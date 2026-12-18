using System.Text.RegularExpressions;
using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Marketing;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>campaign_performance → CampaignService.StatsAsync (one campaign) or ListAsync + StatsAsync (campaign owner data scope).</summary>
public sealed class CampaignPerformanceTool : AgentToolBase
{
    private readonly CampaignService _campaigns;
    public CampaignPerformanceTool(CampaignService campaigns) => _campaigns = campaigns;
    public override string Name => "campaign_performance";
    public override string Description =>
        "Marketing campaign effectiveness computed by the CRM: audience, sent, skipped / failed with reasons, unique opens and clicks, open rate, CTR, " +
        "click-to-open, unsubscribes, leads created and converted (by utm_campaign), conversion rate, cost, cost per lead and budget used, A/B " +
        "variants and links. Give campaignId for one campaign, or filter (status, channel, text) to compare up to 10 campaigns. Rates are fractions 0..1.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"campaignId":{"type":"integer"},
     "status":{"type":"string","enum":["DRAFT","SCHEDULED","SENDING","PAUSED","COMPLETED","CANCELLED"]},
     "channel":{"type":"string","enum":["EMAIL","SMS","ZALO"]},"search":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":10}},
     "additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Marketing, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { MarketingPermissions.CampaignsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        if (a.Long("campaignId") is { } id)
        {
            var stats = await _campaigns.StatsAsync(id, ct);
            var code = DynamicRow.Str(Props(stats), "Code");
            return new AgentToolResult(new { campaign = stats }, $"stats of campaign {code}", new[] { new RecordRef("CAMPAIGN", id, code, null) });
        }
        var page = await _campaigns.ListAsync(new CampaignListQuery
        {
            Page = 1, PageSize = a.Int("limit", 1, 10) ?? 5, Search = a.String("search", 200), Status = a.Code("status", CampaignStatuses.All),
            Channel = a.Code("channel", new[] { "EMAIL", "SMS", "ZALO" }), SortDesc = true
        }, ct);
        var list = new List<object>();
        foreach (var c in page.Items)
            list.Add(new { c.Id, c.Code, c.Name, c.Channel, c.Status, c.TemplateName, c.SegmentName, c.OwnerName, c.CreatedAt, stats = await _campaigns.StatsAsync(c.Id, ct) });
        return new AgentToolResult(new { total = page.Total, returned = list.Count, campaigns = list }, $"{list.Count} of {page.Total} campaigns",
            page.Items.Select(c => new RecordRef("CAMPAIGN", c.Id, c.Code, c.Name)).ToList());
    }

    private static object Props(object anon) =>
        anon.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(anon));
}

/// <summary>marketing_segments → SegmentService (saved segments, size and channel eligibility; no personal data is returned).</summary>
public sealed class MarketingSegmentsTool : AgentToolBase
{
    private readonly SegmentService _segments;
    public MarketingSegmentsTool(SegmentService segments) => _segments = segments;
    public override string Name => "marketing_segments";
    public override string Description =>
        "Saved marketing segments (lead / contact audiences defined by rules). Without segmentId: list segments with their last count and number of " +
        "campaigns. With segmentId: its rules and the live audience size, and with a channel how many are eligible (address, consent, unsubscribe) " +
        "and why the others are excluded. Use it to choose an audience for a campaign.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"segmentId":{"type":"integer"},"channel":{"type":"string","enum":["EMAIL","SMS","ZALO"]},"search":{"type":"string"}},
     "additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Marketing };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { MarketingPermissions.CampaignsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        if (a.Long("segmentId") is { } id)
        {
            var s = await _segments.GetAsync(id, ct);
            var preview = await _segments.PreviewSavedAsync(id, a.Code("channel", new[] { "EMAIL", "SMS", "ZALO" }), 1, ct);
            return new AgentToolResult(new
            {
                segment = new { s.Id, s.Name, s.Description, s.EntityType, s.Match, s.Rules },
                audience = preview.Count, channel = preview.Channel, eligible = preview.Eligible, excluded = preview.Excluded, preview.EligibilityTruncated
            }, $"segment {s.Name}: {preview.Count}", new[] { new RecordRef("SEGMENT", s.Id, null, s.Name) });
        }
        var page = await _segments.ListAsync(new PageRequest(1, 50, a.String("search", 200)), null, ct);
        return new AgentToolResult(new { total = page.Total, segments = page.Items.Select(s => new { s.Id, s.Name, s.Description, s.EntityType, s.LastCount, s.LastCountedAt, s.CampaignCount }) },
            $"{page.Items.Count} segments", page.Items.Select(s => new RecordRef("SEGMENT", s.Id, null, s.Name)).ToList());
    }
}

