namespace XFlow.Crm.Infrastructure.Reporting;

#pragma warning disable CS8618 // Dapper-materialised DTOs
public sealed record PeriodDto(DateTime From, DateTime To);

public sealed class LeadKpis { public int Total { get; set; } public int NewInPeriod { get; set; } public int Qualified { get; set; } public int Hot { get; set; } }
public sealed class CustomerKpis { public int Total { get; set; } public int Active { get; set; } }
public sealed class OpportunityKpis { public int OpenCount { get; set; } public decimal PipelineValue { get; set; } public decimal WeightedValue { get; set; } }
public sealed class RevenueKpis { public int SignedContracts { get; set; } public decimal SignedRevenue { get; set; } public decimal CollectedRevenue { get; set; } }
public sealed class ReceivableKpis { public decimal Outstanding { get; set; } public decimal Overdue { get; set; } public int OverdueInstallments { get; set; } }
public sealed class CountAmount { public int Count { get; set; } public decimal Amount { get; set; } }
public sealed class TaskKpis { public int Open { get; set; } public int Overdue { get; set; } }
/// <summary>Delivery figures on the executive dashboard; a field is null when the caller lacks projects.view / tickets.view.</summary>
public sealed class DeliveryKpis { public int? ProjectsInProgress { get; set; } public int? LateProjects { get; set; } public int? OpenTickets { get; set; } }

/// <summary>
/// Executive dashboard. <c>ContractsUpForRenewal</c> = signed contracts with at least one ACTIVE renewable service term
/// (sales.ServiceTerms: licence maintenance, hosting, support, warranty) ending within 90 days; <c>RenewalTermsExpiringIn90Days</c> = those terms.
/// </summary>
public sealed record ExecutiveDashboard(
    PeriodDto Period, LeadKpis Leads, CustomerKpis Customers, OpportunityKpis Opportunities, RevenueKpis Revenue,
    ReceivableKpis? Receivables, CountAmount QuotationsAwaitingResponse, CountAmount ContractsAwaitingSignature, TaskKpis Tasks,
    int ContractsUpForRenewal, int RenewalTermsExpiringIn90Days, DeliveryKpis? Delivery = null);

