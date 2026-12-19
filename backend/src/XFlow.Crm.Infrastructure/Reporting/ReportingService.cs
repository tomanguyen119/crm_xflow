using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;

namespace XFlow.Crm.Infrastructure.Reporting;

public interface IReportingService
{
    Task<ExecutiveDashboard> GetExecutiveAsync(ReportFilter filter, CancellationToken ct = default);
    Task<SalesDashboard> GetSalesAsync(ReportFilter filter, CancellationToken ct = default);
    Task<MarketingDashboard> GetMarketingAsync(ReportFilter filter, CancellationToken ct = default);
    Task<ReportTable> GetReportAsync(string name, ReportFilter filter, CancellationToken ct = default);
    /// <summary>Records behind a dashboard figure (<see cref="DashboardDrillKinds"/>), same filters and data scope as the dashboard.</summary>
    Task<ReportTable> DrillAsync(string kind, IReadOnlyDictionary<string, string?> args, ReportFilter filter, CancellationToken ct = default);
    /// <summary>A dashboard (executive / sales / marketing) as KPI tiles + sections, for the Excel / PDF export.</summary>
    Task<ReportBook> GetDashboardBookAsync(string dashboard, ReportFilter filter, CancellationToken ct = default);
}

/// <summary>
/// Read-only dashboards and reports computed from live CRM/sales/marketing data. Every query applies the caller's
/// data scope (<see cref="DataScopeFilter"/>) on the owner column of the entity, so SALES_STAFF only see their own numbers.
/// Each dashboard is one database round-trip (multi-result batch).
/// Definitions: signed revenue = contracts SIGNED/IN_PROGRESS/COMPLETED by SignedAt; collected = CONFIRMED (or REFUNDED) payments net of their confirmed refunds, by PaidAt;
/// a productLine filter keeps contracts/quotations that contain at least one item of that line.
/// </summary>
public sealed partial class ReportingService : IReportingService
{
    private const string SignedStatuses = "('SIGNED','IN_PROGRESS','COMPLETED')";
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly ILogger<ReportingService> _log;
    private readonly IAnalyticsReportService _analytics;

    public ReportingService(IDbConnectionFactory db, ICurrentUser user, IClock clock, ILogger<ReportingService> log, IAnalyticsReportService analytics)
    {
        _db = db; _user = user; _clock = clock; _log = log; _analytics = analytics;
    }

    // ------------------------------------------------------------------ helpers
    private sealed class Sql
    {
        private readonly ICurrentUser _user;
        public Sql(ICurrentUser user, ReportFilter f, DateTime from, DateTime to, DateTime today)
        {
            _user = user;
            P = DataScopeFilter.For(user, "x").Params;
            P.AddDynamicParams(new { from, to, today, owner = f.OwnerUserId, pl = f.ProductLine });
        }
        public DynamicParameters P { get; }
        public string Scope(string col) => DataScopeFilter.For(_user, col).Sql;

        public string Leads(string a = "l") =>
            $"{a}.IsDeleted = 0 AND {Scope($"{a}.OwnerUserId")} AND (@owner IS NULL OR {a}.OwnerUserId = @owner) AND (@pl IS NULL OR {a}.ProductLine = @pl)";
        public string Opps(string a = "o") =>
            $"{a}.IsDeleted = 0 AND {Scope($"{a}.OwnerUserId")} AND (@owner IS NULL OR {a}.OwnerUserId = @owner) " +
            $"AND (@pl IS NULL OR EXISTS (SELECT 1 FROM crm.Products px WHERE px.Id = {a}.ProductId AND px.ProductLine = @pl))";
        public string Contracts(string a = "c", bool productLine = true) =>
            $"{a}.IsDeleted = 0 AND {Scope($"{a}.OwnerUserId")} AND (@owner IS NULL OR {a}.OwnerUserId = @owner)" +
            (productLine ? $" AND (@pl IS NULL OR EXISTS (SELECT 1 FROM sales.ContractItems cix JOIN crm.Products px ON px.Id = cix.ProductId WHERE cix.ContractId = {a}.Id AND px.ProductLine = @pl))" : "");
        /// <summary>Customers of the product line: an opportunity on a product of the line or a contract with an item of the line.</summary>
        public string CustomerLine(string a = "cu") =>
            $"(@pl IS NULL OR EXISTS (SELECT 1 FROM crm.Opportunities ox JOIN crm.Products px ON px.Id = ox.ProductId WHERE ox.CustomerId = {a}.Id AND ox.IsDeleted = 0 AND px.ProductLine = @pl) " +
            $"OR EXISTS (SELECT 1 FROM sales.Contracts cx JOIN sales.ContractItems cix ON cix.ContractId = cx.Id JOIN crm.Products px ON px.Id = cix.ProductId WHERE cx.CustomerId = {a}.Id AND cx.IsDeleted = 0 AND px.ProductLine = @pl))";
        /// <summary>Receivable rows (alias r of sales.vReceivables) of contracts with an item of the product line.</summary>
        public string ReceivableLine(string a = "r") =>
            $"(@pl IS NULL OR EXISTS (SELECT 1 FROM sales.ContractItems cix JOIN crm.Products px ON px.Id = cix.ProductId WHERE cix.ContractId = {a}.ContractId AND px.ProductLine = @pl))";
        /// <summary>Renewable service terms (alias st) of the product line: the term's product, else an item of its contract.</summary>
        public string TermLine(string a = "st") =>
            $"(@pl IS NULL OR EXISTS (SELECT 1 FROM crm.Products px WHERE px.Id = {a}.ProductId AND px.ProductLine = @pl) " +
            $"OR ({a}.ProductId IS NULL AND EXISTS (SELECT 1 FROM sales.ContractItems cix JOIN crm.Products px ON px.Id = cix.ProductId WHERE cix.ContractId = {a}.ContractId AND px.ProductLine = @pl)))";
        public string Quotations(string a = "q") =>
            $"{a}.IsDeleted = 0 AND {Scope($"{a}.OwnerUserId")} AND (@owner IS NULL OR {a}.OwnerUserId = @owner) " +
            $"AND (@pl IS NULL OR EXISTS (SELECT 1 FROM sales.QuotationItems qix JOIN crm.Products px ON px.Id = qix.ProductId WHERE qix.QuotationId = {a}.Id AND px.ProductLine = @pl))";
    }

