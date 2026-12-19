using System.Data;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Identity;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>User administration, role assignment, activation, password reset and the employee skill matrix.</summary>
public sealed class UserService
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IPasswordHasher<object> _hasher;
    private readonly UserSecurityStampCache _stamps;
    private readonly ILogger<UserService> _log;
    private readonly IEventPublisher _events;

    public UserService(IDbConnectionFactory db, IClock clock, ICurrentUser user, IAuditWriter audit, IPasswordHasher<object> hasher,
        UserSecurityStampCache stamps, ILogger<UserService> log, IEventPublisher events)
    {
        _db = db; _clock = clock; _user = user; _audit = audit; _hasher = hasher; _stamps = stamps; _log = log; _events = events;
    }

    /// <summary>
    /// Customer portal accounts: publishes customer.account_provisioned / customer.account_status_changed (outbox) so subscribed
    /// websites learn the account status. Only the status and opaque references leave the CRM (see IntegrationSyncHandler).
    /// </summary>
    private Task PublishAccountEventAsync(IDbConnection conn, IDbTransaction tx, string userType, long userId, string eventType, string? to, CancellationToken ct) =>
        userType != "CUSTOMER" ? Task.CompletedTask
            : _events.PublishAsync(conn, tx, new DomainEventMessage(eventType, "USER", userId, to is null ? null : new { to }, _user.UserId), ct);

    private const string SelectUser = @"
SELECT u.Id, u.Email, u.FullName, u.Phone, u.UserType, u.CustomerId, c.Name AS CustomerName, u.DepartmentId, d.Name AS DepartmentName,
       u.Title, u.PreferredLanguage, u.IsActive, u.TwoFactorEnabled, u.LastLoginAt, u.LockoutEndAt, u.CreatedAt, u.UpdatedAt,
       u.RowVersion AS RowVersionBytes
FROM sec.Users u
LEFT JOIN sec.Departments d ON d.Id = u.DepartmentId
LEFT JOIN crm.Customers c ON c.Id = u.CustomerId";

    private sealed class UserRow
    {
        public long Id { get; set; }
        public string Email { get; set; } = "";
        public string FullName { get; set; } = "";
        public string? Phone { get; set; }
        public string UserType { get; set; } = "";
        public long? CustomerId { get; set; }
        public string? CustomerName { get; set; }
        public long? DepartmentId { get; set; }
        public string? DepartmentName { get; set; }
        public string? Title { get; set; }
        public string PreferredLanguage { get; set; } = "vi";
        public bool IsActive { get; set; }
        public bool TwoFactorEnabled { get; set; }
        public DateTime? LastLoginAt { get; set; }
        public DateTime? LockoutEndAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public byte[]? RowVersionBytes { get; set; }

        public UserDto ToDto(IReadOnlyList<string> roles) => new()
        {
            Id = Id, Email = Email, FullName = FullName, Phone = Phone, UserType = UserType, CustomerId = CustomerId, CustomerName = CustomerName,
            DepartmentId = DepartmentId, DepartmentName = DepartmentName, Title = Title, PreferredLanguage = PreferredLanguage, IsActive = IsActive,
            TwoFactorEnabled = TwoFactorEnabled, LastLoginAt = LastLoginAt, LockoutEndAt = LockoutEndAt, CreatedAt = CreatedAt, UpdatedAt = UpdatedAt,
            Roles = roles, RowVersion = RowVersionBytes is null ? null : Convert.ToBase64String(RowVersionBytes)
        };
    }

    // ------------------------------------------------------------------ queries
    public async Task<PagedResult<UserDto>> ListAsync(UserListQuery q, CancellationToken ct = default)
    {
        var page = new PageRequest(q.Page, q.PageSize, q.Search, q.SortBy, q.SortDesc);
        var where = new List<string> { "u.IsDeleted = 0" };
        var p = new DynamicParameters();
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            where.Add("(u.FullName LIKE @search OR u.Email LIKE @search OR u.Phone LIKE @search OR u.Title LIKE @search)");
            p.Add("search", "%" + EscapeLike(q.Search.Trim()) + "%");
        }
        if (!string.IsNullOrWhiteSpace(q.RoleCode))
        {
            where.Add("EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=u.Id AND r.Code=@roleCode)");
            p.Add("roleCode", q.RoleCode.Trim());
        }
        if (q.DepartmentId is not null) { where.Add("u.DepartmentId = @departmentId"); p.Add("departmentId", q.DepartmentId); }
        if (q.IsActive is not null) { where.Add("u.IsActive = @isActive"); p.Add("isActive", q.IsActive); }
        if (!string.IsNullOrWhiteSpace(q.UserType)) { where.Add("u.UserType = @userType"); p.Add("userType", q.UserType.Trim().ToUpperInvariant()); }
        var orderCol = (q.SortBy ?? "").ToLowerInvariant() switch
        {
            "email" => "u.Email", "createdat" => "u.CreatedAt", "lastloginat" => "u.LastLoginAt", "department" => "d.Name", _ => "u.FullName"
        };
        var sql = $@"{SelectUser} WHERE {string.Join(" AND ", where)}