public sealed class OwnerRevenueRow
{
    public long? OwnerUserId { get; set; } public string? OwnerName { get; set; }
    public int ContractCount { get; set; } public decimal SignedAmount { get; set; } public decimal CollectedAmount { get; set; }
    public int OpenOpportunities { get; set; } public decimal PipelineValue { get; set; }
}
public sealed class ProductRevenueRow
{
    public long? ProductId { get; set; } public string? ProductCode { get; set; } public string? ProductName { get; set; } public string? ProductLine { get; set; }
    public int ContractCount { get; set; } public decimal Quantity { get; set; } public decimal Amount { get; set; }
}
public sealed class MonthRevenueRow
{
    public DateTime MonthStart { get; set; }
    public string Month => MonthStart.ToString("yyyy-MM");
    public int ContractCount { get; set; } public decimal SignedAmount { get; set; } public decimal CollectedAmount { get; set; }
}
public sealed class FunnelDto
{
    public int LeadsCreated { get; set; } public int LeadsConverted { get; set; }
    public int OpportunitiesCreated { get; set; } public int OpportunitiesWon { get; set; }
    public decimal LeadToOpportunityRate => LeadsCreated == 0 ? 0 : Math.Round(100m * LeadsConverted / LeadsCreated, 2);
    public decimal OpportunityToWonRate => OpportunitiesCreated == 0 ? 0 : Math.Round(100m * OpportunitiesWon / OpportunitiesCreated, 2);
    public decimal LeadToWonRate => LeadsCreated == 0 ? 0 : Math.Round(100m * OpportunitiesWon / LeadsCreated, 2);
}
public sealed class WinLossDto
{
    public int WonCount { get; set; } public decimal WonValue { get; set; } public int LostCount { get; set; } public decimal LostValue { get; set; }
    public decimal WinRate => WonCount + LostCount == 0 ? 0 : Math.Round(100m * WonCount / (WonCount + LostCount), 2);
    public decimal LossRate => WonCount + LostCount == 0 ? 0 : Math.Round(100m * LostCount / (WonCount + LostCount), 2);
}
public sealed class StageRow { public string Stage { get; set; } public int Count { get; set; } public decimal Value { get; set; } public decimal WeightedValue { get; set; } }
public sealed class StatusCountRow { public string Status { get; set; } public int Count { get; set; } public decimal Amount { get; set; } }
public sealed class SourceRow
{
    public string SourceChannel { get; set; } public string? SourceWebsite { get; set; }
    public int Leads { get; set; } public int Qualified { get; set; } public int Converted { get; set; } public int WonLeads { get; set; } public decimal WonValue { get; set; }
    public decimal ConversionRate => Leads == 0 ? 0 : Math.Round(100m * Converted / Leads, 2);
    public decimal WinRate => Leads == 0 ? 0 : Math.Round(100m * WonLeads / Leads, 2);
}
public sealed class UtmRow
{
    public string? UtmSource { get; set; } public string? UtmMedium { get; set; } public string? UtmCampaign { get; set; }
    public int Leads { get; set; } public int Converted { get; set; }
    public decimal ConversionRate => Leads == 0 ? 0 : Math.Round(100m * Converted / Leads, 2);
}
public sealed class KeyCountRow
{
    public string? Key { get; set; } public int Leads { get; set; } public int Converted { get; set; }
    public decimal ConversionRate => Leads == 0 ? 0 : Math.Round(100m * Converted / Leads, 2);
}
public sealed class DeliveryRow { public string Channel { get; set; } public string Status { get; set; } public int Count { get; set; } public decimal Cost { get; set; } }

public sealed record SalesDashboard(
    PeriodDto Period, IReadOnlyList<OwnerRevenueRow> RevenueByOwner, IReadOnlyList<ProductRevenueRow> RevenueByProduct,
    IReadOnlyList<MonthRevenueRow> RevenueByMonth, FunnelDto Conversion, WinLossDto WinLoss, IReadOnlyList<StageRow> PipelineByStage,
    IReadOnlyList<StatusCountRow> Quotations, IReadOnlyList<SourceRow> LeadSourceEffectiveness);

public sealed record MarketingDashboard(
    PeriodDto Period, int TotalLeads, IReadOnlyList<SourceRow> BySource, IReadOnlyList<KeyCountRow> ByWebsite, IReadOnlyList<UtmRow> ByUtmCampaign,
    IReadOnlyList<KeyCountRow> ByRequestType, IReadOnlyList<KeyCountRow> ByProductLine, IReadOnlyList<DeliveryRow>? MessageDelivery,
    MarketingEfficiency? Efficiency = null);

public sealed class ReceivableRow
{
    public string ContractCode { get; set; } public string ContractTitle { get; set; } public string CustomerName { get; set; }
    public int InstallmentNo { get; set; } public string InstallmentName { get; set; }
    public decimal Amount { get; set; } public decimal PaidAmount { get; set; } public decimal RemainingAmount { get; set; }
    public DateTime? DueDate { get; set; } public int DaysOverdue { get; set; } public bool IsOverdue { get; set; } public string Status { get; set; }
    public string? OwnerName { get; set; }
}
public sealed class PipelineRow
{
    public string Code { get; set; } public string Name { get; set; } public string CustomerName { get; set; } public string? OwnerName { get; set; }
    public string? ProductName { get; set; } public string Stage { get; set; } public decimal EstimatedValue { get; set; } public int Probability { get; set; }
    public decimal WeightedValue { get; set; } public DateTime? ExpectedCloseDate { get; set; } public DateTime? LastActivityAt { get; set; }
}
#pragma warning restore CS8618