    private (Sql Q, PeriodDto Period) Prepare(ReportFilter f)
    {
        f.Validate();
        if (_user.DataScope == DataScope.Customer) throw new ForbiddenException("Customer accounts cannot access internal reports.");
        var now = _clock.UtcNow;
        var (from, to) = f.Period(now);
        return (new Sql(_user, f, from, to, VietnamTime.Today(now)), new PeriodDto(from, to));
    }

    /// <summary>ACTIVE renewable service term (alias st) ending within 90 days from today (Vietnam calendar day).</summary>
    private const string RenewalTermWindow = "st.Status = 'ACTIVE' AND st.EndDate >= @today AND st.EndDate <= DATEADD(DAY, 90, @today)";
    /// <summary>Project filters of the dashboards (alias p): owner = project manager, product line of the project.</summary>
    private const string ProjectFilter = "(@owner IS NULL OR p.ProjectManagerId = @owner) AND (@pl IS NULL OR p.ProductLine = @pl)";
    /// <summary>Ticket filters of the dashboards (alias t): owner = assignee, product line of the ticket.</summary>
    private const string TicketFilter = "(@owner IS NULL OR t.AssigneeUserId = @owner) AND (@pl IS NULL OR t.ProductLine = @pl)";

    private const string LeadConverted = "(l.ConvertedOpportunityId IS NOT NULL OR l.Status = 'CONVERTED')";

