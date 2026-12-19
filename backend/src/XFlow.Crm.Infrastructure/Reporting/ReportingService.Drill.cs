using System.Globalization;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>Drill-down kinds of the executive / sales / marketing dashboards (GET /api/v1/dashboard/drill?kind=...).</summary>
public static class DashboardDrillKinds
{
    public const string Leads = "leads", Customers = "customers", Opportunities = "opportunities", Contracts = "contracts", Payments = "payments",
        Quotations = "quotations", Receivables = "receivables", Tasks = "tasks", RenewalTerms = "renewal-terms", Projects = "projects",
        Tickets = "tickets", Messages = "messages";
    public static readonly string[] All = { Leads, Customers, Opportunities, Contracts, Payments, Quotations, Receivables, Tasks, RenewalTerms, Projects, Tickets, Messages };
}

/// <summary>
/// Dashboard drill-down: the records behind a KPI tile or a chart bar, recomputed with the same filters (period, owner, product line),
/// definitions and data scope as the dashboard query that produced the figure. Drill parameters are validated (whitelists / parsed ids),
/// never concatenated into SQL. At most <see cref="MaxDrillRows"/> rows are returned; <c>totals.count</c> is the full count.
/// </summary>
public sealed partial class ReportingService
{
    public const int MaxDrillRows = 5000;
    private const string None = "_NONE";

    public async Task<ReportTable> DrillAsync(string kind, IReadOnlyDictionary<string, string?> args, ReportFilter f, CancellationToken ct = default)
    {
        kind = (kind ?? "").Trim().ToLowerInvariant();
        if (!DashboardDrillKinds.All.Contains(kind)) throw new NotFoundException("DashboardDrill", kind);
        if (f.OwnerUserId is <= 0) throw ValidationException.For("ownerUserId", "ownerUserId must be positive.");
        var (q, period) = Prepare(f);
        var a = new Args(args);
        var table = kind switch
        {
            DashboardDrillKinds.Leads => await LeadsDrill(q, a, period, ct),
            DashboardDrillKinds.Customers => await CustomersDrill(q, a, period, ct),
            DashboardDrillKinds.Opportunities => await OpportunitiesDrill(q, a, period, ct),
            DashboardDrillKinds.Contracts => await ContractsDrill(q, a, period, ct),
            DashboardDrillKinds.Payments => await PaymentsDrill(q, a, period, ct),
            DashboardDrillKinds.Quotations => await QuotationsDrill(q, a, period, ct),
            DashboardDrillKinds.Receivables => await ReceivablesDrill(q, a, period, ct),
            DashboardDrillKinds.Tasks => await TasksDrill(q, a, period, ct),
            DashboardDrillKinds.RenewalTerms => await RenewalTermsDrill(q, period, ct),
            DashboardDrillKinds.Projects => await ProjectsDrill(f, a, period, ct),
            DashboardDrillKinds.Tickets => await TicketsDrill(f, period, ct),
            _ => await MessagesDrill(q, a, period, ct),
        };
        _log.LogInformation("Dashboard drill-down {Kind} returned {Rows} rows for user {UserId}", kind, table.Rows.Count, _user.UserId);
        return table;
    }

    // ------------------------------------------------------------------ arguments
    private sealed class Args
    {
        private readonly IReadOnlyDictionary<string, string?> _p;
        public Args(IReadOnlyDictionary<string, string?> p) => _p = p;

        private string? Raw(string key) => _p.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        public string OneOf(string key, string fallback, params string[] allowed)
        {
            var v = Raw(key);
            if (v is null) return fallback;
            if (!allowed.Contains(v, StringComparer.OrdinalIgnoreCase)) throw ValidationException.For(key, $"{key} must be one of {string.Join(", ", allowed)}.");
            return allowed.First(x => x.Equals(v, StringComparison.OrdinalIgnoreCase));
        }

        public bool Flag(string key) => Raw(key) is { } v && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

