using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>Roles (system roles are seeded and cannot be deleted), role permissions and the permission catalogue.</summary>
public sealed partial class RoleService
{
    private static readonly string[] Scopes = { "ALL", "DEPARTMENT", "OWN", "CUSTOMER" };
    /// <summary>Permissions the ADMIN role must always keep so the system stays administrable.</summary>
    private static readonly string[] AdminRequired = { "users.view", "users.manage", "roles.manage" };

    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly UserSecurityStampCache _stamps;
    private readonly ILogger<RoleService> _log;

    public RoleService(IDbConnectionFactory db, IClock clock, ICurrentUser user, IAuditWriter audit, UserSecurityStampCache stamps, ILogger<RoleService> log)
    {
        _db = db; _clock = clock; _user = user; _audit = audit; _stamps = stamps; _log = log;
    }

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,49}$")]
    private static partial Regex CodeRegex();

    private const string SelectRole = @"
SELECT r.Id, r.Code, r.Name, r.Description, r.IsSystem, r.DataScope, r.CreatedAt, r.UpdatedAt, r.RowVersion,
       (SELECT COUNT(*) FROM sec.UserRoles ur JOIN sec.Users u ON u.Id=ur.UserId WHERE ur.RoleId=r.Id AND u.IsDeleted=0) AS UserCount,
       (SELECT COUNT(*) FROM sec.RolePermissions rp WHERE rp.RoleId=r.Id) AS PermissionCount