    // ------------------------------------------------------------------ executive
    public async Task<ExecutiveDashboard> GetExecutiveAsync(ReportFilter f, CancellationToken ct = default)
    {
        var (q, period) = Prepare(f);
        var withReceivables = _user.Has(Permissions.ReceivablesView);
        var sql = $@"
SELECT COUNT(*) AS Total,
       ISNULL(SUM(CASE WHEN l.CreatedAt >= @from AND l.CreatedAt < @to THEN 1 ELSE 0 END), 0) AS NewInPeriod,
       ISNULL(SUM(CASE WHEN l.Status = 'QUALIFIED' THEN 1 ELSE 0 END), 0) AS Qualified,
       ISNULL(SUM(CASE WHEN l.Grade = 'HOT' AND l.Status NOT IN ('CONVERTED','DUPLICATE','UNQUALIFIED') THEN 1 ELSE 0 END), 0) AS Hot
FROM crm.Leads l WHERE {q.Leads()};

SELECT COUNT(*) AS Total, ISNULL(SUM(CASE WHEN cu.Status = 'ACTIVE' THEN 1 ELSE 0 END), 0) AS Active
FROM crm.Customers cu WHERE cu.IsDeleted = 0 AND {q.Scope("cu.OwnerUserId")} AND (@owner IS NULL OR cu.OwnerUserId = @owner) AND {q.CustomerLine()};

SELECT COUNT(*) AS OpenCount, ISNULL(SUM(o.EstimatedValue), 0) AS PipelineValue,
       ISNULL(CAST(SUM(o.EstimatedValue * o.Probability) / 100 AS DECIMAL(18,2)), 0) AS WeightedValue
FROM crm.Opportunities o WHERE {q.Opps()} AND o.Stage NOT IN ('WON','LOST');

SELECT (SELECT COUNT(*) FROM sales.Contracts c WHERE {q.Contracts()} AND c.Status IN {SignedStatuses} AND c.SignedAt >= @from AND c.SignedAt < @to) AS SignedContracts,
       (SELECT ISNULL(SUM(c.TotalAmount), 0) FROM sales.Contracts c WHERE {q.Contracts()} AND c.Status IN {SignedStatuses} AND c.SignedAt >= @from AND c.SignedAt < @to) AS SignedRevenue,
       (SELECT ISNULL(SUM(p.Amount - p.RefundedAmount), 0) FROM sales.Payments p JOIN sales.Contracts c ON c.Id = p.ContractId
         WHERE {q.Contracts()} AND p.IsDeleted = 0 AND p.Status IN ('CONFIRMED','REFUNDED') AND p.PaidAt >= @from AND p.PaidAt < @to) AS CollectedRevenue;

SELECT COUNT(*) AS Count, ISNULL(SUM(q.TotalAmount), 0) AS Amount FROM sales.Quotations q WHERE {q.Quotations()} AND q.Status = 'SENT';

SELECT COUNT(*) AS Count, ISNULL(SUM(c.TotalAmount), 0) AS Amount FROM sales.Contracts c WHERE {q.Contracts()} AND c.Status = 'PENDING_SIGNATURE';

SELECT ISNULL(SUM(CASE WHEN t.Status IN ('OPEN','IN_PROGRESS') THEN 1 ELSE 0 END), 0) AS [Open],
       ISNULL(SUM(CASE WHEN t.Status IN ('OPEN','IN_PROGRESS') AND t.DueAt < SYSUTCDATETIME() THEN 1 ELSE 0 END), 0) AS Overdue
FROM crm.Tasks t WHERE t.IsDeleted = 0 AND {q.Scope("t.AssigneeUserId")} AND (@owner IS NULL OR t.AssigneeUserId = @owner);

SELECT COUNT(DISTINCT st.ContractId) AS Contracts, COUNT(*) AS Terms
FROM sales.ServiceTerms st JOIN sales.Contracts c ON c.Id = st.ContractId
WHERE {q.Contracts(productLine: false)} AND c.Status IN {SignedStatuses} AND {RenewalTermWindow} AND {q.TermLine()};
" + (withReceivables ? $@"
SELECT ISNULL(SUM(r.RemainingAmount), 0) AS Outstanding,
       ISNULL(SUM(CASE WHEN r.IsOverdue = 1 THEN r.RemainingAmount ELSE 0 END), 0) AS Overdue,
       ISNULL(SUM(CASE WHEN r.IsOverdue = 1 THEN 1 ELSE 0 END), 0) AS OverdueInstallments
FROM sales.vReceivables r WHERE r.Status IN ('PENDING','PARTIAL') AND {q.Scope("r.OwnerUserId")} AND (@owner IS NULL OR r.OwnerUserId = @owner) AND {q.ReceivableLine()};" : "");

        await using var conn = await _db.OpenAsync(ct);
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition(sql, q.P, cancellationToken: ct));
        var leads = await grid.ReadSingleAsync<LeadKpis>();
        var customers = await grid.ReadSingleAsync<CustomerKpis>();
        var opps = await grid.ReadSingleAsync<OpportunityKpis>();
        var revenue = await grid.ReadSingleAsync<RevenueKpis>();
        var quotes = await grid.ReadSingleAsync<CountAmount>();
        var awaitingSign = await grid.ReadSingleAsync<CountAmount>();
        var tasks = await grid.ReadSingleAsync<TaskKpis>();
        var renewals = await grid.ReadSingleAsync<(int Contracts, int Terms)>();
        var receivables = withReceivables ? await grid.ReadSingleAsync<ReceivableKpis>() : null;
        grid.Dispose();   // free the connection's reader before the delivery queries
        var delivery = await DeliveryKpisAsync(conn, f, ct);
        _log.LogDebug("Executive dashboard computed for user {UserId}", _user.UserId);
        return new ExecutiveDashboard(period, leads, customers, opps, revenue, receivables, quotes, awaitingSign, tasks, renewals.Contracts, renewals.Terms, delivery);
    }

    /// <summary>
    /// Projects in progress / late and open tickets, with the same definitions and visibility as the project and support dashboards
    /// (<see cref="DeliveryFilters"/>; projects: ALL scope or PM/member; tickets: ALL scope or own assignments). Null without the module permission.
    /// </summary>
    private async Task<DeliveryKpis?> DeliveryKpisAsync(Microsoft.Data.SqlClient.SqlConnection conn, ReportFilter f, CancellationToken ct)
    {
        var seeProjects = _user.Has(ProjectPermissions.View);
        var seeTickets = _user.Has(SupportPermissions.TicketsView);
        if (!seeProjects && !seeTickets) return null;
        var k = new DeliveryKpis();
        if (seeProjects)
        {
            var (scope, p) = ProjectService.StaffAccessFilter(_user, "p");
            p.AddDynamicParams(new { owner = f.OwnerUserId, pl = f.ProductLine });
            var r = await conn.QuerySingleAsync<(int InProgress, int Late)>(new CommandDefinition($@"
SELECT ISNULL(SUM(CASE WHEN {DeliveryFilters.ProjectActive} THEN 1 ELSE 0 END),0), ISNULL(SUM(p.IsLate),0)
FROM (SELECT p.Status, CASE WHEN {DeliveryFilters.ProjectLate} THEN 1 ELSE 0 END AS IsLate FROM prj.Projects p WHERE p.IsDeleted=0 AND {scope} AND {ProjectFilter}) p", p, cancellationToken: ct));
            k.ProjectsInProgress = r.InProgress; k.LateProjects = r.Late;
        }
        if (seeTickets)
            k.OpenTickets = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                $"SELECT COUNT(*) FROM sup.Tickets t WHERE t.IsDeleted=0 AND t.Status<>'CLOSED' AND (@all=1 OR t.AssigneeUserId=@uid) AND {TicketFilter}",
                new { all = _user.DataScope == DataScope.All ? 1 : 0, uid = _user.UserId ?? -1, owner = f.OwnerUserId, pl = f.ProductLine }, cancellationToken: ct));
        return k;
    }

    // ------------------------------------------------------------------ sales
    private static string OwnerRevenueSql(Sql q, bool withPipeline) => $@"
