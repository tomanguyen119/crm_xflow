using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Reporting;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>Dashboard names accepted by the export endpoint (GET /api/v1/dashboard/{name}/export?format=xlsx|pdf).</summary>
public static class DashboardNames
{
    public const string Executive = "executive", Sales = "sales", Marketing = "marketing";
    public static readonly string[] All = { Executive, Sales, Marketing };
}

/// <summary>
/// Dashboards rendered as a <see cref="ReportBook"/> (KPI tiles + one section per chart) so they are exported with the same Excel / PDF
/// writers as the analytics reports. The figures are those of the dashboard endpoints (same service call, filters and data scope).
/// </summary>
public sealed partial class ReportingService
{
    public async Task<ReportBook> GetDashboardBookAsync(string dashboard, ReportFilter f, CancellationToken ct = default)
    {
        dashboard = (dashboard ?? "").Trim().ToLowerInvariant();
        var book = dashboard switch
        {
            DashboardNames.Executive => ExecutiveBook(await GetExecutiveAsync(f, ct)),
            DashboardNames.Sales => SalesBook(await GetSalesAsync(f, ct)),
            DashboardNames.Marketing => MarketingBook(await GetMarketingAsync(f, ct)),
            _ => throw new NotFoundException("Dashboard", dashboard)
        };
        return book with { Notes = book.Notes.Concat(FilterNotes(f)).ToList() };
    }

    private static IEnumerable<string> FilterNotes(ReportFilter f)
    {
        if (f.OwnerUserId is not null) yield return $"Lọc theo người phụ trách #{f.OwnerUserId}.";
        if (f.ProductLine is not null) yield return $"Lọc theo dòng sản phẩm {f.ProductLine}.";
    }

    private static ReportKpi K(string key, string title, decimal? value, string type = "number") => new(key, title, value, type);
    private static ReportColumn Col(string key, string title, string type = "text") => new(key, title, type);

    private static ReportSection Section(string key, string title, ReportColumn[] cols, IEnumerable<IDictionary<string, object?>> rows, IDictionary<string, object?>? totals = null) =>
        new(key, title, cols, rows.ToList(), totals ?? new Dictionary<string, object?>());

    private static ReportBook ExecutiveBook(ExecutiveDashboard d)
    {
        var k = new List<ReportKpi>
        {
            K("leadsTotal", "Tổng lead", d.Leads.Total), K("leadsNew", "Lead mới trong kỳ", d.Leads.NewInPeriod),
            K("leadsQualified", "Lead tiềm năng (đạt chuẩn)", d.Leads.Qualified), K("leadsHot", "Lead nóng", d.Leads.Hot),
            K("customers", "Số khách hàng", d.Customers.Total), K("customersActive", "Khách hàng đang hoạt động", d.Customers.Active),
            K("openOpportunities", "Cơ hội bán hàng đang mở", d.Opportunities.OpenCount), K("pipelineValue", "Tổng giá trị pipeline", d.Opportunities.PipelineValue, "money"),
            K("weightedValue", "Pipeline gia quyền", d.Opportunities.WeightedValue, "money"),
            K("signedContracts", "Hợp đồng ký trong kỳ", d.Revenue.SignedContracts), K("signedRevenue", "Doanh thu đã ký", d.Revenue.SignedRevenue, "money"),
            K("collectedRevenue", "Doanh thu đã thu", d.Revenue.CollectedRevenue, "money"),
        };
        if (d.Receivables is { } r)
        {
            k.Add(K("receivables", "Công nợ phải thu", r.Outstanding, "money"));
            k.Add(K("receivablesOverdue", "Công nợ quá hạn", r.Overdue, "money"));
        }
        k.Add(K("quotationsAwaiting", "Báo giá chờ phản hồi", d.QuotationsAwaitingResponse.Count));
        k.Add(K("quotationsAwaitingAmount", "Giá trị báo giá chờ phản hồi", d.QuotationsAwaitingResponse.Amount, "money"));
        k.Add(K("contractsAwaitingSignature", "Hợp đồng chờ ký", d.ContractsAwaitingSignature.Count));
        k.Add(K("contractsAwaitingSignatureAmount", "Giá trị hợp đồng chờ ký", d.ContractsAwaitingSignature.Amount, "money"));
        k.Add(K("tasksOpen", "Công việc đang mở", d.Tasks.Open));
        k.Add(K("tasksOverdue", "Công việc quá hạn", d.Tasks.Overdue));
        k.Add(K("contractsUpForRenewal", "Hợp đồng sắp gia hạn (90 ngày)", d.ContractsUpForRenewal));
        k.Add(K("renewalTerms", "Dịch vụ hết hạn trong 90 ngày", d.RenewalTermsExpiringIn90Days));
        if (d.Delivery is { } dl)
        {
            if (dl.ProjectsInProgress is not null) k.Add(K("projectsInProgress", "Dự án đang triển khai", dl.ProjectsInProgress));
            if (dl.LateProjects is not null) k.Add(K("lateProjects", "Dự án trễ hạn", dl.LateProjects));
            if (dl.OpenTickets is not null) k.Add(K("openTickets", "Ticket đang mở", dl.OpenTickets));
        }
        var notes = new List<string>
        {
            "Doanh thu đã ký: hợp đồng SIGNED / IN_PROGRESS / COMPLETED theo ngày ký; đã thu: thanh toán đã xác nhận (trừ hoàn tiền) theo ngày thu.",
            "Hợp đồng sắp gia hạn: hợp đồng có dịch vụ gia hạn (bảo trì bản quyền, hosting, hỗ trợ, bảo hành) đang hiệu lực, hết hạn trong 90 ngày tới.",
        };
        return new ReportBook(DashboardNames.Executive, "Executive Dashboard", d.Period.From, d.Period.To, k, Array.Empty<ReportSection>(), notes);
    }

