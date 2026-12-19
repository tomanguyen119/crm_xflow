using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Delivery;

public sealed record CountByKey(string? Key, int Count);
public sealed record DelayedProject(long Id, string Code, string Name, string CustomerName, string Status, decimal ProgressPercent, string HealthStatus,
    DateTime? PlannedEndDate, int OverdueTasks);
/// <summary>Open tasks of the projects in scope held by one person (UserId null = unassigned).</summary>
public sealed record WorkloadRow(long? UserId, string? FullName, int OpenTasks, int OverdueTasks, int Projects);

/// <summary>Project delivery KPIs (projects.view). Rates are percentages 0..100, null when there is nothing to divide by.</summary>
public sealed record ProjectDashboardKpis(
    int InProgress, int Late, decimal? AverageProgress, int Completed, int CompletedOnTime, decimal? OnTimeRate,
    int AcceptanceApproved, int AcceptanceDecided, decimal? AcceptanceRate, int PendingAcceptance,
    IReadOnlyList<CountByKey> ByStatus, IReadOnlyList<CountByKey> ByProductLine, IReadOnlyList<WorkloadRow> Workload)
{
    /// <summary>Implementation cost (budget vs actual) of the projects in scope that are not completed / cancelled; null without projects.costs.view.</summary>
    public ProjectCostKpis? Costs { get; init; }
}

/// <summary>
/// Budget vs actual cost of the open projects in scope (status not COMPLETED / CANCELLED). Budget = Σ prj.Projects.Budget of the projects that have one
/// (null when none is configured); ActualCost = Σ prj.ProjectCostEntries of all of them; variance / utilisation over the budgeted projects only.
/// </summary>
public sealed record ProjectCostKpis(int Projects, int BudgetedProjects, decimal? Budget, decimal ActualCost, decimal BudgetedActualCost, decimal? Variance,
    decimal? BudgetUsedPercent, int OverBudgetProjects);

/// <summary>Support KPIs (tickets.view). <see cref="ScopeAssigneeUserId"/> is set when the caller only sees tickets assigned to them,
/// so drill-down links add the same assignee filter to the ticket list.</summary>
public sealed record SupportDashboardKpis(
    int New, int Processing, int SlaOverdue, int Open, decimal? AverageFirstResponseHoursLast30Days, decimal? AverageResolutionHoursLast30Days,
    decimal? AverageCsatLast90Days, int CsatResponsesLast90Days, IReadOnlyList<CountByKey> OpenByProductLine, IReadOnlyList<CountByKey> OpenByType,
    IReadOnlyList<CountByKey> OpenByPriority, long? ScopeAssigneeUserId)
{
    /// <summary>Tickets resolved in the last 30 days without a resolution SLA breach / all resolved (percentage, null when none was resolved).</summary>
    public decimal? OnTimeResolutionRateLast30Days { get; init; }
    public int ResolvedOnTimeLast30Days { get; init; }
    public int ResolvedLast30Days { get; init; }
}

public sealed record DeliveryDashboard(
    int ActiveProjects, IReadOnlyList<CountByKey> ProjectsByStatus, IReadOnlyList<CountByKey> ProjectsByHealth, IReadOnlyList<DelayedProject> DelayedProjects,
    int PendingCustomerApprovals, int PendingDataReviews,
    int OpenTickets, IReadOnlyList<CountByKey> OpenTicketsByPriority, int TicketsAtSlaRisk,
    int TicketsResolvedLast30Days, int SlaBreachesLast30Days, decimal? SlaComplianceLast30Days, decimal? AverageCsatLast90Days, decimal? AverageResolutionHoursLast30Days)
{
    /// <summary>Project dashboard figures; null without projects.view or when another section was requested.</summary>
    public ProjectDashboardKpis? Projects { get; init; }
    /// <summary>Support dashboard figures; null without tickets.view or when another section was requested.</summary>
    public SupportDashboardKpis? Support { get; init; }
}

