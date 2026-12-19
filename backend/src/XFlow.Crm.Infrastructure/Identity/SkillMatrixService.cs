using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Identity;

public static class SkillGroups
{
    public static readonly string[] All = { "BUSINESS", "PRODUCT", "TECHNICAL", "SERVICE", "MANAGEMENT", "SALES", "SUPPORT", "OTHER" };
    public static readonly string[] ProductLines = { "XFLOW", "HRONLINE", "CONBASE", "LANDCORE", "CUSTOM", "SERVICE" };
}

public sealed record SkillCatalogDto(string Code, string Name, string SkillGroup, string? ProductLine, string? Description, bool IsActive, int SortOrder, int HolderCount);

public sealed record SkillCatalogInput(string? Code, string? Name, string? SkillGroup, string? ProductLine, string? Description, bool IsActive = true, int SortOrder = 0);

public sealed record SkillMatrixQuery(long? DepartmentId = null, string? ProductLine = null, string? SkillCode = null, string? SkillGroup = null, string? Search = null);

public sealed record SkillMatrixCell(string SkillCode, int Level, decimal? YearsOfExperience, string? Note);

public sealed record SkillMatrixPerson(long UserId, string FullName, string? Title, long? DepartmentId, string? DepartmentName, IReadOnlyList<SkillMatrixCell> Skills);

public sealed record SkillMatrixDto(IReadOnlyList<SkillCatalogDto> Skills, IReadOnlyList<SkillMatrixPerson> People);

/// <summary>Level 0 / null removes the skill from the person.</summary>
public sealed record SkillCellInput(int? Level, decimal? YearsOfExperience, string? Note);

/// <summary>
/// Skill catalog and the people x skills matrix (spec PHẦN VII §3 Skill Matrix). The catalog is the list of skills staff can hold
/// (sec.SkillCatalog); sec.EmployeeSkills references it. Reading: skills.view (catalog also for users.view / projects.view, used by pickers);
/// changing the catalog or a person's level: skills.manage. Every change is audited.
/// </summary>
public sealed partial class SkillMatrixService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<SkillMatrixService> _log;

    public SkillMatrixService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<SkillMatrixService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    [GeneratedRegex("^[A-Z0-9_]{2,50}$")]
    private static partial Regex CodeRegex();

    private bool IsStaff => _user.CustomerId is null && _user.DataScope != DataScope.Customer;

    private void Require(params string[] anyOf)
    {
        if (!IsStaff || !anyOf.Any(_user.Has)) throw new ForbiddenException();
    }

    private const string CatalogSelect = @"SELECT s.Code, s.Name, s.SkillGroup, s.ProductLine, s.Description, s.IsActive, s.SortOrder,
       (SELECT COUNT(*) FROM sec.EmployeeSkills e JOIN sec.Users u ON u.Id = e.UserId WHERE e.SkillCode = s.Code AND u.IsActive = 1 AND u.IsDeleted = 0) AS HolderCount