/// <summary>
/// project_risk: risk assessment of one project from its tasks, Gantt (critical path computed by the CRM), approvals and linked tickets.
/// Every factor is a fixed rule; expectedProgressPercent = elapsed share of the planned duration.
/// </summary>
public sealed class ProjectRiskTool : AgentToolBase
{
    private readonly ProjectService _projects;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    public ProjectRiskTool(ProjectService projects, IDbConnectionFactory db, ICurrentUser user, IClock clock) { _projects = projects; _db = db; _user = user; _clock = clock; }

    public override string Name => "project_risk";
    public override string Description =>
        "Risk and delay analysis of one project computed by CRM rules: schedule slip vs baseline, planned end passed, actual vs expected progress " +
        "(elapsed share of the planned duration), delayed tasks on the critical path, overdue unassigned tasks, tasks waiting for the customer past " +
        "their due date, customer approvals pending for more than 5 days, open SLA-breached tickets of the project. Returns factors with severity, " +
        "the overall risk level and the tasks concerned. Base any recommendation only on these facts.";
    protected override string SchemaJson => """{"type":"object","properties":{"projectId":{"type":"integer"}},"required":["projectId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Project, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { ProjectPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var id = a.RequiredLong("projectId");
        dynamic detail = await _projects.GetAsync(id, ct); // access check (PM / member / ALL scope)
        var project = DynamicRow.D((object)detail.project);
        var tasks = ((IEnumerable<ProjectTaskDto>)detail.tasks).Where(t => t.Status != ProjectTaskStatuses.Cancelled).ToList();
        var approvals = ((IEnumerable<dynamic>)detail.approvals).Select(x => DynamicRow.D((object)x)).ToList();
        var gantt = await _projects.GetGanttAsync(id, ct);
        var now = _clock.UtcNow;
        var today = VietnamTime.Today(now);
        var factors = new List<RiskFactor>();
        var status = project["Status"]?.ToString();
        var finished = status is "COMPLETED" or "CANCELLED" or "WARRANTY";

        if (gantt.ProjectEnd is { } end && gantt.BaselineEnd is { } bEnd && end > bEnd)
        {
            var slip = (int)(end - bEnd).TotalDays;
            factors.Add(new RiskFactor("SCHEDULE_SLIP", slip > 14 ? RiskRules.High : RiskRules.Medium, $"Planned end {end:yyyy-MM-dd} is {slip} days after the baseline {bEnd:yyyy-MM-dd}.", slip));
        }
        var plannedEnd = project["PlannedEndDate"] as DateTime?;
        var start = project["StartDate"] as DateTime?;
        if (!finished && plannedEnd is not null && plannedEnd.Value.Date < today)
            factors.Add(new RiskFactor("PLANNED_END_PASSED", RiskRules.High, $"Planned end date {plannedEnd:yyyy-MM-dd} has passed and the project is {status}.",
                (int)(today - plannedEnd.Value.Date).TotalDays));
        var progress = Convert.ToInt32(project["ProgressPercent"] ?? 0);
        int? expected = null;
        if (!finished && start is not null && plannedEnd is not null && plannedEnd > start)
        {
            var total = (plannedEnd.Value.Date - start.Value.Date).TotalDays;
            expected = (int)Math.Round(Math.Clamp((today - start.Value.Date).TotalDays / total, 0, 1) * 100);
            var gap = expected.Value - progress;
            if (gap >= 15) factors.Add(new RiskFactor("BEHIND_PLAN", gap >= 30 ? RiskRules.High : RiskRules.Medium,
                $"Progress {progress}% while {expected}% of the planned duration has elapsed (gap {gap} points).", gap));
        }
        var criticalDelayed = gantt.Bars.Where(b => b.IsCritical && b.IsDelayed).ToList();
        if (criticalDelayed.Count > 0)
            factors.Add(new RiskFactor("CRITICAL_PATH_DELAYED", RiskRules.High, $"{criticalDelayed.Count} delayed task(s) are on the critical path.", criticalDelayed.Count));
        var delayed = gantt.Bars.Count(b => b.IsDelayed);
        if (delayed > criticalDelayed.Count)
            factors.Add(new RiskFactor("DELAYED_TASKS", RiskRules.Medium, $"{delayed - criticalDelayed.Count} other delayed task(s).", delayed - criticalDelayed.Count));
        var unassignedOverdue = tasks.Where(t => t.IsOverdue && t.AssigneeUserId is null).ToList();
        if (unassignedOverdue.Count > 0)
            factors.Add(new RiskFactor("OVERDUE_UNASSIGNED", RiskRules.Medium, $"{unassignedOverdue.Count} overdue task(s) have no assignee.", unassignedOverdue.Count));
        var waiting = tasks.Where(t => t.Status == ProjectTaskStatuses.WaitingCustomer).ToList();
        var waitingLate = waiting.Where(t => t.DueDate is not null && t.DueDate.Value.Date < today).ToList();
        if (waitingLate.Count > 0)
            factors.Add(new RiskFactor("CUSTOMER_BLOCKING", RiskRules.Medium, $"{waitingLate.Count} task(s) waiting for the customer are past their due date.", waitingLate.Count));
        var oldApprovals = approvals.Where(x => Equals(x["Status"], "PENDING") && x["RequestedAt"] is DateTime r && (now - r).TotalDays > 5).ToList();
        if (oldApprovals.Count > 0)
            factors.Add(new RiskFactor("APPROVALS_PENDING", RiskRules.Medium, $"{oldApprovals.Count} customer approval(s) pending for more than 5 days.", oldApprovals.Count));
        int? breached = null;
        if (_user.Has(SupportPermissions.TicketsView))
        {
            await using var c = await _db.OpenAsync(ct);
            breached = await c.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(*) FROM sup.Tickets WHERE ProjectId=@id AND IsDeleted=0 AND Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')
  AND (ResolutionBreached=1 OR ResponseBreached=1)", new { id }, cancellationToken: ct));
            if (breached > 0) factors.Add(new RiskFactor("SLA_BREACHED_TICKETS", RiskRules.Medium, $"{breached} open ticket(s) of the project breached their SLA.", breached));
        }

        var code = project["Code"]?.ToString();
        var refs = new List<RecordRef> { new("PROJECT", id, code, project["Name"]?.ToString()) };
        var listed = criticalDelayed.Select(b => b.Id).Concat(unassignedOverdue.Select(t => t.Id)).Concat(waitingLate.Select(t => t.Id)).Distinct().ToHashSet();
        refs.AddRange(tasks.Where(t => listed.Contains(t.Id)).Select(t => new RecordRef("PROJECT_TASK", t.Id, t.WbsCode, t.Title)));
        return new AgentToolResult(new
        {
            project = new { id, code, name = project["Name"], status, healthStatus = project["HealthStatus"], customerName = project["CustomerName"], startDate = start, plannedEndDate = plannedEnd,
                projectManagerName = project["ProjectManagerName"] },
            riskLevel = finished ? "CLOSED" : RiskRules.Level(factors),
            progressPercent = progress, expectedProgressPercent = expected,
            schedule = new { gantt.ProjectStart, gantt.ProjectEnd, gantt.BaselineEnd, gantt.CriticalTaskCount, gantt.DelayedTaskCount },
            riskFactors = factors,
            criticalDelayedTasks = criticalDelayed.Select(b => new { b.Id, b.Title, b.PhaseCode, b.End, b.BaselineEnd, b.Progress, b.Status, b.AssigneeName,
                daysLate = b.Status != "DONE" && b.End < today ? (int)(today - b.End).TotalDays : b.BaselineEnd is not null && b.End > b.BaselineEnd ? (int)(b.End - b.BaselineEnd.Value).TotalDays : 0 }),
            overdueUnassignedTasks = unassignedOverdue.Select(t => new { t.Id, t.Title, t.DueDate, t.Status }),
            waitingCustomerTasks = waiting.Select(t => new { t.Id, t.Title, t.DueDate, pastDue = waitingLate.Contains(t), t.AssigneeName }),
            pendingApprovals = approvals.Where(x => Equals(x["Status"], "PENDING")).Select(x => new { id = x["Id"], title = x["Title"], type = x["ApprovalType"], requestedAt = x["RequestedAt"] }),
            openSlaBreachedTickets = breached,
            rule = "HIGH when a HIGH factor exists or at least 3 MEDIUM factors; MEDIUM with at least one MEDIUM factor; otherwise LOW"
        }, $"project {code} risk {(finished ? "CLOSED" : RiskRules.Level(factors))}", refs);
    }
}

/// <summary>project_meetings → ProjectMeetingService.ListAsync (project access rules): agenda, minutes and attendees for meeting summaries.</summary>
public sealed class ProjectMeetingsTool : AgentToolBase
{
    private readonly ProjectMeetingService _meetings;
    public ProjectMeetingsTool(ProjectMeetingService meetings) => _meetings = meetings;
    public override string Name => "project_meetings";
    public override string Description =>
        "Meetings of a project (kickoff, status, training, UAT, ...) with status, time, agenda, recorded minutes (truncated) and attendees, newest first. " +
        "Use it to summarise meetings or to draft follow-up tasks from the minutes.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"projectId":{"type":"integer"},"status":{"type":"string","enum":["SCHEDULED","DONE","CANCELLED"]},
     "from":{"type":"string"},"to":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":20}},"required":["projectId"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Project };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { ProjectPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var projectId = a.RequiredLong("projectId");
        var rows = (await _meetings.ListAsync(projectId, new MeetingListQuery(null, a.Code("status", ProjectMeetingStatuses.All), a.Date("from"), a.Date("to")), ct))
            .Take(a.Int("limit", 1, 20) ?? 10).ToList();
        return new AgentToolResult(new
        {
            projectId, count = rows.Count,
            meetings = rows.Select(m => new
            {
                m.Id, m.MeetingType, m.Title, m.Status, m.StartAt, m.EndAt, m.Location, agenda = Cut(m.Agenda, 800), minutes = Cut(m.Minutes, 2500), m.CompletedAt,
                m.CancelReason, staff = m.StaffAttendees.Select(x => new { x.FullName, x.Attended }), customer = m.CustomerAttendees.Select(x => new { x.FullName, x.Title, x.Attended })
            })
        }, $"{rows.Count} meetings", new[] { new RecordRef("PROJECT", projectId, null, null) });
    }

    private static string? Cut(string? s, int n) => s is null || s.Length <= n ? s : s[..n] + "…";
}

/// <summary>recurring_issues: repeated support problems (same product, same customer, shared title keywords, reopened tickets) over a period.</summary>
public sealed partial class RecurringIssuesTool : AgentToolBase
{
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    { "the", "and", "for", "with", "not", "khi", "của", "cho", "các", "những", "được", "không", "trong", "này", "với", "lỗi", "bug", "error", "issue", "từ", "vào", "đã", "bị", "theo", "trên" };

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    public RecurringIssuesTool(IDbConnectionFactory db, ICurrentUser user, IClock clock) { _db = db; _user = user; _clock = clock; }

    public override string Name => "recurring_issues";
    public override string Description =>
        "Detects recurring support problems in tickets created in the last `days` days (default 90): groups by product and ticket type, customers " +
        "with repeated tickets on the same product, title keywords shared by several tickets, and reopened tickets. Each group lists its ticket ids. " +
        "Use it for 'which errors keep coming back' questions.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"days":{"type":"integer","minimum":7,"maximum":365},
     "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},"customerId":{"type":"integer"},
     "minCount":{"type":"integer","minimum":2,"maximum":20}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support, AgentTypes.Management, AgentTypes.Project };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { SupportPermissions.TicketsView };

    [GeneratedRegex(@"[\p{L}\p{N}]{3,}")]
    private static partial Regex WordRegex();

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        if (_user.CustomerId is not null) throw new ForbiddenException();
        var days = a.Int("days", 7, 365) ?? 90;
        var min = a.Int("minCount", 2, 20) ?? 2;
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<TicketRow>(new CommandDefinition(@"
SELECT TOP 3000 t.Id, t.Code, t.Title, t.ProductLine, t.ProductId, pr.Name AS ProductName, t.TicketType, t.Priority, t.Status, t.CustomerId, cu.Name AS CustomerName,
       t.ReopenCount, t.CreatedAt
FROM sup.Tickets t JOIN crm.Customers cu ON cu.Id=t.CustomerId LEFT JOIN crm.Products pr ON pr.Id=t.ProductId
WHERE t.IsDeleted=0 AND t.CreatedAt >= @since AND (@line IS NULL OR t.ProductLine=@line) AND (@customer IS NULL OR t.CustomerId=@customer)
ORDER BY t.CreatedAt DESC", new { since = _clock.UtcNow.AddDays(-days), line = a.Code("productLine", ProductLines.All), customer = a.Long("customerId") },
            cancellationToken: ct))).ToList();

        static object Group(string key, IEnumerable<TicketRow> g) { var l = g.ToList(); return new { key, count = l.Count, openCount = l.Count(x => x.Status != "CLOSED" && x.Status != "RESOLVED"), latestAt = l.Max(x => x.CreatedAt), ticketIds = l.Take(10).Select(x => x.Id) }; }
        var byProduct = rows.GroupBy(r => $"{r.ProductLine ?? "-"} / {r.ProductName ?? "-"} / {r.TicketType}").Where(g => g.Count() >= min)
            .OrderByDescending(g => g.Count()).Take(15).Select(g => Group(g.Key, g)).ToList();
        var byCustomer = rows.GroupBy(r => (r.CustomerId, r.CustomerName, r.ProductName)).Where(g => g.Count() >= min).OrderByDescending(g => g.Count()).Take(15)
            .Select(g => new { customerId = g.Key.CustomerId, customerName = g.Key.CustomerName, productName = g.Key.ProductName, count = g.Count(), ticketIds = g.Take(10).Select(x => x.Id) }).ToList();
        var keywords = rows.SelectMany(r => WordRegex().Matches(r.Title).Select(m => m.Value.ToLowerInvariant()).Where(w => !Stop.Contains(w)).Distinct().Select(w => (w, r)))
            .GroupBy(x => x.w).Where(g => g.Count() >= min).OrderByDescending(g => g.Count()).Take(15)
            .Select(g => Group(g.Key, g.Select(x => x.r))).ToList();
        var reopened = rows.Where(r => r.ReopenCount > 0).OrderByDescending(r => r.ReopenCount).Take(15)
            .Select(r => new { r.Id, r.Code, r.Title, r.CustomerName, r.ReopenCount, r.Status }).ToList();

        var ids = new HashSet<long>();
        foreach (var r in rows.Where(r => r.ReopenCount > 0).Take(15)) ids.Add(r.Id);
        var refs = rows.Where(r => ids.Contains(r.Id)).Select(r => new RecordRef("TICKET", r.Id, r.Code, r.Title)).ToList();
        refs.AddRange(rows.Take(100).Where(r => !ids.Contains(r.Id)).Select(r => new RecordRef("TICKET", r.Id, r.Code, r.Title)));
        refs.AddRange(byCustomer.Select(x => Refs.Customer(x.customerId, "", x.customerName)));
        return new AgentToolResult(new
        {
            periodDays = days, minCount = min, ticketsAnalysed = rows.Count,
            byProductAndType = byProduct, repeatedByCustomer = byCustomer, sharedTitleKeywords = keywords, reopenedTickets = reopened,
            tickets = rows.Take(100).Select(r => new { r.Id, r.Code, r.Title, r.Status, r.Priority, r.CustomerName })
        }, $"{rows.Count} tickets analysed, {byProduct.Count + keywords.Count} recurring groups", refs);
    }

    private sealed record TicketRow(long Id, string Code, string Title, string? ProductLine, long? ProductId, string? ProductName, string TicketType, string Priority,
        string Status, long CustomerId, string CustomerName, int ReopenCount, DateTime CreatedAt);
}

/// <summary>
/// suggest_ticket_assignee: ranks active support staff (role with tickets.manage) for a ticket by product-line skill, experience on resolved
/// tickets of the same product line (last 180 days) and current open-ticket workload. score = 40·skill/5 + 30·experience share + 30·(1 − load share).
/// </summary>
public sealed class SuggestTicketAssigneeTool : AgentToolBase
{
    private readonly SupportService _support;
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    public SuggestTicketAssigneeTool(SupportService support, IDbConnectionFactory db, IClock clock) { _support = support; _db = db; _clock = clock; }

    public override string Name => "suggest_ticket_assignee";
    public override string Description =>
        "Ranks support staff for a ticket: product-line skill level, tickets of the same product line they resolved in the last 180 days, open tickets " +
        "and open CRITICAL/HIGH tickets currently assigned. Returns score (0-100, computed by the CRM) and reason per person. A suggestion only: " +
        "use propose_assign_ticket to propose the assignment.";
    protected override string SchemaJson => """{"type":"object","properties":{"ticketId":{"type":"integer"}},"required":["ticketId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { SupportPermissions.TicketsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var ticketId = a.RequiredLong("ticketId");
        dynamic r = await _support.GetAsync(ticketId, ct);
        var t = (IDictionary<string, object?>)r.ticket;
        var line = t["ProductLine"]?.ToString();
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<StaffRow>(new CommandDefinition(@"
SELECT u.Id AS UserId, u.FullName,
  CAST(ISNULL((SELECT MAX(s.Level) FROM sec.EmployeeSkills s WHERE s.UserId=u.Id AND s.SkillCode=@line), 0) AS INT) AS SkillLevel,
  (SELECT COUNT(*) FROM sup.Tickets x WHERE x.AssigneeUserId=u.Id AND x.IsDeleted=0 AND x.Status IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')
     AND x.ResolvedAt >= @since AND (@line IS NULL OR x.ProductLine=@line)) AS ResolvedSameLine,
  (SELECT COUNT(*) FROM sup.Tickets x WHERE x.AssigneeUserId=u.Id AND x.IsDeleted=0 AND x.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')) AS OpenTickets,
  (SELECT COUNT(*) FROM sup.Tickets x WHERE x.AssigneeUserId=u.Id AND x.IsDeleted=0 AND x.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')
     AND x.Priority IN ('CRITICAL','HIGH')) AS OpenUrgent
FROM sec.Users u
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'
  AND EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN sec.Permissions p ON p.Id=rp.PermissionId
              WHERE ur.UserId=u.Id AND p.Code='tickets.manage')", new { line, since = _clock.UtcNow.AddDays(-180) }, cancellationToken: ct))).ToList();
        var maxResolved = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(x => x.ResolvedSameLine));
        var maxOpen = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(x => x.OpenTickets));
        var ranked = rows.Select(x =>
        {
            var score = Math.Round(40.0 * x.SkillLevel / 5 + 30.0 * x.ResolvedSameLine / maxResolved + 30.0 * (1 - (double)x.OpenTickets / maxOpen), 1);
            var reason = $"{(line is null ? "ticket has no product line" : x.SkillLevel > 0 ? $"{line} level {x.SkillLevel}/5" : $"no {line} skill")}, " +
                         $"resolved {x.ResolvedSameLine} similar ticket(s) in 180 days, {x.OpenTickets} open ticket(s) ({x.OpenUrgent} CRITICAL/HIGH)";
            return new { x.UserId, x.FullName, x.SkillLevel, x.ResolvedSameLine, x.OpenTickets, x.OpenUrgent, score, reason };
        }).OrderByDescending(x => x.score).ThenBy(x => x.FullName).Take(10).ToList();
        var refs = new List<RecordRef> { new("TICKET", ticketId, t["Code"]?.ToString(), t["Title"]?.ToString()) };
        refs.AddRange(ranked.Select(x => new RecordRef("USER", x.UserId, null, x.FullName)));
        return new AgentToolResult(new
        {
            ticket = new { id = ticketId, code = t["Code"], productLine = line, priority = t["Priority"], currentAssignee = t["AssigneeName"] },
            candidates = ranked,
            rule = "score = 40 x skill/5 + 30 x resolved-same-line share + 30 x (1 - open-ticket share)"
        }, $"{ranked.Count} assignee candidates", refs);
    }

    private sealed record StaffRow(long UserId, string FullName, int SkillLevel, int ResolvedSameLine, int OpenTickets, int OpenUrgent);
}