/// <summary>
/// Delivery KPIs (projects + support) for the project and support dashboards. Projects follow the same visibility as the project list
/// (<see cref="ProjectService.StaffAccessFilter"/>: ALL scope → every project; otherwise PM/member); support figures need tickets.view and use
/// ALL scope or own assignments. Late / active / SLA-overdue definitions are shared with the list filters (<see cref="DeliveryFilters"/>).
/// </summary>
public sealed class DeliveryDashboardService
{
    public const string SectionProjects = "projects", SectionSupport = "support";
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly ILogger<DeliveryDashboardService> _log;
    public DeliveryDashboardService(IDbConnectionFactory db, ICurrentUser user, ILogger<DeliveryDashboardService> log) { _db = db; _user = user; _log = log; }

    public async Task<DeliveryDashboard> GetAsync(string? section = null, CancellationToken ct = default)
    {
        if (_user.CustomerId is not null) throw new ForbiddenException();
        section = string.IsNullOrWhiteSpace(section) ? null : section.Trim().ToLowerInvariant();
        if (section is not (null or SectionProjects or SectionSupport))
            throw ValidationException.For("section", "section must be 'projects' or 'support'.");
        var seeProjects = _user.Has(ProjectPermissions.View);
        var seeTickets = _user.Has(SupportPermissions.TicketsView);
        if (!seeProjects && !seeTickets) throw new ForbiddenException();
        if ((section == SectionProjects && !seeProjects) || (section == SectionSupport && !seeTickets)) throw new ForbiddenException();
        var wantProjects = seeProjects && (section is null || section == SectionProjects);
        var wantTickets = seeTickets && (section is null || section == SectionSupport);

        await using var c = await _db.OpenAsync(ct);
        var proj = wantProjects ? await ProjectsAsync(c, ct) : null;
        var sup = wantTickets ? await SupportAsync(c, ct) : null;
        _log.LogDebug("Delivery dashboard ({Section}) computed for user {UserId}", section ?? "all", _user.UserId);

        var byStatus = proj?.ByStatusAll ?? new List<CountByKey>();
        var active = byStatus.Where(s => s.Key is not ("COMPLETED" or "CANCELLED")).Sum(s => s.Count);
        return new DeliveryDashboard(active, byStatus, proj?.ByHealth ?? new List<CountByKey>(), proj?.Delayed ?? new List<DelayedProject>(),
            proj?.PendingApprovals ?? 0, proj?.PendingReviews ?? 0,
            sup?.Kpis.Open ?? 0, sup?.Kpis.OpenByPriority ?? Array.Empty<CountByKey>(), sup?.AtRisk ?? 0,
            sup?.Resolved ?? 0, sup?.Breached ?? 0, sup?.Compliance, sup?.Kpis.AverageCsatLast90Days, sup?.Kpis.AverageResolutionHoursLast30Days)
        {
            Projects = proj?.Kpis,
            Support = sup?.Kpis
        };
    }

    private sealed record ProjectPart(ProjectDashboardKpis Kpis, List<CountByKey> ByStatusAll, List<CountByKey> ByHealth, List<DelayedProject> Delayed,
        int PendingApprovals, int PendingReviews);

