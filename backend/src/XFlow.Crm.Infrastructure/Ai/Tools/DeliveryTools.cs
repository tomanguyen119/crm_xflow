using System.Text.RegularExpressions;
using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

internal static class DynamicRow
{
    public static IDictionary<string, object?> D(object row) => (IDictionary<string, object?>)row;
    public static long Long(object row, string key) => Convert.ToInt64(D(row)[key]);
    public static string? Str(object row, string key) => D(row).TryGetValue(key, out var v) ? v?.ToString() : null;
}

/// <summary>list_projects → ProjectService.ListAsync (PM / member / ALL scope).</summary>
public sealed class ListProjectsTool : AgentToolBase
{
    private readonly ProjectService _projects;
    public ListProjectsTool(ProjectService projects) => _projects = projects;
    public override string Name => "list_projects";
    public override string Description =>
        "Deployment projects visible to the user with status, progress %, health (GREEN/AMBER/RED), planned dates, overdue task count and tasks " +
        "waiting for the customer. Filter by status, customer, project manager, product line, delayed-only or text.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"status":{"type":"string"},"customerId":{"type":"integer"},"projectManagerId":{"type":"integer"},
     "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},"delayedOnly":{"type":"boolean"},
     "search":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Project, AgentTypes.Management, AgentTypes.Support };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { ProjectPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var status = a.String("status", 30)?.ToUpperInvariant();
        if (status is not null && !ProjectStatuses.IsValid(status)) throw new ToolArgumentException($"Unknown project status '{status}'.");
        var page = await _projects.ListAsync(new ProjectListQuery(1, Limit(a), a.String("search", 200), status, a.Long("customerId"), a.Long("projectManagerId"),
            a.Code("productLine", ProductLines.All), a.Bool("delayedOnly")), ct);
        return new AgentToolResult(new { total = page.Total, returned = page.Items.Count, projects = page.Items }, $"{page.Items.Count} of {page.Total} projects",
            page.Items.Select(p => new RecordRef("PROJECT", p.Id, p.Code, p.Name)).ToList());
    }
}

