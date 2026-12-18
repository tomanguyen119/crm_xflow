using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.CustomerSuccess;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Renewals;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>A risk factor computed by a CRM rule (never by the model). Severity HIGH / MEDIUM / INFO.</summary>
public sealed record RiskFactor(string Code, string Severity, string Detail, object? Value = null);

public static class RiskRules
{
    public const string High = "HIGH", Medium = "MEDIUM", Info = "INFO";

    /// <summary>HIGH when a HIGH factor exists or three or more MEDIUM ones; MEDIUM with at least one MEDIUM factor; otherwise LOW.</summary>
    public static string Level(IReadOnlyCollection<RiskFactor> f)
    {
        var medium = f.Count(x => x.Severity == Medium);
        if (f.Any(x => x.Severity == High) || medium >= 3) return High;
        return medium > 0 ? Medium : "LOW";
    }
}

/// <summary>
/// opportunity_win_forecast: deal risk and close forecast of one opportunity. Every factor is a fixed CRM rule over the opportunity, its
/// tasks, quotations and stage history; the historical win rates are counted over closed opportunities of the caller's data scope.
/// adjustedProbability = recorded probability − 15 points per HIGH factor − 5 per MEDIUM factor (min 0), so the model never estimates it.
/// </summary>
public sealed class OpportunityWinForecastTool : AgentToolBase
{
    private readonly OpportunityService _opps;
    private readonly TaskService _tasks;
    private readonly IQuotationService _quotations;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly AutomationOptions _automation;
    private readonly IClock _clock;

    public OpportunityWinForecastTool(OpportunityService opps, TaskService tasks, IQuotationService quotations, IDbConnectionFactory db, ICurrentUser user,
        AutomationOptions automation, IClock clock)
    { _opps = opps; _tasks = tasks; _quotations = quotations; _db = db; _user = user; _automation = automation; _clock = clock; }

