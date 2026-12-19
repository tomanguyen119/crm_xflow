using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Core.Sales;

// Codes below mirror the CHECK constraints of migration 0930_Renewals.sql.

public static class RenewalPermissions
{
    /// <summary>See renewal cases and the expiring-services list (data scope applies).</summary>
    public const string View = "renewals.view";
    /// <summary>Work renewal cases: log contacts / customer responses, change status, reassign, create renewal quotations.</summary>
    public const string Manage = "renewals.manage";
    /// <summary>Create / edit / cancel the renewable service terms of a contract (sales and accountants).</summary>
    public const string TermsManage = "renewals.terms.manage";
}

public static class ServiceTermTypes
{
    public const string LicenseMaintenance = "LICENSE_MAINTENANCE", Hosting = "HOSTING", Support = "SUPPORT", Warranty = "WARRANTY";
    /// <summary>Any other recurring service of the contract (domain, SSL, SMS package...), named freely in the term's Name (migration 1131).</summary>
    public const string Other = "OTHER";
    public static readonly string[] All = { LicenseMaintenance, Hosting, Support, Warranty, Other };

    /// <summary>Quotation line item type used for the renewal of a term.</summary>
    public static string ItemType(string termType) => termType switch
    {
        Hosting => SalesItemTypes.Hosting,
        Support or Other => SalesItemTypes.Other,
        _ => SalesItemTypes.Maintenance, // licence maintenance, and the maintenance package offered when the warranty ends
    };

    public static string Label(string termType) => termType switch
    {
        LicenseMaintenance => "Bảo trì bản quyền phần mềm",
        Hosting => "Hosting",
        Support => "Dịch vụ hỗ trợ",
        Warranty => "Bảo hành",
        Other => "Dịch vụ định kỳ khác",
        _ => termType
    };
}

public static class ServiceTermStatuses
{
    public const string Active = "ACTIVE", Cancelled = "CANCELLED";
    public static readonly string[] All = { Active, Cancelled };
}

public static class ServiceTermSources
{
    /// <summary>CONTRACT: generated from the contract's warranty / maintenance dates (one per contract and type);
    /// MANUAL: entered by a user; RENEWAL: maintenance package created when a warranty renewal case was won.</summary>
    public const string Contract = "CONTRACT", Manual = "MANUAL", Renewal = "RENEWAL";
}

public static class BillingCycles
{
    public const string Monthly = "MONTHLY", Quarterly = "QUARTERLY", SemiAnnual = "SEMI_ANNUAL", Annual = "ANNUAL", Biennial = "BIENNIAL",
        Triennial = "TRIENNIAL";
    public static readonly string[] All = { Monthly, Quarterly, SemiAnnual, Annual, Biennial, Triennial };

    public static int Months(string? cycle) => cycle switch
    {
        Monthly => 1, Quarterly => 3, SemiAnnual => 6, Annual => 12, Biennial => 24, Triennial => 36,
        _ => 12 // warranty terms have no cycle: the maintenance package offered is yearly
    };

    /// <summary>Unit printed on the renewal quotation line (Vietnamese documents).</summary>
    public static string Unit(string? cycle) => cycle switch
    {
        Monthly => "tháng", Quarterly => "quý", SemiAnnual => "6 tháng", Biennial => "2 năm", Triennial => "3 năm", _ => "năm"
    };
}

public static class RenewalStatuses
{
    public const string Open = "OPEN", Contacted = "CONTACTED", Quoted = "QUOTED", Won = "WON", Lost = "LOST";
    /// <summary>Quotation accepted / renewal contract signed, the term is extended once the renewal contract is paid (ExtendOn = PAYMENT).</summary>
    public const string AwaitingPayment = "AWAITING_PAYMENT";
    public static readonly string[] All = { Open, Contacted, Quoted, AwaitingPayment, Won, Lost };
    public static readonly string[] Active = { Open, Contacted, Quoted, AwaitingPayment };
    /// <summary>SQL list of <see cref="Active"/>.</summary>
    public const string ActiveSql = "('OPEN','CONTACTED','QUOTED','AWAITING_PAYMENT')";
    /// <summary>Statuses a user may set through POST renewals/{id}/status (QUOTED comes with the renewal quotation). WON is only reached through an accepted renewal
    /// quotation or a signed renewal contract (the term end date is extended at that moment).</summary>
    public static readonly string[] ManualTargets = { Open, Contacted, Lost };
}

