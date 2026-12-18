using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Reporting;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>
/// Renewal report from the warranty and maintenance end dates of signed contracts (SIGNED, IN_PROGRESS, COMPLETED, LIQUIDATED), scoped on
/// the contract owner and filtered by owner, customer and product line (a contract item of that line). Each warranty / maintenance end
/// date in the period is one service to renew. Outcome: RENEWED when a signed RENEWAL contract has this contract as parent; otherwise
/// LOST once the end date has passed, PENDING before it. Renewal rate = renewed / (renewed + lost). Default period: this month + 11 months.
/// </summary>
public sealed partial class AnalyticsReportService
{
    private sealed class RenewalRow
    {
        public long ContractId { get; set; }
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public long CustomerId { get; set; }
        public string CustomerName { get; set; } = "";
        public string? OwnerName { get; set; }
        public string Kind { get; set; } = "";
        public DateTime EndDate { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal MaintenanceAmount { get; set; }
        public long? RenewalContractId { get; set; }
        public string? RenewalCode { get; set; }
        public decimal? RenewalAmount { get; set; }
        public DateTime? RenewalSignedAt { get; set; }
        public string Outcome { get; set; } = "";
        public string Month => EndDate.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
    }

    private const string RenewedStatuses = "('SIGNED','IN_PROGRESS','COMPLETED','LIQUIDATED')";
    private static readonly string[] RenewalKinds = { "WARRANTY", "MAINTENANCE" };
    private static readonly string[] RenewalOutcomes = { "RENEWED", "LOST", "PENDING" };

    private async Task<List<RenewalRow>> LoadRenewalsAsync(SqlConnection c, Ctx x, CancellationToken ct)
    {
        var sql = $@"
WITH s AS (
    SELECT c.Id, 'WARRANTY' AS Kind, c.WarrantyEndDate AS EndDate FROM sales.Contracts c WHERE c.WarrantyEndDate IS NOT NULL
    UNION ALL
    SELECT c.Id, 'MAINTENANCE', c.MaintenanceEndDate FROM sales.Contracts c WHERE c.MaintenanceEndDate IS NOT NULL)
SELECT c.Id AS ContractId, c.Code, c.Title, c.CustomerId, cu.Name AS CustomerName, u.FullName AS OwnerName, s.Kind, CAST(s.EndDate AS DATETIME2) AS EndDate,
       c.TotalAmount, ISNULL((SELECT SUM(ci.LineTotal) FROM sales.ContractItems ci WHERE ci.ContractId = c.Id AND ci.ItemType = 'MAINTENANCE'), 0) AS MaintenanceAmount,
       r.Id AS RenewalContractId, r.Code AS RenewalCode, r.TotalAmount AS RenewalAmount, r.SignedAt AS RenewalSignedAt
FROM s
JOIN sales.Contracts c ON c.Id = s.Id
JOIN crm.Customers cu ON cu.Id = c.CustomerId
LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId
OUTER APPLY (SELECT TOP 1 r.Id, r.Code, r.TotalAmount, r.SignedAt FROM sales.Contracts r
             WHERE r.ParentContractId = c.Id AND r.ContractType = 'RENEWAL' AND r.IsDeleted = 0 AND r.Status IN {RenewedStatuses}
             ORDER BY r.SignedAt, r.Id) r
WHERE c.IsDeleted = 0 AND c.Status IN {RenewedStatuses} AND {Scope(x, "c.OwnerUserId")}
  AND (@owner IS NULL OR c.OwnerUserId = @owner) AND (@cust IS NULL OR c.CustomerId = @cust)
  AND (@pl IS NULL OR EXISTS (SELECT 1 FROM sales.ContractItems cix JOIN crm.Products px ON px.Id = cix.ProductId WHERE cix.ContractId = c.Id AND px.ProductLine = @pl))
  AND s.EndDate >= CAST(@from AS DATE) AND s.EndDate < @to
ORDER BY s.EndDate, c.Id, s.Kind;";
        var rows = (await c.QueryAsync<RenewalRow>(new CommandDefinition(sql, x.P, cancellationToken: ct))).AsList();
        foreach (var r in rows) r.Outcome = r.RenewalContractId is not null ? "RENEWED" : r.EndDate < x.Today ? "LOST" : "PENDING";
        return rows;
    }

