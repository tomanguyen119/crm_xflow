using System.Text.RegularExpressions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Sales;

// Codes below mirror the CHECK constraints of migration 0003_Sales.sql / 0002_Crm.sql.

public static class QuotationStatuses
{
    public const string Draft = "DRAFT", PendingApproval = "PENDING_APPROVAL", Approved = "APPROVED", Rejected = "REJECTED",
        Sent = "SENT", Accepted = "ACCEPTED", Declined = "DECLINED", Expired = "EXPIRED", Superseded = "SUPERSEDED";
    public static readonly string[] All = { Draft, PendingApproval, Approved, Rejected, Sent, Accepted, Declined, Expired, Superseded };
}

public static class QuotationTypes
{
    public const string New = "NEW", Renewal = "RENEWAL", Upgrade = "UPGRADE", ChangeRequest = "CHANGE_REQUEST";
    public static readonly string[] All = { New, Renewal, Upgrade, ChangeRequest };
}

public static class SalesItemTypes
{
    public const string License = "LICENSE", Implementation = "IMPLEMENTATION", Customization = "CUSTOMIZATION", Integration = "INTEGRATION",
        Training = "TRAINING", Maintenance = "MAINTENANCE", Upgrade = "UPGRADE", Hosting = "HOSTING", Other = "OTHER";
    public static readonly string[] All = { License, Implementation, Customization, Integration, Training, Maintenance, Upgrade, Hosting, Other };

    public static string Label(string type, string lang = "vi") => (type, lang) switch
    {
        (License, "en") => "Software licence", (Implementation, "en") => "Implementation", (Customization, "en") => "Customisation",
        (Integration, "en") => "Integration", (Training, "en") => "Training", (Maintenance, "en") => "Maintenance",
        (Upgrade, "en") => "Upgrade", (Hosting, "en") => "Hosting", (_, "en") => "Other",
        (License, _) => "Bản quyền phần mềm", (Implementation, _) => "Triển khai", (Customization, _) => "Tùy chỉnh",
        (Integration, _) => "Tích hợp", (Training, _) => "Đào tạo", (Maintenance, _) => "Bảo trì",
        (Upgrade, _) => "Nâng cấp", (Hosting, _) => "Hạ tầng/Hosting", _ => "Khác"
    };
}

public static class LicenseModels
{
    public const string Perpetual = "PERPETUAL", Subscription = "SUBSCRIPTION", Service = "SERVICE";
    public static readonly string[] All = { Perpetual, Subscription, Service };
}

public static class ProductCategories
{
    public const string Software = "SOFTWARE", Service = "SERVICE";
    public static readonly string[] All = { Software, Service };
}

public static class ContractStatuses
{
    public const string Draft = "DRAFT", PendingApproval = "PENDING_APPROVAL", PendingSignature = "PENDING_SIGNATURE", Signed = "SIGNED",
        InProgress = "IN_PROGRESS", Completed = "COMPLETED", Liquidated = "LIQUIDATED", Cancelled = "CANCELLED";
    public static readonly string[] All = { Draft, PendingApproval, PendingSignature, Signed, InProgress, Completed, Liquidated, Cancelled };
    /// <summary>Statuses in which money can be collected against the contract.</summary>
    public static readonly string[] Payable = { Signed, InProgress, Completed };
}

public static class ContractTypes
{
    public const string New = "NEW", Renewal = "RENEWAL", Appendix = "APPENDIX", Upgrade = "UPGRADE";
}

public static class PaymentStatuses
{
    public const string PendingConfirmation = "PENDING_CONFIRMATION", Confirmed = "CONFIRMED", Rejected = "REJECTED";
    public static readonly string[] All = { PendingConfirmation, Confirmed, Rejected };
}

public static class ScheduleStatuses
{
    public const string Pending = "PENDING", Partial = "PARTIAL", Paid = "PAID", Cancelled = "CANCELLED";
}

public static class PaymentMethods
{
    public const string BankTransfer = "BANK_TRANSFER", Cash = "CASH", Card = "CARD", Gateway = "GATEWAY", Other = "OTHER";
    public static readonly string[] All = { BankTransfer, Cash, Card, Gateway, Other };
}

public static class PaymentSources
{
    public const string Manual = "MANUAL", BankWebhook = "BANK_WEBHOOK", Gateway = "GATEWAY";
}

public static class BankTransactionStatuses
{
    public const string Matched = "MATCHED", Unmatched = "UNMATCHED", Resolved = "RESOLVED", Ignored = "IGNORED";
    public static readonly string[] All = { Matched, Unmatched, Resolved, Ignored };
}