    private static ReportBook SalesBook(SalesDashboard d)
    {
        var k = new List<ReportKpi>
        {
            K("leadsCreated", "Lead tạo trong kỳ", d.Conversion.LeadsCreated), K("leadsConverted", "Lead chuyển đổi", d.Conversion.LeadsConverted),
            K("leadToOpportunityRate", "Tỷ lệ lead → cơ hội (%)", d.Conversion.LeadToOpportunityRate, "percent"),
            K("opportunityToWonRate", "Tỷ lệ cơ hội → thắng (%)", d.Conversion.OpportunityToWonRate, "percent"),
            K("wonCount", "Cơ hội thắng", d.WinLoss.WonCount), K("wonValue", "Giá trị thắng", d.WinLoss.WonValue, "money"),
            K("lostCount", "Cơ hội thua", d.WinLoss.LostCount), K("winRate", "Tỷ lệ thắng (%)", d.WinLoss.WinRate, "percent"),
            K("pipelineValue", "Giá trị pipeline", d.PipelineByStage.Sum(s => s.Value), "money"),
            K("quotations", "Số lượng báo giá", d.Quotations.Sum(s => s.Count)),
        };
        var sections = new List<ReportSection>
        {
            Section("revenueByOwner", "Doanh thu theo nhân viên",
                new[] { Col("ownerName", "Nhân viên"), Col("contractCount", "Số HĐ", "number"), Col("signedAmount", "Doanh số ký", "money"), Col("collectedAmount", "Đã thu", "money") },
                d.RevenueByOwner.Select(r => Row(("ownerName", r.OwnerName ?? "(Chưa phân công)"), ("contractCount", r.ContractCount), ("signedAmount", r.SignedAmount), ("collectedAmount", r.CollectedAmount))),
                Row(("contractCount", d.RevenueByOwner.Sum(r => r.ContractCount)), ("signedAmount", d.RevenueByOwner.Sum(r => r.SignedAmount)), ("collectedAmount", d.RevenueByOwner.Sum(r => r.CollectedAmount)))),
            Section("revenueByProduct", "Doanh thu theo sản phẩm",
                new[] { Col("productName", "Sản phẩm"), Col("productLine", "Dòng SP"), Col("contractCount", "Số HĐ", "number"), Col("amount", "Doanh số", "money") },
                d.RevenueByProduct.Select(r => Row(("productName", r.ProductName ?? "(Hạng mục không gắn sản phẩm)"), ("productLine", r.ProductLine), ("contractCount", r.ContractCount), ("amount", r.Amount))),
                Row(("amount", d.RevenueByProduct.Sum(r => r.Amount)))),
            Section("revenueByMonth", "Doanh thu theo tháng",
                new[] { Col("month", "Tháng"), Col("contractCount", "Số HĐ ký", "number"), Col("signedAmount", "Doanh số ký", "money"), Col("collectedAmount", "Đã thu", "money") },
                d.RevenueByMonth.Select(r => Row(("month", r.Month), ("contractCount", r.ContractCount), ("signedAmount", r.SignedAmount), ("collectedAmount", r.CollectedAmount)))),
            Section("pipelineByStage", "Giá trị pipeline theo giai đoạn",
                new[] { Col("stage", "Giai đoạn"), Col("count", "Số cơ hội", "number"), Col("value", "Giá trị", "money"), Col("weightedValue", "Gia quyền", "money") },
                d.PipelineByStage.Select(r => Row(("stage", r.Stage), ("count", r.Count), ("value", r.Value), ("weightedValue", r.WeightedValue))),
                Row(("count", d.PipelineByStage.Sum(r => r.Count)), ("value", d.PipelineByStage.Sum(r => r.Value)), ("weightedValue", d.PipelineByStage.Sum(r => r.WeightedValue)))),
            Section("quotations", "Báo giá theo trạng thái",
                new[] { Col("status", "Trạng thái"), Col("count", "Số báo giá", "number"), Col("amount", "Giá trị", "money") },
                d.Quotations.Select(r => Row(("status", r.Status), ("count", r.Count), ("amount", r.Amount)))),
            SourceSection(d.LeadSourceEffectiveness, "leadSourceEffectiveness", "Hiệu quả nguồn lead"),
        };
        return new ReportBook(DashboardNames.Sales, "Sales Dashboard", d.Period.From, d.Period.To, k, sections, Array.Empty<string>());
    }