        /// <summary>A grouping value of a chart row: text (max 200), or <c>_NONE</c> for "not set".</summary>
        public string? Text(string key)
        {
            var v = Raw(key);
            if (v is not null && v.Length > 200) throw ValidationException.For(key, $"{key} is too long.");
            return v;
        }

        public string? Code(string key, IEnumerable<string> allowed)
        {
            var v = Raw(key)?.ToUpperInvariant();
            if (v is null || v == None) return v;
            if (!allowed.Contains(v)) throw ValidationException.For(key, $"Unknown {key} '{v}'.");
            return v;
        }

        /// <summary>Positive id, or <c>_NONE</c> (returned as 0) for "not set".</summary>
        public long? Id(string key)
        {
            var v = Raw(key);
            if (v is null) return null;
            if (v == None) return 0;
            if (!long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) throw ValidationException.For(key, $"{key} must be a positive id.");
            return id;
        }

        public DateTime? Month(string key)
        {
            var v = Raw(key);
            if (v is null) return null;
            if (!DateTime.TryParseExact(v, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) throw ValidationException.For(key, $"{key} must be yyyy-MM.");
            return m;
        }
    }

    /// <summary>SQL condition for an optional grouping value: null = no condition, <c>_NONE</c> = column empty, else equality.</summary>
    private static string Match(DynamicParameters p, string name, string column, string? value)
    {
        if (value is null) return "1=1";
        if (value == None) return $"({column} IS NULL OR {column} = '')";
        p.Add(name, value);
        return $"{column} = @{name}";
    }

    private static string MatchId(DynamicParameters p, string name, string column, long? value)
    {
        if (value is null) return "1=1";
        if (value == 0) return $"{column} IS NULL";
        p.Add(name, value);
        return $"{column} = @{name}";
    }

    private static string MonthOf(DynamicParameters p, string name, string column, DateTime? month)
    {
        if (month is null) return "1=1";
        p.Add(name + "From", month.Value);
        p.Add(name + "To", month.Value.AddMonths(1));
        return $"{column} >= @{name}From AND {column} < @{name}To";
    }

    private static ReportColumn C(string key, string title, string type = "text") => new(key, title, type);

    /// <summary>Runs a drill query (<c>TOP</c> rows + <c>COUNT(*) OVER()</c> as <c>__total</c>) and keeps the declared columns plus the row link.</summary>
    private async Task<ReportTable> RunDrillAsync(string kind, string title, PeriodDto period, IReadOnlyList<ReportColumn> columns, string select, string fromWhereOrder,
        DynamicParameters p, Func<IDictionary<string, object>, string?> link, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var sql = $"SELECT TOP ({MaxDrillRows}) {select}, COUNT(*) OVER() AS __total {fromWhereOrder}";
        var raw = (await conn.QueryAsync(new CommandDefinition(sql, p, cancellationToken: ct))).Cast<IDictionary<string, object>>().ToList();
        var total = raw.Count == 0 ? 0 : Convert.ToInt32(raw[0]["__total"], CultureInfo.InvariantCulture);
        var rows = raw.Select(r =>
        {
            IDictionary<string, object?> d = new Dictionary<string, object?>(columns.Count + 1);
            foreach (var c in columns) d[c.Key] = r.TryGetValue(c.Key, out var v) ? v : null;
            if (link(r) is { } l) d[ReportRowKeys.Link] = l;
            return d;
        }).ToList();
        var totals = new Dictionary<string, object?> { ["count"] = total };
        foreach (var c in columns.Where(c => c.Type == "money")) totals[c.Key] = rows.Sum(r => r[c.Key] is decimal m ? m : 0m);
        return new ReportTable($"dashboard-{kind}", title, period.From, period.To, columns, rows, totals);
    }

    private static string? LinkTo(string path, IDictionary<string, object> r, string idKey = "__id") =>
        r.TryGetValue(idKey, out var v) && v is not null ? $"{path}/{Convert.ToInt64(v, CultureInfo.InvariantCulture)}" : null;