/// <summary>Allowed quotation status transitions (DRAFT→PENDING_APPROVAL→APPROVED/REJECTED→SENT→ACCEPTED/DECLINED, EXPIRED, SUPERSEDED).</summary>
public static class QuotationWorkflow
{
    private static readonly Dictionary<string, string[]> Transitions = new()
    {
        [QuotationStatuses.Draft] = new[] { QuotationStatuses.PendingApproval, QuotationStatuses.Superseded },
        [QuotationStatuses.PendingApproval] = new[] { QuotationStatuses.Approved, QuotationStatuses.Rejected, QuotationStatuses.Superseded },
        [QuotationStatuses.Rejected] = new[] { QuotationStatuses.Draft, QuotationStatuses.PendingApproval, QuotationStatuses.Superseded },
        [QuotationStatuses.Approved] = new[] { QuotationStatuses.Sent, QuotationStatuses.Expired, QuotationStatuses.Superseded },
        [QuotationStatuses.Sent] = new[] { QuotationStatuses.Accepted, QuotationStatuses.Declined, QuotationStatuses.Expired, QuotationStatuses.Superseded },
        [QuotationStatuses.Declined] = new[] { QuotationStatuses.Superseded },
        [QuotationStatuses.Expired] = new[] { QuotationStatuses.Superseded },
        [QuotationStatuses.Accepted] = Array.Empty<string>(),
        [QuotationStatuses.Superseded] = Array.Empty<string>(),
    };

    public static bool CanTransition(string from, string to) => Transitions.TryGetValue(from, out var next) && next.Contains(to);

    public static void EnsureTransition(string from, string to)
    {
        if (!CanTransition(from, to))
            throw new BusinessRuleException("invalid_status_transition", $"Quotation cannot move from {from} to {to}.");
    }

    /// <summary>Items and header can only be edited while the quotation is DRAFT or REJECTED.</summary>
    public static bool IsEditable(string status) => status is QuotationStatuses.Draft or QuotationStatuses.Rejected;

    /// <summary>A new version can be cut from any non-draft quotation that is still the live one in its group.</summary>
    public static bool CanCreateNewVersion(string status) => CanTransition(status, QuotationStatuses.Superseded) && status != QuotationStatuses.Draft;

    public static bool CanCreateContract(string status) => status is QuotationStatuses.Approved or QuotationStatuses.Accepted;

    /// <summary>Approval is required unless a positive auto-approve threshold is configured and the total is below it.</summary>
    public static bool RequiresApproval(decimal totalAmount, decimal autoApproveBelow) => autoApproveBelow <= 0 || totalAmount >= autoApproveBelow;
}

public static class ContractWorkflow
{
    private static readonly Dictionary<string, string[]> Transitions = new()
    {
        [ContractStatuses.Draft] = new[] { ContractStatuses.PendingApproval, ContractStatuses.Cancelled },
        [ContractStatuses.PendingApproval] = new[] { ContractStatuses.PendingSignature, ContractStatuses.Draft, ContractStatuses.Cancelled },
        [ContractStatuses.PendingSignature] = new[] { ContractStatuses.Signed, ContractStatuses.Cancelled },
        [ContractStatuses.Signed] = new[] { ContractStatuses.InProgress, ContractStatuses.Liquidated, ContractStatuses.Cancelled },
        [ContractStatuses.InProgress] = new[] { ContractStatuses.Completed, ContractStatuses.Liquidated, ContractStatuses.Cancelled },
        [ContractStatuses.Completed] = new[] { ContractStatuses.Liquidated },
        [ContractStatuses.Liquidated] = Array.Empty<string>(),
        [ContractStatuses.Cancelled] = Array.Empty<string>(),
    };

    /// <summary>Targets that may be set through the generic status endpoint (others have dedicated endpoints: submit/approve/sign).</summary>
    public static readonly string[] ManualTargets =
        { ContractStatuses.Draft, ContractStatuses.InProgress, ContractStatuses.Completed, ContractStatuses.Liquidated, ContractStatuses.Cancelled };

    public static bool CanTransition(string from, string to) => Transitions.TryGetValue(from, out var next) && next.Contains(to);

    public static void EnsureTransition(string from, string to)
    {
        if (!CanTransition(from, to))
            throw new BusinessRuleException("invalid_status_transition", $"Contract cannot move from {from} to {to}.");
    }

    public static bool IsEditable(string status) => status == ContractStatuses.Draft;
    public static bool IsPayable(string status) => ContractStatuses.Payable.Contains(status);
    public static bool IsTerminal(string status) => status is ContractStatuses.Liquidated or ContractStatuses.Cancelled;
}

public static class OpportunityStageRules
{
    /// <summary>True when an open opportunity is at an earlier pipeline stage than <paramref name="target"/>.</summary>
    public static bool ShouldAdvance(string currentStage, string target)
    {
        if (OpportunityStages.IsClosed(currentStage)) return false;
        var order = OpportunityStages.Pipeline.Select(p => p.Code).ToList();
        var cur = order.IndexOf(currentStage);
        var tgt = order.IndexOf(target);
        return cur >= 0 && tgt >= 0 && cur < tgt;
    }
}

public sealed record ScheduleBalance(long Id, int InstallmentNo, decimal Amount, decimal PaidAmount, string Status)
{
    public decimal Remaining => Status == ScheduleStatuses.Cancelled ? 0 : Math.Max(0, Amount - PaidAmount);
}

