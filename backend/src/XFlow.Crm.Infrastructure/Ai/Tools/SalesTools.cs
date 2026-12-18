using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

internal static class Refs
{
    public static RecordRef Lead(LeadListItemDto l) => new("LEAD", l.Id, l.Code, l.FullName ?? l.CompanyName);
    public static RecordRef Opp(OpportunityDto o) => new("OPPORTUNITY", o.Id, o.Code, o.Name);
    public static RecordRef Customer(long id, string? code, string? name) => new("CUSTOMER", id, string.IsNullOrEmpty(code) ? null : code, name);
}

/// <summary>search_leads → LeadService.ListAsync (data scope of the caller).</summary>
public sealed class SearchLeadsTool : AgentToolBase
{
    private readonly LeadService _leads;
    public SearchLeadsTool(LeadService leads) => _leads = leads;
    public override string Name => "search_leads";
    public override string Description =>
        "Find leads the user can see, filtered by status, grade, product line, source website, request type, owner, creation period or free text " +
        "(name, company, email, phone, code, tax code). Returns the matching leads (newest or highest score first) and the total count.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "status":{"type":"string","enum":["NEW","CONTACTED","NURTURING","QUALIFIED","UNQUALIFIED","CONVERTED","DUPLICATE"]},
      "grade":{"type":"string","enum":["HOT","WARM","COLD"]},
      "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},
      "sourceWebsite":{"type":"string","description":"Domain such as hronline.vn"},
      "requestType":{"type":"string","enum":["LEAD","DEMO","CONTACT","PRICING","TRIAL","SUPPORT","MANUAL","DISCOVERY","IMPORT"]},
      "ownerUserId":{"type":"integer"},
      "createdFrom":{"type":"string","description":"yyyy-MM-dd"},
      "createdTo":{"type":"string","description":"yyyy-MM-dd (inclusive)"},
      "search":{"type":"string"},
      "sortBy":{"type":"string","enum":["createdAt","score","lastActivityAt","priority"]},
      "limit":{"type":"integer","minimum":1,"maximum":50}},
     "additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.LeadsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var q = new LeadQuery(a.Code("status", LeadStatuses.All), a.Code("grade", CrmCodes.Grades), a.Long("ownerUserId"), a.String("sourceWebsite", 200),
            a.Code("productLine", ProductLines.All), a.Code("requestType", CrmCodes.RequestTypes), a.Date("createdFrom"), a.Date("createdTo"));
        var page = await _leads.ListAsync(q, new PageRequest(1, Limit(a), a.String("search", 200), a.String("sortBy", 30) ?? "createdAt", true), ct);
        var items = page.Items.Select(l => new
        {
            l.Id, l.Code, l.FullName, l.CompanyName, l.ProductLine, l.RequestType, l.SourceWebsite, l.Status, l.Score, l.Grade, l.Priority,
            l.OwnerUserId, l.OwnerName, l.CustomerId, l.LastActivityAt, l.RegisteredAt, l.CreatedAt
        }).ToList();
        return new AgentToolResult(new { total = page.Total, returned = items.Count, leads = items },
            $"{items.Count} of {page.Total} leads", page.Items.Select(Refs.Lead).ToList());
    }
}

