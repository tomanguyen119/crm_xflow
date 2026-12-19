using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Reporting;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

internal static class PeriodArgs
{
    public const string Schema = """
      "from":{"type":"string","description":"yyyy-MM-dd; default: first day of the current month"},
      "to":{"type":"string","description":"yyyy-MM-dd inclusive; default: today"}
    """;

    public static ReportFilter Filter(ToolArgs a, string? productLine = null) => new(a.Date("from"), a.Date("to"), a.Long("ownerUserId"), productLine);
}

/// <summary>lead_source_stats → ReportingService.GetMarketingAsync (caller's data scope).</summary>
public sealed class LeadSourceStatsTool : AgentToolBase
{
    private readonly IReportingService _reports;
    public LeadSourceStatsTool(IReportingService reports) => _reports = reports;
    public override string Name => "lead_source_stats";
    public override string Description =>
        "Lead source effectiveness for a period: leads, qualified, converted, won leads and won value per source channel/website, plus counts " +
        "by website, UTM campaign, request type and product line. Rates are percentages computed by the CRM.";
    protected override string SchemaJson => "{\"type\":\"object\",\"properties\":{" + PeriodArgs.Schema + """
      ,"productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},"ownerUserId":{"type":"integer"}},
      "additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Marketing, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.DashboardView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var m = await _reports.GetMarketingAsync(PeriodArgs.Filter(a, a.Code("productLine", ProductLines.All)), ct);
        return new AgentToolResult(new
        {
            period = m.Period, totalLeads = m.TotalLeads, bySource = m.BySource, byWebsite = m.ByWebsite, byUtmCampaign = m.ByUtmCampaign,
            byRequestType = m.ByRequestType, byProductLine = m.ByProductLine
        }, $"{m.TotalLeads} leads in period", Array.Empty<RecordRef>());
    }
}

/// <summary>message_delivery_stats → marketing dashboard delivery block (organisation-wide scope only, as in the UI).</summary>
public sealed class MessageDeliveryStatsTool : AgentToolBase
{
    private readonly IReportingService _reports;
    public MessageDeliveryStatsTool(IReportingService reports) => _reports = reports;
    public override string Name => "message_delivery_stats";
    public override string Description =>
        "Outbound email/Zalo/SMS delivery counts and cost per channel and status (QUEUED, SENT, DELIVERED, FAILED, BLOCKED, ...) for a period. " +
        "Only users with organisation-wide data scope can see these numbers; otherwise the result says they are not available.";
    protected override string SchemaJson => "{\"type\":\"object\",\"properties\":{" + PeriodArgs.Schema + "},\"additionalProperties\":false}";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Marketing, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.DashboardView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var m = await _reports.GetMarketingAsync(new ReportFilter(a.Date("from"), a.Date("to")), ct);
        if (m.MessageDelivery is null)
            return new AgentToolResult(new { period = m.Period, available = false, reason = "Message delivery statistics are only available to users with organisation-wide data scope." },
                "delivery stats not available for this user", Array.Empty<RecordRef>());
        var byChannel = m.MessageDelivery.GroupBy(r => r.Channel).Select(g => new { channel = g.Key, total = g.Sum(r => r.Count), cost = g.Sum(r => r.Cost),
            byStatus = g.Select(r => new { r.Status, r.Count, r.Cost }) });
        return new AgentToolResult(new { period = m.Period, available = true, channels = byChannel }, $"{m.MessageDelivery.Sum(r => r.Count)} messages", Array.Empty<RecordRef>());
    }
}

/// <summary>lead_segment_stats: counts of a lead segment by grade and status, via LeadService (scoped totals).</summary>
public sealed class LeadSegmentStatsTool : AgentToolBase
{
    private readonly LeadService _leads;
    public LeadSegmentStatsTool(LeadService leads) => _leads = leads;
    public override string Name => "lead_segment_stats";
    public override string Description =>
        "Size of a lead segment (product line, source website, request type, creation period) broken down by grade (HOT/WARM/COLD) and by status.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},
      "sourceWebsite":{"type":"string"},
      "requestType":{"type":"string","enum":["LEAD","DEMO","CONTACT","PRICING","TRIAL","SUPPORT","MANUAL","DISCOVERY","IMPORT"]},
      "createdFrom":{"type":"string"},"createdTo":{"type":"string"}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Marketing, AgentTypes.Sales, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.LeadsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var line = a.Code("productLine", ProductLines.All);
        var site = a.String("sourceWebsite", 200);
        var req = a.Code("requestType", CrmCodes.RequestTypes);
        var from = a.Date("createdFrom");
        var to = a.Date("createdTo");
        async Task<int> Count(string? status, string? grade) =>
            (await _leads.ListAsync(new LeadQuery(status, grade, null, site, line, req, from, to), new PageRequest(1, 1), ct)).Total;
        var total = await Count(null, null);
        var byGrade = new Dictionary<string, int>();
        foreach (var g in CrmCodes.Grades) byGrade[g] = await Count(null, g);
        var byStatus = new Dictionary<string, int>();
        foreach (var s in LeadStatuses.All) byStatus[s] = await Count(s, null);
        return new AgentToolResult(new { segment = new { productLine = line, sourceWebsite = site, requestType = req, createdFrom = from, createdTo = to },
            total, byGrade, byStatus }, $"segment of {total} leads", Array.Empty<RecordRef>());
    }
}

/// <summary>list_message_templates: active templates the agent may base a message draft on (no customer data).</summary>
public sealed class ListMessageTemplatesTool : AgentToolBase
{
    private readonly IDbConnectionFactory _db;
    public ListMessageTemplatesTool(IDbConnectionFactory db) => _db = db;
    public override string Name => "list_message_templates";
    public override string Description =>
        "Active email/Zalo message templates (code, channel, purpose, language, name, subject, body with {{placeholders}}; designed emails give their plain-text version). A message draft must use " +
        "one of these templates; Zalo templates need an approved provider template.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"channel":{"type":"string","enum":["EMAIL","ZALO"]},"language":{"type":"string","enum":["vi","en"]}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing, AgentTypes.Support };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.ActivitiesManage };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var channel = a.Code("channel", new[] { Channels.Email, Channels.Zalo });
        var lang = a.String("language", 5);
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<TemplateRow>(new CommandDefinition(@"
SELECT TOP 100 Id, Code, Channel, Purpose, Language, Name, Subject, LEFT(COALESCE(TextBody, Body), 1500) AS Body,
       CAST(CASE WHEN ProviderTemplateId IS NULL THEN 0 ELSE 1 END AS BIT) AS HasProviderTemplate
FROM mkt.MessageTemplates WHERE IsDeleted = 0 AND IsActive = 1 AND Channel IN ('EMAIL','ZALO')
  AND (@channel IS NULL OR Channel = @channel) AND (@lang IS NULL OR Language = @lang) ORDER BY Channel, Code, Language",
            new { channel, lang }, cancellationToken: ct))).ToList();
        // Keep the result inside the agent's tool-result budget so it stays valid JSON: shorten bodies first, then list fewer templates.
        var bodyChars = 1500;
        var shown = rows;
        while (JsonDefaults.Serialize(shown).Length > ResultBudgetChars && bodyChars > 200)
        {
            bodyChars /= 2;
            shown = rows.Select(r => r.Body.Length > bodyChars ? r with { Body = r.Body[..bodyChars] + "…" } : r).ToList();
        }
        while (shown.Count > 1 && JsonDefaults.Serialize(shown).Length > ResultBudgetChars) shown = shown.Take(shown.Count * 3 / 4).ToList();
        var shortened = bodyChars < 1500 || shown.Count < rows.Count;
        return new AgentToolResult(new
            {
                count = rows.Count, shown = shown.Count, templates = shown,
                note = shortened ? "Bodies shortened / list cut to fit; call again with channel and language to see full bodies." : null,
            }, $"{rows.Count} templates",
            shown.Select(r => new RecordRef("MESSAGE_TEMPLATE", r.Id, r.Code, r.Name)).ToList());
    }

    /// <summary>Below the agent's default tool-result limit (24,000 characters) with room for the envelope.</summary>
    private const int ResultBudgetChars = 20_000;

    private sealed record TemplateRow(long Id, string Code, string Channel, string Purpose, string Language, string Name, string? Subject, string Body, bool HasProviderTemplate);
}

/// <summary>executive_kpis → ReportingService.GetExecutiveAsync.</summary>
public sealed class ExecutiveKpisTool : AgentToolBase
{
    private readonly IReportingService _reports;
    public ExecutiveKpisTool(IReportingService reports) => _reports = reports;
    public override string Name => "executive_kpis";
    public override string Description =>
        "Executive KPIs for a period from the reporting module: leads (total/new/qualified/hot), customers, open pipeline and weighted value, " +
        "signed and collected revenue, receivables (if permitted), quotations awaiting response, contracts awaiting signature, open/overdue tasks, " +
        "maintenance contracts expiring in 90 days.";
    protected override string SchemaJson => "{\"type\":\"object\",\"properties\":{" + PeriodArgs.Schema + ",\"ownerUserId\":{\"type\":\"integer\"}},\"additionalProperties\":false}";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Management, AgentTypes.Sales };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.DashboardView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var d = await _reports.GetExecutiveAsync(PeriodArgs.Filter(a), ct);
        return new AgentToolResult(d, $"executive KPIs {d.Period.From:yyyy-MM-dd}..{d.Period.To:yyyy-MM-dd}", Array.Empty<RecordRef>());
    }
}

/// <summary>sales_performance → ReportingService.GetSalesAsync.</summary>
public sealed class SalesPerformanceTool : AgentToolBase
{
    private readonly IReportingService _reports;
    public SalesPerformanceTool(IReportingService reports) => _reports = reports;
    public override string Name => "sales_performance";
    public override string Description =>
        "Sales dashboard for a period: revenue by owner, by product and by month, lead→opportunity→won funnel, win/loss, pipeline by stage, " +
        "quotations by status and lead source effectiveness.";
    protected override string SchemaJson => "{\"type\":\"object\",\"properties\":{" + PeriodArgs.Schema + """
      ,"productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},"ownerUserId":{"type":"integer"}},
      "additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Management, AgentTypes.Sales };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.DashboardView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var d = await _reports.GetSalesAsync(PeriodArgs.Filter(a, a.Code("productLine", ProductLines.All)), ct);
        return new AgentToolResult(d, $"sales dashboard {d.Period.From:yyyy-MM-dd}..{d.Period.To:yyyy-MM-dd}", Array.Empty<RecordRef>());
    }
}

