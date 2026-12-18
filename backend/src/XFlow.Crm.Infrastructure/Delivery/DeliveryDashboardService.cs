using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Delivery;

public sealed record CountByKey(string Key, int Count);
public sealed record DelayedProject(long Id, string Code, string Name, string CustomerName, string Status, decimal ProgressPercent, string HealthStatus,
    DateTime? PlannedEndDate, int OverdueTasks);
public sealed record DeliveryDashboard(
    int ActiveProjects, IReadOnlyList<CountByKey> ProjectsByStatus, IReadOnlyList<CountByKey> ProjectsByHealth, IReadOnlyList<DelayedProject> DelayedProjects,
    int PendingCustomerApprovals, int PendingDataReviews,
    int OpenTickets, IReadOnlyList<CountByKey> OpenTicketsByPriority, int TicketsAtSlaRisk,
    int TicketsResolvedLast30Days, int SlaBreachesLast30Days, decimal? SlaComplianceLast30Days, decimal? AverageCsatLast90Days, decimal? AverageResolutionHoursLast30Days);

/// <summary>
/// Delivery KPIs (projects + support) for the management dashboard. Projects follow the same visibility as the project list
/// (ALL scope → every project; otherwise PM/member); support figures need tickets.view and use ALL scope or own assignments.
/// </summary>
public sealed class DeliveryDashboardService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    public DeliveryDashboardService(IDbConnectionFactory db, ICurrentUser user) { _db = db; _user = user; }

    public async Task<DeliveryDashboard> GetAsync(CancellationToken ct = default)
    {
        if (_user.CustomerId is not null) throw new ForbiddenException();
        var seeProjects = _user.Has(ProjectPermissions.View);
        var seeTickets = _user.Has(SupportPermissions.TicketsView);
        if (!seeProjects && !seeTickets) throw new ForbiddenException();
        var all = _user.DataScope == DataScope.All;
        var p = new DynamicParameters(new { all = all ? 1 : 0, uid = _user.UserId ?? -1 });
        const string projectScope = "(@all=1 OR p.ProjectManagerId=@uid OR EXISTS (SELECT 1 FROM prj.ProjectMembers m WHERE m.ProjectId=p.Id AND m.UserId=@uid))";
        const string ticketScope = "(@all=1 OR t.AssigneeUserId=@uid)";

        await using var c = await _db.OpenAsync(ct);
        var sql = $@"
SELECT p.Status AS [Key], COUNT(*) AS [Count] FROM prj.Projects p WHERE p.IsDeleted=0 AND {projectScope} GROUP BY p.Status;
SELECT p.HealthStatus AS [Key], COUNT(*) AS [Count] FROM prj.Projects p WHERE p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED') AND {projectScope} GROUP BY p.HealthStatus;
SELECT TOP 20 p.Id, p.Code, p.Name, cu.Name AS CustomerName, p.Status, p.ProgressPercent, p.HealthStatus, CAST(p.PlannedEndDate AS DATETIME2) AS PlannedEndDate,
  (SELECT COUNT(*) FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND t.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED') AND t.DueDate < CAST(SYSUTCDATETIME() AS DATE)) AS OverdueTasks
FROM prj.Projects p JOIN crm.Customers cu ON cu.Id=p.CustomerId
WHERE p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED','WARRANTY') AND {projectScope}
  AND (p.HealthStatus='RED' OR p.PlannedEndDate < CAST(SYSUTCDATETIME() AS DATE)
       OR EXISTS (SELECT 1 FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND t.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED') AND t.DueDate < CAST(SYSUTCDATETIME() AS DATE)))
ORDER BY CASE p.HealthStatus WHEN 'RED' THEN 0 WHEN 'AMBER' THEN 1 ELSE 2 END, p.PlannedEndDate;
SELECT COUNT(*) FROM prj.ProjectApprovals a JOIN prj.Projects p ON p.Id=a.ProjectId WHERE a.Status='PENDING' AND p.IsDeleted=0 AND {projectScope};
SELECT COUNT(*) FROM prj.DataSubmissions d JOIN prj.Projects p ON p.Id=d.ProjectId WHERE d.Status IN ('SUBMITTED','IN_REVIEW') AND p.IsDeleted=0 AND {projectScope};
SELECT t.Priority AS [Key], COUNT(*) AS [Count] FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.Status<>'CLOSED' AND {ticketScope} GROUP BY t.Priority;
SELECT COUNT(*) FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.Status NOT IN ('CLOSED','RESOLVED','WAITING_CONFIRMATION') AND {ticketScope}
  AND (t.ResponseBreached=1 OR t.ResolutionBreached=1
       OR (t.FirstRespondedAt IS NULL AND t.FirstResponseDueAt < DATEADD(HOUR, 2, SYSUTCDATETIME()))
       OR (t.ResolutionDueAt < DATEADD(HOUR, 4, SYSUTCDATETIME())));
SELECT COUNT(*) AS Resolved, ISNULL(SUM(CASE WHEN t.ResponseBreached=1 OR t.ResolutionBreached=1 THEN 1 ELSE 0 END),0) AS Breached,
  AVG(CAST(DATEDIFF(MINUTE, t.CreatedAt, t.ResolvedAt) AS DECIMAL(18,2)) / 60) AS AvgHours
FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.ResolvedAt >= DATEADD(DAY,-30,SYSUTCDATETIME()) AND {ticketScope};
SELECT AVG(CAST(t.SatisfactionScore AS DECIMAL(5,2))) FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.SatisfactionScore IS NOT NULL AND t.ClosedAt >= DATEADD(DAY,-90,SYSUTCDATETIME()) AND {ticketScope};";
        using var grid = await c.QueryMultipleAsync(new CommandDefinition(sql, p, cancellationToken: ct));
        var byStatus = (await grid.ReadAsync<CountByKey>()).AsList();
        var byHealth = (await grid.ReadAsync<CountByKey>()).AsList();
        var delayed = (await grid.ReadAsync<DelayedProject>()).AsList();
        var approvals = await grid.ReadSingleAsync<int>();
        var reviews = await grid.ReadSingleAsync<int>();
        var byPriority = (await grid.ReadAsync<CountByKey>()).AsList();
        var atRisk = await grid.ReadSingleAsync<int>();
        var resolved = await grid.ReadSingleAsync<(int Resolved, int Breached, decimal? AvgHours)>();
        var csat = await grid.ReadSingleAsync<decimal?>();

        if (!seeProjects) { byStatus = new(); byHealth = new(); delayed = new(); approvals = 0; reviews = 0; }
        var active = byStatus.Where(s => s.Key is not ("COMPLETED" or "CANCELLED")).Sum(s => s.Count);
        if (!seeTickets)
            return new DeliveryDashboard(active, byStatus, byHealth, delayed, approvals, reviews, 0, Array.Empty<CountByKey>(), 0, 0, 0, null, null, null);
        decimal? compliance = resolved.Resolved == 0 ? null : Math.Round(100m * (resolved.Resolved - resolved.Breached) / resolved.Resolved, 1);
        return new DeliveryDashboard(active, byStatus, byHealth, delayed, approvals, reviews, byPriority.Sum(x => x.Count), byPriority, atRisk,
            resolved.Resolved, resolved.Breached, compliance, csat is null ? null : Math.Round(csat.Value, 2),
            resolved.AvgHours is null ? null : Math.Round(resolved.AvgHours.Value, 1));
    }
}