/// <summary>get_lead → LeadService.GetAsync + score explanation + recent activities and open tasks.</summary>
public sealed class GetLeadTool : AgentToolBase
{
    private readonly LeadService _leads;
    private readonly ActivityService _activities;
    private readonly TaskService _tasks;
    public GetLeadTool(LeadService leads, ActivityService activities, TaskService tasks) { _leads = leads; _activities = activities; _tasks = tasks; }
    public override string Name => "get_lead";
    public override string Description =>
        "Full detail of one lead: contact data, needs, source/UTM, score with the explanation of every scoring criterion, allowed next statuses, " +
        "the 10 most recent activities and the open follow-up tasks.";
    protected override string SchemaJson => """{"type":"object","properties":{"leadId":{"type":"integer"}},"required":["leadId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.LeadsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var l = await _leads.GetAsync(a.RequiredLong("leadId"), ct);
        var acts = await _activities.ListAsync(new ActivityQuery("LEAD", l.Id, null), new PageRequest(1, 10, null, "activityAt", true), ct);
        var tasks = await _tasks.ListAsync(new TaskQuery(null, null, "LEAD", l.Id, null), new PageRequest(1, 20, null, "dueAt", false), ct);
        var openTasks = tasks.Items.Where(t => t.Status is "OPEN" or "IN_PROGRESS").ToList();
        var refs = new List<RecordRef> { Refs.Lead(l) };
        if (l.CustomerId is not null) refs.Add(new RecordRef("CUSTOMER", l.CustomerId.Value, null, l.CustomerName));
        refs.AddRange(openTasks.Select(t => new RecordRef("TASK", t.Id, null, t.Title)));
        return new AgentToolResult(new
        {
            lead = new
            {
                l.Id, l.Code, l.FullName, l.JobTitle, l.Phone, l.Email, l.CompanyName, l.TaxCode, l.Industry, l.CompanySize, l.EmployeeCount, l.Province,
                l.Website, l.ProductLine, l.ProductName, l.RequestType, l.SourceChannel, l.SourceWebsite, l.UtmSource, l.UtmMedium, l.UtmCampaign,
                l.Needs, l.Message, l.Budget, l.HasDecisionMaker, l.MarketingConsent, l.Status, l.AllowedNextStatuses, l.Score, l.Grade, l.Priority,
                l.ScoreReasons, l.ScoredAt, l.OwnerUserId, l.OwnerName, l.AssignedAt, l.CustomerId, l.CustomerName, l.ContactId,
                l.DuplicateOfLeadId, l.DuplicateOfLeadCode, l.ConvertedOpportunityId, l.UnqualifiedReason, l.LastActivityAt, l.RegisteredAt, l.CreatedAt
            },
            recentActivities = acts.Items.Select(x => new { x.Id, x.ActivityType, x.Subject, x.Content, x.Outcome, x.ActivityAt, x.UserName }),
            openTasks = openTasks.Select(t => new { t.Id, t.Title, t.TaskType, t.Priority, t.Status, t.DueAt, t.IsOverdue, t.AssigneeName })
        }, $"lead {l.Code} ({l.Status}, score {l.Score})", refs);
    }
}

/// <summary>find_stale_opportunities: open opportunities without activity for N days (same rule as the scheduler), caller's data scope.</summary>
public sealed class StaleOpportunitiesTool : AgentToolBase
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly AutomationOptions _automation;
    public StaleOpportunitiesTool(IDbConnectionFactory db, ICurrentUser user, AutomationOptions automation) { _db = db; _user = user; _automation = automation; }
    public override string Name => "find_stale_opportunities";
    public override string Description =>
        "Open opportunities (not WON/LOST) with no activity, update or creation for at least `inactiveDays` days (default: the CRM stale rule). " +
        "Ordered by days inactive, then value.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"inactiveDays":{"type":"integer","minimum":1,"maximum":365},"ownerUserId":{"type":"integer"},
     "limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.OpportunitiesView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var days = a.Int("inactiveDays", 1, 365) ?? Math.Max(1, _automation.StaleOpportunityDays);
        var (scope, p) = DataScopeFilter.For(_user, "o.OwnerUserId");
        p.Add("cutoff", DateTime.UtcNow.AddDays(-days));
        p.Add("owner", a.Long("ownerUserId"));
        p.Add("take", Limit(a));
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<StaleRow>(new CommandDefinition($@"
SELECT TOP (@take) o.Id, o.Code, o.Name, o.CustomerId, cu.Name AS CustomerName, o.Stage, o.EstimatedValue, o.Currency, o.Probability,
       o.ExpectedCloseDate, o.OwnerUserId, u.FullName AS OwnerName, COALESCE(o.LastActivityAt, o.UpdatedAt, o.CreatedAt) AS LastTouchedAt,
       DATEDIFF(DAY, COALESCE(o.LastActivityAt, o.UpdatedAt, o.CreatedAt), SYSUTCDATETIME()) AS DaysInactive
FROM crm.Opportunities o JOIN crm.Customers cu ON cu.Id = o.CustomerId LEFT JOIN sec.Users u ON u.Id = o.OwnerUserId
WHERE o.IsDeleted = 0 AND o.Stage NOT IN ('WON','LOST') AND COALESCE(o.LastActivityAt, o.UpdatedAt, o.CreatedAt) < @cutoff
  AND (@owner IS NULL OR o.OwnerUserId = @owner) AND {scope}
ORDER BY DaysInactive DESC, o.EstimatedValue DESC", p, cancellationToken: ct))).ToList();
        var refs = rows.SelectMany(r => new[] { new RecordRef("OPPORTUNITY", r.Id, r.Code, r.Name), Refs.Customer(r.CustomerId, "", r.CustomerName) }).ToList();
        return new AgentToolResult(new { inactiveDays = days, count = rows.Count, opportunities = rows }, $"{rows.Count} stale opportunities (≥{days} days)", refs);
    }

    private sealed record StaleRow(long Id, string Code, string Name, long CustomerId, string CustomerName, string Stage, decimal EstimatedValue, string Currency,
        byte Probability, DateTime? ExpectedCloseDate, long? OwnerUserId, string? OwnerName, DateTime LastTouchedAt, int DaysInactive);
}

/// <summary>get_opportunity → OpportunityService.GetAsync (stage history) + linked quotations.</summary>
public sealed class GetOpportunityTool : AgentToolBase
{
    private readonly OpportunityService _opps;
    private readonly ActivityService _activities;
    public GetOpportunityTool(OpportunityService opps, ActivityService activities) { _opps = opps; _activities = activities; }
    public override string Name => "get_opportunity";
    public override string Description => "Detail of one opportunity: stage, value, probability, expected close, needs, competitors, stage history and recent activities.";
    protected override string SchemaJson => """{"type":"object","properties":{"opportunityId":{"type":"integer"}},"required":["opportunityId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.OpportunitiesView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var o = await _opps.GetAsync(a.RequiredLong("opportunityId"), ct);
        var acts = await _activities.ListAsync(new ActivityQuery("OPPORTUNITY", o.Id, null), new PageRequest(1, 10, null, "activityAt", true), ct);
        return new AgentToolResult(new
        {
            opportunity = new
            {
                o.Id, o.Code, o.Name, o.CustomerId, o.CustomerName, o.ContactName, o.LeadId, o.ProductName, o.ProductLine, o.Stage, o.EstimatedValue,
                o.Currency, o.Probability, o.WeightedValue, o.ExpectedCloseDate, o.OwnerUserId, o.OwnerName, o.Needs, o.Competitors, o.WinLossReason,
                o.ClosedAt, o.LastActivityAt, o.CreatedAt, o.StageHistory
            },
            recentActivities = acts.Items.Select(x => new { x.Id, x.ActivityType, x.Subject, x.Outcome, x.ActivityAt, x.UserName })
        }, $"opportunity {o.Code} ({o.Stage})", new[] { Refs.Opp(o), Refs.Customer(o.CustomerId, "", o.CustomerName ?? "") });
    }
}

/// <summary>quotation_status → IQuotationService.ListAsync (caller's scope).</summary>
public sealed class QuotationStatusTool : AgentToolBase
{
    private readonly IQuotationService _quotations;
    public QuotationStatusTool(IQuotationService quotations) => _quotations = quotations;
    public override string Name => "quotation_status";
    public override string Description =>
        "List quotations with their status (DRAFT, PENDING_APPROVAL, APPROVED, REJECTED, SENT, ACCEPTED, DECLINED, EXPIRED, ...), totals, validity " +
        "and timestamps, filtered by status, customer, opportunity or text. Use it for 'which quotes are waiting for the customer' questions.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"status":{"type":"string"},"customerId":{"type":"integer"},"opportunityId":{"type":"integer"},
     "search":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.QuotationsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var page = await _quotations.ListAsync(new QuotationQuery(a.String("status", 30)?.ToUpperInvariant(), a.Long("customerId"), a.Long("opportunityId"), null, null),
            new PageRequest(1, Limit(a), a.String("search", 200), "createdat", true), ct);
        var items = page.Items.Select(q => new
        {
            q.Id, q.Code, q.Title, q.VersionNo, q.Status, q.CustomerId, q.CustomerName, q.OpportunityId, q.OpportunityName, q.Currency, q.TotalAmount,
            q.IssueDate, q.ValidUntil, q.SubmittedAt, q.ApprovedAt, q.SentAt, q.RespondedAt, q.OwnerName, q.Notes
        }).ToList();
        var refs = page.Items.Select(q => new RecordRef("QUOTATION", q.Id, q.Code, q.Title)).ToList();
        return new AgentToolResult(new { total = page.Total, returned = items.Count, quotations = items }, $"{items.Count} of {page.Total} quotations", refs);
    }
}