public sealed record ScheduleAllocation(long ScheduleId, decimal Applied, decimal NewPaidAmount, string NewStatus);

/// <summary>Applies a confirmed payment to the contract's installments. Over-payment is rejected.</summary>
public static class PaymentAllocator
{
    public static IReadOnlyList<ScheduleAllocation> Allocate(IReadOnlyList<ScheduleBalance> schedules, decimal amount, long? scheduleId)
    {
        if (amount <= 0) throw ValidationException.For("amount", "Amount must be greater than 0.");
        IEnumerable<ScheduleBalance> targets;
        if (scheduleId is not null)
        {
            var s = schedules.FirstOrDefault(x => x.Id == scheduleId)
                    ?? throw ValidationException.For("paymentScheduleId", "The installment does not belong to this contract.");
            if (s.Status == ScheduleStatuses.Cancelled)
                throw new BusinessRuleException("installment_cancelled", "The installment is cancelled.");
            targets = new[] { s };
        }
        else
        {
            targets = schedules.Where(s => s.Remaining > 0).OrderBy(s => s.InstallmentNo);
        }

        var list = targets.ToList();
        var remainingTotal = list.Sum(s => s.Remaining);
        if (amount > remainingTotal)
            throw new BusinessRuleException("overpayment",
                $"Payment amount {amount:0.##} exceeds the outstanding amount {remainingTotal:0.##}.");

        var result = new List<ScheduleAllocation>();
        var left = amount;
        foreach (var s in list)
        {
            if (left <= 0) break;
            var applied = Math.Min(left, s.Remaining);
            if (applied <= 0) continue;
            var newPaid = s.PaidAmount + applied;
            result.Add(new ScheduleAllocation(s.Id, applied, newPaid, newPaid >= s.Amount ? ScheduleStatuses.Paid : ScheduleStatuses.Partial));
            left -= applied;
        }
        return result;
    }
}

public static class DeploymentReadiness
{
    /// <summary>
    /// The contract is ready for deployment when it is SIGNED or IN_PROGRESS, it has at least one installment flagged
    /// as deployment trigger, and every such installment is fully PAID.
    /// </summary>
    public static bool IsReady(string contractStatus, IEnumerable<(bool IsDeploymentTrigger, string Status)> schedules)
    {
        if (contractStatus is not (ContractStatuses.Signed or ContractStatuses.InProgress)) return false;
        var triggers = schedules.Where(s => s.IsDeploymentTrigger && s.Status != ScheduleStatuses.Cancelled).ToList();
        return triggers.Count > 0 && triggers.All(s => s.Status == ScheduleStatuses.Paid);
    }
}

public sealed record ContractTerm(DateTime? WarrantyEndDate, DateTime? MaintenanceStartDate, DateTime? MaintenanceEndDate);

public static class ContractDates
{
    /// <summary>
    /// Warranty runs from the start date for N months (inclusive end date). Maintenance starts the day after the warranty
    /// ends (or on the start date when there is no warranty) and runs for M months.
    /// </summary>
    public static ContractTerm Compute(DateTime startDate, int? warrantyMonths, int? maintenanceMonths)
    {
        if (warrantyMonths is < 0 or > 240) throw ValidationException.For("warrantyMonths", "Warranty months must be within 0..240.");
        if (maintenanceMonths is < 0 or > 240) throw ValidationException.For("maintenanceMonths", "Maintenance months must be within 0..240.");
        var start = startDate.Date;
        DateTime? warrantyEnd = warrantyMonths is > 0 ? start.AddMonths(warrantyMonths.Value).AddDays(-1) : null;
        if (maintenanceMonths is not > 0) return new ContractTerm(warrantyEnd, null, null);
        var mStart = warrantyEnd?.AddDays(1) ?? start;
        return new ContractTerm(warrantyEnd, mStart, mStart.AddMonths(maintenanceMonths.Value).AddDays(-1));
    }
}

public static class RenewalPricing
{
    /// <summary>Maintenance fee for <paramref name="months"/> months = licence net amount × annual rate% × months / 12.</summary>
    public static decimal MaintenanceFee(decimal licenseNetAmount, decimal annualRatePercent, int months, string currency = "VND")
    {
        if (months is < 1 or > 120) throw ValidationException.For("months", "Months must be within 1..120.");
        if (annualRatePercent is <= 0 or > 100) throw new ArgumentOutOfRangeException(nameof(annualRatePercent));
        var decimals = currency == "VND" ? 0 : 2;
        return Math.Round(licenseNetAmount * annualRatePercent / 100m * months / 12m, decimals, MidpointRounding.AwayFromZero);
    }
}

/// <summary>Finds CRM contract codes (HD000123) in free-text bank transfer descriptions.</summary>
public static partial class BankReferenceMatcher
{
    [GeneratedRegex(@"(?<![A-Z0-9])HD[\s\-_\.]?(\d{6})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContractCodeRegex();

    public static IReadOnlyList<string> ExtractContractCodes(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        return ContractCodeRegex().Matches(text).Select(m => "HD" + m.Groups[1].Value).Distinct().ToList();
    }
}
