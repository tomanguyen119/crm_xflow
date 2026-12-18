using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>Department hierarchy (used for DEPARTMENT data scope and team structure).</summary>
public sealed partial class DepartmentService
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;

    public DepartmentService(IDbConnectionFactory db, IClock clock, ICurrentUser user, IAuditWriter audit)
    {
        _db = db; _clock = clock; _user = user; _audit = audit;
    }

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,50}$")]
    private static partial Regex CodeRegex();

    private sealed class Row
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public long? ParentId { get; set; }
        public string? ParentName { get; set; }
        public long? ManagerUserId { get; set; }
        public string? ManagerName { get; set; }
        public int UserCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public byte[]? RowVersion { get; set; }
        public DepartmentDto ToDto() => new()
        {
            Id = Id, Code = Code, Name = Name, ParentId = ParentId, ParentName = ParentName, ManagerUserId = ManagerUserId, ManagerName = ManagerName,
            UserCount = UserCount, CreatedAt = CreatedAt, UpdatedAt = UpdatedAt, RowVersion = RowVersion is null ? null : Convert.ToBase64String(RowVersion)
        };
    }

    private const string Select = @"
SELECT d.Id, d.Code, d.Name, d.ParentId, p.Name AS ParentName, d.ManagerUserId, m.FullName AS ManagerName,
       (SELECT COUNT(*) FROM sec.Users u WHERE u.DepartmentId=d.Id AND u.IsDeleted=0) AS UserCount,
       d.CreatedAt, d.UpdatedAt, d.RowVersion
FROM sec.Departments d
LEFT JOIN sec.Departments p ON p.Id=d.ParentId
LEFT JOIN sec.Users m ON m.Id=d.ManagerUserId";

    public async Task<IReadOnlyList<DepartmentDto>> ListAsync(string? search, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<Row>(new CommandDefinition($@"{Select}
WHERE d.IsDeleted=0 AND (@search IS NULL OR d.Name LIKE @search OR d.Code LIKE @search) ORDER BY d.Name",
            new { search = string.IsNullOrWhiteSpace(search) ? null : "%" + UserService.EscapeLike(search.Trim()) + "%" }, cancellationToken: ct));
        return rows.Select(r => r.ToDto()).ToList();
    }

    public async Task<DepartmentDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    private static async Task<DepartmentDto> GetAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct) =>
        (await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition($"{Select} WHERE d.Id=@id AND d.IsDeleted=0", new { id }, tx, cancellationToken: ct)))?.ToDto()
        ?? throw new NotFoundException("Department", id);

    private async Task ValidateAsync(IDbConnection conn, IDbTransaction tx, long? id, DepartmentRequest req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(req.Code) || !CodeRegex().IsMatch(req.Code.Trim())) errors["code"] = new[] { "Mã phòng ban không hợp lệ (≤ 50 ký tự, A-Z 0-9 _ . -) / Invalid code." };
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length > 200) errors["name"] = new[] { "Tên phòng ban là bắt buộc (≤ 200 ký tự) / Name is required." };
        if (errors.Count > 0) throw new ValidationException("Dữ liệu không hợp lệ / Invalid data.", errors);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Departments WHERE Code=@code AND IsDeleted=0 AND (@id IS NULL OR Id<>@id)",
                new { code = req.Code!.Trim().ToUpperInvariant(), id }, tx, cancellationToken: ct)) > 0)
            throw new ConflictException("Mã phòng ban đã tồn tại / Department code already exists.");
        if (req.ParentId is not null)
        {
            if (req.ParentId == id) throw ValidationException.For("parentId", "Phòng ban không thể là cha của chính nó / A department cannot be its own parent.");
            if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Departments WHERE Id=@ParentId AND IsDeleted=0",
                    new { req.ParentId }, tx, cancellationToken: ct)) == 0)
                throw ValidationException.For("parentId", "Phòng ban cha không tồn tại / Parent department not found.");
            if (id is not null)
            {
                // walk up from the new parent; reaching this department means a cycle
                var cycle = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
WITH up AS (SELECT Id, ParentId, 0 AS Depth FROM sec.Departments WHERE Id=@ParentId
            UNION ALL SELECT d.Id, d.ParentId, up.Depth+1 FROM sec.Departments d JOIN up ON d.Id=up.ParentId WHERE up.Depth < 100)
SELECT COUNT(*) FROM up WHERE Id=@id", new { req.ParentId, id }, tx, cancellationToken: ct));
                if (cycle > 0) throw ValidationException.For("parentId", "Cấu trúc phòng ban bị vòng lặp / Department hierarchy would contain a cycle.");
            }
        }
        if (req.ManagerUserId is not null && await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE Id=@ManagerUserId AND IsDeleted=0 AND UserType='STAFF'", new { req.ManagerUserId }, tx, cancellationToken: ct)) == 0)
            throw ValidationException.For("managerUserId", "Người quản lý không tồn tại / Manager not found.");
    }

    public async Task<DepartmentDto> CreateAsync(DepartmentRequest req, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await ValidateAsync(conn, tx, null, req, ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sec.Departments (Code, Name, ParentId, ManagerUserId, CreatedAt, CreatedBy) OUTPUT INSERTED.Id
VALUES (@code, @name, @ParentId, @ManagerUserId, @now, @actor)",
            new { code = req.Code!.Trim().ToUpperInvariant(), name = req.Name!.Trim(), req.ParentId, req.ManagerUserId, now = _clock.UtcNow, actor = _user.UserId },
            tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "department.created", "DEPARTMENT", id, null, new { req.Code, req.Name, req.ParentId, req.ManagerUserId }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<DepartmentDto> UpdateAsync(long id, DepartmentRequest req, CancellationToken ct = default)
    {
        var rv = IdentityRules.ParseRowVersion(req.RowVersion) ?? throw ValidationException.For("rowVersion", "rowVersion là bắt buộc / rowVersion is required.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        await ValidateAsync(conn, tx, id, req, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.Departments SET Code=@code, Name=@name, ParentId=@ParentId, ManagerUserId=@ManagerUserId, UpdatedAt=@now, UpdatedBy=@actor
WHERE Id=@id AND IsDeleted=0 AND RowVersion=@rv",
            new { id, code = req.Code!.Trim().ToUpperInvariant(), name = req.Name!.Trim(), req.ParentId, req.ManagerUserId, now = _clock.UtcNow, actor = _user.UserId, rv },
            tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("Dữ liệu đã bị thay đổi bởi người khác / The record was modified by someone else.");
        await _audit.WriteAsync(conn, tx, "department.updated", "DEPARTMENT", id, new { old.Code, old.Name, old.ParentId, old.ManagerUserId },
            new { req.Code, req.Name, req.ParentId, req.ManagerUserId }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        if (old.UserCount > 0) throw new ConflictException("Phòng ban còn nhân viên / The department still has users.");
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Departments WHERE ParentId=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct)) > 0)
            throw new ConflictException("Phòng ban còn phòng ban con / The department has sub-departments.");
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sec.Departments SET IsDeleted=1, UpdatedAt=@now, UpdatedBy=@actor WHERE Id=@id",
            new { id, now = _clock.UtcNow, actor = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "department.deleted", "DEPARTMENT", id, new { old.Code, old.Name }, null, ct);
        await tx.CommitAsync(ct);
    }
}