/// <summary>get_customer → CustomerService.GetAsync (360 view).</summary>
public sealed class GetCustomerTool : AgentToolBase
{
    private readonly CustomerService _customers;
    public GetCustomerTool(CustomerService customers) => _customers = customers;
    public override string Name => "get_customer";
    public override string Description => "Customer 360: company data, contacts, opportunities, contracts, leads, recent activities and pipeline/won/contract value.";
    protected override string SchemaJson => """{"type":"object","properties":{"customerId":{"type":"integer"}},"required":["customerId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Support, AgentTypes.Project, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.CustomersView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var c = await _customers.GetAsync(a.RequiredLong("customerId"), ct);
        var refs = new List<RecordRef> { Refs.Customer(c.Id, c.Code, c.Name) };
        refs.AddRange(c.Contacts.Select(x => new RecordRef("CONTACT", x.Id, null, x.FullName)));
        refs.AddRange(c.Opportunities.Select(Refs.Opp));
        refs.AddRange(c.Contracts.Select(x => new RecordRef("CONTRACT", x.Id, x.Code, x.Title)));
        refs.AddRange(c.Leads.Select(x => new RecordRef("LEAD", x.Id, x.Code, x.FullName)));
        return new AgentToolResult(new
        {
            customer = new { c.Id, c.Code, c.Name, c.TaxCode, c.Industry, c.CompanySize, c.EmployeeCount, c.Website, c.Province, c.Status, c.OwnerUserId, c.OwnerName },
            contacts = c.Contacts.Select(x => new { x.Id, x.FullName, x.Title, x.ContactRole, x.Phone, x.Email, x.IsPrimary, x.MarketingConsent }),
            opportunities = c.Opportunities.Select(o => new { o.Id, o.Code, o.Name, o.Stage, o.EstimatedValue, o.Probability, o.ExpectedCloseDate, o.LastActivityAt }),
            contracts = c.Contracts.Select(x => new { x.Id, x.Code, x.ContractNumber, x.Title, x.Status, x.TotalAmount, x.Currency, x.SignedAt, x.EndDate }),
            leads = c.Leads.Select(x => new { x.Id, x.Code, x.FullName, x.ProductLine, x.Status, x.Score, x.Grade, x.CreatedAt }),
            recentActivities = c.RecentActivities.Take(10).Select(x => new { x.Id, x.EntityType, x.ActivityType, x.Subject, x.ActivityAt, x.UserName }),
            c.OpenPipelineValue, c.WonValue, c.ContractValue
        }, $"customer {c.Code}", refs);
    }
}

/// <summary>list_tasks → TaskService.ListAsync (assignee/creator and data scope).</summary>
public sealed class ListTasksTool : AgentToolBase
{
    private readonly TaskService _tasks;
    public ListTasksTool(TaskService tasks) => _tasks = tasks;
    public override string Name => "list_tasks";
    public override string Description => "CRM follow-up tasks visible to the user (own tasks by default), optionally only overdue ones or those linked to a record.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"assignee":{"type":"string","description":"'me' (default) or a user id; 'any' for every visible task"},
     "status":{"type":"string","enum":["OPEN","IN_PROGRESS","DONE","CANCELLED"]},"overdueOnly":{"type":"boolean"},
     "entityType":{"type":"string","enum":["LEAD","CUSTOMER","CONTACT","OPPORTUNITY","QUOTATION","CONTRACT"]},"entityId":{"type":"integer"},
     "limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => AllAgents;
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.TasksView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var assignee = a.String("assignee", 20) ?? "me";
        if (assignee.Equals("any", StringComparison.OrdinalIgnoreCase)) assignee = "";
        var page = await _tasks.ListAsync(new TaskQuery(assignee, a.Code("status", CrmCodes.TaskStatuses), a.String("entityType", 30), a.Long("entityId"), a.Bool("overdueOnly")),
            new PageRequest(1, Limit(a), null, "dueAt", false), ct);
        var items = page.Items.Select(t => new { t.Id, t.Title, t.TaskType, t.EntityType, t.EntityId, t.Priority, t.Status, t.DueAt, t.IsOverdue, t.AssigneeName }).ToList();
        return new AgentToolResult(new { total = page.Total, returned = items.Count, tasks = items }, $"{items.Count} of {page.Total} tasks",
            page.Items.Select(t => new RecordRef("TASK", t.Id, null, t.Title)).ToList());
    }
}

/// <summary>
/// next_action_context: the facts the agent needs to suggest a next best action for a lead or opportunity (status rules, days since
/// last touch, open/overdue tasks, last activities, linked quotations). The suggestion itself is the model's reasoning over these facts.
/// </summary>
public sealed class NextActionContextTool : AgentToolBase
{
    private readonly LeadService _leads;
    private readonly OpportunityService _opps;
    private readonly ActivityService _activities;
    private readonly TaskService _tasks;
    private readonly IQuotationService _quotations;
    private readonly ICurrentUser _user;
    public NextActionContextTool(LeadService leads, OpportunityService opps, ActivityService activities, TaskService tasks, IQuotationService quotations, ICurrentUser user)
    { _leads = leads; _opps = opps; _activities = activities; _tasks = tasks; _quotations = quotations; _user = user; }
    public override string Name => "next_action_context";
    public override string Description =>
        "Facts for suggesting the next best action on a LEAD or OPPORTUNITY: current status/stage and allowed transitions, days since the last " +
        "touch, open and overdue tasks, the last activities with outcomes and (for opportunities) quotations. Base any suggestion only on these facts.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"entityType":{"type":"string","enum":["LEAD","OPPORTUNITY"]},"entityId":{"type":"integer"}},
     "required":["entityType","entityId"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.LeadsView, Permissions.OpportunitiesView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var type = a.RequiredCode("entityType", new[] { "LEAD", "OPPORTUNITY" });
        var id = a.RequiredLong("entityId");
        var now = DateTime.UtcNow;
        var refs = new List<RecordRef>();
        object subject;
        DateTime lastTouch;
        if (type == "LEAD")
        {
            var l = await _leads.GetAsync(id, ct);
            refs.Add(Refs.Lead(l));
            lastTouch = l.LastActivityAt ?? l.CreatedAt;
            subject = new { l.Id, l.Code, l.FullName, l.CompanyName, l.Status, allowedNextStatuses = l.AllowedNextStatuses, l.Score, l.Grade, l.Priority,
                l.RequestType, l.ProductLine, l.Needs, l.HasDecisionMaker, l.MarketingConsent, l.ConvertedOpportunityId, l.OwnerName };
        }
        else
        {
            var o = await _opps.GetAsync(id, ct);
            refs.Add(Refs.Opp(o));
            lastTouch = o.LastActivityAt ?? o.CreatedAt;
            var allowedStages = OpportunityStages.Pipeline.Select(p => p.Code).Where(s => s != o.Stage).ToArray();
            var quotes = _user.Has(Permissions.QuotationsView)
                ? (await _quotations.ListAsync(new QuotationQuery(null, null, o.Id, null, null), new PageRequest(1, 10), ct)).Items
                : new List<QuotationDto>();
            refs.AddRange(quotes.Select(q => new RecordRef("QUOTATION", q.Id, q.Code, q.Title)));
            subject = new { o.Id, o.Code, o.Name, o.CustomerName, o.Stage, o.Probability, o.EstimatedValue, o.Currency, o.ExpectedCloseDate,
                o.Needs, o.Competitors, o.OwnerName, otherStages = allowedStages,
                quotations = quotes.Select(q => new { q.Id, q.Code, q.Status, q.TotalAmount, q.ValidUntil, q.SentAt }) };
        }
        var acts = await _activities.ListAsync(new ActivityQuery(type, id, null), new PageRequest(1, 8, null, "activityAt", true), ct);
        var tasks = (await _tasks.ListAsync(new TaskQuery(null, null, type, id, null), new PageRequest(1, 20, null, "dueAt", false), ct)).Items
            .Where(t => t.Status is "OPEN" or "IN_PROGRESS").ToList();
        refs.AddRange(tasks.Select(t => new RecordRef("TASK", t.Id, null, t.Title)));
        return new AgentToolResult(new
        {
            entityType = type, subject, daysSinceLastTouch = (int)(now - lastTouch).TotalDays, lastTouchAt = lastTouch,
            openTasks = tasks.Select(t => new { t.Id, t.Title, t.DueAt, t.IsOverdue, t.Priority }),
            overdueTaskCount = tasks.Count(t => t.IsOverdue),
            lastActivities = acts.Items.Select(x => new { x.ActivityType, x.Subject, x.Outcome, x.ActivityAt, x.UserName })
        }, $"next-action facts for {type} {id}", refs);
    }
}