public static class RenewalLogTypes
{
    public const string Created = "CREATED", Contact = "CONTACT", Response = "RESPONSE", Status = "STATUS", Quotation = "QUOTATION",
        Won = "WON", Lost = "LOST", Reopened = "REOPENED", Expired = "EXPIRED", Owner = "OWNER", System = "SYSTEM",
        /// <summary>Quotation accepted / contract signed while the term waits for the payment (migration 1131).</summary>
        Accepted = "ACCEPTED",
        /// <summary>A payment of the renewal contract was confirmed (progress towards the full payment).</summary>
        Payment = "PAYMENT";
}

public static class RenewalChannels
{
    public const string Call = "CALL", Email = "EMAIL", Zalo = "ZALO", Sms = "SMS", Meeting = "MEETING", Other = "OTHER";
    public static readonly string[] All = { Call, Email, Zalo, Sms, Meeting, Other };
}

public static class RenewalResponses
{
    public const string Interested = "INTERESTED", NeedsTime = "NEEDS_TIME", PriceConcern = "PRICE_CONCERN", Agreed = "AGREED",
        Declined = "DECLINED", NoResponse = "NO_RESPONSE";
    public static readonly string[] All = { Interested, NeedsTime, PriceConcern, Agreed, Declined, NoResponse };
}

public static class RenewalEvents
{
    /// <summary>A renewal case was won (quotation accepted / renewal contract signed) and the term end date extended. Entity: CONTRACT.</summary>
    public const string Succeeded = "renewal.succeeded";
    /// <summary>A service term passed its end date without being renewed (once per term and end date). Entity: CONTRACT.</summary>
    public const string Expired = "renewal.expired";
    /// <summary>A hosting / support term is approaching its end (reminder cycle buckets). Entity: CONTRACT.</summary>
    public const string ServiceExpiring = "contract.service_expiring";
    public static readonly string[] All = { Succeeded, Expired, ServiceExpiring };
}

/// <summary>
/// When the renewed term is extended (sales.RenewalCases.ExtendOn, migration 1131): on acceptance of the renewal quotation / signature of the
/// renewal contract, or only once the renewal contract is fully paid. New cases take the core.Settings value <see cref="SettingsKey"/>.
/// </summary>
public static class RenewalExtendOn
{
    public const string Acceptance = "ACCEPTANCE", Payment = "PAYMENT";
    public static readonly string[] All = { Acceptance, Payment };
    public const string SettingsKey = "renewals.extension";
    /// <summary>Used when the setting is missing or unreadable (the spec: track the payment, then set the new term date).</summary>
    public const string Default = Payment;
}

public static class RenewalWorkflow
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [RenewalStatuses.Open] = new[] { RenewalStatuses.Contacted, RenewalStatuses.Quoted, RenewalStatuses.Lost },
        [RenewalStatuses.Contacted] = new[] { RenewalStatuses.Quoted, RenewalStatuses.Lost },
        [RenewalStatuses.Quoted] = new[] { RenewalStatuses.Contacted, RenewalStatuses.Lost },
        [RenewalStatuses.AwaitingPayment] = new[] { RenewalStatuses.Lost },
        [RenewalStatuses.Lost] = new[] { RenewalStatuses.Open },
        [RenewalStatuses.Won] = Array.Empty<string>(),
    };

    public static bool CanTransition(string from, string to) => Allowed.TryGetValue(from, out var t) && t.Contains(to);

    public static void EnsureTransition(string from, string to)
    {
        if (!CanTransition(from, to))
            throw new BusinessRuleException("invalid_status_transition", $"A renewal case cannot move from {from} to {to}.");
    }

    public static bool IsActive(string status) => RenewalStatuses.Active.Contains(status);
}

