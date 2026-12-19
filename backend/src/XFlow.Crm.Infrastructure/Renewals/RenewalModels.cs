using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Renewals;

public static class RenewalEntityTypes
{
    public const string ServiceTerm = "SERVICE_TERM", RenewalCase = "RENEWAL_CASE";
}

// ------------------------------ DTOs ------------------------------
public sealed class ServiceTermDto : VersionedDto
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public string? ContractCode { get; set; }
    public string? ContractTitle { get; set; }
    public string? ContractStatus { get; set; }
    public long? ContractOwnerUserId { get; set; }
    public long CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string TermType { get; set; } = "";
    public string Name { get; set; } = "";
    public long? ProductId { get; set; }
    public string? ProductName { get; set; }
    public string? ProductLine { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal? RenewalPrice { get; set; }
    public decimal VatPercent { get; set; }
    public string Currency { get; set; } = "VND";
    public string? BillingCycle { get; set; }
    public string Status { get; set; } = "";
    public string Source { get; set; } = "";
    public string? Notes { get; set; }
    public string? CancelReason { get; set; }
    public DateTime? CancelledAt { get; set; }
    /// <summary>Days from today (Vietnam) to the end date; negative once expired.</summary>
    public int DaysRemaining { get; set; }
    /// <summary>The renewal case for the current end date, if one was opened.</summary>
    public long? CaseId { get; set; }
    public string? CaseCode { get; set; }
    public string? CaseStatus { get; set; }
    public long? CaseOwnerUserId { get; set; }
    public string? CaseOwnerName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed class RenewalCaseDto : VersionedDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public long ServiceTermId { get; set; }
    public string? TermName { get; set; }
    public string? TermStatus { get; set; }
    public DateTime? TermEndDate { get; set; }
    public DateTime? CurrentTermEndDate { get; set; }
    public decimal? RenewalPrice { get; set; }
    public string? BillingCycle { get; set; }
    public string Currency { get; set; } = "VND";
    public long ContractId { get; set; }
    public string? ContractCode { get; set; }
    public string? ContractTitle { get; set; }
    public long CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string CaseType { get; set; } = "";
    public long? ProductId { get; set; }
    public string? ProductName { get; set; }
    public string? ProductLine { get; set; }
    public int DaysRemaining { get; set; }
    public string Status { get; set; } = "";
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public long? QuotationId { get; set; }
    public string? QuotationCode { get; set; }
    public string? QuotationStatus { get; set; }
    public decimal? QuotationTotal { get; set; }
    public long? RenewalContractId { get; set; }
    public string? RenewalContractCode { get; set; }
    public int? ProposedPeriods { get; set; }
    public int? ProposedMonths { get; set; }
    public decimal? ProposedUnitPrice { get; set; }
    public DateTime? NewEndDate { get; set; }
    public DateTime? LastContactAt { get; set; }
    public string? LastResponse { get; set; }
    public DateTime? NextFollowUpDate { get; set; }
    public string? LostReason { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime? ExpiredAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    /// <summary>When the term is extended: ACCEPTANCE (quotation accepted / contract signed) or PAYMENT (renewal contract fully paid).</summary>
    public string ExtendOn { get; set; } = "";
    public DateTime? AcceptedAt { get; set; }
    public string? RenewalContractStatus { get; set; }
    public decimal? RenewalContractTotal { get; set; }
    public decimal? PaidAmount { get; set; }
    public int? InstallmentCount { get; set; }
    public int? PaidInstallmentCount { get; set; }
    public DateTime? NextDueDate { get; set; }
    /// <summary>NONE (no renewal contract) / UNPAID / PARTIAL / OVERDUE / PAID.</summary>
    public string PaymentStatus { get; set; } = RenewalPaymentStatuses.None;
    public List<RenewalLogDto>? Logs { get; set; }
}

public static class RenewalPaymentStatuses
{
    public const string None = "NONE", Unpaid = "UNPAID", Partial = "PARTIAL", Overdue = "OVERDUE", Paid = "PAID";

    public static string Of(RenewalCaseDto c, DateTime today)
    {
        if (c.RenewalContractId is null) return None;
        var state = new RenewalPaymentState
        {
            TotalAmount = c.RenewalContractTotal ?? 0, PaidAmount = c.PaidAmount ?? 0, InstallmentCount = c.InstallmentCount ?? 0,
            PaidInstallmentCount = c.PaidInstallmentCount ?? 0, NextDueDate = c.NextDueDate
        };
        if (state.FullyPaid) return Paid;
        if (state.NextDueDate is { } due && due.Date < today) return Overdue;
        return state.PaidAmount > 0 ? Partial : Unpaid;
    }
}

public sealed class RenewalLogDto
{
    public long Id { get; set; }
    public string LogType { get; set; } = "";
    public string? Channel { get; set; }
    public string? Response { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public string? Note { get; set; }
    public long? QuotationId { get; set; }
    public DateTime OccurredAt { get; set; }
    public long? CreatedBy { get; set; }
    public string? CreatedByName { get; set; }
}

public sealed record RenewalSettingsDto(IReadOnlyList<int> DaysBefore, IReadOnlyList<int> DaysAfter, int WindowDays, int LookbackDays,
    DateTime? UpdatedAt, long? UpdatedBy);

/// <summary>When new renewal cases extend the term (core.Settings renewals.extension): ACCEPTANCE or PAYMENT. Own ETag (settings concurrency).</summary>
public sealed record RenewalExtensionDto(string ExtendOn, DateTime? UpdatedAt, long? UpdatedBy);

// ------------------------------ requests ------------------------------
public sealed record ServiceTermRequest(long? ContractId, string? TermType, string? Name, long? ProductId, DateTime? StartDate, DateTime? EndDate,
    decimal? RenewalPrice, decimal? VatPercent, string? BillingCycle, string? Notes, string? RowVersion);

public sealed record CancelTermRequest(string? Reason);

public sealed record RenewalInteractionRequest(string? Kind, string? Channel, string? Response, string? Note, DateTime? OccurredAt, DateTime? NextFollowUpDate);

public sealed record RenewalStatusRequest(string? Status, string? Reason);

public sealed record RenewalOwnerRequest(long? OwnerUserId);

public sealed record RenewalQuotationCreateRequest(int? Periods, DateTime? ValidUntil, string? Note);

public sealed record RenewalSettingsRequest(List<int>? DaysBefore, List<int>? DaysAfter);

public sealed record RenewalExtensionRequest(string? ExtendOn);

public sealed record RenewalCaseQuery(string? Status, string? CaseType, long? OwnerUserId, string? ProductLine, int? WindowDays, long? CustomerId,
    long? ContractId, bool ActiveOnly = false);

public sealed record ExpiringTermQuery(int WindowDays, string? TermType, long? OwnerUserId, string? ProductLine, string? CaseStatus, bool IncludeExpired,
    long? CustomerId);

/// <summary>Data scope of renewal records: the contract owner, the customer owner or the case owner (sales see their own customers).</summary>
internal static class RenewalScope
{
    /// <summary>Requires aliases c (contract), cu (customer) and rc (renewal case, may be LEFT JOINed).</summary>
    public static (string Sql, DynamicParameters Params) For(ICurrentUser user, bool withCase = true)
    {
        var (contract, p) = DataScopeFilter.For(user, "c.OwnerUserId");
        if (contract is "1=1" or "1=0") return (contract, p);
        var (customer, _) = DataScopeFilter.For(user, "cu.OwnerUserId");
        if (!withCase) return ($"({contract} OR {customer})", p);
        var (owner, _) = DataScopeFilter.For(user, "rc.OwnerUserId");
        return ($"({contract} OR {customer} OR {owner})", p);
    }
}