    private async Task<ReportBook> RenewalsAsync(Ctx x, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var rows = await LoadRenewalsAsync(c, x, ct);
        const string K = "contracts";
        int renewed = rows.Count(r => r.Outcome == "RENEWED"), lost = rows.Count(r => r.Outcome == "LOST"), pending = rows.Count(r => r.Outcome == "PENDING");
        var soon = rows.Count(r => r.Outcome == "PENDING" && r.EndDate <= x.Today.AddDays(90));
        var kpis = new List<ReportKpi>
        {
            new("expiring", "Dịch vụ hết hạn trong kỳ", rows.Count, "number", Drill(K)),
            new("renewed", "Đã gia hạn", renewed, "number", Drill(K, ("outcome", "RENEWED"))),
            new("lost", "Không gia hạn (đã hết hạn)", lost, "number", Drill(K, ("outcome", "LOST"))),
            new("pending", "Chưa đến hạn", pending, "number", Drill(K, ("outcome", "PENDING"))),
            new("expiringIn90Days", "Sắp hết hạn trong 90 ngày", soon, "number", Drill(K, ("outcome", "PENDING"), ("within", "90"))),
            new("renewalRate", "Tỷ lệ gia hạn (%)", Rate(renewed, renewed + lost), "percent"),
            new("maintenanceValue", "Giá trị bảo trì đến hạn", rows.Where(r => r.Kind == "MAINTENANCE").Sum(r => r.MaintenanceAmount), "money"),
            new("renewedAmount", "Giá trị hợp đồng gia hạn", rows.Where(r => r.RenewalAmount is not null).GroupBy(r => r.RenewalContractId).Sum(g => g.First().RenewalAmount!.Value), "money"),
        };

        var byMonth = rows.GroupBy(r => (r.Month, r.Kind)).OrderBy(g => g.Key.Month).ThenBy(g => Array.IndexOf(RenewalKinds, g.Key.Kind)).Select(g =>
        {
            var list = g.ToList();
            int rn = list.Count(r => r.Outcome == "RENEWED"), ls = list.Count(r => r.Outcome == "LOST");
            (string, string?)[] key = { ("month", g.Key.Month), ("kind", g.Key.Kind) };
            return WithDrills(Row(("month", g.Key.Month), ("kind", g.Key.Kind), ("expiring", list.Count), ("renewed", rn), ("lost", ls),
                    ("pending", list.Count(r => r.Outcome == "PENDING")), ("renewalRate", Rate(rn, rn + ls)),
                    ("maintenanceValue", g.Key.Kind == "MAINTENANCE" ? list.Sum(r => r.MaintenanceAmount) : null)),
                ("expiring", Drill(K, key)), ("renewed", Drill(K, key.Append(("outcome", "RENEWED")).ToArray())),
                ("lost", Drill(K, key.Append(("outcome", "LOST")).ToArray())), ("pending", Drill(K, key.Append(("outcome", "PENDING")).ToArray())));
        }).ToList();

        var sections = new List<ReportSection>
        {
            new("byMonth", "Bảo hành / bảo trì hết hạn theo tháng", new[]
                {
                    Col("month", "Tháng"), Col("kind", "Dịch vụ"), Col("expiring", "Hết hạn", "number"), Col("renewed", "Đã gia hạn", "number"), Col("lost", "Không gia hạn", "number"),
                    Col("pending", "Chưa đến hạn", "number"), Col("renewalRate", "Tỷ lệ gia hạn (%)", "percent"), Col("maintenanceValue", "Giá trị bảo trì", "money"),
                },
                byMonth, new Dictionary<string, object?>
                {
                    ["expiring"] = rows.Count, ["renewed"] = renewed, ["lost"] = lost, ["pending"] = pending, ["renewalRate"] = Rate(renewed, renewed + lost),
                    ["maintenanceValue"] = rows.Where(r => r.Kind == "MAINTENANCE").Sum(r => r.MaintenanceAmount),
                }),
            new("contracts", "Danh sách dịch vụ đến hạn", RenewalColumns(), rows.Select(RenewalListRow).ToList(), new Dictionary<string, object?>()),
        };
        var notes = new List<string>
        {
            "Mỗi ngày hết hạn bảo hành / bảo trì của hợp đồng đã ký là một dịch vụ cần gia hạn; người phụ trách = người phụ trách hợp đồng.",
            "Đã gia hạn: có hợp đồng loại RENEWAL đã ký với hợp đồng gốc là hợp đồng này. Không gia hạn: đã quá ngày hết hạn mà chưa có hợp đồng gia hạn.",
        };
        return new ReportBook(AnalyticsReportNames.Renewals, "Báo cáo gia hạn bảo hành / bảo trì", x.From, x.To, kpis, sections, notes);
    }