public static class RenewalDates
{
    /// <summary>The new end date after renewing for <paramref name="months"/> months: the next period starts the day after
    /// <paramref name="currentEnd"/> and ends the day before the same day-of-month <paramref name="months"/> months later.</summary>
    public static DateTime Extend(DateTime currentEnd, int months)
    {
        if (months is < 1 or > 120) throw ValidationException.For("months", "Months must be within 1..120.");
        var start = currentEnd.Date.AddDays(1);
        return start.AddMonths(months).AddDays(-1);
    }
}

/// <summary>
/// The configurable reminder cycle (core.Settings key <c>renewals.reminders</c>): days before the end date (0 = the end date itself)
/// and days after it. Default = 90 / 60 / 30 / 7 / 0 days before and 7 days after (the former fixed list).
/// </summary>
public sealed record RenewalReminderPolicy(IReadOnlyList<int> DaysBefore, IReadOnlyList<int> DaysAfter)
{
    public const string SettingsKey = "renewals.reminders";
    public const int MaxEntries = 12, MaxDays = 365;
    /// <summary>Never start reminding about something that ended longer ago than this (unless a later after-expiry reminder is configured).</summary>
    public const int MinLookbackDays = 30;

    public static RenewalReminderPolicy Default { get; } = new(new[] { 90, 60, 30, 7, 0 }, new[] { 7 });

    /// <summary>Thresholds as days remaining, descending (after-expiry reminders are negative).</summary>
    public IReadOnlyList<int> Thresholds => DaysBefore.Concat(DaysAfter.Select(d => -d)).Distinct().OrderByDescending(x => x).ToList();

    /// <summary>A renewal case is opened when the term enters this window (the earliest reminder).</summary>
    public int WindowDays => DaysBefore.Count == 0 ? 0 : DaysBefore.Max();

    public int LookbackDays => Math.Max(MinLookbackDays, DaysAfter.Count == 0 ? 0 : DaysAfter.Max());

    /// <summary>The tightest reminder threshold already reached, or null outside the reminder range.</summary>
    public int? Bucket(int daysRemaining) => Automation.ReminderBuckets.ExpiryBucket(daysRemaining, Thresholds, LookbackDays);

    /// <summary>Validates and normalises (distinct, sorted descending / ascending) a policy submitted by an administrator.</summary>
    public static RenewalReminderPolicy Normalize(IReadOnlyList<int>? daysBefore, IReadOnlyList<int>? daysAfter)
    {
        var errors = new Dictionary<string, string[]>();
        var before = daysBefore ?? Array.Empty<int>();
        var after = daysAfter ?? Array.Empty<int>();
        if (before.Count == 0) errors["daysBefore"] = new[] { "At least one reminder before the end date is required." };
        else if (before.Count > MaxEntries) errors["daysBefore"] = new[] { $"At most {MaxEntries} reminders are allowed." };
        else if (before.Any(d => d is < 0 or > MaxDays)) errors["daysBefore"] = new[] { $"Days before the end date must be within 0..{MaxDays}." };
        else if (before.Distinct().Count() != before.Count) errors["daysBefore"] = new[] { "Days before the end date must be unique." };
        if (after.Count > MaxEntries) errors["daysAfter"] = new[] { $"At most {MaxEntries} reminders are allowed." };
        else if (after.Any(d => d is < 1 or > MaxDays)) errors["daysAfter"] = new[] { $"Days after the end date must be within 1..{MaxDays}." };
        else if (after.Distinct().Count() != after.Count) errors["daysAfter"] = new[] { "Days after the end date must be unique." };
        if (errors.Count > 0) throw new ValidationException("One or more validation errors occurred.", errors);
        return new RenewalReminderPolicy(before.OrderByDescending(x => x).ToList(), after.OrderBy(x => x).ToList());
    }
}
