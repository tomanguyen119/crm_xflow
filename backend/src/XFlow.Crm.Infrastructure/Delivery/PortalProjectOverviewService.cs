using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Delivery;

/// <summary>Progress of one of the customer's projects, counted on customer-visible work items only (summary tasks excluded).</summary>
public sealed record PortalProjectProgress(long ProjectId, string Code, string Name, string Status, decimal ProgressPercent,
    string? CurrentPhaseCode, string? CurrentPhaseName, int TasksTotal, int TasksInProgress, int TasksDone, int TasksWaitingCustomer, int TasksOverdue);

/// <summary>
/// An upcoming acceptance milestone: a customer-visible milestone task not done yet (Kind = MILESTONE, Date = its due date) or a pending
/// UAT / acceptance / handover approval (Kind = APPROVAL, Date = when it was requested).
/// </summary>
public sealed record PortalMilestone(string Kind, long Id, long ProjectId, string ProjectName, string Title, string? ApprovalType, DateTime? Date, bool IsOverdue);

public sealed record PortalProjectOverview(IReadOnlyList<PortalProjectProgress> Projects, IReadOnlyList<PortalMilestone> UpcomingMilestones);

/// <summary>
/// Per-project progress block of the customer portal home page: current phase, task counts and the next acceptance milestones.
/// Always limited to the signed-in portal user's own company and to tasks flagged customer-visible; never returns internal notes.
/// </summary>
public sealed class PortalProjectOverviewService
{
    public const int MaxMilestones = 20;
    private readonly IDbConnectionFactory _db;
    private readonly PortalService _portal;
    private readonly ILogger<PortalProjectOverviewService> _log;
    public PortalProjectOverviewService(IDbConnectionFactory db, PortalService portal, ILogger<PortalProjectOverviewService> log) { _db = db; _portal = portal; _log = log; }

    public async Task<PortalProjectOverview> GetAsync(CancellationToken ct = default)
    {
        var customerId = _portal.RequireCustomer();
        // leaf = customer-visible task without customer-visible children (summary rows would double count)
        const string leaf = "t.IsDeleted=0 AND t.IsCustomerVisible=1 AND NOT EXISTS (SELECT 1 FROM prj.ProjectTasks ch WHERE ch.ParentTaskId=t.Id AND ch.IsDeleted=0 AND ch.IsCustomerVisible=1)";
        var today = VietnamTime.SqlToday;
        var sql = $@"
SELECT p.Id AS ProjectId, p.Code, p.Name, p.Status, p.ProgressPercent,
       cur.Code AS CurrentPhaseCode, cur.Name AS CurrentPhaseName,
       ISNULL(k.Total,0) AS TasksTotal, ISNULL(k.InProgress,0) AS TasksInProgress, ISNULL(k.Done,0) AS TasksDone,
       ISNULL(k.WaitingCustomer,0) AS TasksWaitingCustomer, ISNULL(k.Overdue,0) AS TasksOverdue
FROM prj.Projects p
OUTER APPLY (SELECT COUNT(*) AS Total,
                    SUM(CASE WHEN t.Status IN ('IN_PROGRESS','IN_REVIEW') THEN 1 ELSE 0 END) AS InProgress,
                    SUM(CASE WHEN t.Status='DONE' THEN 1 ELSE 0 END) AS Done,
                    SUM(CASE WHEN t.Status='WAITING_CUSTOMER' THEN 1 ELSE 0 END) AS WaitingCustomer,
                    SUM(CASE WHEN t.Status NOT IN ('DONE','CANCELLED') AND t.DueDate < {today} THEN 1 ELSE 0 END) AS Overdue
             FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND t.Status<>'CANCELLED' AND {leaf}) k
OUTER APPLY (SELECT TOP 1 ph.Code, ph.Name FROM prj.ProjectPhases ph
             WHERE ph.ProjectId=p.Id AND EXISTS (SELECT 1 FROM prj.ProjectTasks t WHERE t.PhaseId=ph.Id AND t.Status NOT IN ('DONE','CANCELLED') AND {leaf})
             ORDER BY ph.SortOrder) cur
WHERE p.CustomerId=@customerId AND p.IsDeleted=0 AND p.Status<>'CANCELLED'
ORDER BY p.CreatedAt DESC;

SELECT TOP (@max) x.Kind, x.Id, x.ProjectId, x.ProjectName, x.Title, x.ApprovalType, x.[Date], x.IsOverdue FROM (
  SELECT 'MILESTONE' AS Kind, t.Id, p.Id AS ProjectId, p.Name AS ProjectName, t.Title, t.ApprovalType, CAST(t.DueDate AS DATETIME2) AS [Date],
         CAST(CASE WHEN t.DueDate < {today} THEN 1 ELSE 0 END AS BIT) AS IsOverdue
  FROM prj.ProjectTasks t JOIN prj.Projects p ON p.Id=t.ProjectId
  WHERE p.CustomerId=@customerId AND p.IsDeleted=0 AND p.Status NOT IN ('CANCELLED','COMPLETED')
    AND t.IsDeleted=0 AND t.IsCustomerVisible=1 AND t.IsMilestone=1 AND t.Status NOT IN ('DONE','CANCELLED')
  UNION ALL
  SELECT 'APPROVAL', a.Id, p.Id, p.Name, a.Title, a.ApprovalType, a.RequestedAt, CAST(0 AS BIT)
  FROM prj.ProjectApprovals a JOIN prj.Projects p ON p.Id=a.ProjectId
  WHERE p.CustomerId=@customerId AND p.IsDeleted=0 AND a.Status='PENDING' AND a.ApprovalType IN {DeliveryFilters.AcceptanceApprovalTypes}
) x ORDER BY CASE WHEN x.Kind='APPROVAL' THEN 0 ELSE 1 END, CASE WHEN x.[Date] IS NULL THEN 1 ELSE 0 END, x.[Date], x.Id;";
        await using var c = await _db.OpenAsync(ct);
        using var g = await c.QueryMultipleAsync(new CommandDefinition(sql, new { customerId, max = MaxMilestones }, cancellationToken: ct));
        var projects = (await g.ReadAsync<PortalProjectProgress>()).AsList();
        var milestones = (await g.ReadAsync<PortalMilestone>()).AsList();
        _log.LogDebug("Portal project overview for customer {CustomerId}: {Projects} projects, {Milestones} milestones", customerId, projects.Count, milestones.Count);
        return new PortalProjectOverview(projects, milestones);
    }
}