    private static ReportColumn[] RenewalColumns() => new[]
    {
        Col("code", "Hợp đồng"), Col("title", "Tên hợp đồng"), Col("customerName", "Khách hàng"), Col("ownerName", "Phụ trách"), Col("kind", "Dịch vụ"),
        Col("endDate", "Ngày hết hạn", "date"), Col("outcome", "Kết quả"), Col("maintenanceAmount", "Giá trị bảo trì", "money"),
        Col("renewalCode", "HĐ gia hạn"), Col("renewalAmount", "Giá trị gia hạn", "money"),
    };

    private static IDictionary<string, object?> RenewalListRow(RenewalRow r) => WithLink(Row(("code", r.Code), ("title", r.Title), ("customerName", r.CustomerName),
        ("ownerName", r.OwnerName), ("kind", r.Kind), ("endDate", r.EndDate), ("outcome", r.Outcome), ("maintenanceAmount", r.Kind == "MAINTENANCE" ? r.MaintenanceAmount : null),
        ("renewalCode", r.RenewalCode), ("renewalAmount", r.RenewalAmount)), $"/contracts/{r.ContractId}");

    private async Task<ReportTable> RenewalsDrillAsync(Ctx x, string kind, DrillArgs d, CancellationToken ct)
    {
        if (kind != "contracts") throw UnknownDrill(AnalyticsReportNames.Renewals, kind);
        var month = d.Raw("month");
        if (month is not null && !System.Text.RegularExpressions.Regex.IsMatch(month, @"^\d{4}-\d{2}$")) throw ValidationException.For("month", "month must be yyyy-MM.");
        var serviceKind = d.Code("kind", RenewalKinds);
        var outcome = d.Code("outcome", RenewalOutcomes);
        var within = d.Raw("within");
        int? withinDays = within is null ? null : int.TryParse(within, out var w) && w is > 0 and <= 3660 ? w : throw ValidationException.For("within", "within must be a number of days.");
        await using var c = await _db.OpenAsync(ct);
        var rows = await LoadRenewalsAsync(c, x, ct);
        var list = rows.Where(r => (month is null || r.Month == month) && Matches(serviceKind, r.Kind) && Matches(outcome, r.Outcome)
            && (withinDays is null || r.EndDate <= x.Today.AddDays(withinDays.Value))).ToList();
        return DrillTable(AnalyticsReportNames.Renewals, kind, "Dịch vụ đến hạn gia hạn", x, RenewalColumns(), list.Select(RenewalListRow).ToList(),
            new Dictionary<string, object?> { ["maintenanceAmount"] = list.Sum(r => r.Kind == "MAINTENANCE" ? r.MaintenanceAmount : 0m) });
    }
}