    public override string Name => "opportunity_win_forecast";
    public override string Description =>
        "Deal risk and win forecast of one OPPORTUNITY computed by CRM rules: risk factors (inactivity, expected close date passed or missing, " +
        "overdue / missing next-step tasks, quotation expired / declined / missing in a late stage, stage regression, long time in stage, competitors), " +
        "risk level, recorded vs rule-adjusted probability, forecast category (COMMIT / BEST_CASE / PIPELINE / CLOSED) and historical win rates " +
        "(overall, same owner, same product line, last 365 days) with their sample sizes. Use it for 'will this deal close?' questions.";
    protected override string SchemaJson => """{"type":"object","properties":{"opportunityId":{"type":"integer"}},"required":["opportunityId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.OpportunitiesView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var o = await _opps.GetAsync(a.RequiredLong("opportunityId"), ct);
        var now = _clock.UtcNow;
        var today = VietnamTime.Today(now);
        var factors = new List<RiskFactor>();
        var refs = new List<RecordRef> { Refs.Opp(o), Refs.Customer(o.CustomerId, "", o.CustomerName ?? "") };
        var closed = OpportunityStages.IsClosed(o.Stage);

        var lastTouch = o.LastActivityAt ?? o.CreatedAt;
        var idleDays = (int)(now - lastTouch).TotalDays;
        var staleDays = Math.Max(1, _automation.StaleOpportunityDays);
        if (!closed && idleDays >= staleDays)
            factors.Add(new RiskFactor("NO_RECENT_ACTIVITY", idleDays >= staleDays * 2 ? RiskRules.High : RiskRules.Medium,
                $"No activity for {idleDays} days (stale rule: {staleDays} days).", idleDays));
        if (!closed && o.ExpectedCloseDate is null)
            factors.Add(new RiskFactor("NO_EXPECTED_CLOSE_DATE", RiskRules.Medium, "The opportunity has no expected close date."));
        else if (!closed && o.ExpectedCloseDate!.Value.Date < today)
            factors.Add(new RiskFactor("CLOSE_DATE_PASSED", RiskRules.High,
                $"Expected close date {o.ExpectedCloseDate:yyyy-MM-dd} passed {(int)(today - o.ExpectedCloseDate.Value.Date).TotalDays} days ago.",
                (int)(today - o.ExpectedCloseDate.Value.Date).TotalDays));

        var tasks = (await _tasks.ListAsync(new TaskQuery(null, null, "OPPORTUNITY", o.Id, null), new PageRequest(1, 50, null, "dueAt", false), ct)).Items
            .Where(t => t.Status is "OPEN" or "IN_PROGRESS").ToList();
        refs.AddRange(tasks.Select(t => new RecordRef("TASK", t.Id, null, t.Title)));
        var overdue = tasks.Count(t => t.IsOverdue);
        if (!closed && overdue > 0) factors.Add(new RiskFactor("OVERDUE_TASKS", RiskRules.Medium, $"{overdue} follow-up task(s) are overdue.", overdue));
        if (!closed && tasks.Count == 0) factors.Add(new RiskFactor("NO_NEXT_STEP", RiskRules.Medium, "No open follow-up task is planned."));

        var quotes = _user.Has(Permissions.QuotationsView)
            ? (await _quotations.ListAsync(new QuotationQuery(null, null, o.Id, null, null), new PageRequest(1, 20, null, "createdat", true), ct)).Items
            : new List<QuotationDto>();
        refs.AddRange(quotes.Select(q => new RecordRef("QUOTATION", q.Id, q.Code, q.Title)));
        var latest = quotes.FirstOrDefault();
        var lateStages = new[] { OpportunityStages.QuoteSent, OpportunityStages.Negotiation, OpportunityStages.AwaitingSignature };
        if (!closed && _user.Has(Permissions.QuotationsView))
        {
            if (latest is null && lateStages.Contains(o.Stage))
                factors.Add(new RiskFactor("NO_QUOTATION", RiskRules.Medium, $"Stage {o.Stage} but no quotation is linked to the opportunity."));
            else if (latest is not null && latest.Status is "DECLINED" or "REJECTED")
                factors.Add(new RiskFactor("QUOTATION_" + latest.Status, RiskRules.High, $"The latest quotation {latest.Code} is {latest.Status}."));
            else if (latest is not null && (latest.Status == "EXPIRED" || (latest.Status == "SENT" && latest.ValidUntil is not null && latest.ValidUntil.Value.Date < today)))
                factors.Add(new RiskFactor("QUOTATION_EXPIRED", RiskRules.Medium, $"The latest quotation {latest.Code} expired on {latest.ValidUntil:yyyy-MM-dd}."));
        }

        var order = OpportunityStages.Pipeline.Select((p, i) => (p.Code, i)).ToDictionary(x => x.Code, x => x.i);
        var history = (o.StageHistory ?? new List<StageHistoryDto>()).OrderBy(h => h.ChangedAt).ToList();
        var regressions = history.Count(h => h.FromStage is not null && order.TryGetValue(h.FromStage, out var f) && order.TryGetValue(h.ToStage, out var t)
                                             && h.ToStage != OpportunityStages.Lost && t < f);
        if (!closed && regressions > 0) factors.Add(new RiskFactor("STAGE_REGRESSION", RiskRules.Medium, $"Moved back to an earlier stage {regressions} time(s).", regressions));
        var enteredStage = history.LastOrDefault(h => h.ToStage == o.Stage)?.ChangedAt ?? o.CreatedAt;
        var daysInStage = (int)(now - enteredStage).TotalDays;
        if (!closed && daysInStage > 30) factors.Add(new RiskFactor("LONG_IN_STAGE", RiskRules.Medium, $"In stage {o.Stage} for {daysInStage} days.", daysInStage));
        if (!closed && !string.IsNullOrWhiteSpace(o.Competitors)) factors.Add(new RiskFactor("COMPETITORS", RiskRules.Info, $"Competitors recorded: {o.Competitors}"));

        // historical win rates (closed in the last 365 days, caller's data scope)
        var (scope, p) = DataScopeFilter.For(_user, "o.OwnerUserId");
        p.Add("since", now.AddDays(-365)); p.Add("owner", o.OwnerUserId); p.Add("line", o.ProductLine);
        await using var c = await _db.OpenAsync(ct);
        var wr = await c.QuerySingleAsync<WinRow>(new CommandDefinition($@"
SELECT COALESCE(SUM(CASE WHEN o.Stage='WON' THEN 1 ELSE 0 END),0) AS Won, COUNT(*) AS Closed,
       COALESCE(SUM(CASE WHEN o.Stage='WON' AND o.OwnerUserId=@owner THEN 1 ELSE 0 END),0) AS OwnerWon,
       COALESCE(SUM(CASE WHEN o.OwnerUserId=@owner THEN 1 ELSE 0 END),0) AS OwnerClosed,
       COALESCE(SUM(CASE WHEN o.Stage='WON' AND pr.ProductLine=@line THEN 1 ELSE 0 END),0) AS LineWon,
       COALESCE(SUM(CASE WHEN pr.ProductLine=@line THEN 1 ELSE 0 END),0) AS LineClosed
FROM crm.Opportunities o LEFT JOIN crm.Products pr ON pr.Id=o.ProductId
WHERE o.IsDeleted=0 AND o.Stage IN ('WON','LOST') AND o.ClosedAt >= @since AND {scope}", p, cancellationToken: ct));
        static object Rate(int won, int n) => new { won, closed = n, winRatePercent = n == 0 ? (decimal?)null : Math.Round(100m * won / n, 1) };

        var level = closed ? "CLOSED" : RiskRules.Level(factors);
        var adjusted = closed ? o.Probability
            : Math.Max(0, o.Probability - 15 * factors.Count(f => f.Severity == RiskRules.High) - 5 * factors.Count(f => f.Severity == RiskRules.Medium));
        var category = closed ? "CLOSED" : adjusted >= 70 && level != RiskRules.High ? "COMMIT" : adjusted >= 40 ? "BEST_CASE" : "PIPELINE";
        return new AgentToolResult(new
        {
            opportunity = new { o.Id, o.Code, o.Name, o.CustomerId, o.CustomerName, o.Stage, o.EstimatedValue, o.Currency, o.ExpectedCloseDate, o.OwnerName, o.ProductLine },
            recordedProbability = o.Probability, stageDefaultProbability = OpportunityStages.DefaultProbability(o.Stage),
            adjustedProbability = adjusted, adjustedWeightedValue = Math.Round(o.EstimatedValue * adjusted / 100m, 2), recordedWeightedValue = o.WeightedValue,
            riskLevel = level, forecastCategory = category, daysSinceLastActivity = idleDays, daysInCurrentStage = daysInStage,
            riskFactors = factors,
            openTasks = tasks.Select(t => new { t.Id, t.Title, t.DueAt, t.IsOverdue }),
            quotations = quotes.Select(q => new { q.Id, q.Code, q.Status, q.TotalAmount, q.ValidUntil }),
            historicalWinRate = new
            {
                period = "last 365 days", overall = Rate(wr.Won, wr.Closed), sameOwner = Rate(wr.OwnerWon, wr.OwnerClosed),
                sameProductLine = o.ProductLine is null ? null : Rate(wr.LineWon, wr.LineClosed)
            },
            rule = "adjustedProbability = recorded probability - 15 per HIGH factor - 5 per MEDIUM factor; COMMIT >= 70 without HIGH risk, BEST_CASE >= 40"
        }, $"forecast {o.Code}: {level}, {adjusted}%", refs);
    }

    private sealed record WinRow(int Won, int Closed, int OwnerWon, int OwnerClosed, int LineWon, int LineClosed);
}

/// <summary>pipeline_forecast: open pipeline by expected close month (weighted by probability) and won revenue by month, caller's data scope.</summary>
public sealed class PipelineForecastTool : AgentToolBase
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    public PipelineForecastTool(IDbConnectionFactory db, ICurrentUser user, IClock clock) { _db = db; _user = user; _clock = clock; }

    public override string Name => "pipeline_forecast";
    public override string Description =>
        "Sales forecast: open opportunities grouped by expected close month (Vietnam calendar) for the next `months` months with count, total value, " +
        "weighted value (value × probability) and commit value (probability ≥ 70), plus overdue (close date passed) and undated buckets, and the won " +
        "value per month for the previous `months` months for comparison. Totals per currency. Optional owner / product line filter.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"months":{"type":"integer","minimum":1,"maximum":12},"ownerUserId":{"type":"integer"},
     "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Management, AgentTypes.Sales };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.OpportunitiesView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var months = a.Int("months", 1, 12) ?? 6;
        var today = VietnamTime.Today(_clock);
        var firstOfMonth = new DateTime(today.Year, today.Month, 1);
        var (scope, p) = DataScopeFilter.For(_user, "o.OwnerUserId");
        p.Add("today", today); p.Add("monthStart", firstOfMonth); p.Add("horizon", firstOfMonth.AddMonths(months));
        p.Add("wonFrom", VietnamTime.StartOfDayUtc(firstOfMonth.AddMonths(-months)));
        p.Add("owner", a.Long("ownerUserId")); p.Add("line", a.Code("productLine", ProductLines.All));
        var filter = $"o.IsDeleted=0 AND {scope} AND (@owner IS NULL OR o.OwnerUserId=@owner) AND (@line IS NULL OR pr.ProductLine=@line)";
        await using var c = await _db.OpenAsync(ct);
        var open = (await c.QueryAsync<BucketRow>(new CommandDefinition($@"
SELECT CASE WHEN o.ExpectedCloseDate IS NULL THEN 'NO_DATE' WHEN o.ExpectedCloseDate < @today THEN 'OVERDUE'
            ELSE FORMAT(o.ExpectedCloseDate, 'yyyy-MM') END AS Bucket, o.Currency,
       COUNT(*) AS Count, SUM(o.EstimatedValue) AS TotalValue, SUM(o.EstimatedValue * o.Probability / 100.0) AS WeightedValue,
       SUM(CASE WHEN o.Probability >= 70 THEN o.EstimatedValue ELSE 0 END) AS CommitValue
FROM crm.Opportunities o LEFT JOIN crm.Products pr ON pr.Id=o.ProductId
WHERE {filter} AND o.Stage NOT IN ('WON','LOST') AND (o.ExpectedCloseDate IS NULL OR o.ExpectedCloseDate < @horizon)
GROUP BY CASE WHEN o.ExpectedCloseDate IS NULL THEN 'NO_DATE' WHEN o.ExpectedCloseDate < @today THEN 'OVERDUE'
            ELSE FORMAT(o.ExpectedCloseDate, 'yyyy-MM') END, o.Currency", p, cancellationToken: ct))).ToList();
        var won = (await c.QueryAsync<BucketRow>(new CommandDefinition($@"
SELECT FORMAT(DATEADD(HOUR, 7, o.ClosedAt), 'yyyy-MM') AS Bucket, o.Currency, COUNT(*) AS Count, SUM(o.EstimatedValue) AS TotalValue,
       SUM(o.EstimatedValue) AS WeightedValue, SUM(o.EstimatedValue) AS CommitValue
FROM crm.Opportunities o LEFT JOIN crm.Products pr ON pr.Id=o.ProductId
WHERE {filter} AND o.Stage='WON' AND o.ClosedAt >= @wonFrom
GROUP BY FORMAT(DATEADD(HOUR, 7, o.ClosedAt), 'yyyy-MM'), o.Currency", p, cancellationToken: ct))).ToList();

        object Round(BucketRow r) => new { month = r.Bucket, r.Currency, r.Count, totalValue = Math.Round(r.TotalValue, 2), weightedValue = Math.Round(r.WeightedValue, 2), commitValue = Math.Round(r.CommitValue, 2) };
        var byMonth = open.Where(r => r.Bucket is not ("OVERDUE" or "NO_DATE")).OrderBy(r => r.Bucket).Select(Round).ToList();
        var totals = open.GroupBy(r => r.Currency).Select(g => new
        {
            currency = g.Key, count = g.Sum(r => r.Count), totalValue = Math.Round(g.Sum(r => r.TotalValue), 2),
            weightedValue = Math.Round(g.Sum(r => r.WeightedValue), 2), commitValue = Math.Round(g.Sum(r => r.CommitValue), 2)
        }).ToList();
        return new AgentToolResult(new
        {
            horizon = new { from = firstOfMonth, toExclusive = firstOfMonth.AddMonths(months), months },
            forecastByMonth = byMonth,
            overdue = open.Where(r => r.Bucket == "OVERDUE").Select(Round),
            withoutCloseDate = open.Where(r => r.Bucket == "NO_DATE").Select(Round),
            totals,
            wonByMonth = won.OrderBy(r => r.Bucket).Select(r => new { month = r.Bucket, r.Currency, r.Count, wonValue = Math.Round(r.TotalValue, 2) }),
            rule = "weightedValue = sum(estimated value × probability / 100); commitValue = value of opportunities with probability >= 70"
        }, $"pipeline forecast {months} months: {open.Sum(r => r.Count)} open opportunities", Array.Empty<RecordRef>());
    }

    private sealed record BucketRow(string Bucket, string Currency, int Count, decimal TotalValue, decimal WeightedValue, decimal CommitValue);
}

/// <summary>renewal_pipeline → IRenewalService.ExpiringAsync + ListAsync (renewal data scope of the caller).</summary>
public sealed class RenewalPipelineTool : AgentToolBase
{
    private readonly IRenewalService _renewals;
    public RenewalPipelineTool(IRenewalService renewals) => _renewals = renewals;
    public override string Name => "renewal_pipeline";
    public override string Description =>
        "Services (licence maintenance, warranty, hosting, support terms) expiring within `windowDays` (default 90; optionally already expired) with " +
        "days remaining, renewal price and the renewal case status, plus the open renewal cases (OPEN / CONTACTED / QUOTED) with last customer " +
        "response, next follow-up and quotation. Use it for 'which contracts are due for renewal' questions.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"windowDays":{"type":"integer","minimum":1,"maximum":365},"includeExpired":{"type":"boolean"},
     "customerId":{"type":"integer"},"ownerUserId":{"type":"integer"},
     "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},
     "limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Management, AgentTypes.Support };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { RenewalPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var window = a.Int("windowDays", 1, 365) ?? 90;
        var line = a.Code("productLine", ProductLines.All);
        var owner = a.Long("ownerUserId");
        var customer = a.Long("customerId");
        var take = Limit(a);
        var terms = await _renewals.ExpiringAsync(new ExpiringTermQuery(window, null, owner, line, null, a.Bool("includeExpired") ?? false, customer),
            new PageRequest(1, take), ct);
        var cases = await _renewals.ListAsync(new RenewalCaseQuery(null, null, owner, line, null, customer, null, ActiveOnly: true),
            new PageRequest(1, take, null, null, false), ct);
        var refs = new List<RecordRef>();
        refs.AddRange(terms.Items.Select(t => new RecordRef("CONTRACT", t.ContractId, t.ContractCode, t.ContractTitle)));
        refs.AddRange(terms.Items.Select(t => Refs.Customer(t.CustomerId, "", t.CustomerName)));
        refs.AddRange(cases.Items.Select(x => new RecordRef("RENEWAL_CASE", x.Id, x.Code, x.TermName)));
        refs.AddRange(cases.Items.Where(x => x.QuotationId is not null).Select(x => new RecordRef("QUOTATION", x.QuotationId!.Value, x.QuotationCode, null)));
        return new AgentToolResult(new
        {
            windowDays = window,
            expiringTotal = terms.Total,
            expiring = terms.Items.Select(t => new
            {
                termId = t.Id, t.TermType, t.Name, t.ContractId, t.ContractCode, t.CustomerId, t.CustomerName, t.ProductName, t.ProductLine, t.EndDate,
                t.DaysRemaining, t.RenewalPrice, t.Currency, t.BillingCycle, t.CaseId, t.CaseCode, t.CaseStatus, t.CaseOwnerName
            }),
            openCasesTotal = cases.Total,
            openCases = cases.Items.Select(x => new
            {
                x.Id, x.Code, x.CaseType, x.Status, x.CustomerId, x.CustomerName, x.ContractCode, x.TermName, x.TermEndDate, x.DaysRemaining, x.OwnerName,
                x.LastContactAt, x.LastResponse, x.NextFollowUpDate, x.QuotationId, x.QuotationCode, x.QuotationStatus, x.QuotationTotal, x.Currency
            })
        }, $"{terms.Items.Count} of {terms.Total} expiring services, {cases.Items.Count} of {cases.Total} open renewal cases", refs);
    }
}

/// <summary>customers_at_risk → CustomerHealthService.ListAsync (AT_RISK / CRITICAL customers, owner data scope).</summary>
public sealed class CustomersAtRiskTool : AgentToolBase
{
    private readonly CustomerHealthService _health;
    public CustomersAtRiskTool(CustomerHealthService health) => _health = health;
    public override string Name => "customers_at_risk";
    public override string Description =>
        "Customers whose health band is AT_RISK or CRITICAL (churn / non-renewal risk), worst score first, with the main scoring factors and metrics " +
        "(overdue debt, SLA-breached tickets, CSAT, late projects, days since last contact, services expiring soon). Set expiringServicesOnly to keep " +
        "only customers with services expiring soon (renewal risk).";
    protected override string SchemaJson => """
    {"type":"object","properties":{"band":{"type":"string","enum":["AT_RISK","CRITICAL"]},"ownerUserId":{"type":"integer"},
     "expiringServicesOnly":{"type":"boolean"},"limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Management, AgentTypes.Sales, AgentTypes.Support };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { CustomerSuccessPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var band = a.Code("band", new[] { "AT_RISK", "CRITICAL" });
        var take = Limit(a);
        var page = await _health.ListAsync(new HealthListQuery(band, a.Long("ownerUserId"), band is null ? true : null),
            new PageRequest(1, a.Bool("expiringServicesOnly") == true ? 200 : take, null, "score", false), ct);
        var rows = page.Items.Where(h => a.Bool("expiringServicesOnly") != true || h.ExpiringServices > 0).OrderBy(h => h.Score).Take(take).ToList();
        return new AgentToolResult(new
        {
            totalAtRisk = page.Total, returned = rows.Count,
            customers = rows.Select(h => new
            {
                customerId = h.CustomerId, h.CustomerCode, h.CustomerName, h.OwnerName, h.Score, h.Band, h.PreviousBand, h.BandChangedAt,
                topFactors = h.Factors.Where(f => f.Penalty > 0).Take(3).Select(f => new { f.Code, pointsDeducted = f.Penalty, f.Value }),
                h.OverdueAmount, h.SlaBreachedTickets, h.CsatAverage, lateOrAmberProjects = h.LateProjects, h.DaysSinceLastContact, h.ExpiringServices
            })
        }, $"{rows.Count} customers at risk", rows.Select(h => Refs.Customer(h.CustomerId, h.CustomerCode, h.CustomerName)).ToList());
    }
}

/// <summary>product_recommendations: catalogue products/modules of a product line and installed-base upsell suggestions of a customer.</summary>
public sealed class ProductRecommendationsTool : AgentToolBase
{
    private readonly IProductCatalogService _catalog;
    private readonly UpsellService _upsell;
    private readonly ICurrentUser _user;
    private readonly LeadService _leads;
    public ProductRecommendationsTool(IProductCatalogService catalog, UpsellService upsell, ICurrentUser user, LeadService leads)
    { _catalog = catalog; _upsell = upsell; _user = user; _leads = leads; }

