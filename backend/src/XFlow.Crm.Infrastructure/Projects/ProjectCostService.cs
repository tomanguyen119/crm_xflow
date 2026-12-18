using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Projects;

public sealed record UpsertProjectCostRequest(DateTime? EntryDate, string? Category, decimal? Amount, string? Description, string? RowVersion = null);

public sealed class ProjectCostEntryDto
{
    public long Id { get; set; }
    public long ProjectId { get; set; }
    public DateTime EntryDate { get; set; }
    public string Category { get; set; } = "";
    public decimal Amount { get; set; }
    public string Description { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedByName { get; set; }
    public string RowVersion { get; set; } = "";
}

public sealed record CostByCategory(string Category, decimal Amount);

/// <summary>Planned budget vs actual cost of a project. Variance = actual − budget (positive = over budget); null without a budget.</summary>
public sealed record ProjectCostSummary(long ProjectId, decimal? Budget, decimal ActualCost, decimal? Variance, decimal? UsedPercent, bool CanManage,
    IReadOnlyList<CostByCategory> ByCategory, IReadOnlyList<ProjectCostEntryDto> Entries);

/// <summary>
/// Actual cost entries of deployment projects (prj.ProjectCostEntries) against the planned budget (prj.Projects.Budget).
/// Staff only: viewing needs projects.costs.view and access to the project (<see cref="ProjectService.StaffAccessFilter"/>: ALL scope,
/// PM or member); recording needs projects.costs.manage and being the project manager or having the ALL data scope.
/// Portal users never see costs. Every change is audited (entity PROJECT_COST).
/// </summary>
public sealed class ProjectCostService
{
    public const string EntityType = "PROJECT_COST";
    private const int MaxDescription = 500;
    private const decimal MaxAmount = 1_000_000_000_000m;

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<ProjectCostService> _log;

    public ProjectCostService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<ProjectCostService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    private sealed record ProjectRef(long Id, string Code, long? PmId, decimal? Budget);