WITH s AS (SELECT c.OwnerUserId, COUNT(*) AS Cnt, SUM(c.TotalAmount) AS Amt FROM sales.Contracts c
           WHERE {q.Contracts()} AND c.Status IN {SignedStatuses} AND c.SignedAt >= @from AND c.SignedAt < @to GROUP BY c.OwnerUserId),
     k AS (SELECT c.OwnerUserId, SUM(p.Amount - p.RefundedAmount) AS Amt FROM sales.Payments p JOIN sales.Contracts c ON c.Id = p.ContractId
           WHERE {q.Contracts()} AND p.IsDeleted = 0 AND p.Status IN ('CONFIRMED','REFUNDED') AND p.PaidAt >= @from AND p.PaidAt < @to GROUP BY c.OwnerUserId),
     o AS (SELECT o.OwnerUserId, COUNT(*) AS Cnt, SUM(o.EstimatedValue) AS Amt FROM crm.Opportunities o
           WHERE {q.Opps()} AND o.Stage NOT IN ('WON','LOST') AND {(withPipeline ? "1=1" : "1=0")} GROUP BY o.OwnerUserId),
     owners AS (SELECT OwnerUserId FROM s UNION SELECT OwnerUserId FROM k UNION SELECT OwnerUserId FROM o)
SELECT w.OwnerUserId, u.FullName AS OwnerName, ISNULL(s.Cnt, 0) AS ContractCount, ISNULL(s.Amt, 0) AS SignedAmount,
       ISNULL(k.Amt, 0) AS CollectedAmount, ISNULL(o.Cnt, 0) AS OpenOpportunities, ISNULL(o.Amt, 0) AS PipelineValue
FROM owners w
LEFT JOIN s ON ISNULL(s.OwnerUserId, -1) = ISNULL(w.OwnerUserId, -1)
LEFT JOIN k ON ISNULL(k.OwnerUserId, -1) = ISNULL(w.OwnerUserId, -1)
LEFT JOIN o ON ISNULL(o.OwnerUserId, -1) = ISNULL(w.OwnerUserId, -1)
LEFT JOIN sec.Users u ON u.Id = w.OwnerUserId
ORDER BY ISNULL(s.Amt, 0) DESC, ISNULL(k.Amt, 0) DESC, u.FullName;";

    private static string ProductRevenueSql(Sql q) => $@"
SELECT pr.Id AS ProductId, pr.Code AS ProductCode, pr.Name AS ProductName, pr.ProductLine,
       COUNT(DISTINCT c.Id) AS ContractCount, SUM(ci.Quantity) AS Quantity, SUM(ci.LineTotal) AS Amount
FROM sales.ContractItems ci
JOIN sales.Contracts c ON c.Id = ci.ContractId
LEFT JOIN crm.Products pr ON pr.Id = ci.ProductId
WHERE {q.Contracts(productLine: false)} AND c.Status IN {SignedStatuses} AND c.SignedAt >= @from AND c.SignedAt < @to
  AND ci.ParentItemId IS NULL AND (@pl IS NULL OR pr.ProductLine = @pl)
GROUP BY pr.Id, pr.Code, pr.Name, pr.ProductLine
ORDER BY SUM(ci.LineTotal) DESC;";

    private static string MonthRevenueSql(Sql q) => $@"
WITH s AS (SELECT DATEFROMPARTS(YEAR(c.SignedAt), MONTH(c.SignedAt), 1) AS M, COUNT(*) AS Cnt, SUM(c.TotalAmount) AS Amt
           FROM sales.Contracts c WHERE {q.Contracts()} AND c.Status IN {SignedStatuses} AND c.SignedAt >= @from AND c.SignedAt < @to
           GROUP BY DATEFROMPARTS(YEAR(c.SignedAt), MONTH(c.SignedAt), 1)),
     k AS (SELECT DATEFROMPARTS(YEAR(p.PaidAt), MONTH(p.PaidAt), 1) AS M, SUM(p.Amount - p.RefundedAmount) AS Amt
           FROM sales.Payments p JOIN sales.Contracts c ON c.Id = p.ContractId
           WHERE {q.Contracts()} AND p.IsDeleted = 0 AND p.Status IN ('CONFIRMED','REFUNDED') AND p.PaidAt >= @from AND p.PaidAt < @to
           GROUP BY DATEFROMPARTS(YEAR(p.PaidAt), MONTH(p.PaidAt), 1))