FROM sec.Roles r";

    public async Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<RoleDto>(new CommandDefinition($"{SelectRole} ORDER BY r.IsSystem DESC, r.Id", cancellationToken: ct))).ToList();
    }

    public async Task<RoleDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    private static async Task<RoleDto> GetAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var role = await conn.QuerySingleOrDefaultAsync<RoleDto>(new CommandDefinition($"{SelectRole} WHERE r.Id=@id", new { id }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Role", id);
        role.PermissionCodes = (await conn.QueryAsync<string>(new CommandDefinition(@"SELECT p.Code FROM sec.RolePermissions rp
JOIN sec.Permissions p ON p.Id=rp.PermissionId WHERE rp.RoleId=@id ORDER BY p.Module, p.Code", new { id }, tx, cancellationToken: ct))).ToList();
        return role;
    }

    public async Task<IReadOnlyList<PermissionDto>> ListPermissionsAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<PermissionDto>(new CommandDefinition(
            "SELECT Id, Code, Module, Name FROM sec.Permissions ORDER BY Module, Code", cancellationToken: ct))).ToList();
    }

    public async Task<RoleDto> CreateAsync(CreateRoleRequest req, CancellationToken ct = default)
    {
        var code = req.Code?.Trim().ToUpperInvariant() ?? "";
        var name = req.Name?.Trim();
        var scope = string.IsNullOrWhiteSpace(req.DataScope) ? "OWN" : req.DataScope.Trim().ToUpperInvariant();
        var errors = new Dictionary<string, string[]>();
        if (!CodeRegex().IsMatch(code)) errors["code"] = new[] { "Mã vai trò: chữ hoa, số, gạch dưới (2-50 ký tự) / Code must be A-Z, 0-9, _ (2-50 chars)." };
        if (string.IsNullOrEmpty(name) || name.Length > 150) errors["name"] = new[] { "Tên vai trò là bắt buộc (≤ 150 ký tự) / Name is required." };
        if (req.Description is { Length: > 500 }) errors["description"] = new[] { "Mô tả tối đa 500 ký tự." };
        if (!Scopes.Contains(scope)) errors["dataScope"] = new[] { "dataScope phải là ALL, DEPARTMENT, OWN hoặc CUSTOMER." };
        else if ((scope == "CUSTOMER") != code.StartsWith("CUSTOMER_"))
            errors["dataScope"] = new[] { "Vai trò khách hàng phải có mã CUSTOMER_* và dataScope CUSTOMER / Customer roles need code CUSTOMER_* and scope CUSTOMER." };
        if (errors.Count > 0) throw new ValidationException("Dữ liệu không hợp lệ / Invalid data.", errors);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Roles WHERE Code=@code", new { code }, tx, cancellationToken: ct)) > 0)
            throw new ConflictException($"Mã vai trò {code} đã tồn tại / Role code already exists.");
        var permIds = await ResolvePermissionsAsync(conn, tx, req.PermissionCodes, Array.Empty<string>(), ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sec.Roles (Code, Name, Description, IsSystem, DataScope) OUTPUT INSERTED.Id VALUES (@code, @name, @description, 0, @scope)",
            new { code, name, description = req.Description?.Trim(), scope }, tx, cancellationToken: ct));
        foreach (var pid in permIds.Select(p => p.Id))
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO sec.RolePermissions (RoleId, PermissionId) VALUES (@id, @pid)", new { id, pid }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "role.created", "ROLE", id, null, new { code, name, scope, permissions = permIds.Select(p => p.Code) }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<RoleDto> UpdateAsync(long id, UpdateRoleRequest req, CancellationToken ct = default)
    {
        var name = req.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 150) throw ValidationException.For("name", "Tên vai trò là bắt buộc (≤ 150 ký tự) / Name is required.");
        if (req.Description is { Length: > 500 }) throw ValidationException.For("description", "Mô tả tối đa 500 ký tự.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await Concurrency.CheckAsync(conn, tx, "sec.Roles", id, req.RowVersion, "role", ct);
        var old = await GetAsync(conn, tx, id, ct);
        var scope = string.IsNullOrWhiteSpace(req.DataScope) ? old.DataScope : req.DataScope.Trim().ToUpperInvariant();
        if (!Scopes.Contains(scope)) throw ValidationException.For("dataScope", "dataScope phải là ALL, DEPARTMENT, OWN hoặc CUSTOMER.");
        if (scope != old.DataScope)
        {
            if (old.IsSystem) throw new BusinessRuleException("system_role", "Không thể đổi phạm vi dữ liệu của vai trò hệ thống / The data scope of a system role cannot be changed.");
            if ((scope == "CUSTOMER") != old.Code.StartsWith("CUSTOMER_"))
                throw ValidationException.For("dataScope", "Phạm vi CUSTOMER chỉ dành cho vai trò CUSTOMER_* / CUSTOMER scope is only for CUSTOMER_* roles.");
        }
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.Roles SET Name=@name, Description=@description, DataScope=@scope, UpdatedAt=@now WHERE Id=@id",
            new { id, name, description = req.Description?.Trim(), scope, now = _clock.UtcNow }, tx, cancellationToken: ct));
        var affected = Array.Empty<long>();
        if (scope != old.DataScope) affected = await RotateStampsForRoleAsync(conn, tx, id, ct);
        await _audit.WriteAsync(conn, tx, "role.updated", "ROLE", id, new { old.Name, old.Description, old.DataScope },
            new { name, description = req.Description, dataScope = scope }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(affected);
        return dto;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        if (old.IsSystem) throw new BusinessRuleException("system_role", "Không thể xóa vai trò hệ thống / System roles cannot be deleted.");
        if (old.UserCount > 0) throw new ConflictException("Vai trò đang được gán cho người dùng / The role is still assigned to users.");
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sec.UserRoles WHERE RoleId=@id", new { id }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sec.Roles WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "role.deleted", "ROLE", id, new { old.Code, old.Name, old.DataScope, old.PermissionCodes }, null, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<RoleDto> SetPermissionsAsync(long id, string[]? permissionCodes, string? rowVersion, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await Concurrency.CheckAsync(conn, tx, "sec.Roles", id, rowVersion, "role", ct);
        var old = await GetAsync(conn, tx, id, ct);
        var perms = await ResolvePermissionsAsync(conn, tx, permissionCodes, old.PermissionCodes ?? Array.Empty<string>(), ct);
        if (old.Code == "ADMIN")
        {
            var missing = AdminRequired.Except(perms.Select(p => p.Code)).ToArray();
            if (missing.Length > 0)
                throw new BusinessRuleException("admin_permissions", $"Vai trò ADMIN phải giữ quyền / ADMIN must keep: {string.Join(", ", missing)}");
        }
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sec.RolePermissions WHERE RoleId=@id", new { id }, tx, cancellationToken: ct));
        foreach (var pid in perms.Select(p => p.Id))
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO sec.RolePermissions (RoleId, PermissionId) VALUES (@id, @pid)", new { id, pid }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sec.Roles SET UpdatedAt=@now WHERE Id=@id", new { id, now = _clock.UtcNow }, tx, cancellationToken: ct));
        var affected = await RotateStampsForRoleAsync(conn, tx, id, ct);
        await _audit.WriteAsync(conn, tx, "role.permissions_changed", "ROLE", id, new { permissions = old.PermissionCodes },
            new { permissions = perms.Select(p => p.Code) }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(affected);
        _log.LogInformation("Permissions of role {RoleCode} changed by {ActorId}; {Count} users must re-authenticate", old.Code, _user.UserId, affected.Length);
        return dto;
    }

    /// <summary>Validates permission codes; newly granted permissions must be held by the acting user (no privilege escalation).</summary>
    private async Task<List<(long Id, string Code)>> ResolvePermissionsAsync(IDbConnection conn, IDbTransaction tx, string[]? codes,
        IReadOnlyCollection<string> existing, CancellationToken ct)
    {
        var clean = IdentityRules.CleanCodes(codes).Select(c => c.ToLowerInvariant()).ToArray();
        if (clean.Length == 0) return new();
        var found = (await conn.QueryAsync<(long Id, string Code)>(new CommandDefinition(
            "SELECT Id, Code FROM sec.Permissions WHERE Code IN @clean", new { clean }, tx, cancellationToken: ct))).ToList();
        var missing = clean.Except(found.Select(f => f.Code), StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0) throw ValidationException.For("permissionCodes", $"Quyền không tồn tại / Unknown permissions: {string.Join(", ", missing)}");
        var lacking = found.Select(f => f.Code).Where(c => !existing.Contains(c) && !_user.Permissions.Contains(c) && !_user.Permissions.Contains("*")).ToArray();
        if (lacking.Length > 0)
            throw new ForbiddenException($"Bạn không thể cấp quyền mà bạn không có / You cannot grant permissions you do not hold: {string.Join(", ", lacking)}");
        return found;
    }

    private async Task<long[]> RotateStampsForRoleAsync(IDbConnection conn, IDbTransaction tx, long roleId, CancellationToken ct) =>
        (await conn.QueryAsync<long>(new CommandDefinition(@"
UPDATE u SET SecurityStamp=NEWID(), UpdatedAt=@now
OUTPUT INSERTED.Id
FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id WHERE ur.RoleId=@roleId AND u.IsDeleted=0",
            new { roleId, now = _clock.UtcNow }, tx, cancellationToken: ct))).ToArray();
}