    private async Task<ProjectRef> LoadAsync(SqlConnection c, long projectId, bool manage, SqlTransaction? tx = null)
    {
        if (_user.CustomerId is not null || !_user.Has(ProjectCostPermissions.View)) throw new ForbiddenException();
        var p = await c.QuerySingleOrDefaultAsync<ProjectRef>(
            "SELECT Id, Code, ProjectManagerId AS PmId, Budget FROM prj.Projects WHERE Id=@projectId AND IsDeleted=0", new { projectId }, tx)
            ?? throw new NotFoundException("Project", projectId);
        var (sql, prm) = ProjectService.StaffAccessFilter(_user, "p");
        prm.Add("projectId", projectId);
        if (await c.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM prj.Projects p WHERE p.Id=@projectId AND {sql}", prm, tx) == 0)
            throw new ForbiddenException("You are not a member of this project.");
        if (manage && !CanManage(p)) throw new ForbiddenException("Chỉ quản lý dự án được ghi nhận chi phí / Only the project manager can record costs.");
        return p;
    }

    private bool CanManage(ProjectRef p) =>
        _user.Has(ProjectCostPermissions.Manage) && (_user.DataScope == DataScope.All || (p.PmId is not null && p.PmId == _user.UserId));

    public async Task<ProjectCostSummary> GetAsync(long projectId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAsync(c, projectId, manage: false);
        var entries = (await c.QueryAsync<ProjectCostEntryDto>(new CommandDefinition(@"
SELECT e.Id, e.ProjectId, CAST(e.EntryDate AS DATETIME2) AS EntryDate, e.Category, e.Amount, e.Description, e.CreatedAt, cu.FullName AS CreatedByName,
       e.UpdatedAt, uu.FullName AS UpdatedByName, CONVERT(VARCHAR(50), CAST(e.RowVersion AS VARBINARY(8)), 2) AS RowVersion
FROM prj.ProjectCostEntries e LEFT JOIN sec.Users cu ON cu.Id = e.CreatedBy LEFT JOIN sec.Users uu ON uu.Id = e.UpdatedBy
WHERE e.ProjectId=@projectId AND e.IsDeleted=0 ORDER BY e.EntryDate DESC, e.Id DESC", new { projectId }, cancellationToken: ct))).AsList();
        foreach (var e in entries) e.RowVersion = ProjectService.HexToBase64(e.RowVersion);
        var actual = entries.Sum(e => e.Amount);
        var byCategory = entries.GroupBy(e => e.Category).Select(g => new CostByCategory(g.Key, g.Sum(e => e.Amount)))
            .OrderBy(x => Array.IndexOf(ProjectCostCategories.All, x.Category)).ToList();
        return new ProjectCostSummary(projectId, p.Budget, actual, p.Budget is null ? null : actual - p.Budget.Value,
            p.Budget is > 0 ? Math.Round(100m * actual / p.Budget.Value, 1) : null, CanManage(p), byCategory, entries);
    }

    private sealed record Input(DateTime EntryDate, string Category, decimal Amount, string Description);

    private Input Normalize(UpsertProjectCostRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        void Err(string f, string m) => errors[f] = new[] { m };
        var category = r.Category?.Trim().ToUpperInvariant();
        if (r.EntryDate is null) Err("entryDate", "entryDate is required.");
        else if (r.EntryDate.Value.Date > VietnamTime.Today(_clock)) Err("entryDate", "A cost cannot be recorded for a future date.");
        if (category is null || !ProjectCostCategories.All.Contains(category)) Err("category", $"category must be one of {string.Join(", ", ProjectCostCategories.All)}.");
        if (r.Amount is null or <= 0) Err("amount", "amount must be greater than 0.");
        else if (r.Amount > MaxAmount) Err("amount", "amount is too large.");
        var description = r.Description?.Trim();
        if (string.IsNullOrEmpty(description)) Err("description", "description is required.");
        else if (description.Length > MaxDescription) Err("description", $"description cannot exceed {MaxDescription} characters.");
        if (errors.Count > 0) throw new ValidationException("Invalid cost entry.", errors);
        return new Input(r.EntryDate!.Value.Date, category!, Math.Round(r.Amount!.Value, 2), description!);
    }

    public async Task<long> CreateAsync(long projectId, UpsertProjectCostRequest r, CancellationToken ct = default)
    {
        var i = Normalize(r);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadAsync(c, projectId, manage: true, tx);
        var id = await c.ExecuteScalarAsync<long>(@"
INSERT INTO prj.ProjectCostEntries (ProjectId, EntryDate, Category, Amount, Description, CreatedBy)
OUTPUT INSERTED.Id VALUES (@projectId, @EntryDate, @Category, @Amount, @Description, @uid)",
            new { projectId, i.EntryDate, i.Category, i.Amount, i.Description, uid = _user.UserId }, tx);
        await _audit.WriteAsync(c, tx, "CREATE", EntityType, id, null, new { projectId, i.EntryDate, i.Category, i.Amount, i.Description }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Cost {CostId} of {Amount} ({Category}) recorded on project {ProjectCode}", id, i.Amount, i.Category, p.Code);
        return id;
    }

    private sealed record Row(long Id, DateTime EntryDate, string Category, decimal Amount, string Description);

    private static async Task<Row> LoadEntryAsync(SqlConnection c, SqlTransaction tx, long projectId, long costId) =>
        await c.QuerySingleOrDefaultAsync<Row>(@"SELECT Id, CAST(EntryDate AS DATETIME2) AS EntryDate, Category, Amount, Description
FROM prj.ProjectCostEntries WHERE Id=@costId AND ProjectId=@projectId AND IsDeleted=0", new { costId, projectId }, tx)
        ?? throw new NotFoundException("ProjectCostEntry", costId);

    public async Task UpdateAsync(long projectId, long costId, UpsertProjectCostRequest r, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(r.RowVersion)) throw ValidationException.For("rowVersion", "rowVersion is required.");
        var i = Normalize(r);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadAsync(c, projectId, manage: true, tx);
        var old = await LoadEntryAsync(c, tx, projectId, costId);
        var n = await c.ExecuteAsync(@"
UPDATE prj.ProjectCostEntries SET EntryDate=@EntryDate, Category=@Category, Amount=@Amount, Description=@Description, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@costId AND ProjectId=@projectId AND IsDeleted=0 AND RowVersion=@rv",
            new { costId, projectId, i.EntryDate, i.Category, i.Amount, i.Description, uid = _user.UserId, rv = ProjectService.Base64ToBytes(r.RowVersion) }, tx);
        if (n == 0) throw new ConflictException("The cost entry was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(c, tx, "UPDATE", EntityType, costId, old, new { projectId, i.EntryDate, i.Category, i.Amount, i.Description }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Cost {CostId} of project {ProjectCode} updated", costId, p.Code);
    }

    public async Task DeleteAsync(long projectId, long costId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadAsync(c, projectId, manage: true, tx);
        var old = await LoadEntryAsync(c, tx, projectId, costId);
        await c.ExecuteAsync("UPDATE prj.ProjectCostEntries SET IsDeleted=1, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@costId",
            new { costId, uid = _user.UserId }, tx);
        await _audit.WriteAsync(c, tx, "DELETE", EntityType, costId, old, null, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Cost {CostId} of project {ProjectCode} deleted", costId, p.Code);
    }
}