    // ------------------------------------------------------------------ CRM
    private Task<ReportTable> LeadsDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        var p = q.P;
        var segment = a.OneOf("segment", "all", "all", "qualified", "hot", "converted");
        var where = new List<string> { q.Leads() };
        if (a.Flag("inPeriod")) where.Add("l.CreatedAt >= @from AND l.CreatedAt < @to");
        where.Add(segment switch
        {
            "qualified" => "l.Status = 'QUALIFIED'",
            "hot" => "l.Grade = 'HOT' AND l.Status NOT IN ('CONVERTED','DUPLICATE','UNQUALIFIED')",
            "converted" => LeadConverted,
            _ => "1=1"
        });
        where.Add(Match(p, "dSource", "l.SourceChannel", a.Code("sourceChannel", CrmCodes.SourceChannels)));
        where.Add(Match(p, "dWebsite", "l.SourceWebsite", a.Text("sourceWebsite")));
        where.Add(Match(p, "dRequest", "l.RequestType", a.Text("requestType")));
        where.Add(Match(p, "dLine", "l.ProductLine", a.Text("lineKey")));
        where.Add(Match(p, "dUtmS", "l.UtmSource", a.Text("utmSource")));
        where.Add(Match(p, "dUtmM", "l.UtmMedium", a.Text("utmMedium")));
        where.Add(Match(p, "dUtmC", "l.UtmCampaign", a.Text("utmCampaign")));
        var cols = new[]
        {
            C("code", "Mã"), C("fullName", "Họ tên"), C("companyName", "Công ty"), C("sourceChannel", "Kênh"), C("sourceWebsite", "Website"),
            C("productLine", "Dòng SP"), C("status", "Trạng thái"), C("grade", "Xếp hạng"), C("ownerName", "Phụ trách"), C("createdAt", "Ngày tạo", "date"),
        };
        return RunDrillAsync(DashboardDrillKinds.Leads, "Danh sách lead", period, cols,
            "l.Id AS __id, l.Code AS code, l.FullName AS fullName, l.CompanyName AS companyName, l.SourceChannel AS sourceChannel, l.SourceWebsite AS sourceWebsite, " +
            "l.ProductLine AS productLine, l.Status AS status, l.Grade AS grade, u.FullName AS ownerName, l.CreatedAt AS createdAt",
            $"FROM crm.Leads l LEFT JOIN sec.Users u ON u.Id = l.OwnerUserId WHERE {string.Join(" AND ", where)} ORDER BY l.CreatedAt DESC, l.Id DESC",
            p, r => LinkTo("/leads", r), ct);
    }

    private Task<ReportTable> CustomersDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        var active = a.OneOf("segment", "all", "all", "active") == "active";
        var cols = new[] { C("code", "Mã"), C("name", "Khách hàng"), C("status", "Trạng thái"), C("province", "Tỉnh/thành"), C("ownerName", "Phụ trách"), C("createdAt", "Ngày tạo", "date") };
        return RunDrillAsync(DashboardDrillKinds.Customers, "Danh sách khách hàng", period, cols,
            "cu.Id AS __id, cu.Code AS code, cu.Name AS name, cu.Status AS status, cu.Province AS province, u.FullName AS ownerName, cu.CreatedAt AS createdAt",
            $@"FROM crm.Customers cu LEFT JOIN sec.Users u ON u.Id = cu.OwnerUserId
WHERE cu.IsDeleted = 0 AND {q.Scope("cu.OwnerUserId")} AND (@owner IS NULL OR cu.OwnerUserId = @owner) AND {q.CustomerLine()}{(active ? " AND cu.Status = 'ACTIVE'" : "")}
ORDER BY cu.Name, cu.Id", q.P, r => LinkTo("/customers", r), ct);
    }