ORDER BY {orderCol} {(page.SortDesc ? "DESC" : "ASC")}, u.Id OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;
SELECT COUNT(*) FROM sec.Users u WHERE {string.Join(" AND ", where)};";
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);

        await using var conn = await _db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition(sql, p, cancellationToken: ct));
        var rows = (await multi.ReadAsync<UserRow>()).ToList();
        var total = await multi.ReadSingleAsync<int>();
        var roles = await LoadRolesAsync(conn, null, rows.Select(r => r.Id).ToArray());
        return new PagedResult<UserDto>(rows.Select(r => r.ToDto(roles.GetValueOrDefault(r.Id) ?? new List<string>())).ToList(), total,
            page.SafePage, page.SafePageSize);
    }

    public async Task<UserDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    private static async Task<UserDto> GetAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<UserRow>(new CommandDefinition($"{SelectUser} WHERE u.Id=@id AND u.IsDeleted=0", new { id }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("User", id);
        var roles = await LoadRolesAsync(conn, tx, new[] { id });
        return row.ToDto(roles.GetValueOrDefault(id) ?? new List<string>());
    }

    private static async Task<Dictionary<long, List<string>>> LoadRolesAsync(IDbConnection conn, IDbTransaction? tx, long[] ids)
    {
        if (ids.Length == 0) return new();
        var rows = await conn.QueryAsync<(long UserId, string Code)>(
            "SELECT ur.UserId, r.Code FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId WHERE ur.UserId IN @ids ORDER BY r.Code", new { ids }, tx);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(x => x.Code).ToList());
    }

    internal static string EscapeLike(string s) => s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

    // ------------------------------------------------------------------ commands
    public async Task<UserDto> CreateAsync(CreateUserRequest req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var email = req.Email?.Trim();
        if (!IdentityRules.IsValidEmail(email)) errors["email"] = new[] { "Email không hợp lệ / Invalid e-mail." };
        var fullName = req.FullName?.Trim();
        if (string.IsNullOrEmpty(fullName) || fullName.Length > 200) errors["fullName"] = new[] { "Họ tên là bắt buộc (≤ 200 ký tự) / Full name is required." };
        var pwErrors = PasswordPolicy.Validate(req.Password);
        if (pwErrors.Count > 0) errors["password"] = pwErrors.ToArray();
        var userType = string.IsNullOrWhiteSpace(req.UserType) ? "STAFF" : req.UserType.Trim().ToUpperInvariant();
        if (userType is not ("STAFF" or "CUSTOMER")) errors["userType"] = new[] { "userType phải là STAFF hoặc CUSTOMER." };
        var lang = string.IsNullOrWhiteSpace(req.PreferredLanguage) ? "vi" : req.PreferredLanguage.Trim().ToLowerInvariant();
        if (!IdentityRules.Languages.Contains(lang)) errors["preferredLanguage"] = new[] { "Ngôn ngữ phải là 'vi' hoặc 'en'." };
        if (req.Phone is { Length: > 30 }) errors["phone"] = new[] { "Số điện thoại tối đa 30 ký tự." };
        if (req.Title is { Length: > 150 }) errors["title"] = new[] { "Chức danh tối đa 150 ký tự." };
        if (errors.Count > 0) throw new ValidationException("Dữ liệu không hợp lệ / Invalid data.", errors);

        var roleCodes = IdentityRules.CleanCodes(req.RoleCodes).Select(c => c.ToUpperInvariant()).ToArray();
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await ValidateLinksAsync(conn, tx, userType, req.CustomerId, req.DepartmentId, ct);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE NormalizedEmail=@n AND IsDeleted=0", new { n = IdentityRules.Normalize(email!) }, tx, cancellationToken: ct)) > 0)
            throw new ConflictException("Email đã được sử dụng / E-mail is already in use.");
        var roleIds = await ResolveRolesAsync(conn, tx, roleCodes, userType, ct);

        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sec.Users (Email, NormalizedEmail, FullName, Phone, PasswordHash, UserType, CustomerId, DepartmentId, Title, PreferredLanguage, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@email, @norm, @fullName, @phone, @hash, @userType, @customerId, @departmentId, @title, @lang, @now, @actor)",
            new
            {
                email, norm = IdentityRules.Normalize(email!), fullName, phone = req.Phone?.Trim(), hash = _hasher.HashPassword(new object(), req.Password!),
                userType, customerId = userType == "CUSTOMER" ? req.CustomerId : null, departmentId = req.DepartmentId, title = req.Title?.Trim(),
                lang, now, actor = _user.UserId
            }, tx, cancellationToken: ct));
        foreach (var rid in roleIds)
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO sec.UserRoles (UserId, RoleId) VALUES (@id, @rid)", new { id, rid }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "user.created", "USER", id, null,
            new { email, fullName, userType, req.CustomerId, req.DepartmentId, roles = roleCodes }, ct);
        await PublishAccountEventAsync(conn, tx, userType, id, Core.Integration.OutboundEvents.CustomerAccountProvisioned, null, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("User {UserId} created by {ActorId}", id, _user.UserId);
        return dto;
    }

    public async Task<UserDto> UpdateAsync(long id, UpdateUserRequest req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var email = req.Email?.Trim();
        if (!IdentityRules.IsValidEmail(email)) errors["email"] = new[] { "Email không hợp lệ / Invalid e-mail." };
        var fullName = req.FullName?.Trim();
        if (string.IsNullOrEmpty(fullName) || fullName.Length > 200) errors["fullName"] = new[] { "Họ tên là bắt buộc (≤ 200 ký tự) / Full name is required." };
        var lang = string.IsNullOrWhiteSpace(req.PreferredLanguage) ? "vi" : req.PreferredLanguage.Trim().ToLowerInvariant();
        if (!IdentityRules.Languages.Contains(lang)) errors["preferredLanguage"] = new[] { "Ngôn ngữ phải là 'vi' hoặc 'en'." };
        if (req.Phone is { Length: > 30 }) errors["phone"] = new[] { "Số điện thoại tối đa 30 ký tự." };
        if (req.Title is { Length: > 150 }) errors["title"] = new[] { "Chức danh tối đa 150 ký tự." };
        if (errors.Count > 0) throw new ValidationException("Dữ liệu không hợp lệ / Invalid data.", errors);
        var rowVersion = IdentityRules.ParseRowVersion(req.RowVersion)
            ?? throw ValidationException.For("rowVersion", "rowVersion là bắt buộc / rowVersion is required.");

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        await EnsureCanManageAsync(conn, tx, id, "update", ct);
        await ValidateLinksAsync(conn, tx, old.UserType, req.CustomerId, req.DepartmentId, ct);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE NormalizedEmail=@n AND IsDeleted=0 AND Id<>@id", new { n = IdentityRules.Normalize(email!), id }, tx, cancellationToken: ct)) > 0)
            throw new ConflictException("Email đã được sử dụng / E-mail is already in use.");
        var customerChanged = old.UserType == "CUSTOMER" && old.CustomerId != req.CustomerId;
        var emailChanged = !string.Equals(old.Email, email, StringComparison.OrdinalIgnoreCase);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.Users SET Email=@email, NormalizedEmail=@norm, FullName=@fullName, Phone=@phone, DepartmentId=@departmentId, Title=@title,
    PreferredLanguage=@lang, CustomerId=@customerId, UpdatedAt=@now, UpdatedBy=@actor,
    SecurityStamp = CASE WHEN @rotate = 1 THEN NEWID() ELSE SecurityStamp END
WHERE Id=@id AND IsDeleted=0 AND RowVersion=@rowVersion",
            new
            {
                id, email, norm = IdentityRules.Normalize(email!), fullName, phone = req.Phone?.Trim(), departmentId = req.DepartmentId, title = req.Title?.Trim(),
                lang, customerId = old.UserType == "CUSTOMER" ? req.CustomerId : null, now = _clock.UtcNow, actor = _user.UserId,
                rotate = customerChanged || emailChanged || old.DepartmentId != req.DepartmentId, rowVersion
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("Dữ liệu đã bị thay đổi bởi người khác / The record was modified by someone else.");
        await _audit.WriteAsync(conn, tx, "user.updated", "USER", id,
            new { old.Email, old.FullName, old.Phone, old.DepartmentId, old.Title, old.PreferredLanguage, old.CustomerId },
            new { email, fullName, req.Phone, req.DepartmentId, req.Title, lang, req.CustomerId }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(id);
        return dto;
    }

    public async Task<UserDto> SetRolesAsync(long id, string[]? roleCodes, CancellationToken ct = default)
    {
        var codes = IdentityRules.CleanCodes(roleCodes).Select(c => c.ToUpperInvariant()).ToArray();
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var old = await GetAsync(conn, tx, id, ct);
        await EnsureCanManageAsync(conn, tx, id, "set_roles", ct);
        var roleIds = await ResolveRolesAsync(conn, tx, codes, old.UserType, ct, previous: old.Roles);
        if (old.Roles.Contains("ADMIN") && !codes.Contains("ADMIN") && old.IsActive)
            await EnsureAnotherAdminAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sec.UserRoles WHERE UserId=@id", new { id }, tx, cancellationToken: ct));
        foreach (var rid in roleIds)
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO sec.UserRoles (UserId, RoleId) VALUES (@id, @rid)", new { id, rid }, tx, cancellationToken: ct));
        await IdentityRules.RotateSecurityStampAsync(conn, tx, id, _user.UserId, now);
        await _audit.WriteAsync(conn, tx, "user.roles_changed", "USER", id, new { roles = old.Roles }, new { roles = codes }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(id);
        _log.LogInformation("Roles of user {UserId} changed by {ActorId}: {Roles}", id, _user.UserId, string.Join(",", codes));
        return dto;
    }

    public async Task<UserDto> SetActiveAsync(long id, bool isActive, CancellationToken ct = default)
    {
        if (!isActive && id == _user.UserId) throw new BusinessRuleException("cannot_deactivate_self", "Không thể tự khóa tài khoản của mình / You cannot deactivate your own account.");
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var old = await GetAsync(conn, tx, id, ct);
        await EnsureCanManageAsync(conn, tx, id, isActive ? "activate" : "deactivate", ct);
        if (!isActive && old.IsActive && old.Roles.Contains("ADMIN")) await EnsureAnotherAdminAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.Users SET IsActive=@isActive, SecurityStamp=NEWID(), UpdatedAt=@now, UpdatedBy=@actor,
    FailedLoginCount = CASE WHEN @isActive=1 THEN 0 ELSE FailedLoginCount END,
    LockoutEndAt = CASE WHEN @isActive=1 THEN NULL ELSE LockoutEndAt END
WHERE Id=@id", new { id, isActive, now, actor = _user.UserId }, tx, cancellationToken: ct));
        if (!isActive) await IdentityRules.RevokeAllRefreshTokensAsync(conn, tx, id, "USER_DEACTIVATED", now);
        await _audit.WriteAsync(conn, tx, isActive ? "user.activated" : "user.deactivated", "USER", id,
            new { old.IsActive }, new { isActive }, ct);
        if (old.IsActive != isActive)
            await PublishAccountEventAsync(conn, tx, old.UserType, id, Core.Integration.OutboundEvents.CustomerAccountStatusChanged,
                isActive ? Core.Integration.AccountSyncStatus.Active : Core.Integration.AccountSyncStatus.Disabled, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(id);
        return dto;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        if (id == _user.UserId) throw new BusinessRuleException("cannot_delete_self", "Không thể xóa tài khoản của chính mình / You cannot delete your own account.");
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var old = await GetAsync(conn, tx, id, ct);
        await EnsureCanManageAsync(conn, tx, id, "delete", ct);
        if (old.IsActive && old.Roles.Contains("ADMIN")) await EnsureAnotherAdminAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.Users SET IsDeleted=1, IsActive=0, SecurityStamp=NEWID(), UpdatedAt=@now, UpdatedBy=@actor WHERE Id=@id",
            new { id, now, actor = _user.UserId }, tx, cancellationToken: ct));
        await IdentityRules.RevokeAllRefreshTokensAsync(conn, tx, id, "USER_DELETED", now);
        await _audit.WriteAsync(conn, tx, "user.deleted", "USER", id, new { old.Email, old.FullName, old.Roles }, null, ct);
        await PublishAccountEventAsync(conn, tx, old.UserType, id, Core.Integration.OutboundEvents.CustomerAccountStatusChanged,
            Core.Integration.AccountSyncStatus.Deleted, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(id);
    }

    public async Task ResetPasswordAsync(long id, string? newPassword, CancellationToken ct = default)
    {
        var errors = PasswordPolicy.Validate(newPassword);
        if (errors.Count > 0) throw new ValidationException(errors[0], new Dictionary<string, string[]> { ["newPassword"] = errors.ToArray() });
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await EnsureCanManageAsync(conn, tx, id, "reset_password", ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.Users SET PasswordHash=@h, SecurityStamp=NEWID(), FailedLoginCount=0, LockoutEndAt=NULL, UpdatedAt=@now, UpdatedBy=@actor
WHERE Id=@id AND IsDeleted=0", new { id, h = _hasher.HashPassword(new object(), newPassword!), now, actor = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new NotFoundException("User", id);
        await IdentityRules.RevokeAllRefreshTokensAsync(conn, tx, id, "PASSWORD_RESET", now);
        await _audit.WriteAsync(conn, tx, "user.password_reset", "USER", id, null, null, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(id);
        _log.LogInformation("Password of user {UserId} reset by {ActorId}", id, _user.UserId);
    }

    public async Task ResetTwoFactorAsync(long id, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await EnsureCanManageAsync(conn, tx, id, "reset_2fa", ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.Users SET TwoFactorEnabled=0, TwoFactorSecretEnc=NULL, TwoFactorLastStep=NULL, SecurityStamp=NEWID(), UpdatedAt=@now, UpdatedBy=@actor
WHERE Id=@id AND IsDeleted=0", new { id, now, actor = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new NotFoundException("User", id);
        await IdentityRules.RevokeAllRefreshTokensAsync(conn, tx, id, "2FA_RESET", now);
        await _audit.WriteAsync(conn, tx, "user.2fa_reset", "USER", id, null, null, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(id);
    }

    // ------------------------------------------------------------------ helpers
    private static async Task ValidateLinksAsync(IDbConnection conn, IDbTransaction tx, string userType, long? customerId, long? departmentId, CancellationToken ct)
    {
        if (userType == "CUSTOMER")
        {
            if (customerId is null) throw ValidationException.For("customerId", "Tài khoản khách hàng phải gắn với một khách hàng / Customer users must be linked to a customer.");
            if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM crm.Customers WHERE Id=@customerId AND IsDeleted=0",
                    new { customerId }, tx, cancellationToken: ct)) == 0)
                throw ValidationException.For("customerId", "Khách hàng không tồn tại / Customer not found.");
        }
        else if (customerId is not null)
            throw ValidationException.For("customerId", "Chỉ tài khoản khách hàng mới gắn customerId / Only customer users can have a customerId.");
        if (departmentId is not null && await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Departments WHERE Id=@departmentId AND IsDeleted=0", new { departmentId }, tx, cancellationToken: ct)) == 0)
            throw ValidationException.For("departmentId", "Phòng ban không tồn tại / Department not found.");
    }

    /// <summary>Resolves role codes, enforcing customer/staff role separation and preventing privilege escalation:
    /// a newly granted role may only contain permissions the acting user holds.</summary>
    private async Task<long[]> ResolveRolesAsync(IDbConnection conn, IDbTransaction tx, string[] codes, string userType, CancellationToken ct,
        IReadOnlyList<string>? previous = null)
    {
        if (codes.Length == 0) return Array.Empty<long>();
        var roles = (await conn.QueryAsync<(long Id, string Code)>(new CommandDefinition(
            "SELECT Id, Code FROM sec.Roles WHERE Code IN @codes", new { codes }, tx, cancellationToken: ct))).ToList();
        var missing = codes.Except(roles.Select(r => r.Code), StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0) throw ValidationException.For("roleCodes", $"Vai trò không tồn tại / Unknown roles: {string.Join(", ", missing)}");
        foreach (var r in roles)
        {
            var isCustomerRole = r.Code.StartsWith("CUSTOMER_", StringComparison.OrdinalIgnoreCase);
            if (userType == "CUSTOMER" && !isCustomerRole)
                throw ValidationException.For("roleCodes", $"Tài khoản khách hàng chỉ được gán vai trò CUSTOMER_* / Customer users can only have CUSTOMER_* roles ({r.Code}).");
            if (userType != "CUSTOMER" && isCustomerRole)
                throw ValidationException.For("roleCodes", $"Vai trò {r.Code} chỉ dành cho tài khoản khách hàng / {r.Code} is for customer users only.");
        }
        var granted = roles.Where(r => previous is null || !previous.Contains(r.Code, StringComparer.OrdinalIgnoreCase)).Select(r => r.Id).ToArray();
        if (granted.Length > 0 && !_user.Permissions.Contains("*"))
        {
            var needed = await conn.QueryAsync<string>(new CommandDefinition(@"SELECT DISTINCT p.Code FROM sec.RolePermissions rp
JOIN sec.Permissions p ON p.Id=rp.PermissionId WHERE rp.RoleId IN @granted", new { granted }, tx, cancellationToken: ct));
            var lacking = needed.Where(p => !_user.Permissions.Contains(p)).ToArray();
            if (lacking.Length > 0)
                throw new ForbiddenException($"Bạn không thể cấp quyền mà bạn không có / You cannot grant permissions you do not hold: {string.Join(", ", lacking.Take(10))}");
        }
        return roles.Select(r => r.Id).ToArray();
    }

    /// <summary>
    /// Anti-takeover rule for every administrative action on another account (profile/e-mail change, roles, activation, deletion,
    /// password and 2FA reset, skills): the target's effective permissions must be a subset of the actor's – the same rule
    /// <see cref="ResolveRolesAsync"/> applies when granting roles. Otherwise a users.manage holder could reset the password of an
    /// administrator and sign in as them. Actions on one's own account are not restricted here (self-service rules apply).
    /// </summary>
    private async Task EnsureCanManageAsync(IDbConnection conn, IDbTransaction tx, long targetUserId, string action, CancellationToken ct)
    {
        if (_user.Permissions.Contains("*") || targetUserId == _user.UserId) return;
        var targetPermissions = await conn.QueryAsync<string>(new CommandDefinition(@"
SELECT DISTINCT p.Code FROM sec.UserRoles ur
JOIN sec.RolePermissions rp ON rp.RoleId = ur.RoleId
JOIN sec.Permissions p ON p.Id = rp.PermissionId
WHERE ur.UserId = @targetUserId", new { targetUserId }, tx, cancellationToken: ct));
        var lacking = targetPermissions.Where(p => !_user.Permissions.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).ToArray();
        if (lacking.Length == 0) return;
        _log.LogWarning("User {ActorId} refused {Action} on user {TargetId}: target holds permissions the actor lacks ({Lacking})",
            _user.UserId, action, targetUserId, string.Join(",", lacking.Take(10)));
        throw new ForbiddenException("target_has_more_permissions",
            "Không thể thao tác trên tài khoản có quyền mà bạn không có / You cannot manage an account that holds permissions you do not have: " +
            string.Join(", ", lacking.Take(10)));
    }

    private static async Task EnsureAnotherAdminAsync(IDbConnection conn, IDbTransaction tx, long excludingUserId, CancellationToken ct)
    {
        var others = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(*) FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles r ON r.Id=ur.RoleId
WHERE r.Code='ADMIN' AND u.IsActive=1 AND u.IsDeleted=0 AND u.Id<>@excludingUserId", new { excludingUserId }, tx, cancellationToken: ct));
        if (others == 0) throw new BusinessRuleException("last_admin", "Phải còn ít nhất một quản trị viên đang hoạt động / At least one active administrator is required.");
    }

    // ------------------------------------------------------------------ skills
    public async Task<IReadOnlyList<SkillDto>> GetSkillsAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Users WHERE Id=@userId AND IsDeleted=0", new { userId }, cancellationToken: ct)) == 0)
            throw new NotFoundException("User", userId);
        return (await conn.QueryAsync<SkillDto>(new CommandDefinition(
            "SELECT SkillCode, Level, YearsOfExperience, Note FROM sec.EmployeeSkills WHERE UserId=@userId ORDER BY Level DESC, SkillCode",
            new { userId }, cancellationToken: ct))).ToList();
    }

    public async Task<IReadOnlyList<SkillDto>> SetSkillsAsync(long userId, IReadOnlyList<SkillInput>? skills, CancellationToken ct = default)
    {
        skills ??= Array.Empty<SkillInput>();
        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < skills.Count; i++)
        {
            var s = skills[i];
            var code = s.SkillCode?.Trim();
            if (string.IsNullOrEmpty(code) || code.Length > 50 || !code.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
                errors[$"[{i}].skillCode"] = new[] { "Mã kỹ năng không hợp lệ (A-Z, 0-9, _ - ., ≤ 50) / Invalid skill code." };
            if (s.Level is < 1 or > 5) errors[$"[{i}].level"] = new[] { "Level phải từ 1 đến 5 / Level must be 1-5." };
            if (s.YearsOfExperience is < 0 or > 999) errors[$"[{i}].yearsOfExperience"] = new[] { "Số năm kinh nghiệm không hợp lệ." };
            if (s.Note is { Length: > 500 }) errors[$"[{i}].note"] = new[] { "Ghi chú tối đa 500 ký tự." };
        }
        var dup = skills.GroupBy(s => s.SkillCode?.Trim().ToUpperInvariant()).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        if (dup.Length > 0) errors["skillCode"] = new[] { $"Mã kỹ năng bị trùng / Duplicate skill codes: {string.Join(", ", dup)}" };
        if (errors.Count > 0) throw new ValidationException("Dữ liệu kỹ năng không hợp lệ / Invalid skills.", errors);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var userType = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT UserType FROM sec.Users WHERE Id=@userId AND IsDeleted=0", new { userId }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("User", userId);
        await EnsureCanManageAsync(conn, tx, userId, "set_skills", ct);
        if (userType != "STAFF") throw new BusinessRuleException("not_staff", "Chỉ nhân viên mới có ma trận kỹ năng / Only staff users have skills.");
        var old = (await conn.QueryAsync<SkillDto>(new CommandDefinition(
            "SELECT SkillCode, Level, YearsOfExperience, Note FROM sec.EmployeeSkills WHERE UserId=@userId", new { userId }, tx, cancellationToken: ct))).ToList();
        // skills reference the catalog (sec.SkillCatalog): unknown codes are refused, inactive ones only kept when the person already had them
        var catalog = (await conn.QueryAsync<(string Code, bool IsActive)>(new CommandDefinition("SELECT Code, IsActive FROM sec.SkillCatalog", transaction: tx, cancellationToken: ct)))
            .ToDictionary(x => x.Code, x => x.IsActive, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < skills.Count; i++)
        {
            var code = skills[i].SkillCode!.Trim().ToUpperInvariant();
            if (!catalog.TryGetValue(code, out var active))
                errors[$"[{i}].skillCode"] = new[] { $"Kỹ năng {code} không có trong danh mục / Skill {code} is not in the skill catalog." };
            else if (!active && !old.Any(o => o.SkillCode == code))
                errors[$"[{i}].skillCode"] = new[] { $"Kỹ năng {code} đã ngừng sử dụng / Skill {code} is no longer active." };
        }
        if (errors.Count > 0) throw new ValidationException("Dữ liệu kỹ năng không hợp lệ / Invalid skills.", errors);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sec.EmployeeSkills WHERE UserId=@userId", new { userId }, tx, cancellationToken: ct));
        foreach (var s in skills)
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sec.EmployeeSkills (UserId, SkillCode, Level, YearsOfExperience, Note) VALUES (@userId, @code, @level, @years, @note)",
                new { userId, code = s.SkillCode!.Trim().ToUpperInvariant(), level = (byte)s.Level, years = s.YearsOfExperience, note = s.Note?.Trim() },
                tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "user.skills_updated", "USER", userId, old, skills, ct);
        await tx.CommitAsync(ct);
        return await GetSkillsAsync(userId, ct);
    }

    /// <summary>Active staff with the skill at or above minLevel, with their open task count (for workload-aware assignment).</summary>
    public async Task<IReadOnlyList<SkillSearchRow>> SearchSkillsAsync(string? skillCode, int? minLevel, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(skillCode)) throw ValidationException.For("skillCode", "skillCode là bắt buộc / skillCode is required.");
        if (minLevel is < 1 or > 5) throw ValidationException.For("minLevel", "minLevel phải từ 1 đến 5 / minLevel must be 1-5.");
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<SkillSearchRow>(new CommandDefinition(@"
SELECT u.Id AS UserId, u.FullName, u.Email, u.DepartmentId, d.Name AS DepartmentName, s.SkillCode, s.Level, s.YearsOfExperience,
       (SELECT COUNT(*) FROM crm.Tasks t WHERE t.AssigneeUserId=u.Id AND t.IsDeleted=0 AND t.Status IN ('OPEN','IN_PROGRESS')) AS OpenTaskCount
FROM sec.EmployeeSkills s
JOIN sec.Users u ON u.Id = s.UserId
LEFT JOIN sec.Departments d ON d.Id = u.DepartmentId
WHERE s.SkillCode=@code AND s.Level >= @minLevel AND u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'
ORDER BY s.Level DESC, OpenTaskCount ASC, u.FullName",
            new { code = skillCode.Trim().ToUpperInvariant(), minLevel = minLevel ?? 1 }, cancellationToken: ct))).ToList();
    }
}