/// <summary>project_health → ProjectService.GetAsync + GetGanttAsync (critical path, delays, approvals).</summary>
public sealed class ProjectHealthTool : AgentToolBase
{
    private readonly ProjectService _projects;
    public ProjectHealthTool(ProjectService projects) => _projects = projects;
    public override string Name => "project_health";
    public override string Description =>
        "Health of one project: status, health flag, progress, planned vs baseline end, counts of delayed / critical / waiting-for-customer tasks, " +
        "pending customer approvals and team members.";
    protected override string SchemaJson => """{"type":"object","properties":{"projectId":{"type":"integer"}},"required":["projectId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Project, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { ProjectPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var id = a.RequiredLong("projectId");
        dynamic detail = await _projects.GetAsync(id, ct);
        var project = DynamicRow.D((object)detail.project);
        var tasks = ((IEnumerable<ProjectTaskDto>)detail.tasks).ToList();
        var approvals = ((IEnumerable<dynamic>)detail.approvals).Select(x => DynamicRow.D((object)x)).ToList();
        var members = ((IEnumerable<dynamic>)detail.members).Select(x => DynamicRow.D((object)x)).ToList();
        var gantt = await _projects.GetGanttAsync(id, ct);
        var leaf = tasks.Where(t => t.Status != ProjectTaskStatuses.Cancelled).ToList();
        var code = project.TryGetValue("Code", out var c) ? c?.ToString() : null;
        var name = project.TryGetValue("Name", out var n) ? n?.ToString() : null;
        return new AgentToolResult(new
        {
            project = new
            {
                id, code, name, customerName = Get(project, "CustomerName"), status = Get(project, "Status"), healthStatus = Get(project, "HealthStatus"),
                progressPercent = Get(project, "ProgressPercent"), startDate = Get(project, "StartDate"), plannedEndDate = Get(project, "PlannedEndDate"),
                projectManagerName = Get(project, "ProjectManagerName")
            },
            schedule = new { gantt.ProjectStart, gantt.ProjectEnd, gantt.BaselineEnd, gantt.CriticalTaskCount, gantt.DelayedTaskCount },
            tasks = new
            {
                total = leaf.Count,
                done = leaf.Count(t => t.Status == ProjectTaskStatuses.Done),
                inProgress = leaf.Count(t => t.Status == ProjectTaskStatuses.InProgress),
                waitingCustomer = leaf.Count(t => t.Status == ProjectTaskStatuses.WaitingCustomer),
                overdue = leaf.Count(t => t.Status != ProjectTaskStatuses.Done && t.DueDate < VietnamTime.Today(DateTime.UtcNow))
            },
            pendingApprovals = approvals.Where(x => Equals(Get(x, "Status"), "PENDING")).Select(x => new { id = Get(x, "Id"), title = Get(x, "Title"), type = Get(x, "ApprovalType") }),
            members = members.Select(x => new { userId = Get(x, "UserId"), name = Get(x, "FullName"), role = Get(x, "ProjectRole") })
        }, $"project {code} health", new[] { new RecordRef("PROJECT", id, code, name) });
    }

    private static object? Get(IDictionary<string, object?> d, string k) => d.TryGetValue(k, out var v) ? v : null;
}

/// <summary>delayed_tasks / critical_path → ProjectService.GetGanttAsync (critical path computed by the CRM, never by the model).</summary>
public sealed class ProjectScheduleTool : AgentToolBase
{
    private readonly ProjectService _projects;
    private readonly bool _critical;
    private ProjectScheduleTool(ProjectService projects, bool critical) { _projects = projects; _critical = critical; }
    public static ProjectScheduleTool Delayed(ProjectService p) => new(p, false);
    public static ProjectScheduleTool Critical(ProjectService p) => new(p, true);

    public override string Name => _critical ? "critical_path" : "delayed_tasks";
    public override string Description => _critical
        ? "Tasks on the critical path of a project (zero total float, computed by the CRM scheduler) in start order, with dates, progress and assignee."
        : "Delayed tasks of a project: not done and past due, or planned end later than the baseline. Includes float days and whether each is critical.";
    protected override string SchemaJson => """{"type":"object","properties":{"projectId":{"type":"integer"}},"required":["projectId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Project, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { ProjectPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var id = a.RequiredLong("projectId");
        var g = await _projects.GetGanttAsync(id, ct);
        var bars = (_critical ? g.Bars.Where(b => b.IsCritical) : g.Bars.Where(b => b.IsDelayed)).OrderBy(b => b.Start).ToList();
        var today = VietnamTime.Today(DateTime.UtcNow);
        var rows = bars.Select(b => new
        {
            b.Id, b.Title, b.PhaseCode, b.Start, b.End, b.BaselineEnd, b.Progress, b.Status, b.IsCritical, b.TotalFloatDays, b.AssigneeName,
            daysLate = b.Status != "DONE" && b.End < today ? (int)(today - b.End).TotalDays : (b.BaselineEnd is not null && b.End > b.BaselineEnd ? (int)(b.End - b.BaselineEnd.Value).TotalDays : 0)
        }).ToList();
        return new AgentToolResult(new { projectId = id, count = rows.Count, g.ProjectEnd, g.BaselineEnd, tasks = rows },
            $"{rows.Count} {(_critical ? "critical" : "delayed")} tasks",
            new[] { new RecordRef("PROJECT", id, null, null) }.Concat(bars.Select(b => new RecordRef("PROJECT_TASK", b.Id, null, b.Title))).ToList());
    }
}

/// <summary>suggest_staff → ProjectService.SuggestStaffAsync (ranking computed by the CRM).</summary>
public sealed class SuggestStaffTool : AgentToolBase
{
    private readonly ProjectService _projects;
    public SuggestStaffTool(ProjectService projects) => _projects = projects;
    public override string Name => "suggest_staff";
    public override string Description =>
        "Rank active staff for a skill code (e.g. SALES_HRONLINE, IMPL_CONBASE, DEV_DOTNET) by skill level, experience and current workload; " +
        "returns score and reason per person. A suggestion only.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"skillCode":{"type":"string"},"minLevel":{"type":"integer","minimum":1,"maximum":5}},"required":["skillCode"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Project };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { ProjectPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var skill = a.RequiredString("skillCode", 50).ToUpperInvariant();
        var list = await _projects.SuggestStaffAsync(skill, a.Int("minLevel", 1, 5) ?? 1, ct: ct);
        var top = list.Take(10).ToList();
        return new AgentToolResult(new { skillCode = skill, candidates = top }, $"{top.Count} candidates for {skill}",
            top.Select(s => new RecordRef("USER", s.UserId, null, s.FullName)).ToList());
    }
}