    private Task<ReportTable> OpportunitiesDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        var p = q.P;
        var segment = a.OneOf("segment", "open", "open", "won", "lost", "created");
        var where = new List<string>
        {
            q.Opps(),
            segment switch
            {
                "won" => "o.Stage = 'WON' AND o.ClosedAt >= @from AND o.ClosedAt < @to",
                "lost" => "o.Stage = 'LOST' AND o.ClosedAt >= @from AND o.ClosedAt < @to",
                "created" => "o.CreatedAt >= @from AND o.CreatedAt < @to",
                _ => "o.Stage NOT IN ('WON','LOST')"
            },
            Match(p, "dStage", "o.Stage", a.Code("stage", OpportunityStages.Pipeline.Select(s => s.Code))),
            MatchId(p, "dOwner", "o.OwnerUserId", a.Id("rowOwner")),
        };
        var cols = new[]
        {
            C("code", "Mã"), C("name", "Cơ hội"), C("customerName", "Khách hàng"), C("ownerName", "Phụ trách"), C("stage", "Giai đoạn"),
            C("estimatedValue", "Giá trị", "money"), C("probability", "Xác suất (%)", "number"), C("expectedCloseDate", "Dự kiến chốt", "date"),
        };
        return RunDrillAsync(DashboardDrillKinds.Opportunities, "Danh sách cơ hội", period, cols,
            "o.Id AS __id, o.Code AS code, o.Name AS name, cu.Name AS customerName, u.FullName AS ownerName, o.Stage AS stage, o.EstimatedValue AS estimatedValue, " +
            "CAST(o.Probability AS INT) AS probability, CAST(o.ExpectedCloseDate AS DATETIME2) AS expectedCloseDate",
            $@"FROM crm.Opportunities o JOIN crm.Customers cu ON cu.Id = o.CustomerId LEFT JOIN sec.Users u ON u.Id = o.OwnerUserId
WHERE {string.Join(" AND ", where)} ORDER BY o.EstimatedValue DESC, o.Id", p, r => LinkTo("/opportunities", r), ct);
    }

    private Task<ReportTable> ContractsDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        var p = q.P;
        var pending = a.OneOf("segment", "signed", "signed", "pendingSignature") == "pendingSignature";
        var where = new List<string>
        {
            q.Contracts(),
            pending ? "c.Status = 'PENDING_SIGNATURE'" : $"c.Status IN {SignedStatuses} AND c.SignedAt >= @from AND c.SignedAt < @to",
            MatchId(p, "dOwner", "c.OwnerUserId", a.Id("rowOwner")),
            MonthOf(p, "dMonth", "c.SignedAt", a.Month("month")),
        };
        var product = a.Id("productId");
        if (product == 0) where.Add("EXISTS (SELECT 1 FROM sales.ContractItems ci WHERE ci.ContractId = c.Id AND ci.ParentItemId IS NULL AND ci.ProductId IS NULL)");
        else if (product is not null)
        {
            p.Add("dProduct", product);
            where.Add("EXISTS (SELECT 1 FROM sales.ContractItems ci WHERE ci.ContractId = c.Id AND ci.ParentItemId IS NULL AND ci.ProductId = @dProduct)");
        }
        var cols = new[]
        {
            C("code", "Mã"), C("title", "Hợp đồng"), C("customerName", "Khách hàng"), C("ownerName", "Phụ trách"), C("status", "Trạng thái"),
            C("signedAt", "Ngày ký", "date"), C("totalAmount", "Giá trị", "money"),
        };
        return RunDrillAsync(DashboardDrillKinds.Contracts, pending ? "Hợp đồng chờ ký" : "Hợp đồng đã ký trong kỳ", period, cols,
            "c.Id AS __id, c.Code AS code, c.Title AS title, cu.Name AS customerName, u.FullName AS ownerName, c.Status AS status, c.SignedAt AS signedAt, c.TotalAmount AS totalAmount",
            $@"FROM sales.Contracts c JOIN crm.Customers cu ON cu.Id = c.CustomerId LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId
WHERE {string.Join(" AND ", where)} ORDER BY c.SignedAt DESC, c.Id DESC", p, r => LinkTo("/contracts", r), ct);
    }

