using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>
/// Marketing report. Leads: created in the period, duplicates excluded, scoped on the lead owner; converted = has an opportunity,
/// won = one of its opportunities is WON. Campaigns: started (else scheduled, else created) in the period, scoped on the campaign owner;
/// campaign cost = actual cost entered on the campaign + cost of its message deliveries, attributed leads = every lead whose
/// utm_campaign is the campaign code (same definitions as the campaign statistics, so CPL matches the campaign page).
/// Message rates: delivery logs created in the period (ALL data scope only); opens / clicks also count campaign tracking events.
/// </summary>
public sealed partial class AnalyticsReportService
{
    private sealed class LeadRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string? FullName { get; set; }
        public string? CompanyName { get; set; }
        public string? SourceChannel { get; set; }
        public string? UtmCampaign { get; set; }
        public string Status { get; set; } = "";
        public string? OwnerName { get; set; }
        public DateTime CreatedAt { get; set; }
        public bool Converted { get; set; }
        public int WonCount { get; set; }
        public decimal WonValue { get; set; }
        public bool InPeriod { get; set; }
        public bool Won => WonCount > 0;
    }

    private sealed class CampaignRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string Channel { get; set; } = "";
        public string Status { get; set; } = "";
        public DateTime StartAt { get; set; }
        public decimal? Budget { get; set; }
        public decimal? ActualCost { get; set; }
        public decimal MessageCost { get; set; }
        public decimal TotalCost => (ActualCost ?? 0m) + MessageCost;
    }

    private sealed class ChannelRow
    {
        public string Channel { get; set; } = "";
        public int Sent { get; set; }
        public int Delivered { get; set; }
        public int Opened { get; set; }
        public int Clicked { get; set; }
        public int Bounced { get; set; }
        public int Failed { get; set; }
        public int Blocked { get; set; }
        public decimal Cost { get; set; }
    }

    private const string LeadConvertedSql = "(l.ConvertedOpportunityId IS NOT NULL OR l.Status = 'CONVERTED')";
    private const string CampaignStart = "COALESCE(c.StartedAt, c.ScheduledAt, c.CreatedAt)";

    /// <summary>Message metrics over mkt.MessageDeliveryLogs m (+ campaign tracking rc). Keys are the drill "metric" values.</summary>
    private static readonly Dictionary<string, string> MessageMetrics = new()
    {
        ["sent"] = "m.Status IN ('SENT','DELIVERED','OPENED','CLICKED','BOUNCED')",
        ["delivered"] = "(m.Status IN ('DELIVERED','OPENED','CLICKED') OR rc.FirstOpenedAt IS NOT NULL OR rc.FirstClickedAt IS NOT NULL)",
        ["opened"] = "(m.Status IN ('OPENED','CLICKED') OR rc.FirstOpenedAt IS NOT NULL OR rc.FirstClickedAt IS NOT NULL)",
        ["clicked"] = "(m.Status = 'CLICKED' OR rc.FirstClickedAt IS NOT NULL)",
        ["bounced"] = "m.Status = 'BOUNCED'",
        ["failed"] = "m.Status = 'FAILED'",
        ["blocked"] = "m.Status = 'BLOCKED'",
    };
    private static readonly string[] MessageChannels = { "EMAIL", "ZALO", "SMS" };
    private const string MessageFrom = @"mkt.MessageDeliveryLogs m