SELECT CAST(COALESCE(s.M, k.M) AS DATETIME2) AS MonthStart, ISNULL(s.Cnt, 0) AS ContractCount, ISNULL(s.Amt, 0) AS SignedAmount, ISNULL(k.Amt, 0) AS CollectedAmount
FROM s FULL OUTER JOIN k ON k.M = s.M
ORDER BY COALESCE(s.M, k.M);";

    private static string SourceSql(Sql q) => $@"
SELECT l.SourceChannel, l.SourceWebsite, COUNT(*) AS Leads,
       SUM(CASE WHEN l.Status = 'QUALIFIED' OR {LeadConverted} THEN 1 ELSE 0 END) AS Qualified,
       SUM(CASE WHEN {LeadConverted} THEN 1 ELSE 0 END) AS Converted,
       SUM(CASE WHEN w.WonCnt > 0 THEN 1 ELSE 0 END) AS WonLeads,
       ISNULL(SUM(w.WonVal), 0) AS WonValue
FROM crm.Leads l
OUTER APPLY (SELECT COUNT(*) AS WonCnt, SUM(o.EstimatedValue) AS WonVal FROM crm.Opportunities o
             WHERE o.LeadId = l.Id AND o.IsDeleted = 0 AND o.Stage = 'WON') w
WHERE {q.Leads()} AND l.CreatedAt >= @from AND l.CreatedAt < @to
GROUP BY l.SourceChannel, l.SourceWebsite
ORDER BY COUNT(*) DESC;";

    public async Task<SalesDashboard> GetSalesAsync(ReportFilter f, CancellationToken ct = default)
    {
        var (q, period) = Prepare(f);
        var sql = OwnerRevenueSql(q, withPipeline: false) + ProductRevenueSql(q) + MonthRevenueSql(q) + $@"
SELECT (SELECT COUNT(*) FROM crm.Leads l WHERE {q.Leads()} AND l.CreatedAt >= @from AND l.CreatedAt < @to) AS LeadsCreated,
       (SELECT COUNT(*) FROM crm.Leads l WHERE {q.Leads()} AND l.CreatedAt >= @from AND l.CreatedAt < @to AND {LeadConverted}) AS LeadsConverted,
       (SELECT COUNT(*) FROM crm.Opportunities o WHERE {q.Opps()} AND o.CreatedAt >= @from AND o.CreatedAt < @to) AS OpportunitiesCreated,
       (SELECT COUNT(*) FROM crm.Opportunities o WHERE {q.Opps()} AND o.CreatedAt >= @from AND o.CreatedAt < @to AND o.Stage = 'WON') AS OpportunitiesWon;

SELECT ISNULL(SUM(CASE WHEN o.Stage = 'WON' THEN 1 ELSE 0 END), 0) AS WonCount,
       ISNULL(SUM(CASE WHEN o.Stage = 'WON' THEN o.EstimatedValue ELSE 0 END), 0) AS WonValue,
       ISNULL(SUM(CASE WHEN o.Stage = 'LOST' THEN 1 ELSE 0 END), 0) AS LostCount,
       ISNULL(SUM(CASE WHEN o.Stage = 'LOST' THEN o.EstimatedValue ELSE 0 END), 0) AS LostValue
FROM crm.Opportunities o WHERE {q.Opps()} AND o.Stage IN ('WON','LOST') AND o.ClosedAt >= @from AND o.ClosedAt < @to;

SELECT o.Stage, COUNT(*) AS Count, SUM(o.EstimatedValue) AS Value, CAST(SUM(o.EstimatedValue * o.Probability) / 100 AS DECIMAL(18,2)) AS WeightedValue
FROM crm.Opportunities o WHERE {q.Opps()} AND o.Stage NOT IN ('WON','LOST') GROUP BY o.Stage;

SELECT q.Status, COUNT(*) AS Count, SUM(q.TotalAmount) AS Amount
FROM sales.Quotations q WHERE {q.Quotations()} AND q.IssueDate >= CAST(@from AS DATE) AND q.IssueDate < @to GROUP BY q.Status ORDER BY q.Status;
" + SourceSql(q);

        await using var conn = await _db.OpenAsync(ct);
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition(sql, q.P, cancellationToken: ct));
        var byOwner = (await grid.ReadAsync<OwnerRevenueRow>()).ToList();
        var byProduct = (await grid.ReadAsync<ProductRevenueRow>()).ToList();
        var byMonth = (await grid.ReadAsync<MonthRevenueRow>()).ToList();
        var funnel = await grid.ReadSingleAsync<FunnelDto>();
        var winLoss = await grid.ReadSingleAsync<WinLossDto>();
        var stages = (await grid.ReadAsync<StageRow>()).ToDictionary(s => s.Stage);
        var pipeline = OpportunityStages.Pipeline.Where(p => !OpportunityStages.IsClosed(p.Code))
            .Select(p => stages.TryGetValue(p.Code, out var s) ? s : new StageRow { Stage = p.Code }).ToList();
        var quotations = (await grid.ReadAsync<StatusCountRow>()).ToList();
        var sources = (await grid.ReadAsync<SourceRow>()).ToList();
        return new SalesDashboard(period, byOwner, byProduct, byMonth, funnel, winLoss, pipeline, quotations, sources);
    }

    // ------------------------------------------------------------------ marketing
    public async Task<MarketingDashboard> GetMarketingAsync(ReportFilter f, CancellationToken ct = default)
    {
        var (q, period) = Prepare(f);
        // message delivery logs have no owner: only users with an organisation-wide scope see them
        var withDelivery = _user.DataScope == DataScope.All;
        var leadWhere = $"{q.Leads()} AND l.CreatedAt >= @from AND l.CreatedAt < @to";
        var sql = $"SELECT COUNT(*) FROM crm.Leads l WHERE {leadWhere};" + SourceSql(q) + $@"
SELECT l.SourceWebsite AS [Key], COUNT(*) AS Leads, SUM(CASE WHEN {LeadConverted} THEN 1 ELSE 0 END) AS Converted
FROM crm.Leads l WHERE {leadWhere} GROUP BY l.SourceWebsite ORDER BY COUNT(*) DESC;

SELECT l.UtmSource, l.UtmMedium, l.UtmCampaign, COUNT(*) AS Leads, SUM(CASE WHEN {LeadConverted} THEN 1 ELSE 0 END) AS Converted
FROM crm.Leads l WHERE {leadWhere} AND (l.UtmSource IS NOT NULL OR l.UtmMedium IS NOT NULL OR l.UtmCampaign IS NOT NULL)
GROUP BY l.UtmSource, l.UtmMedium, l.UtmCampaign ORDER BY COUNT(*) DESC;

SELECT l.RequestType AS [Key], COUNT(*) AS Leads, SUM(CASE WHEN {LeadConverted} THEN 1 ELSE 0 END) AS Converted
FROM crm.Leads l WHERE {leadWhere} GROUP BY l.RequestType ORDER BY COUNT(*) DESC;

SELECT l.ProductLine AS [Key], COUNT(*) AS Leads, SUM(CASE WHEN {LeadConverted} THEN 1 ELSE 0 END) AS Converted
FROM crm.Leads l WHERE {leadWhere} GROUP BY l.ProductLine ORDER BY COUNT(*) DESC;
" + (withDelivery ? @"
SELECT m.Channel, m.Status, COUNT(*) AS Count, ISNULL(SUM(m.Cost), 0) AS Cost
FROM mkt.MessageDeliveryLogs m WHERE m.CreatedAt >= @from AND m.CreatedAt < @to
GROUP BY m.Channel, m.Status ORDER BY m.Channel, m.Status;" : "");

        await using var conn = await _db.OpenAsync(ct);
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition(sql, q.P, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var bySource = (await grid.ReadAsync<SourceRow>()).ToList();
        var byWebsite = (await grid.ReadAsync<KeyCountRow>()).ToList();
        var byUtm = (await grid.ReadAsync<UtmRow>()).ToList();
        var byRequestType = (await grid.ReadAsync<KeyCountRow>()).ToList();
        var byProductLine = (await grid.ReadAsync<KeyCountRow>()).ToList();
        var delivery = withDelivery ? (await grid.ReadAsync<DeliveryRow>()).ToList() : null;
        // CPL / cost per won deal / e-mail open and click rates, same definitions as the marketing report
        var efficiency = await _analytics.GetMarketingEfficiencyAsync(f, ct);
        return new MarketingDashboard(period, total, bySource, byWebsite, byUtm, byRequestType, byProductLine, delivery, efficiency);
    }

    // ------------------------------------------------------------------ tabular reports
    public async Task<ReportTable> GetReportAsync(string name, ReportFilter f, CancellationToken ct = default)
    {
        if (!ReportNames.All.Contains(name))
            throw new NotFoundException("Report", name);
        var (q, period) = Prepare(f);
        await using var conn = await _db.OpenAsync(ct);
        CommandDefinition Cmd(string sql) => new(sql, q.P, cancellationToken: ct);

        switch (name)
        {
            case ReportNames.SalesByOwner:
            {
                var rows = (await conn.QueryAsync<OwnerRevenueRow>(Cmd(OwnerRevenueSql(q, withPipeline: true)))).ToList();
                return Table(name, "Doanh số theo nhân viên", period, new[]
                {
                    new ReportColumn("ownerName", "Nhân viên"), new ReportColumn("contractCount", "Số HĐ ký", "number"),
                    new ReportColumn("signedAmount", "Doanh số ký", "money"), new ReportColumn("collectedAmount", "Đã thu", "money"),
                    new ReportColumn("openOpportunities", "Cơ hội đang mở", "number"), new ReportColumn("pipelineValue", "Giá trị pipeline", "money"),
                }, rows.Select(r => Row(("ownerName", r.OwnerName ?? "(Chưa phân công)"), ("contractCount", r.ContractCount), ("signedAmount", r.SignedAmount),
                    ("collectedAmount", r.CollectedAmount), ("openOpportunities", r.OpenOpportunities), ("pipelineValue", r.PipelineValue))),
                    Row(("contractCount", rows.Sum(r => r.ContractCount)), ("signedAmount", rows.Sum(r => r.SignedAmount)), ("collectedAmount", rows.Sum(r => r.CollectedAmount)),
                        ("openOpportunities", rows.Sum(r => r.OpenOpportunities)), ("pipelineValue", rows.Sum(r => r.PipelineValue))));
            }
            case ReportNames.SalesByProduct:
            {
                var rows = (await conn.QueryAsync<ProductRevenueRow>(Cmd(ProductRevenueSql(q)))).ToList();
                return Table(name, "Doanh số theo sản phẩm", period, new[]
                {
                    new ReportColumn("productCode", "Mã SP"), new ReportColumn("productName", "Sản phẩm"), new ReportColumn("productLine", "Dòng SP"),
                    new ReportColumn("contractCount", "Số HĐ", "number"), new ReportColumn("quantity", "Số lượng", "number"), new ReportColumn("amount", "Doanh số", "money"),
                }, rows.Select(r => Row(("productCode", r.ProductCode), ("productName", r.ProductName ?? "(Hạng mục không gắn sản phẩm)"), ("productLine", r.ProductLine),
                    ("contractCount", r.ContractCount), ("quantity", r.Quantity), ("amount", r.Amount))),
                    Row(("amount", rows.Sum(r => r.Amount))));
            }
            case ReportNames.RevenueByMonth:
            {
                var rows = (await conn.QueryAsync<MonthRevenueRow>(Cmd(MonthRevenueSql(q)))).ToList();
                return Table(name, "Doanh thu theo tháng", period, new[]
                {
                    new ReportColumn("month", "Tháng"), new ReportColumn("contractCount", "Số HĐ ký", "number"),
                    new ReportColumn("signedAmount", "Doanh số ký", "money"), new ReportColumn("collectedAmount", "Đã thu", "money"),
                }, rows.Select(r => Row(("month", r.Month), ("contractCount", r.ContractCount), ("signedAmount", r.SignedAmount), ("collectedAmount", r.CollectedAmount))),
                    Row(("contractCount", rows.Sum(r => r.ContractCount)), ("signedAmount", rows.Sum(r => r.SignedAmount)), ("collectedAmount", rows.Sum(r => r.CollectedAmount))));
            }
            case ReportNames.LeadsBySource:
            {
                var rows = (await conn.QueryAsync<SourceRow>(Cmd(SourceSql(q)))).ToList();
                return Table(name, "Lead theo nguồn", period, new[]
                {
                    new ReportColumn("sourceChannel", "Kênh"), new ReportColumn("sourceWebsite", "Website"), new ReportColumn("leads", "Số lead", "number"),
                    new ReportColumn("qualified", "Đạt chuẩn", "number"), new ReportColumn("converted", "Chuyển đổi", "number"),
                    new ReportColumn("conversionRate", "Tỷ lệ chuyển đổi (%)", "percent"), new ReportColumn("wonLeads", "Lead thắng", "number"),
                    new ReportColumn("wonValue", "Giá trị thắng", "money"),
                }, rows.Select(r => Row(("sourceChannel", r.SourceChannel), ("sourceWebsite", r.SourceWebsite), ("leads", r.Leads), ("qualified", r.Qualified),
                    ("converted", r.Converted), ("conversionRate", r.ConversionRate), ("wonLeads", r.WonLeads), ("wonValue", r.WonValue))),
                    Row(("leads", rows.Sum(r => r.Leads)), ("converted", rows.Sum(r => r.Converted)), ("wonValue", rows.Sum(r => r.WonValue))));
            }
            case ReportNames.Receivables:
            {
                var periodFilter = f.From is not null || f.To is not null ? " AND r.DueDate >= CAST(@from AS DATE) AND r.DueDate < @to" : "";
                var rows = (await conn.QueryAsync<ReceivableRow>(Cmd($@"
SELECT r.ContractCode, r.ContractTitle, r.CustomerName, r.InstallmentNo, r.InstallmentName, r.Amount, r.PaidAmount, r.RemainingAmount,
       CAST(r.DueDate AS DATETIME2) AS DueDate, CAST(r.IsOverdue AS BIT) AS IsOverdue, r.Status, u.FullName AS OwnerName,
       CASE WHEN r.IsOverdue = 1 THEN DATEDIFF(DAY, r.DueDate, @today) ELSE 0 END AS DaysOverdue
FROM sales.vReceivables r
LEFT JOIN sec.Users u ON u.Id = r.OwnerUserId
WHERE r.Status IN ('PENDING','PARTIAL') AND {q.Scope("r.OwnerUserId")} AND (@owner IS NULL OR r.OwnerUserId = @owner)
  AND (@pl IS NULL OR EXISTS (SELECT 1 FROM sales.ContractItems cix JOIN crm.Products px ON px.Id = cix.ProductId WHERE cix.ContractId = r.ContractId AND px.ProductLine = @pl)){periodFilter}
ORDER BY r.IsOverdue DESC, r.DueDate, r.ContractCode, r.InstallmentNo;"))).ToList();
                return Table(name, "Công nợ phải thu", period, new[]
                {
                    new ReportColumn("contractCode", "Hợp đồng"), new ReportColumn("contractTitle", "Tên hợp đồng"), new ReportColumn("customerName", "Khách hàng"),
                    new ReportColumn("installmentNo", "Đợt", "number"), new ReportColumn("installmentName", "Nội dung"), new ReportColumn("amount", "Phải thu", "money"),
                    new ReportColumn("paidAmount", "Đã thu", "money"), new ReportColumn("remainingAmount", "Còn lại", "money"), new ReportColumn("dueDate", "Hạn thanh toán", "date"),
                    new ReportColumn("daysOverdue", "Số ngày quá hạn", "number"), new ReportColumn("status", "Trạng thái"), new ReportColumn("ownerName", "Phụ trách"),
                }, rows.Select(r => Row(("contractCode", r.ContractCode), ("contractTitle", r.ContractTitle), ("customerName", r.CustomerName), ("installmentNo", r.InstallmentNo),
                    ("installmentName", r.InstallmentName), ("amount", r.Amount), ("paidAmount", r.PaidAmount), ("remainingAmount", r.RemainingAmount),
                    ("dueDate", r.DueDate), ("daysOverdue", r.DaysOverdue), ("status", r.IsOverdue ? "OVERDUE" : r.Status), ("ownerName", r.OwnerName))),
                    Row(("amount", rows.Sum(r => r.Amount)), ("paidAmount", rows.Sum(r => r.PaidAmount)), ("remainingAmount", rows.Sum(r => r.RemainingAmount)),
                        ("overdueAmount", rows.Where(r => r.IsOverdue).Sum(r => r.RemainingAmount))));
            }
            case ReportNames.Pipeline:
            {
                var periodFilter = f.From is not null || f.To is not null ? " AND o.ExpectedCloseDate >= CAST(@from AS DATE) AND o.ExpectedCloseDate < @to" : "";
                var rows = (await conn.QueryAsync<PipelineRow>(Cmd($@"
SELECT o.Code, o.Name, cu.Name AS CustomerName, u.FullName AS OwnerName, pr.Name AS ProductName, o.Stage, o.EstimatedValue,
       CAST(o.Probability AS INT) AS Probability, CAST(o.EstimatedValue * o.Probability / 100 AS DECIMAL(18,2)) AS WeightedValue,
       CAST(o.ExpectedCloseDate AS DATETIME2) AS ExpectedCloseDate, o.LastActivityAt
FROM crm.Opportunities o
JOIN crm.Customers cu ON cu.Id = o.CustomerId
LEFT JOIN sec.Users u ON u.Id = o.OwnerUserId
LEFT JOIN crm.Products pr ON pr.Id = o.ProductId
WHERE {q.Opps()} AND o.Stage NOT IN ('WON','LOST'){periodFilter}
ORDER BY o.EstimatedValue DESC, o.Id;"))).ToList();
                return Table(name, "Pipeline cơ hội đang mở", period, new[]
                {
                    new ReportColumn("code", "Mã"), new ReportColumn("name", "Cơ hội"), new ReportColumn("customerName", "Khách hàng"), new ReportColumn("ownerName", "Phụ trách"),
                    new ReportColumn("productName", "Sản phẩm"), new ReportColumn("stage", "Giai đoạn"), new ReportColumn("estimatedValue", "Giá trị", "money"),
                    new ReportColumn("probability", "Xác suất (%)", "number"), new ReportColumn("weightedValue", "Giá trị gia quyền", "money"),
                    new ReportColumn("expectedCloseDate", "Dự kiến chốt", "date"),
                }, rows.Select(r => Row(("code", r.Code), ("name", r.Name), ("customerName", r.CustomerName), ("ownerName", r.OwnerName), ("productName", r.ProductName),
                    ("stage", r.Stage), ("estimatedValue", r.EstimatedValue), ("probability", r.Probability), ("weightedValue", r.WeightedValue),
                    ("expectedCloseDate", r.ExpectedCloseDate))),
                    Row(("estimatedValue", rows.Sum(r => r.EstimatedValue)), ("weightedValue", rows.Sum(r => r.WeightedValue)), ("count", rows.Count)));
            }
            default: throw new NotFoundException("Report", name);
        }
    }

    private static IDictionary<string, object?> Row(params (string Key, object? Value)[] cells)
    {
        var d = new Dictionary<string, object?>(cells.Length);
        foreach (var (k, v) in cells) d[k] = v;
        return d;
    }

    private static ReportTable Table(string name, string title, PeriodDto period, IReadOnlyList<ReportColumn> columns,
        IEnumerable<IDictionary<string, object?>> rows, IDictionary<string, object?> totals) =>
        new(name, title, period.From, period.To, columns, rows.ToList(), totals);
}
