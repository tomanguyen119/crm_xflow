using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>
/// Ticket report. Tickets visible to the caller (ALL scope or own assignments, like the support dashboard), filtered on assignee (owner),
/// product line and customer. Volume = created in the period; SLA compliance = resolved in the period without a response or resolution
/// breach / resolved in the period; first response and resolution times are wall-clock hours of tickets responded / resolved in the period;
/// CSAT = scores of tickets closed (else resolved) in the period; backlog = tickets not yet resolved now, aged in Vietnam calendar days.
/// </summary>
public sealed partial class AnalyticsReportService
{
    private sealed class TicketRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public long CustomerId { get; set; }
        public string CustomerName { get; set; } = "";
        public string TicketType { get; set; } = "";
        public string Priority { get; set; } = "";
        public string? ProductLine { get; set; }
        public string Status { get; set; } = "";
        public string? AssigneeName { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? FirstRespondedAt { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public bool ResponseBreached { get; set; }
        public bool ResolutionBreached { get; set; }
        public int? SatisfactionScore { get; set; }
        public bool SlaOverdueNow { get; set; }

        public bool Breached => ResponseBreached || ResolutionBreached;
        public bool Open => Status is not ("RESOLVED" or "WAITING_CONFIRMATION" or "CLOSED");
    }

    private static readonly string[] TicketTypes = { "BUG", "BUSINESS_ERROR", "SUPPORT", "HOWTO", "CHANGE_REQUEST", "FEATURE_REQUEST", "INTEGRATION", "UPGRADE", "MAINTENANCE" };
    private static readonly string[] TicketPriorities = { "CRITICAL", "HIGH", "MEDIUM", "LOW" };
    private static readonly string[] TicketSets = { "created", "resolved", "met", "breached", "responded", "rated", "open", "slaoverdue" };

    /// <summary>Backlog age buckets in days (inclusive bounds).</summary>
    private static readonly (string Key, int Min, int Max)[] AgingBuckets =
        { ("0-1", 0, 1), ("2-3", 2, 3), ("4-7", 4, 7), ("8-14", 8, 14), ("15-30", 15, 30), ("31+", 31, int.MaxValue) };

    private static bool In(DateTime? at, Ctx x) => at is not null && at >= x.From && at < x.To;
    private static int AgeDays(TicketRow t, Ctx x) => (int)(x.Today - VietnamTime.ToLocal(t.CreatedAt).Date).TotalDays;
    private static string AgingOf(TicketRow t, Ctx x) { var a = AgeDays(t, x); return AgingBuckets.First(b => a >= b.Min && a <= b.Max).Key; }
    private static decimal Hours(DateTime from, DateTime to) => (decimal)(to - from).TotalMinutes / 60m;

    private async Task<List<TicketRow>> LoadTicketsAsync(SqlConnection c, Ctx x, CancellationToken ct)
    {
        var sql = $@"
SELECT t.Id, t.Code, t.Title, t.CustomerId, cu.Name AS CustomerName, t.TicketType, t.Priority, t.ProductLine, t.Status, u.FullName AS AssigneeName,
       t.CreatedAt, t.FirstRespondedAt, t.ResolvedAt, t.ClosedAt, t.ResponseBreached, t.ResolutionBreached, CAST(t.SatisfactionScore AS INT) AS SatisfactionScore,
       CAST(CASE WHEN {DeliveryFilters.TicketSlaOverdue} THEN 1 ELSE 0 END AS BIT) AS SlaOverdueNow
FROM sup.Tickets t
JOIN crm.Customers cu ON cu.Id = t.CustomerId
LEFT JOIN sec.Users u ON u.Id = t.AssigneeUserId
WHERE t.IsDeleted = 0 AND (@allTickets = 1 OR t.AssigneeUserId = @scopeUid)
  AND (@owner IS NULL OR t.AssigneeUserId = @owner) AND (@pl IS NULL OR t.ProductLine = @pl) AND (@cust IS NULL OR t.CustomerId = @cust)
  AND ((t.CreatedAt >= @from AND t.CreatedAt < @to) OR (t.ResolvedAt >= @from AND t.ResolvedAt < @to) OR (t.FirstRespondedAt >= @from AND t.FirstRespondedAt < @to)
       OR (t.ClosedAt >= @from AND t.ClosedAt < @to) OR t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED'))
ORDER BY t.CreatedAt DESC;";
        return (await c.QueryAsync<TicketRow>(new CommandDefinition(sql, x.P, cancellationToken: ct))).AsList();
    }

    private static IEnumerable<TicketRow> InSet(IEnumerable<TicketRow> rows, string? set, Ctx x) => set switch
    {
        null or "created" => rows.Where(t => In(t.CreatedAt, x)),
        "resolved" => rows.Where(t => In(t.ResolvedAt, x)),
        "met" => rows.Where(t => In(t.ResolvedAt, x) && !t.Breached),
        "breached" => rows.Where(t => In(t.ResolvedAt, x) && t.Breached),
        "responded" => rows.Where(t => In(t.FirstRespondedAt, x)),
        "rated" => rows.Where(t => t.SatisfactionScore is not null && In(t.ClosedAt ?? t.ResolvedAt, x)),
        "open" => rows.Where(t => t.Open),
        "slaoverdue" => rows.Where(t => t.SlaOverdueNow),
        _ => throw ValidationException.For("set", "Unknown set.")
    };

    private async Task<ReportBook> TicketsAsync(Ctx x, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var rows = await LoadTicketsAsync(c, x, ct);
        const string K = "tickets";
        var created = InSet(rows, "created", x).ToList();
        var resolved = InSet(rows, "resolved", x).ToList();
        var responded = InSet(rows, "responded", x).ToList();
        var rated = InSet(rows, "rated", x).ToList();
        var open = InSet(rows, "open", x).ToList();
        var breached = resolved.Count(t => t.Breached);

        var kpis = new List<ReportKpi>
        {
            new("created", "Ticket mới", created.Count, "number", Drill(K, ("set", "created"))),
            new("resolved", "Đã xử lý xong", resolved.Count, "number", Drill(K, ("set", "resolved"))),
            new("slaCompliance", "Tỷ lệ đúng SLA (%)", Rate(resolved.Count - breached, resolved.Count), "percent", Drill(K, ("set", "met"))),
            new("slaBreached", "Vi phạm SLA", breached, "number", Drill(K, ("set", "breached"))),
            new("avgFirstResponseHours", "Phản hồi đầu TB (giờ)", Avg(responded.Select(t => Hours(t.CreatedAt, t.FirstRespondedAt!.Value))), "hours", Drill(K, ("set", "responded"))),
            new("avgResolutionHours", "Thời gian xử lý TB (giờ)", Avg(resolved.Select(t => Hours(t.CreatedAt, t.ResolvedAt!.Value))), "hours", Drill(K, ("set", "resolved"))),
            new("csat", "Mức hài lòng TB (1-5)", rated.Count == 0 ? null : Math.Round((decimal)rated.Average(t => t.SatisfactionScore!.Value), 2), "score", Drill(K, ("set", "rated"))),
            new("csatResponses", "Số đánh giá", rated.Count, "number", Drill(K, ("set", "rated"))),
            new("backlog", "Tồn đọng chưa xử lý", open.Count, "number", Drill(K, ("set", "open"))),
            new("slaOverdueNow", "Đang quá SLA", rows.Count(t => t.SlaOverdueNow), "number", Drill(K, ("set", "slaoverdue"))),
        };

        ReportColumn[] DimCols(string keyColumn, string title) => new[]
        {
            Col(keyColumn, title), Col("created", "Ticket mới", "number"), Col("resolved", "Đã xử lý", "number"), Col("breached", "Vi phạm SLA", "number"),
            Col("slaCompliance", "Đúng SLA (%)", "percent"), Col("avgResolutionHours", "Xử lý TB (giờ)", "number"), Col("open", "Tồn đọng", "number"),
        };
        IDictionary<string, object?> DimRow(string keyColumn, object? keyValue, string param, string drillValue, List<TicketRow> list)
        {
            var res = InSet(list, "resolved", x).ToList();
            var br = res.Count(t => t.Breached);
            return WithDrills(Row((keyColumn, keyValue), ("created", InSet(list, "created", x).Count()), ("resolved", res.Count), ("breached", br),
                    ("slaCompliance", Rate(res.Count - br, res.Count)), ("avgResolutionHours", Avg(res.Select(t => Hours(t.CreatedAt, t.ResolvedAt!.Value)))),
                    ("open", list.Count(t => t.Open))),
                ("created", Drill(K, (param, drillValue), ("set", "created"))), ("resolved", Drill(K, (param, drillValue), ("set", "resolved"))),
                ("breached", Drill(K, (param, drillValue), ("set", "breached"))), ("open", Drill(K, (param, drillValue), ("set", "open"))));
        }
        Dictionary<string, object?> DimTotals() => new()
        {
            ["created"] = created.Count, ["resolved"] = resolved.Count, ["breached"] = breached, ["slaCompliance"] = Rate(resolved.Count - breached, resolved.Count),
            ["avgResolutionHours"] = Avg(resolved.Select(t => Hours(t.CreatedAt, t.ResolvedAt!.Value))), ["open"] = open.Count,
        };
        // a dimension row exists when the value has tickets created / resolved in the period or still open
        var relevant = rows.Where(t => In(t.CreatedAt, x) || In(t.ResolvedAt, x) || t.Open).ToList();

        var sections = new List<ReportSection>
        {
            new("byType", "Ticket theo loại", DimCols("ticketType", "Loại"),
                relevant.GroupBy(t => t.TicketType).OrderByDescending(g => g.Count()).Select(g => DimRow("ticketType", g.Key, "type", g.Key, g.ToList())).ToList(), DimTotals()),
            new("byPriority", "Ticket theo mức ưu tiên", DimCols("priority", "Ưu tiên"),
                relevant.GroupBy(t => t.Priority).OrderBy(g => Array.IndexOf(TicketPriorities, g.Key)).Select(g => DimRow("priority", g.Key, "priority", g.Key, g.ToList())).ToList(), DimTotals()),
            new("byProductLine", "Ticket theo dòng sản phẩm", DimCols("productLine", "Dòng sản phẩm"),
                relevant.GroupBy(t => t.ProductLine).OrderByDescending(g => g.Count()).Select(g => DimRow("productLine", g.Key, "productLine", KeyOf(g.Key), g.ToList())).ToList(), DimTotals()),
            new("byCustomer", "Ticket theo khách hàng", DimCols("customerName", "Khách hàng"),
                relevant.GroupBy(t => (t.CustomerId, t.CustomerName)).OrderByDescending(g => g.Count()).Take(100)
                    .Select(g => WithLink(DimRow("customerName", g.Key.CustomerName, "customerId", g.Key.CustomerId.ToString(CultureInfo.InvariantCulture), g.ToList()),
                        $"/customers/{g.Key.CustomerId}")).ToList(), DimTotals()),
            new("backlogAging", "Tuổi tồn đọng (ngày)", new[]
                {
                    Col("aging", "Số ngày"), Col("open", "Tồn đọng", "number"), Col("critical", "Khẩn cấp", "number"), Col("high", "Cao", "number"), Col("slaOverdue", "Quá SLA", "number"),
                },
                AgingBuckets.Select(b =>
                {
                    var list = open.Where(t => AgingOf(t, x) == b.Key).ToList();
                    return WithDrills(Row(("aging", b.Key), ("open", list.Count), ("critical", list.Count(t => t.Priority == "CRITICAL")),
                            ("high", list.Count(t => t.Priority == "HIGH")), ("slaOverdue", list.Count(t => t.SlaOverdueNow))),
                        ("open", Drill(K, ("set", "open"), ("aging", b.Key))), ("critical", Drill(K, ("set", "open"), ("aging", b.Key), ("priority", "CRITICAL"))),
                        ("high", Drill(K, ("set", "open"), ("aging", b.Key), ("priority", "HIGH"))), ("slaOverdue", Drill(K, ("set", "slaoverdue"), ("aging", b.Key))));
                }).ToList(),
                new Dictionary<string, object?>
                {
                    ["open"] = open.Count, ["critical"] = open.Count(t => t.Priority == "CRITICAL"), ["high"] = open.Count(t => t.Priority == "HIGH"),
                    ["slaOverdue"] = open.Count(t => t.SlaOverdueNow),
                }),
        };
        var notes = new List<string>
        {
            "Ticket mới: tạo trong kỳ. Đúng SLA: ticket xử lý xong trong kỳ không vi phạm thời hạn phản hồi và xử lý.",
            "Thời gian phản hồi / xử lý tính theo giờ thực tế kể từ khi tạo ticket. CSAT: điểm của ticket đóng (hoặc xử lý xong) trong kỳ.",
            "Tồn đọng: ticket chưa xử lý xong tại thời điểm xem báo cáo, tuổi tính theo ngày lịch Việt Nam; người phụ trách = người được phân công.",
        };
        if (_user.DataScope != DataScope.All) notes.Add("Chỉ gồm các ticket được phân công cho bạn.");
        return new ReportBook(AnalyticsReportNames.Tickets, "Báo cáo Ticket hỗ trợ", x.From, x.To, kpis, sections, notes);
    }

    private async Task<ReportTable> TicketsDrillAsync(Ctx x, string kind, DrillArgs d, CancellationToken ct)
    {
        if (kind != "tickets") throw UnknownDrill(AnalyticsReportNames.Tickets, kind);
        var set = d.OneOf("set", TicketSets);
        var type = d.Code("type", TicketTypes);
        var priority = d.Code("priority", TicketPriorities);
        var line = d.Code("productLine", ProductLines.All);
        var customerId = d.Id("customerId");
        var aging = d.Raw("aging");
        if (aging is not null && AgingBuckets.All(b => b.Key != aging)) throw ValidationException.For("aging", "Unknown aging bucket.");
        await using var c = await _db.OpenAsync(ct);
        var rows = await LoadTicketsAsync(c, x, ct);
        var list = InSet(rows, set, x).Where(t => Matches(type, t.TicketType) && Matches(priority, t.Priority) && Matches(line, t.ProductLine)
            && (customerId is null || t.CustomerId == customerId) && (aging is null || AgingOf(t, x) == aging)).ToList();
        return DrillTable(AnalyticsReportNames.Tickets, kind, "Danh sách ticket", x, new[]
            {
                Col("code", "Mã"), Col("title", "Tiêu đề"), Col("customerName", "Khách hàng"), Col("ticketType", "Loại"), Col("priority", "Ưu tiên"),
                Col("status", "Trạng thái"), Col("assigneeName", "Phụ trách"), Col("createdAt", "Ngày tạo", "date"), Col("resolvedAt", "Ngày xử lý xong", "date"),
                Col("slaBreached", "Vi phạm SLA"), Col("ageDays", "Tuổi (ngày)", "number"), Col("satisfactionScore", "CSAT", "number"),
            },
            list.Select(t => WithLink(Row(("code", t.Code), ("title", t.Title), ("customerName", t.CustomerName), ("ticketType", t.TicketType), ("priority", t.Priority),
                ("status", t.Status), ("assigneeName", t.AssigneeName), ("createdAt", t.CreatedAt), ("resolvedAt", t.ResolvedAt),
                ("slaBreached", t.Breached ? "YES" : "NO"), ("ageDays", t.Open ? AgeDays(t, x) : null), ("satisfactionScore", t.SatisfactionScore)), $"/tickets/{t.Id}")).ToList());
    }
}