/// <summary>tickets_at_sla_risk → SupportService.ListAsync(slaRiskOnly).</summary>
public sealed class TicketsAtSlaRiskTool : AgentToolBase
{
    private readonly SupportService _support;
    public TicketsAtSlaRiskTool(SupportService support) => _support = support;
    public override string Name => "tickets_at_sla_risk";
    public override string Description =>
        "Open support tickets whose SLA is breached or whose resolution is due within 4 hours, most urgent priority first, with due times and assignee.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"priority":{"type":"string","enum":["CRITICAL","HIGH","MEDIUM","LOW"]},"customerId":{"type":"integer"},
     "assigneeUserId":{"type":"integer"},"limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support, AgentTypes.Management, AgentTypes.Project };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { SupportPermissions.TicketsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var page = await _support.ListAsync(new TicketListQuery(1, Limit(a), null, null, a.Code("priority", new[] { "CRITICAL", "HIGH", "MEDIUM", "LOW" }), null,
            a.Long("customerId"), a.Long("assigneeUserId"), SlaRiskOnly: true, OpenOnly: true), ct);
        var now = DateTime.UtcNow;
        var rows = page.Items.Select(t =>
        {
            var d = DynamicRow.D((object)t);
            var due = d["ResolutionDueAt"] as DateTime?;
            return new
            {
                id = d["Id"], code = d["Code"], title = d["Title"], customerName = d["CustomerName"], priority = d["Priority"], status = d["Status"],
                assigneeName = d["AssigneeName"], firstResponseDueAt = d["FirstResponseDueAt"], resolutionDueAt = due,
                minutesToResolutionDue = due is null ? (int?)null : (int)(due.Value - now).TotalMinutes,
                responseBreached = d["ResponseBreached"], resolutionBreached = d["ResolutionBreached"]
            };
        }).ToList();
        return new AgentToolResult(new { total = page.Total, returned = rows.Count, tickets = rows }, $"{rows.Count} of {page.Total} tickets at SLA risk",
            page.Items.Select(t => new RecordRef("TICKET", DynamicRow.Long(t, "Id"), DynamicRow.Str(t, "Code"), DynamicRow.Str(t, "Title"))).ToList());
    }
}