    private async Task<ProjectPart> ProjectsAsync(SqlConnection c, CancellationToken ct)
    {
        var (scope, p) = ProjectService.StaffAccessFilter(_user, "p");
        var today = VietnamTime.SqlToday;
        var sql = $@"
SELECT p.Status AS [Key], COUNT(*) AS [Count] FROM prj.Projects p WHERE p.IsDeleted=0 AND {scope} GROUP BY p.Status;
SELECT p.HealthStatus AS [Key], COUNT(*) AS [Count] FROM prj.Projects p WHERE p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED') AND {scope} GROUP BY p.HealthStatus;
SELECT TOP 20 p.Id, p.Code, p.Name, cu.Name AS CustomerName, p.Status, p.ProgressPercent, p.HealthStatus, CAST(p.PlannedEndDate AS DATETIME2) AS PlannedEndDate,
  (SELECT COUNT(*) FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND {DeliveryFilters.TaskOverdue}) AS OverdueTasks
FROM prj.Projects p JOIN crm.Customers cu ON cu.Id=p.CustomerId
WHERE p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED','WARRANTY') AND {scope}
  AND (p.HealthStatus='RED' OR p.PlannedEndDate < {today} OR EXISTS (SELECT 1 FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND {DeliveryFilters.TaskOverdue}))
ORDER BY CASE p.HealthStatus WHEN 'RED' THEN 0 WHEN 'AMBER' THEN 1 ELSE 2 END, p.PlannedEndDate;
SELECT COUNT(*) FROM prj.ProjectApprovals a JOIN prj.Projects p ON p.Id=a.ProjectId WHERE a.Status='PENDING' AND p.IsDeleted=0 AND {scope};
SELECT COUNT(*) FROM prj.DataSubmissions d JOIN prj.Projects p ON p.Id=d.ProjectId WHERE d.Status IN ('SUBMITTED','IN_REVIEW') AND p.IsDeleted=0 AND {scope};
SELECT ISNULL(SUM(CASE WHEN {DeliveryFilters.ProjectActive} THEN 1 ELSE 0 END),0) AS InProgress,
       ISNULL(SUM(p.IsLate),0) AS Late,
       AVG(CASE WHEN {DeliveryFilters.ProjectActive} THEN CAST(p.ProgressPercent AS DECIMAL(9,2)) END) AS AverageProgress,
       ISNULL(SUM(CASE WHEN p.Status='COMPLETED' THEN 1 ELSE 0 END),0) AS Completed,
       ISNULL(SUM(CASE WHEN {DeliveryFilters.ProjectCompletedOnTime} THEN 1 ELSE 0 END),0) AS CompletedOnTime
FROM (SELECT p.Status, p.ProgressPercent, p.PlannedEndDate, p.ActualEndDate, CASE WHEN {DeliveryFilters.ProjectLate} THEN 1 ELSE 0 END AS IsLate
      FROM prj.Projects p WHERE p.IsDeleted=0 AND {scope}) p;
SELECT ISNULL(SUM(CASE WHEN a.Status='APPROVED' THEN 1 ELSE 0 END),0) AS Approved,
       ISNULL(SUM(CASE WHEN a.Status IN ('APPROVED','REJECTED') THEN 1 ELSE 0 END),0) AS Decided,
       ISNULL(SUM(CASE WHEN a.Status='PENDING' THEN 1 ELSE 0 END),0) AS Pending
FROM prj.ProjectApprovals a JOIN prj.Projects p ON p.Id=a.ProjectId
WHERE a.ApprovalType IN {DeliveryFilters.AcceptanceApprovalTypes} AND p.IsDeleted=0 AND {scope};
SELECT p.ProductLine AS [Key], COUNT(*) AS [Count] FROM prj.Projects p WHERE p.IsDeleted=0 AND p.Status<>'CANCELLED' AND {scope}
GROUP BY p.ProductLine ORDER BY COUNT(*) DESC;
SELECT TOP 30 t.AssigneeUserId AS UserId, u.FullName, COUNT(*) AS OpenTasks,
       ISNULL(SUM(CASE WHEN t.DueDate < {today} THEN 1 ELSE 0 END),0) AS OverdueTasks, COUNT(DISTINCT t.ProjectId) AS Projects
FROM prj.ProjectTasks t JOIN prj.Projects p ON p.Id=t.ProjectId LEFT JOIN sec.Users u ON u.Id=t.AssigneeUserId
WHERE t.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED') AND p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED') AND {scope}
  AND NOT EXISTS (SELECT 1 FROM prj.ProjectTasks ch WHERE ch.ParentTaskId=t.Id AND ch.IsDeleted=0)
GROUP BY t.AssigneeUserId, u.FullName ORDER BY COUNT(*) DESC;";
        using var g = await c.QueryMultipleAsync(new CommandDefinition(sql, p, cancellationToken: ct));
        var byStatus = (await g.ReadAsync<CountByKey>()).AsList();
        var byHealth = (await g.ReadAsync<CountByKey>()).AsList();
        var delayed = (await g.ReadAsync<DelayedProject>()).AsList();
        var approvals = await g.ReadSingleAsync<int>();
        var reviews = await g.ReadSingleAsync<int>();
        var k = await g.ReadSingleAsync<(int InProgress, int Late, decimal? AverageProgress, int Completed, int CompletedOnTime)>();
        var acc = await g.ReadSingleAsync<(int Approved, int Decided, int Pending)>();
        var byLine = (await g.ReadAsync<CountByKey>()).AsList();
        var workload = (await g.ReadAsync<WorkloadRow>()).AsList();
        g.Dispose();
        var kpis = new ProjectDashboardKpis(k.InProgress, k.Late, Round1(k.AverageProgress),
            k.Completed, k.CompletedOnTime, Rate(k.CompletedOnTime, k.Completed), acc.Approved, acc.Decided, Rate(acc.Approved, acc.Decided), acc.Pending,
            byStatus.OrderBy(s => Array.IndexOf(ProjectStatuses.All, s.Key)).ToList(), byLine, workload)
        {
            Costs = _user.Has(ProjectCostPermissions.View) ? await CostsAsync(c, scope, p, ct) : null
        };
        return new ProjectPart(kpis, byStatus, byHealth, delayed, approvals, reviews);
    }

    private static async Task<ProjectCostKpis> CostsAsync(SqlConnection c, string scope, DynamicParameters p, CancellationToken ct)
    {
        var r = await c.QuerySingleAsync<(int Projects, int Budgeted, decimal? Budget, decimal Actual, decimal BudgetedActual, int Over)>(new CommandDefinition($@"
SELECT COUNT(*), ISNULL(SUM(CASE WHEN x.Budget IS NOT NULL THEN 1 ELSE 0 END),0), SUM(x.Budget), ISNULL(SUM(x.Actual),0),
       ISNULL(SUM(CASE WHEN x.Budget IS NOT NULL THEN x.Actual ELSE 0 END),0), ISNULL(SUM(CASE WHEN x.Budget IS NOT NULL AND x.Actual > x.Budget THEN 1 ELSE 0 END),0)
FROM (SELECT p.Budget, ISNULL((SELECT SUM(e.Amount) FROM prj.ProjectCostEntries e WHERE e.ProjectId=p.Id AND e.IsDeleted=0),0) AS Actual
      FROM prj.Projects p WHERE p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED') AND {scope}) x", p, cancellationToken: ct));
        var variance = r.Budget is null ? (decimal?)null : r.BudgetedActual - r.Budget.Value;
        var used = r.Budget is null or 0 ? (decimal?)null : Math.Round(100m * r.BudgetedActual / r.Budget.Value, 1);
        return new ProjectCostKpis(r.Projects, r.Budgeted, r.Budget, r.Actual, r.BudgetedActual, variance, used, r.Over);
    }

    private sealed record SupportPart(SupportDashboardKpis Kpis, int AtRisk, int Resolved, int Breached, decimal? Compliance);

    private async Task<SupportPart> SupportAsync(SqlConnection c, CancellationToken ct)
    {
        var all = _user.DataScope == DataScope.All;
        var p = new DynamicParameters(new { all = all ? 1 : 0, uid = _user.UserId ?? -1 });
        const string scope = "(@all=1 OR t.AssigneeUserId=@uid)";
        var sql = $@"
SELECT t.Priority AS [Key], COUNT(*) AS [Count] FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.Status<>'CLOSED' AND {scope} GROUP BY t.Priority;
SELECT COUNT(*) FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.Status NOT IN ('CLOSED','RESOLVED','WAITING_CONFIRMATION') AND {scope}
  AND (t.ResponseBreached=1 OR t.ResolutionBreached=1
       OR (t.FirstRespondedAt IS NULL AND t.FirstResponseDueAt < DATEADD(HOUR, 2, SYSUTCDATETIME()))
       OR (t.ResolutionDueAt < DATEADD(HOUR, 4, SYSUTCDATETIME())));
SELECT COUNT(*) AS Resolved, ISNULL(SUM(CASE WHEN t.ResponseBreached=1 OR t.ResolutionBreached=1 THEN 1 ELSE 0 END),0) AS Breached,
  AVG(CAST(DATEDIFF(MINUTE, t.CreatedAt, t.ResolvedAt) AS DECIMAL(18,2)) / 60) AS AvgHours
FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.ResolvedAt >= DATEADD(DAY,-30,SYSUTCDATETIME()) AND {scope};
SELECT AVG(CAST(t.SatisfactionScore AS DECIMAL(5,2))) AS Avg, COUNT(*) AS Responses
FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.SatisfactionScore IS NOT NULL AND t.ClosedAt >= DATEADD(DAY,-90,SYSUTCDATETIME()) AND {scope};
SELECT ISNULL(SUM(CASE WHEN t.Status='NEW' THEN 1 ELSE 0 END),0) AS New,
       ISNULL(SUM(CASE WHEN {DeliveryFilters.TicketProcessing} THEN 1 ELSE 0 END),0) AS Processing,
       ISNULL(SUM(CASE WHEN {DeliveryFilters.TicketSlaOverdue} THEN 1 ELSE 0 END),0) AS SlaOverdue
FROM sup.Tickets t WHERE t.IsDeleted=0 AND {scope};
SELECT AVG(CAST(DATEDIFF(MINUTE, t.CreatedAt, t.FirstRespondedAt) AS DECIMAL(18,2)) / 60)
FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.FirstRespondedAt >= DATEADD(DAY,-30,SYSUTCDATETIME()) AND {scope};
SELECT t.ProductLine AS [Key], COUNT(*) AS [Count] FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.Status<>'CLOSED' AND {scope} GROUP BY t.ProductLine ORDER BY COUNT(*) DESC;
SELECT t.TicketType AS [Key], COUNT(*) AS [Count] FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.Status<>'CLOSED' AND {scope} GROUP BY t.TicketType ORDER BY COUNT(*) DESC;
SELECT COUNT(*) AS Resolved, ISNULL(SUM(CASE WHEN t.ResolutionBreached=0 THEN 1 ELSE 0 END),0) AS OnTime
FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.ResolvedAt >= DATEADD(DAY,-30,SYSUTCDATETIME()) AND {scope};";
        using var g = await c.QueryMultipleAsync(new CommandDefinition(sql, p, cancellationToken: ct));
        var byPriority = (await g.ReadAsync<CountByKey>()).AsList();
        var atRisk = await g.ReadSingleAsync<int>();
        var resolved = await g.ReadSingleAsync<(int Resolved, int Breached, decimal? AvgHours)>();
        var csat = await g.ReadSingleAsync<(decimal? Avg, int Responses)>();
        var counts = await g.ReadSingleAsync<(int New, int Processing, int SlaOverdue)>();
        var firstResponse = await g.ReadSingleAsync<decimal?>();
        var byLine = (await g.ReadAsync<CountByKey>()).AsList();
        var byType = (await g.ReadAsync<CountByKey>()).AsList();
        var onTime = await g.ReadSingleAsync<(int Resolved, int OnTime)>();
        var kpis = new SupportDashboardKpis(counts.New, counts.Processing, counts.SlaOverdue, byPriority.Sum(x => x.Count),
            Round1(firstResponse), Round1(resolved.AvgHours), csat.Avg is null ? null : Math.Round(csat.Avg.Value, 2), csat.Responses,
            byLine, byType, byPriority, all ? null : _user.UserId)
        {
            OnTimeResolutionRateLast30Days = Rate(onTime.OnTime, onTime.Resolved), ResolvedOnTimeLast30Days = onTime.OnTime, ResolvedLast30Days = onTime.Resolved
        };
        return new SupportPart(kpis, atRisk, resolved.Resolved, resolved.Breached, Rate(resolved.Resolved - resolved.Breached, resolved.Resolved));
    }

    private static decimal? Rate(int part, int total) => total == 0 ? null : Math.Round(100m * part / total, 1);
    private static decimal? Round1(decimal? v) => v is null ? null : Math.Round(v.Value, 1);
}