    private Task<ReportTable> PaymentsDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        var p = q.P;
        var where = string.Join(" AND ", q.Contracts(), "p.IsDeleted = 0 AND p.Status IN ('CONFIRMED','REFUNDED') AND p.PaidAt >= @from AND p.PaidAt < @to",
            MatchId(p, "dOwner", "c.OwnerUserId", a.Id("rowOwner")), MonthOf(p, "dMonth", "p.PaidAt", a.Month("month")));
        var cols = new[]
        {
            C("code", "Mã thanh toán"), C("contractCode", "Hợp đồng"), C("customerName", "Khách hàng"), C("ownerName", "Phụ trách HĐ"),
            C("paidAt", "Ngày thu", "date"), C("amount", "Số tiền thực thu", "money"), C("status", "Trạng thái"),
        };
        return RunDrillAsync(DashboardDrillKinds.Payments, "Khoản đã thu trong kỳ", period, cols,
            "p.Id AS __id, p.Code AS code, c.Code AS contractCode, cu.Name AS customerName, u.FullName AS ownerName, p.PaidAt AS paidAt, p.Amount - p.RefundedAmount AS amount, p.Status AS status",
            $@"FROM sales.Payments p JOIN sales.Contracts c ON c.Id = p.ContractId JOIN crm.Customers cu ON cu.Id = p.CustomerId LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId
WHERE {where} ORDER BY p.PaidAt DESC, p.Id DESC", p, r => LinkTo("/payments", r), ct);
    }

    private Task<ReportTable> QuotationsDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        var p = q.P;
        var issued = a.OneOf("segment", "awaiting", "awaiting", "issued") == "issued";
        var where = string.Join(" AND ", q.Quotations(),
            issued ? "q.IssueDate >= CAST(@from AS DATE) AND q.IssueDate < @to" : "q.Status = 'SENT'",
            Match(p, "dStatus", "q.Status", a.Code("status", QuotationStatuses.All)));
        var cols = new[]
        {
            C("code", "Mã"), C("title", "Báo giá"), C("customerName", "Khách hàng"), C("ownerName", "Phụ trách"), C("status", "Trạng thái"),
            C("issueDate", "Ngày lập", "date"), C("totalAmount", "Giá trị", "money"),
        };
        return RunDrillAsync(DashboardDrillKinds.Quotations, issued ? "Báo giá lập trong kỳ" : "Báo giá chờ phản hồi", period, cols,
            "q.Id AS __id, q.Code AS code, q.Title AS title, cu.Name AS customerName, u.FullName AS ownerName, q.Status AS status, CAST(q.IssueDate AS DATETIME2) AS issueDate, q.TotalAmount AS totalAmount",
            $@"FROM sales.Quotations q JOIN crm.Customers cu ON cu.Id = q.CustomerId LEFT JOIN sec.Users u ON u.Id = q.OwnerUserId
WHERE {where} ORDER BY q.IssueDate DESC, q.Id DESC", p, r => LinkTo("/quotations", r), ct);
    }

    private Task<ReportTable> ReceivablesDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        if (!_user.Has(Permissions.ReceivablesView)) throw new ForbiddenException();
        var overdue = a.OneOf("segment", "outstanding", "outstanding", "overdue") == "overdue";
        var cols = new[]
        {
            C("contractCode", "Hợp đồng"), C("customerName", "Khách hàng"), C("installmentName", "Đợt thanh toán"), C("amount", "Phải thu", "money"),
            C("remainingAmount", "Còn lại", "money"), C("dueDate", "Hạn thanh toán", "date"), C("daysOverdue", "Số ngày quá hạn", "number"), C("ownerName", "Phụ trách"),
        };
        return RunDrillAsync(DashboardDrillKinds.Receivables, overdue ? "Công nợ quá hạn" : "Công nợ phải thu", period, cols,
            "r.ContractId AS __id, r.ContractCode AS contractCode, r.CustomerName AS customerName, r.InstallmentName AS installmentName, r.Amount AS amount, " +
            "r.RemainingAmount AS remainingAmount, CAST(r.DueDate AS DATETIME2) AS dueDate, CASE WHEN r.IsOverdue = 1 THEN DATEDIFF(DAY, r.DueDate, @today) ELSE 0 END AS daysOverdue, u.FullName AS ownerName",
            $@"FROM sales.vReceivables r LEFT JOIN sec.Users u ON u.Id = r.OwnerUserId
WHERE r.Status IN ('PENDING','PARTIAL') AND {q.Scope("r.OwnerUserId")} AND (@owner IS NULL OR r.OwnerUserId = @owner) AND {q.ReceivableLine()}{(overdue ? " AND r.IsOverdue = 1" : "")}
ORDER BY r.IsOverdue DESC, r.DueDate, r.ContractCode, r.InstallmentNo", q.P, r => LinkTo("/contracts", r), ct);
    }