FROM sec.SkillCatalog s";

    public async Task<IReadOnlyList<SkillCatalogDto>> ListCatalogAsync(bool includeInactive, CancellationToken ct = default)
    {
        Require(Permissions.SkillsView, Permissions.UsersView, ProjectPermissions.View, ProjectPermissions.TemplatesManage);
        await using var c = await _db.OpenAsync(ct);
        return (await c.QueryAsync<SkillCatalogDto>(new CommandDefinition($"{CatalogSelect} WHERE @all = 1 OR s.IsActive = 1 ORDER BY s.SortOrder, s.Code",
            new { all = includeInactive }, cancellationToken: ct))).ToList();
    }

    private static SkillCatalogInput ValidateCatalog(SkillCatalogInput r, bool creating)
    {
        var code = r.Code?.Trim().ToUpperInvariant();
        var group = r.SkillGroup?.Trim().ToUpperInvariant();
        var line = string.IsNullOrWhiteSpace(r.ProductLine) ? null : r.ProductLine.Trim().ToUpperInvariant();
        new Validator()
            .When(creating && (code is null || !CodeRegex().IsMatch(code)), "code", "Mã kỹ năng: 2-50 ký tự A-Z, 0-9, _ / Skill code: 2-50 characters A-Z, 0-9, _.")
            .Required("name", r.Name, 200)
            .When(group is null || !SkillGroups.All.Contains(group), "skillGroup", $"Nhóm kỹ năng không hợp lệ / Invalid group ({string.Join(", ", SkillGroups.All)}).")
            .When(line is not null && !SkillGroups.ProductLines.Contains(line), "productLine", "Dòng sản phẩm không hợp lệ / Invalid product line.")
            .Max("description", r.Description, 500)
            .When(r.SortOrder is < 0 or > 100000, "sortOrder", "0..100000")
            .ThrowIfInvalid();
        return r with { Code = code, Name = r.Name!.Trim(), SkillGroup = group, ProductLine = line, Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim() };
    }

    public async Task<SkillCatalogDto> CreateSkillAsync(SkillCatalogInput input, CancellationToken ct = default)
    {
        Require(Permissions.SkillsManage);
        var r = ValidateCatalog(input, creating: true);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.SkillCatalog WITH (UPDLOCK, HOLDLOCK) WHERE Code=@Code", new { r.Code }, tx, cancellationToken: ct)) > 0)
            throw new ConflictException($"Mã kỹ năng {r.Code} đã tồn tại / Skill code {r.Code} already exists.");
        await c.ExecuteAsync(new CommandDefinition(@"INSERT INTO sec.SkillCatalog (Code, Name, SkillGroup, ProductLine, Description, IsActive, SortOrder, CreatedAt, CreatedBy)
VALUES (@Code, @Name, @SkillGroup, @ProductLine, @Description, @IsActive, @SortOrder, @now, @uid)",
            new { r.Code, r.Name, r.SkillGroup, r.ProductLine, r.Description, r.IsActive, r.SortOrder, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "skill.created", "SKILL", null, null, r, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Skill {Code} added to the catalog by user {UserId}", r.Code, _user.UserId);
        return await c.QuerySingleAsync<SkillCatalogDto>(new CommandDefinition($"{CatalogSelect} WHERE s.Code=@Code", new { r.Code }, cancellationToken: ct));
    }

    /// <summary>Updates name / group / product line / active of a skill (the code is the key and cannot change; deactivate instead of deleting).</summary>
    public async Task<SkillCatalogDto> UpdateSkillAsync(string code, SkillCatalogInput input, CancellationToken ct = default)
    {
        Require(Permissions.SkillsManage);
        var r = ValidateCatalog(input, creating: false);
        code = code.Trim().ToUpperInvariant();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var old = await c.QuerySingleOrDefaultAsync<SkillCatalogDto>(new CommandDefinition($"{CatalogSelect} WHERE s.Code=@code", new { code }, tx, cancellationToken: ct))
                  ?? throw new NotFoundException("Skill", code);
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE sec.SkillCatalog SET Name=@Name, SkillGroup=@SkillGroup, ProductLine=@ProductLine, Description=@Description,
    IsActive=@IsActive, SortOrder=@SortOrder, UpdatedAt=@now, UpdatedBy=@uid WHERE Code=@code",
            new { code, r.Name, r.SkillGroup, r.ProductLine, r.Description, r.IsActive, r.SortOrder, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "skill.updated", "SKILL", null, old, r with { Code = code }, ct);
        await tx.CommitAsync(ct);
        return await c.QuerySingleAsync<SkillCatalogDto>(new CommandDefinition($"{CatalogSelect} WHERE s.Code=@code", new { code }, cancellationToken: ct));
    }

    /// <summary>
    /// The people x skills grid: active skills (optionally of one group / product line) as columns and active staff (optionally of one
    /// department, holding one skill, or matching a name) as rows with their level per skill.
    /// </summary>
    public async Task<SkillMatrixDto> MatrixAsync(SkillMatrixQuery q, CancellationToken ct = default)
    {
        Require(Permissions.SkillsView);
        var line = string.IsNullOrWhiteSpace(q.ProductLine) ? null : q.ProductLine.Trim().ToUpperInvariant();
        var group = string.IsNullOrWhiteSpace(q.SkillGroup) ? null : q.SkillGroup.Trim().ToUpperInvariant();
        var skill = string.IsNullOrWhiteSpace(q.SkillCode) ? null : q.SkillCode.Trim().ToUpperInvariant();
        var search = string.IsNullOrWhiteSpace(q.Search) ? null : $"%{q.Search.Trim()}%";
        await using var c = await _db.OpenAsync(ct);
        var skills = (await c.QueryAsync<SkillCatalogDto>(new CommandDefinition($@"{CatalogSelect}
WHERE s.IsActive = 1 AND (@line IS NULL OR s.ProductLine = @line) AND (@group IS NULL OR s.SkillGroup = @group) AND (@skill IS NULL OR s.Code = @skill)
ORDER BY s.SortOrder, s.Code", new { line, group, skill }, cancellationToken: ct))).ToList();
        var people = (await c.QueryAsync<(long UserId, string FullName, string? Title, long? DepartmentId, string? DepartmentName)>(new CommandDefinition(@"
SELECT u.Id, u.FullName, u.Title, u.DepartmentId, d.Name FROM sec.Users u LEFT JOIN sec.Departments d ON d.Id = u.DepartmentId
WHERE u.IsActive = 1 AND u.IsDeleted = 0 AND u.UserType = 'STAFF'
  AND (@dept IS NULL OR u.DepartmentId = @dept)
  AND (@search IS NULL OR u.FullName LIKE @search OR u.Email LIKE @search)
  AND (@skill IS NULL OR EXISTS (SELECT 1 FROM sec.EmployeeSkills e WHERE e.UserId = u.Id AND e.SkillCode = @skill))
  AND (@line IS NULL OR EXISTS (SELECT 1 FROM sec.EmployeeSkills e JOIN sec.SkillCatalog s ON s.Code = e.SkillCode WHERE e.UserId = u.Id AND s.ProductLine = @line))
ORDER BY d.Name, u.FullName", new { dept = q.DepartmentId, search, skill, line }, cancellationToken: ct))).ToList();
        var ids = people.Select(p => p.UserId).ToList();
        var codes = skills.Select(s => s.Code).ToList();
        var cells = ids.Count == 0 || codes.Count == 0 ? new List<(long UserId, string SkillCode, int Level, decimal? Years, string? Note)>()
            : (await c.QueryAsync<(long UserId, string SkillCode, int Level, decimal? Years, string? Note)>(new CommandDefinition(
                "SELECT UserId, SkillCode, CAST(Level AS INT), YearsOfExperience, Note FROM sec.EmployeeSkills WHERE UserId IN @ids AND SkillCode IN @codes",
                new { ids, codes }, cancellationToken: ct))).ToList();
        var byUser = cells.ToLookup(x => x.UserId);
        return new SkillMatrixDto(skills, people.Select(p => new SkillMatrixPerson(p.UserId, p.FullName, p.Title, p.DepartmentId, p.DepartmentName,
            byUser[p.UserId].Select(x => new SkillMatrixCell(x.SkillCode, x.Level, x.Years, x.Note)).ToList())).ToList());
    }

    /// <summary>Sets (or with level 0 / null removes) one person's level of one skill, edited in place in the matrix.</summary>
    public async Task<SkillMatrixCell?> SetCellAsync(long userId, string skillCode, SkillCellInput r, CancellationToken ct = default)
    {
        Require(Permissions.SkillsManage);
        var code = skillCode.Trim().ToUpperInvariant();
        var remove = r.Level is null or 0;
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        new Validator()
            .When(!remove && r.Level is < 1 or > 5, "level", "Level phải từ 1 đến 5 (0 = xoá) / Level must be 1-5 (0 removes the skill).")
            .When(r.YearsOfExperience is < 0 or > 99, "yearsOfExperience", "Số năm kinh nghiệm 0-99 / Years of experience 0-99.")
            .When(note is { Length: > 500 }, "note", "Ghi chú tối đa 500 ký tự / Note is limited to 500 characters.")
            .ThrowIfInvalid();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var userType = await c.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT UserType FROM sec.Users WHERE Id=@userId AND IsDeleted=0", new { userId }, tx, cancellationToken: ct))
                       ?? throw new NotFoundException("User", userId);
        if (userType != "STAFF") throw new BusinessRuleException("not_staff", "Chỉ nhân viên mới có ma trận kỹ năng / Only staff users have skills.");
        var active = await c.ExecuteScalarAsync<bool?>(new CommandDefinition("SELECT IsActive FROM sec.SkillCatalog WHERE Code=@code", new { code }, tx, cancellationToken: ct));
        if (active is null) throw new NotFoundException("Skill", code);
        var old = await c.QuerySingleOrDefaultAsync<SkillMatrixCell>(new CommandDefinition(
            "SELECT SkillCode, CAST(Level AS INT) AS Level, YearsOfExperience, Note FROM sec.EmployeeSkills WHERE UserId=@userId AND SkillCode=@code", new { userId, code }, tx, cancellationToken: ct));
        if (!remove && old is null && active == false)
            throw new BusinessRuleException("skill_inactive", "Kỹ năng đã ngừng sử dụng / This skill is no longer active.");
        SkillMatrixCell? result = null;
        if (remove)
            await c.ExecuteAsync(new CommandDefinition("DELETE FROM sec.EmployeeSkills WHERE UserId=@userId AND SkillCode=@code", new { userId, code }, tx, cancellationToken: ct));
        else
        {
            await c.ExecuteAsync(new CommandDefinition(@"
MERGE sec.EmployeeSkills AS t USING (SELECT @userId AS UserId, @code AS SkillCode) s ON t.UserId = s.UserId AND t.SkillCode = s.SkillCode
WHEN MATCHED THEN UPDATE SET Level=@level, YearsOfExperience=@years, Note=@note, UpdatedAt=@now, UpdatedBy=@uid
WHEN NOT MATCHED THEN INSERT (UserId, SkillCode, Level, YearsOfExperience, Note) VALUES (@userId, @code, @level, @years, @note);",
                new { userId, code, level = (byte)r.Level!.Value, years = r.YearsOfExperience, note, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
            result = new SkillMatrixCell(code, r.Level.Value, r.YearsOfExperience, note);
        }
        await _audit.WriteAsync(c, tx, "user.skill_set", "USER", userId, old, (object?)result ?? new { SkillCode = code, removed = true }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("User {UserId}: skill {Code} set to level {Level} by user {ActorId}", userId, code, r.Level ?? 0, _user.UserId);
        return result;
    }
}