OUTER APPLY (SELECT MAX(r.FirstOpenedAt) AS FirstOpenedAt, MAX(r.FirstClickedAt) AS FirstClickedAt FROM mkt.CampaignRecipients r WHERE r.DeliveryLogId = m.Id) rc";

    /// <summary>Owner data-scope predicate; its parameters are added once to the context (<see cref="Prepare"/>).</summary>
    private string Scope(Ctx x, string column) => DataScopeFilter.For(_user, column).Sql;

    private string LeadWhere(Ctx x) =>
        $"l.IsDeleted = 0 AND l.Status <> 'DUPLICATE' AND {Scope(x, "l.OwnerUserId")} AND (@owner IS NULL OR l.OwnerUserId = @owner) " +
        "AND (@pl IS NULL OR l.ProductLine = @pl) AND (@cust IS NULL OR l.CustomerId = @cust)";

    private string CampaignWhere(Ctx x) =>
        $"c.IsDeleted = 0 AND {Scope(x, "c.OwnerUserId")} AND (@owner IS NULL OR c.OwnerUserId = @owner) AND {CampaignStart} >= @from AND {CampaignStart} < @to";

    private async Task<(List<LeadRow> Leads, List<CampaignRow> Campaigns)> LoadMarketingAsync(SqlConnection c, Ctx x, CancellationToken ct)
    {
        var leadWhere = LeadWhere(x);
        var campaignWhere = CampaignWhere(x);
        var sql = $@"
SELECT l.Id, l.Code, l.FullName, l.CompanyName, l.SourceChannel, l.UtmCampaign, l.Status, u.FullName AS OwnerName, l.CreatedAt,
       CAST(CASE WHEN {LeadConvertedSql} THEN 1 ELSE 0 END AS BIT) AS Converted, w.WonCount, ISNULL(w.WonValue, 0) AS WonValue,
       CAST(CASE WHEN l.CreatedAt >= @from AND l.CreatedAt < @to THEN 1 ELSE 0 END AS BIT) AS InPeriod
FROM crm.Leads l
LEFT JOIN sec.Users u ON u.Id = l.OwnerUserId
OUTER APPLY (SELECT COUNT(*) AS WonCount, SUM(o.EstimatedValue) AS WonValue FROM crm.Opportunities o WHERE o.LeadId = l.Id AND o.IsDeleted = 0 AND o.Stage = 'WON') w
WHERE {leadWhere} AND ((l.CreatedAt >= @from AND l.CreatedAt < @to) OR l.UtmCampaign IN (SELECT c.Code FROM mkt.Campaigns c WHERE {campaignWhere}));

SELECT c.Id, c.Code, c.Name, c.Channel, c.Status, {CampaignStart} AS StartAt, c.Budget, c.ActualCost,
       ISNULL((SELECT SUM(m.Cost) FROM mkt.MessageDeliveryLogs m WHERE m.EntityType = 'CAMPAIGN' AND m.EntityId = c.Id), 0) AS MessageCost
FROM mkt.Campaigns c WHERE {campaignWhere}
ORDER BY {CampaignStart} DESC, c.Id DESC;";
        using var g = await c.QueryMultipleAsync(new CommandDefinition(sql, x.P, cancellationToken: ct));
        var leads = (await g.ReadAsync<LeadRow>()).AsList();
        var campaigns = (await g.ReadAsync<CampaignRow>()).AsList();
        return (leads, campaigns);
    }

    private async Task<List<ChannelRow>?> LoadChannelsAsync(SqlConnection c, Ctx x, CancellationToken ct)
    {
        if (_user.DataScope != DataScope.All) return null;   // delivery logs have no owner
        var m = MessageMetrics;
        var sql = $@"
SELECT m.Channel,
       SUM(CASE WHEN {m["sent"]} THEN 1 ELSE 0 END) AS Sent, SUM(CASE WHEN {m["delivered"]} THEN 1 ELSE 0 END) AS Delivered,
       SUM(CASE WHEN {m["opened"]} THEN 1 ELSE 0 END) AS Opened, SUM(CASE WHEN {m["clicked"]} THEN 1 ELSE 0 END) AS Clicked,
       SUM(CASE WHEN {m["bounced"]} THEN 1 ELSE 0 END) AS Bounced, SUM(CASE WHEN {m["failed"]} THEN 1 ELSE 0 END) AS Failed,
       SUM(CASE WHEN {m["blocked"]} THEN 1 ELSE 0 END) AS Blocked, ISNULL(SUM(m.Cost), 0) AS Cost
FROM {MessageFrom}
WHERE m.CreatedAt >= @from AND m.CreatedAt < @to
GROUP BY m.Channel;";
        var rows = (await c.QueryAsync<ChannelRow>(new CommandDefinition(sql, x.P, cancellationToken: ct))).ToDictionary(r => r.Channel);
        return MessageChannels.Select(ch => rows.TryGetValue(ch, out var r) ? r : new ChannelRow { Channel = ch }).ToList();
    }

    private sealed record CampaignTotals(decimal Cost, int Leads, int Converted, int Won);

    private static Dictionary<string, List<LeadRow>> LeadsByCampaign(List<LeadRow> leads) =>
        leads.Where(l => l.UtmCampaign is not null).GroupBy(l => l.UtmCampaign!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

    private static CampaignTotals Totals(List<CampaignRow> campaigns, Dictionary<string, List<LeadRow>> byCampaign)
    {
        var leads = campaigns.SelectMany(c => byCampaign.TryGetValue(c.Code, out var l) ? l : new List<LeadRow>()).ToList();
        return new CampaignTotals(campaigns.Sum(c => c.TotalCost), leads.Count, leads.Count(l => l.Converted), leads.Count(l => l.Won));
    }

    public async Task<MarketingEfficiency> GetMarketingEfficiencyAsync(ReportFilter filter, CancellationToken ct = default)
    {
        var x = Prepare(AnalyticsReportNames.Marketing, filter);
        await using var c = await _db.OpenAsync(ct);
        var (leads, campaigns) = await LoadMarketingAsync(c, x, ct);
        var channels = await LoadChannelsAsync(c, x, ct);
        var t = Totals(campaigns, LeadsByCampaign(leads));
        var email = channels?.Single(r => r.Channel == "EMAIL");
        return new MarketingEfficiency(t.Cost, t.Leads, t.Won, Ratio(t.Cost, t.Leads), Ratio(t.Cost, t.Won),
            email is null ? null : Rate(email.Opened, email.Sent), email is null ? null : Rate(email.Clicked, email.Sent));
    }

    private async Task<ReportBook> MarketingAsync(Ctx x, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var (all, campaigns) = await LoadMarketingAsync(c, x, ct);
        var channels = await LoadChannelsAsync(c, x, ct);
        var period = all.Where(l => l.InPeriod).ToList();
        var byCampaign = LeadsByCampaign(all);
        var t = Totals(campaigns, byCampaign);
        int leads = period.Count, converted = period.Count(l => l.Converted), won = period.Count(l => l.Won);
        var email = channels?.Single(r => r.Channel == "EMAIL");
        const string K = "leads", CK = "campaign-leads";

        var kpis = new List<ReportKpi>
        {
            new("leads", "Lead mới", leads, "number", Drill(K)),
            new("converted", "Chuyển thành cơ hội", converted, "number", Drill(K, ("stage", "converted"))),
            new("won", "Lead thắng", won, "number", Drill(K, ("stage", "won"))),
            new("conversionRate", "Tỷ lệ Lead → Cơ hội (%)", Rate(converted, leads), "percent"),
            new("winRate", "Tỷ lệ Lead → Thắng (%)", Rate(won, leads), "percent"),
            new("campaignCost", "Chi phí chiến dịch", t.Cost, "money"),
            new("costPerLead", "Chi phí / Lead (CPL)", Ratio(t.Cost, t.Leads), "money"),
            new("costPerWon", "Chi phí / Hợp đồng thắng", Ratio(t.Cost, t.Won), "money"),
        };
        if (email is not null)
        {
            kpis.Add(new("emailOpenRate", "Tỷ lệ mở email (%)", Rate(email.Opened, email.Sent), "percent"));
            kpis.Add(new("emailClickRate", "Tỷ lệ click email (%)", Rate(email.Clicked, email.Sent), "percent"));
        }

        var sections = new List<ReportSection>();
        var stageCounts = new[] { ("LEADS", leads, (string?)null), ("CONVERTED", converted, "converted"), ("WON", won, "won") };
        sections.Add(new ReportSection("funnel", "Phễu chuyển đổi Lead → Cơ hội → Thắng",
            new[] { Col("stage", "Giai đoạn"), Col("count", "Số lead", "number"), Col("rateFromPrevious", "Tỷ lệ so với bước trước (%)", "percent"), Col("rateFromLeads", "Tỷ lệ so với lead (%)", "percent") },
            stageCounts.Select((s, i) => WithDrills(Row(("stage", s.Item1), ("count", s.Item2),
                ("rateFromPrevious", i == 0 ? null : Rate(s.Item2, stageCounts[i - 1].Item2)), ("rateFromLeads", i == 0 ? null : Rate(s.Item2, leads))),
                ("count", Drill(K, ("stage", s.Item3))))).ToList(),
            new Dictionary<string, object?>()));

        IDictionary<string, object?> LeadGroup(string keyColumn, string? keyValue, List<LeadRow> rows, string drillParam, string? drillValue) =>
            WithDrills(Row((keyColumn, keyValue), ("leads", rows.Count), ("converted", rows.Count(l => l.Converted)), ("won", rows.Count(l => l.Won)),
                    ("conversionRate", Rate(rows.Count(l => l.Converted), rows.Count)), ("winRate", Rate(rows.Count(l => l.Won), rows.Count)), ("wonValue", rows.Sum(l => l.WonValue))),
                ("leads", Drill(K, (drillParam, drillValue))), ("converted", Drill(K, (drillParam, drillValue), ("stage", "converted"))),
                ("won", Drill(K, (drillParam, drillValue), ("stage", "won"))));
        ReportColumn[] GroupCols(string keyColumn, string keyTitle) => new[]
        {
            Col(keyColumn, keyTitle), Col("leads", "Số lead", "number"), Col("converted", "Chuyển đổi", "number"), Col("won", "Thắng", "number"),
            Col("conversionRate", "Tỷ lệ chuyển đổi (%)", "percent"), Col("winRate", "Tỷ lệ thắng (%)", "percent"), Col("wonValue", "Giá trị thắng", "money"),
        };
        Dictionary<string, object?> GroupTotals(List<LeadRow> rows) => new()
        {
            ["leads"] = rows.Count, ["converted"] = rows.Count(l => l.Converted), ["won"] = rows.Count(l => l.Won), ["wonValue"] = rows.Sum(l => l.WonValue),
            ["conversionRate"] = Rate(rows.Count(l => l.Converted), rows.Count), ["winRate"] = Rate(rows.Count(l => l.Won), rows.Count),
        };

        sections.Add(new ReportSection("bySource", "Lead theo nguồn", GroupCols("sourceChannel", "Nguồn"),
            period.GroupBy(l => l.SourceChannel).OrderByDescending(g => g.Count())
                .Select(g => LeadGroup("sourceChannel", g.Key, g.ToList(), "source", KeyOf(g.Key))).ToList(), GroupTotals(period)));
        sections.Add(new ReportSection("byUtmCampaign", "Lead theo mã chiến dịch (utm_campaign)", GroupCols("utmCampaign", "Mã chiến dịch"),
            period.GroupBy(l => l.UtmCampaign?.ToUpperInvariant()).OrderByDescending(g => g.Count())
                .Select(g => LeadGroup("utmCampaign", g.First().UtmCampaign, g.ToList(), "utm", KeyOf(g.Key))).ToList(), GroupTotals(period)));

        sections.Add(new ReportSection("byCampaign", "Hiệu quả chiến dịch (CPL, chi phí / hợp đồng thắng)", new[]
            {
                Col("code", "Mã"), Col("name", "Chiến dịch"), Col("channel", "Kênh"), Col("status", "Trạng thái"), Col("startAt", "Bắt đầu", "date"),
                Col("budget", "Ngân sách", "money"), Col("totalCost", "Chi phí", "money"), Col("budgetUsedPercent", "% ngân sách", "percent"),
                Col("leads", "Lead", "number"), Col("converted", "Chuyển đổi", "number"), Col("won", "Thắng", "number"),
                Col("costPerLead", "CPL", "money"), Col("costPerWon", "Chi phí / thắng", "money"),
            },
            campaigns.Select(cp =>
            {
                var l = byCampaign.TryGetValue(cp.Code, out var list) ? list : new List<LeadRow>();
                int n = l.Count, cv = l.Count(r => r.Converted), w = l.Count(r => r.Won);
                return WithLink(WithDrills(Row(("code", cp.Code), ("name", cp.Name), ("channel", cp.Channel), ("status", cp.Status), ("startAt", cp.StartAt),
                        ("budget", cp.Budget), ("totalCost", cp.TotalCost), ("budgetUsedPercent", cp.Budget is > 0 ? Math.Round(100m * cp.TotalCost / cp.Budget.Value, 1) : null),
                        ("leads", n), ("converted", cv), ("won", w), ("costPerLead", Ratio(cp.TotalCost, n)), ("costPerWon", Ratio(cp.TotalCost, w))),
                    ("leads", Drill(CK, ("campaign", cp.Code))), ("converted", Drill(CK, ("campaign", cp.Code), ("stage", "converted"))),
                    ("won", Drill(CK, ("campaign", cp.Code), ("stage", "won")))), $"/marketing/campaigns/{cp.Id}");
            }).ToList(),
            new Dictionary<string, object?>
            {
                ["budget"] = campaigns.Sum(cp => cp.Budget ?? 0m), ["totalCost"] = t.Cost, ["leads"] = t.Leads, ["converted"] = t.Converted, ["won"] = t.Won,
                ["costPerLead"] = Ratio(t.Cost, t.Leads), ["costPerWon"] = Ratio(t.Cost, t.Won),
            }));

        if (channels is not null)
        {
            var canDrill = _user.Has(Permissions.MessagingManage);
            IDictionary<string, object?> ChannelRow(ChannelRow r, string? channel)
            {
                var row = Row(("channel", r.Channel), ("sent", r.Sent), ("delivered", r.Delivered), ("opened", r.Opened), ("clicked", r.Clicked),
                    ("bounced", r.Bounced), ("failed", r.Failed), ("blocked", r.Blocked), ("deliveryRate", Rate(r.Delivered, r.Sent)), ("openRate", Rate(r.Opened, r.Sent)),
                    ("clickRate", Rate(r.Clicked, r.Sent)), ("bounceRate", Rate(r.Bounced, r.Sent)), ("cost", r.Cost));
                return canDrill && channel is not null
                    ? WithDrills(row, MessageMetrics.Keys.Select(k => (k, Drill("messages", ("channel", channel), ("metric", k)))).ToArray())
                    : row;
            }
            var sum = new ChannelRow
            {
                Channel = "", Sent = channels.Sum(r => r.Sent), Delivered = channels.Sum(r => r.Delivered), Opened = channels.Sum(r => r.Opened),
                Clicked = channels.Sum(r => r.Clicked), Bounced = channels.Sum(r => r.Bounced), Failed = channels.Sum(r => r.Failed), Blocked = channels.Sum(r => r.Blocked),
                Cost = channels.Sum(r => r.Cost)
            };
            var totals = ChannelRow(sum, null);
            totals.Remove("channel");
            sections.Add(new ReportSection("messages", "Hiệu quả Email / Zalo / SMS", new[]
                {
                    Col("channel", "Kênh"), Col("sent", "Đã gửi", "number"), Col("delivered", "Đã nhận", "number"), Col("opened", "Đã mở", "number"),
                    Col("clicked", "Đã click", "number"), Col("bounced", "Bounce", "number"), Col("failed", "Lỗi", "number"), Col("blocked", "Bị chặn", "number"),
                    Col("deliveryRate", "Tỷ lệ nhận (%)", "percent"), Col("openRate", "Tỷ lệ mở (%)", "percent"), Col("clickRate", "Tỷ lệ click (%)", "percent"),
                    Col("bounceRate", "Tỷ lệ bounce (%)", "percent"), Col("cost", "Chi phí gửi", "money"),
                },
                channels.Select(r => ChannelRow(r, r.Channel)).ToList(), totals));
        }

        var notes = new List<string>
        {
            "Lead: tạo trong kỳ, không tính lead trùng; chuyển đổi = đã tạo cơ hội; thắng = có cơ hội ở giai đoạn WON.",
            "Chiến dịch: bắt đầu trong kỳ; chi phí = chi phí thực tế nhập trên chiến dịch + chi phí gửi tin; lead quy về chiến dịch theo utm_campaign = mã chiến dịch.",
        };
        notes.Add(channels is null
            ? "Hiệu quả Email/Zalo/SMS chỉ hiển thị với phạm vi dữ liệu toàn công ty."
            : "Tỷ lệ nhận/mở/click/bounce tính trên số tin đã gửi trong kỳ; bộ lọc người phụ trách, dòng sản phẩm, khách hàng không áp dụng cho nhật ký gửi tin.");
        return new ReportBook(AnalyticsReportNames.Marketing, "Báo cáo Marketing", x.From, x.To, kpis, sections, notes);
    }

    private async Task<ReportTable> MarketingDrillAsync(Ctx x, string kind, DrillArgs d, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        if (kind == "messages") return await MessagesDrillAsync(c, x, d, ct);
        if (kind is not ("leads" or "campaign-leads")) throw UnknownDrill(AnalyticsReportNames.Marketing, kind);

        var (all, campaigns) = await LoadMarketingAsync(c, x, ct);
        var stage = d.OneOf("stage", "converted", "won");
        IEnumerable<LeadRow> rows;
        string title;
        if (kind == "leads")
        {
            var source = d.Text("source", 30)?.ToUpperInvariant();
            var utm = d.Text("utm", 200)?.ToUpperInvariant();
            rows = all.Where(l => l.InPeriod && Matches(source, l.SourceChannel) && Matches(utm, l.UtmCampaign?.ToUpperInvariant()));
            title = "Danh sách lead";
        }
        else
        {
            var code = d.Text("campaign", 50) ?? throw ValidationException.For("campaign", "campaign is required.");
            var campaign = campaigns.FirstOrDefault(cp => string.Equals(cp.Code, code, StringComparison.OrdinalIgnoreCase));
            rows = campaign is null ? Enumerable.Empty<LeadRow>() : all.Where(l => string.Equals(l.UtmCampaign, campaign.Code, StringComparison.OrdinalIgnoreCase));
            title = $"Lead của chiến dịch {code}";
        }
        if (stage == "converted") rows = rows.Where(l => l.Converted);
        if (stage == "won") rows = rows.Where(l => l.Won);
        var list = rows.OrderByDescending(l => l.CreatedAt).ToList();
        return DrillTable(AnalyticsReportNames.Marketing, kind, title, x, new[]
            {
                Col("code", "Mã"), Col("fullName", "Họ tên"), Col("companyName", "Công ty"), Col("sourceChannel", "Nguồn"), Col("utmCampaign", "Chiến dịch"),
                Col("status", "Trạng thái"), Col("ownerName", "Phụ trách"), Col("createdAt", "Ngày tạo", "date"), Col("wonValue", "Giá trị thắng", "money"),
            },
            list.Select(l => WithLink(Row(("code", l.Code), ("fullName", l.FullName), ("companyName", l.CompanyName), ("sourceChannel", l.SourceChannel),
                ("utmCampaign", l.UtmCampaign), ("status", l.Status), ("ownerName", l.OwnerName), ("createdAt", l.CreatedAt), ("wonValue", l.WonValue)), $"/leads/{l.Id}")).ToList(),
            new Dictionary<string, object?> { ["wonValue"] = list.Sum(l => l.WonValue) });
    }

    private async Task<ReportTable> MessagesDrillAsync(SqlConnection c, Ctx x, DrillArgs d, CancellationToken ct)
    {
        // individual deliveries (recipients, subjects) are the messaging logs: organisation-wide scope and messaging.manage
        if (_user.DataScope != DataScope.All || !_user.Has(Permissions.MessagingManage)) throw new ForbiddenException();
        var channel = d.Code("channel", MessageChannels) ?? throw ValidationException.For("channel", "channel is required.");
        var metric = d.OneOf("metric", MessageMetrics.Keys.ToArray()) ?? "sent";
        x.P.Add("channel", channel);
        x.P.Add("take", MaxDrillRows + 1);
        var rows = (await c.QueryAsync<(long Id, string Channel, string Recipient, string? Subject, string? TemplateCode, string Status, string? EntityType, long? EntityId, DateTime CreatedAt, decimal? Cost)>(
            new CommandDefinition($@"
SELECT TOP (@take) m.Id, m.Channel, m.Recipient, m.Subject, m.TemplateCode, m.Status, m.EntityType, m.EntityId, m.CreatedAt, m.Cost
FROM {MessageFrom}
WHERE m.CreatedAt >= @from AND m.CreatedAt < @to AND m.Channel = @channel AND {MessageMetrics[metric]}
ORDER BY m.CreatedAt DESC, m.Id DESC", x.P, cancellationToken: ct))).ToList();
        static string? Link(string? type, long? id) => id is null ? null : type switch
        {
            "CAMPAIGN" => $"/marketing/campaigns/{id}", "LEAD" => $"/leads/{id}", "CUSTOMER" => $"/customers/{id}", "CONTRACT" => $"/contracts/{id}",
            "TICKET" => $"/tickets/{id}", "OPPORTUNITY" => $"/opportunities/{id}", "QUOTATION" => $"/quotations/{id}", "PROJECT" => $"/projects/{id}",
            _ => null
        };
        return DrillTable(AnalyticsReportNames.Marketing, "messages", $"Tin {channel} - {metric}", x, new[]
            {
                Col("createdAt", "Thời gian", "date"), Col("channel", "Kênh"), Col("recipient", "Người nhận"), Col("subject", "Tiêu đề"), Col("templateCode", "Mẫu"),
                Col("status", "Trạng thái"), Col("entityType", "Đối tượng"), Col("cost", "Chi phí", "money"),
            },
            rows.Select(r =>
            {
                var row = Row(("createdAt", r.CreatedAt), ("channel", r.Channel), ("recipient", r.Recipient), ("subject", r.Subject), ("templateCode", r.TemplateCode),
                    ("status", r.Status), ("entityType", r.EntityType), ("cost", r.Cost));
                var link = Link(r.EntityType, r.EntityId);
                return link is null ? row : WithLink(row, link);
            }).ToList(),
            new Dictionary<string, object?> { ["cost"] = rows.Sum(r => r.Cost ?? 0m) });
    }
}