    private Task<ReportTable> TasksDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        var overdue = a.OneOf("segment", "open", "open", "overdue") == "overdue";
        var cols = new[] { C("title", "Công việc"), C("taskType", "Loại"), C("priority", "Ưu tiên"), C("status", "Trạng thái"), C("assigneeName", "Người thực hiện"), C("dueAt", "Hạn", "date") };
        return RunDrillAsync(DashboardDrillKinds.Tasks, overdue ? "Công việc quá hạn" : "Công việc đang mở", period, cols,
            "t.Id AS __id, t.Title AS title, t.TaskType AS taskType, t.Priority AS priority, t.Status AS status, u.FullName AS assigneeName, t.DueAt AS dueAt",
            $@"FROM crm.Tasks t LEFT JOIN sec.Users u ON u.Id = t.AssigneeUserId
WHERE t.IsDeleted = 0 AND {q.Scope("t.AssigneeUserId")} AND (@owner IS NULL OR t.AssigneeUserId = @owner) AND t.Status IN ('OPEN','IN_PROGRESS'){(overdue ? " AND t.DueAt < SYSUTCDATETIME()" : "")}
ORDER BY t.DueAt, t.Id", q.P, _ => "/tasks", ct);
    }

    private Task<ReportTable> RenewalTermsDrill(Sql q, PeriodDto period, CancellationToken ct)
    {
        var cols = new[]
        {
            C("contractCode", "Hợp đồng"), C("customerName", "Khách hàng"), C("termType", "Loại dịch vụ"), C("name", "Dịch vụ"), C("endDate", "Ngày hết hạn", "date"),
            C("daysRemaining", "Số ngày còn lại", "number"), C("renewalPrice", "Giá gia hạn", "money"), C("ownerName", "Phụ trách HĐ"),
        };
        return RunDrillAsync(DashboardDrillKinds.RenewalTerms, "Dịch vụ cần gia hạn trong 90 ngày", period, cols,
            "c.Id AS __id, c.Code AS contractCode, cu.Name AS customerName, st.TermType AS termType, st.Name AS name, CAST(st.EndDate AS DATETIME2) AS endDate, " +
            "DATEDIFF(DAY, @today, st.EndDate) AS daysRemaining, st.RenewalPrice AS renewalPrice, u.FullName AS ownerName",
            $@"FROM sales.ServiceTerms st JOIN sales.Contracts c ON c.Id = st.ContractId JOIN crm.Customers cu ON cu.Id = c.CustomerId LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId
WHERE {q.Contracts(productLine: false)} AND c.Status IN {SignedStatuses} AND {RenewalTermWindow} AND {q.TermLine()}
ORDER BY st.EndDate, c.Id, st.Id", q.P, r => LinkTo("/contracts", r), ct);
    }

    private Task<ReportTable> MessagesDrill(Sql q, Args a, PeriodDto period, CancellationToken ct)
    {
        // message delivery logs have no owner: organisation-wide scope only (same rule as the marketing dashboard)
        if (_user.DataScope != DataScope.All) throw new ForbiddenException();
        var p = q.P;
        var where = string.Join(" AND ", "m.CreatedAt >= @from AND m.CreatedAt < @to",
            Match(p, "dChannel", "m.Channel", a.Text("channel")?.ToUpperInvariant()),
            Match(p, "dStatus", "m.Status", a.Text("status")?.ToUpperInvariant()));
        var cols = new[] { C("createdAt", "Thời điểm", "date"), C("channel", "Kênh"), C("recipient", "Người nhận"), C("subject", "Tiêu đề"), C("status", "Trạng thái"), C("cost", "Chi phí", "money") };
        return RunDrillAsync(DashboardDrillKinds.Messages, "Tin nhắn đã gửi", period, cols,
            "m.CreatedAt AS createdAt, m.Channel AS channel, m.Recipient AS recipient, m.Subject AS subject, m.Status AS status, m.Cost AS cost",
            $"FROM mkt.MessageDeliveryLogs m WHERE {where} ORDER BY m.CreatedAt DESC, m.Id DESC", p, _ => null, ct);
    }

    // ------------------------------------------------------------------ delivery
    private Task<ReportTable> ProjectsDrill(ReportFilter f, Args a, PeriodDto period, CancellationToken ct)
    {
        if (!_user.Has(ProjectPermissions.View)) throw new ForbiddenException();
        var late = a.OneOf("segment", "inProgress", "inProgress", "late") == "late";
        var (scope, p) = ProjectService.StaffAccessFilter(_user, "p");
        p.AddDynamicParams(new { owner = f.OwnerUserId, pl = f.ProductLine });
        var cols = new[]
        {
            C("code", "Mã"), C("name", "Dự án"), C("customerName", "Khách hàng"), C("status", "Trạng thái"), C("progressPercent", "Tiến độ (%)", "percent"),
            C("plannedEndDate", "Kết thúc dự kiến", "date"), C("managerName", "Quản lý dự án"),
        };
        return RunDrillAsync(DashboardDrillKinds.Projects, late ? "Dự án trễ hạn" : "Dự án đang triển khai", period, cols,
            "p.Id AS __id, p.Code AS code, p.Name AS name, cu.Name AS customerName, p.Status AS status, p.ProgressPercent AS progressPercent, " +
            "CAST(p.PlannedEndDate AS DATETIME2) AS plannedEndDate, u.FullName AS managerName",
            $@"FROM prj.Projects p JOIN crm.Customers cu ON cu.Id = p.CustomerId LEFT JOIN sec.Users u ON u.Id = p.ProjectManagerId
WHERE p.IsDeleted = 0 AND {scope} AND {ProjectFilter} AND {(late ? DeliveryFilters.ProjectLate : DeliveryFilters.ProjectActive)}
ORDER BY p.PlannedEndDate, p.Id", p, r => LinkTo("/projects", r), ct);
    }

    private Task<ReportTable> TicketsDrill(ReportFilter f, PeriodDto period, CancellationToken ct)
    {
        if (!_user.Has(SupportPermissions.TicketsView)) throw new ForbiddenException();
        var p = new DynamicParameters(new { all = _user.DataScope == DataScope.All ? 1 : 0, uid = _user.UserId ?? -1, owner = f.OwnerUserId, pl = f.ProductLine });
        var cols = new[]
        {
            C("code", "Mã"), C("title", "Tiêu đề"), C("customerName", "Khách hàng"), C("ticketType", "Loại"), C("priority", "Ưu tiên"), C("status", "Trạng thái"),
            C("assigneeName", "Người xử lý"), C("createdAt", "Ngày tạo", "date"),
        };
        return RunDrillAsync(DashboardDrillKinds.Tickets, "Ticket đang mở", period, cols,
            "t.Id AS __id, t.Code AS code, t.Title AS title, cu.Name AS customerName, t.TicketType AS ticketType, t.Priority AS priority, t.Status AS status, " +
            "u.FullName AS assigneeName, t.CreatedAt AS createdAt",
            $@"FROM sup.Tickets t JOIN crm.Customers cu ON cu.Id = t.CustomerId LEFT JOIN sec.Users u ON u.Id = t.AssigneeUserId
WHERE t.IsDeleted = 0 AND t.Status <> 'CLOSED' AND (@all = 1 OR t.AssigneeUserId = @uid) AND {TicketFilter}
ORDER BY t.CreatedAt DESC, t.Id DESC", p, r => LinkTo("/tickets", r), ct);
    }
}