/// <summary>run_report → ReportingService.GetReportAsync (receivables additionally needs receivables.view, as the API).</summary>
public sealed class RunReportTool : AgentToolBase
{
    private readonly IReportingService _reports;
    private readonly ICurrentUser _user;
    public RunReportTool(IReportingService reports, ICurrentUser user) { _reports = reports; _user = user; }
    public override string Name => "run_report";
    public override string Description =>
        "Tabular report: sales-by-owner, sales-by-product, revenue-by-month, leads-by-source, receivables, pipeline. Returns columns, rows (max 100) and totals.";
    protected override string SchemaJson => "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\",\"enum\":[\"sales-by-owner\",\"sales-by-product\",\"revenue-by-month\",\"leads-by-source\",\"receivables\",\"pipeline\"]}," +
        PeriodArgs.Schema + """
      ,"productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]}},"required":["name"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.DashboardView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var name = a.RequiredString("name", 40).ToLowerInvariant();
        if (!ReportNames.All.Contains(name)) throw new ToolArgumentException($"Unknown report '{name}'.");
        if (name == ReportNames.Receivables && !_user.Has(Permissions.ReceivablesView)) throw new ForbiddenException("The receivables report requires receivables.view.");
        var t = await _reports.GetReportAsync(name, PeriodArgs.Filter(a, a.Code("productLine", ProductLines.All)), ct);
        return new AgentToolResult(new { t.Name, t.Title, t.From, t.To, t.Columns, totalRows = t.Rows.Count, rows = t.Rows.Take(100), t.Totals },
            $"report {t.Name}: {t.Rows.Count} rows", Array.Empty<RecordRef>());
    }
}