    private static ReportSection SourceSection(IEnumerable<SourceRow> rows, string key, string title) => Section(key, title,
        new[]
        {
            Col("sourceChannel", "Kênh"), Col("sourceWebsite", "Website"), Col("leads", "Số lead", "number"), Col("converted", "Chuyển đổi", "number"),
            Col("conversionRate", "Tỷ lệ chuyển đổi (%)", "percent"), Col("wonValue", "Giá trị thắng", "money"),
        },
        rows.Select(r => Row(("sourceChannel", r.SourceChannel), ("sourceWebsite", r.SourceWebsite), ("leads", r.Leads), ("converted", r.Converted),
            ("conversionRate", r.ConversionRate), ("wonValue", r.WonValue))));

    private static ReportSection KeySection(IEnumerable<KeyCountRow> rows, string key, string title, string keyTitle) => Section(key, title,
        new[] { Col("key", keyTitle), Col("leads", "Số lead", "number"), Col("converted", "Chuyển đổi", "number"), Col("conversionRate", "Tỷ lệ chuyển đổi (%)", "percent") },
        rows.Select(r => Row(("key", r.Key ?? "(Không xác định)"), ("leads", r.Leads), ("converted", r.Converted), ("conversionRate", r.ConversionRate))));

    private static ReportBook MarketingBook(MarketingDashboard d)
    {
        var k = new List<ReportKpi> { K("totalLeads", "Tổng lead trong kỳ", d.TotalLeads) };
        if (d.Efficiency is { } e)
        {
            k.Add(K("campaignCost", "Chi phí chiến dịch", e.CampaignCost, "money"));
            k.Add(K("costPerLead", "Chi phí / lead", e.CostPerLead, "money"));
            k.Add(K("costPerWon", "Chi phí / hợp đồng thắng", e.CostPerWon, "money"));
            if (e.EmailOpenRate is not null) k.Add(K("emailOpenRate", "Tỷ lệ mở email (%)", e.EmailOpenRate, "percent"));
            if (e.EmailClickRate is not null) k.Add(K("emailClickRate", "Tỷ lệ click email (%)", e.EmailClickRate, "percent"));
        }
        if (d.MessageDelivery is { } md)
            foreach (var g in md.GroupBy(m => m.Channel))
            {
                var sent = g.Where(m => m.Status is "SENT" or "DELIVERED" or "OPENED" or "CLICKED").Sum(m => m.Count);
                k.Add(K($"{g.Key.ToLowerInvariant()}Sent", $"{g.Key}: gửi thành công", sent));
                k.Add(K($"{g.Key.ToLowerInvariant()}Bounced", $"{g.Key}: bị trả về (bounce)", g.Where(m => m.Status == "BOUNCED").Sum(m => m.Count)));
                k.Add(K($"{g.Key.ToLowerInvariant()}Failed", $"{g.Key}: thất bại / bị chặn", g.Where(m => m.Status is "FAILED" or "BLOCKED").Sum(m => m.Count)));
                k.Add(K($"{g.Key.ToLowerInvariant()}Clicked", $"{g.Key}: có click", g.Where(m => m.Status == "CLICKED").Sum(m => m.Count)));
            }
        var sections = new List<ReportSection>
        {
            SourceSection(d.BySource, "bySource", "Lead theo nguồn"),
            KeySection(d.ByWebsite, "byWebsite", "Lead theo website", "Website"),
            Section("byUtmCampaign", "Lead theo chiến dịch (UTM)",
                new[] { Col("utmSource", "UTM source"), Col("utmMedium", "UTM medium"), Col("utmCampaign", "UTM campaign"), Col("leads", "Số lead", "number"), Col("converted", "Chuyển đổi", "number"), Col("conversionRate", "Tỷ lệ (%)", "percent") },
                d.ByUtmCampaign.Select(r => Row(("utmSource", r.UtmSource), ("utmMedium", r.UtmMedium), ("utmCampaign", r.UtmCampaign), ("leads", r.Leads), ("converted", r.Converted), ("conversionRate", r.ConversionRate)))),
            KeySection(d.ByRequestType, "byRequestType", "Lead theo loại yêu cầu", "Loại yêu cầu"),
            KeySection(d.ByProductLine, "byProductLine", "Lead theo dòng sản phẩm", "Dòng sản phẩm"),
        };
        if (d.MessageDelivery is { } m)
            sections.Add(Section("messageDelivery", "Tin nhắn theo kênh và trạng thái",
                new[] { Col("channel", "Kênh"), Col("status", "Trạng thái"), Col("count", "Số tin", "number"), Col("cost", "Chi phí", "money") },
                m.Select(r => Row(("channel", r.Channel), ("status", r.Status), ("count", r.Count), ("cost", r.Cost)))));
        return new ReportBook(DashboardNames.Marketing, "Marketing Dashboard", d.Period.From, d.Period.To, k, sections, Array.Empty<string>());
    }
}