    public override string Name => "product_recommendations";
    public override string Description =>
        "Facts for recommending products: the active catalogue products of a product line (description, target segment, features, licence model, " +
        "modules) and, for a customer, the upsell suggestions computed from its installed base (modules of products it uses that it does not own yet, " +
        "licences near their user limit). With leadId the lead's product line and needs are used. Recommend only products returned here.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},
     "customerId":{"type":"integer"},"leadId":{"type":"integer"}},"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { Permissions.ProductsView };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var line = a.Code("productLine", ProductLines.All);
        var customerId = a.Long("customerId");
        var refs = new List<RecordRef>();
        object? lead = null;
        if (a.Long("leadId") is { } leadId)
        {
            if (!_user.Has(Permissions.LeadsView)) throw new ForbiddenException("Reading a lead requires leads.view.");
            var l = await _leads.GetAsync(leadId, ct);
            refs.Add(Refs.Lead(l));
            line ??= l.ProductLine;
            customerId ??= l.CustomerId;
            lead = new { l.Id, l.Code, l.CompanyName, l.Industry, l.CompanySize, l.EmployeeCount, l.ProductLine, l.ProductName, l.Needs, l.Budget };
        }
        if (line is null && customerId is null) throw new ToolArgumentException("Provide productLine, customerId or leadId.");
        var products = new List<object>();
        if (line is not null)
        {
            var page = await _catalog.ListProductsAsync(new ProductQuery(line, true), new PageRequest(1, 20), ct);
            foreach (var p in page.Items)
            {
                var full = await _catalog.GetProductAsync(p.Id, ct);
                products.Add(new
                {
                    full.Id, full.Code, full.Name, full.ProductLine, full.Category, full.Description, full.Version, full.TargetSegment, full.Features,
                    full.LicenseModel, full.DeploymentPolicy, modules = full.Modules?.Where(m => m.IsActive).Select(m => new { m.Id, m.Code, m.Name, m.Description })
                });
                refs.Add(new RecordRef("PRODUCT", full.Id, full.Code, full.Name));
            }
        }
        object? upsell = null;
        if (customerId is not null)
        {
            if (_user.Has(CustomerSuccessPermissions.View))
            {
                var s = await _upsell.ListAsync(new UpsellQuery(null, null, customerId), new PageRequest(1, 30), ct);
                upsell = s.Items.Select(x => new { x.Kind, x.ProductId, x.ProductCode, x.ProductName, x.ProductLine, x.ModuleId, x.ModuleName, x.Quantity, x.Unit, x.ActiveUsers, x.UsagePercent });
                if (s.Items.Count > 0) refs.Add(Refs.Customer(customerId.Value, s.Items[0].CustomerCode, s.Items[0].CustomerName));
            }
            else upsell = new { available = false, reason = "Upsell suggestions require customer_success.view." };
        }
        return new AgentToolResult(new { productLine = line, lead, products, upsellSuggestions = upsell },
            $"{products.Count} catalogue products{(customerId is null ? "" : ", upsell for customer " + customerId)}", refs);
    }
}