/// <summary>get_ticket → SupportService.GetAsync (comments truncated).</summary>
public sealed class GetTicketTool : AgentToolBase
{
    private readonly SupportService _support;
    public GetTicketTool(SupportService support) => _support = support;
    public override string Name => "get_ticket";
    public override string Description => "Detail of one support ticket: description, SLA due times and breaches, scope decision, last comments and status history.";
    protected override string SchemaJson => """{"type":"object","properties":{"ticketId":{"type":"integer"}},"required":["ticketId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support, AgentTypes.Project };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { SupportPermissions.TicketsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var id = a.RequiredLong("ticketId");
        dynamic r = await _support.GetAsync(id, ct);
        var ticket = (IDictionary<string, object?>)r.ticket;
        ticket.Remove("rowVersion");
        var comments = ((IEnumerable<dynamic>)r.comments).Select(x => DynamicRow.D((object)x)).TakeLast(10)
            .Select(c => new { author = c["AuthorName"], authorType = c["AuthorType"], body = Truncate(c["Body"]?.ToString(), 800), isInternal = c["IsInternal"], createdAt = c["CreatedAt"] });
        var history = ((IEnumerable<dynamic>)r.history).Select(x => DynamicRow.D((object)x)).TakeLast(15);
        var code = ticket.TryGetValue("Code", out var c0) ? c0?.ToString() : null;
        var refs = new List<RecordRef> { new("TICKET", id, code, ticket["Title"]?.ToString()) };
        if (ticket["CustomerId"] is long cid) refs.Add(new RecordRef("CUSTOMER", cid, null, ticket["CustomerName"]?.ToString()));
        return new AgentToolResult(new { ticket, comments, history }, $"ticket {code}", refs);
    }

    private static string? Truncate(string? s, int n) => s is null || s.Length <= n ? s : s[..n] + "…";
}

/// <summary>similar_resolved_tickets: resolved/closed tickets sharing keywords (title/description) and product line (tickets.view, as the list).</summary>
public sealed partial class SimilarResolvedTicketsTool : AgentToolBase
{
    private readonly IDbConnectionFactory _db;
    private readonly SupportService _support;
    public SimilarResolvedTicketsTool(IDbConnectionFactory db, SupportService support) { _db = db; _support = support; }
    public override string Name => "similar_resolved_tickets";
    public override string Description =>
        "Resolved or closed tickets similar to a given ticket (or to a text), ranked by the number of shared title keywords and same product line. " +
        "Returns how each was resolved (last staff comment) so the agent can suggest a fix.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"ticketId":{"type":"integer"},"text":{"type":"string"},
     "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},"limit":{"type":"integer","minimum":1,"maximum":20}},
     "additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { SupportPermissions.TicketsView };

    [GeneratedRegex(@"[\p{L}\p{N}]{3,}")]
    private static partial Regex WordRegex();

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var ticketId = a.Long("ticketId");
        var text = a.String("text", 2000);
        var line = a.Code("productLine", ProductLines.All);
        if (ticketId is null && text is null) throw new ToolArgumentException("Provide ticketId or text.");
        if (ticketId is not null)
        {
            dynamic r = await _support.GetAsync(ticketId.Value, ct); // access check + source text
            var t = (IDictionary<string, object?>)r.ticket;
            text = $"{t["Title"]} {text}";
            line ??= t["ProductLine"]?.ToString();
        }
        var words = WordRegex().Matches(text!).Select(m => m.Value.ToLowerInvariant()).Distinct().OrderByDescending(w => w.Length).Take(8).ToList();
        if (words.Count == 0) return new AgentToolResult(new { count = 0, tickets = Array.Empty<object>() }, "no keywords", Array.Empty<RecordRef>());
        var p = new DynamicParameters();
        var score = string.Join(" + ", words.Select((w, i) => { p.Add($"w{i}", $"%{w}%"); return $"CASE WHEN t.Title LIKE @w{i} THEN 1 ELSE 0 END"; }));
        p.Add("line", line); p.Add("self", ticketId ?? 0); p.Add("take", a.Int("limit", 1, 20) ?? 5);
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<SimilarRow>(new CommandDefinition($@"
SELECT TOP (@take) x.* FROM (
  SELECT t.Id, t.Code, t.Title, t.ProductLine, t.TicketType, t.Status, t.ResolvedAt, t.ClosedAt, cu.Name AS CustomerName, ({score}) AS MatchedKeywords,
    (SELECT TOP 1 LEFT(cm.Body, 600) FROM sup.TicketComments cm JOIN sec.Users u ON u.Id = cm.AuthorUserId
      WHERE cm.TicketId = t.Id AND u.UserType = 'STAFF' ORDER BY cm.CreatedAt DESC) AS LastStaffComment
  FROM sup.Tickets t JOIN crm.Customers cu ON cu.Id = t.CustomerId
  WHERE t.IsDeleted = 0 AND t.Id <> @self AND t.Status IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')
    AND (@line IS NULL OR t.ProductLine = @line OR t.ProductLine IS NULL)) x
WHERE x.MatchedKeywords > 0 ORDER BY x.MatchedKeywords DESC, COALESCE(x.ResolvedAt, x.ClosedAt) DESC", p, cancellationToken: ct))).ToList();
        return new AgentToolResult(new { keywords = words, count = rows.Count, tickets = rows }, $"{rows.Count} similar resolved tickets",
            rows.Select(r => new RecordRef("TICKET", r.Id, r.Code, r.Title)).ToList());
    }

    private sealed record SimilarRow(long Id, string Code, string Title, string? ProductLine, string TicketType, string Status, DateTime? ResolvedAt, DateTime? ClosedAt,
        string CustomerName, int MatchedKeywords, string? LastStaffComment);
}

/// <summary>search_kb → KnowledgeSourceService.SearchAsync over the knowledge sources enabled in AI settings (ai.KnowledgeSources).</summary>
public sealed class SearchKbTool : AgentToolBase
{
    private readonly KnowledgeSourceService _sources;
    public SearchKbTool(KnowledgeSourceService sources) => _sources = sources;
    public override string Name => "search_kb";
    public override string Description => "Search the knowledge sources enabled for this agent (knowledge base articles, project user guides / documents of " +
        "projects the user can access, approved documentation URLs) by text and product line; returns articles (title, excerpt, status, public), " +
        "documents (title, type, project) and links (title, url).";
    protected override string SchemaJson => """
    {"type":"object","properties":{"query":{"type":"string"},"productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]}},
     "required":["query"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support, AgentTypes.Project };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { SupportPermissions.TicketsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var r = await _sources.SearchAsync(a.RequiredString("query", 200), a.Code("productLine", ProductLines.All), ctx.AgentType, ct);
        if (r.SourceCount == 0) return new AgentToolResult(new { count = 0, message = "No knowledge source is enabled for this agent (AI settings > Knowledge sources)." },
            "no knowledge source enabled", Array.Empty<RecordRef>());
        var count = r.Articles.Count + r.Documents.Count + r.Links.Count;
        return new AgentToolResult(new { count, articles = r.Articles, documents = r.Documents, links = r.Links },
            $"{r.Articles.Count} KB articles, {r.Documents.Count} documents, {r.Links.Count} links", r.Records);
    }
}
