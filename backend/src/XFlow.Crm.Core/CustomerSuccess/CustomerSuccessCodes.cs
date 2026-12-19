using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Core.CustomerSuccess;

public static class CustomerSuccessPermissions
{
    /// <summary>Health scores, churn-risk list, upsell suggestions (data scope of the customer owner applies).</summary>
    public const string View = "customer_success.view";
    /// <summary>Recompute scores on demand, change the scoring settings, record licence usage of installed products.</summary>
    public const string Manage = "customer_success.manage";
}

public static class HealthBands
{
    public const string Healthy = "HEALTHY", AtRisk = "AT_RISK", Critical = "CRITICAL";
    public static readonly string[] All = { Healthy, AtRisk, Critical };
    /// <summary>0 = healthy, 2 = critical (used to tell a worsening from an improvement).</summary>
    public static int Severity(string? band) => band switch { Critical => 2, AtRisk => 1, _ => 0 };
}

public static class InstalledProductStatuses
{
    public const string Active = "ACTIVE", Expired = "EXPIRED";
    public static readonly string[] All = { Active, Expired };
}

public static class CustomerSuccessEvents
{
    /// <summary>The health band of a customer changed (payload: customer, fromBand, toBand, score, previousScore, factors).</summary>
    public const string HealthChanged = "customer.health_changed";
}

public static class HealthFactorCodes
{
    public const string OverdueDebt = "OVERDUE_DEBT", SlaBreaches = "SLA_BREACHES", OpenTickets = "OPEN_TICKETS", LowCsat = "LOW_CSAT",
        LateProjects = "LATE_PROJECTS", Inactivity = "INACTIVITY", ExpiringServices = "EXPIRING_SERVICES",
        /// <summary>Recorded active users (usage API / manual) far below the licensed quantity.</summary>
        LowUsage = "LOW_USAGE";
    public static readonly string[] All = { OverdueDebt, SlaBreaches, OpenTickets, LowCsat, LateProjects, Inactivity, ExpiringServices, LowUsage };
}

public static class UpsellKinds
{
    /// <summary>An active product (or module) of a product line the customer already uses, which the customer does not own.</summary>
    public const string MissingProduct = "MISSING_PRODUCT", MissingModule = "MISSING_MODULE";
    /// <summary>Recorded active users reached the configured share of the licensed quantity.</summary>
    public const string NearLicenceLimit = "NEAR_LICENCE_LIMIT";
    public static readonly string[] All = { MissingProduct, MissingModule, NearLicenceLimit };
}

/// <summary>
/// Configurable weights and thresholds of the customer health score (core.Settings key <see cref="SettingsKey"/>).
/// Score = 100 − Σ(weight × severity) where every factor's severity is 0..1; the weights must add up to 100.
/// </summary>
public sealed record HealthSettings
{
    public const string SettingsKey = "customerSuccess.health";

    public int WeightOverdueDebt { get; init; } = 25;
    public int WeightSlaBreaches { get; init; } = 15;
    public int WeightOpenTickets { get; init; } = 10;
    public int WeightLowCsat { get; init; } = 15;
    public int WeightLateProjects { get; init; } = 15;
    public int WeightInactivity { get; init; } = 10;
    public int WeightExpiringServices { get; init; } = 10;
    /// <summary>Low usage weight; 0 by default so existing settings (summing to 100 without it) stay valid.</summary>
    public int WeightLowUsage { get; init; } = 0;

    /// <summary>Overdue debt: severity grows with the oldest overdue installment, full at this many days (at least 25% once anything is overdue).</summary>
    public int OverdueDaysForFullPenalty { get; init; } = 60;
    /// <summary>Open (unresolved) tickets: full penalty at this count.</summary>
    public int OpenTicketsForFullPenalty { get; init; } = 5;
    /// <summary>SLA: open tickets past their SLA plus tickets with a recorded breach in the look-back window; full penalty at this count.</summary>
    public int SlaBreachesForFullPenalty { get; init; } = 3;
    public int SlaLookbackDays { get; init; } = 90;
    /// <summary>CSAT (1..5) average of rated tickets in the look-back window; no penalty at or above the target, full at 1.</summary>
    public decimal CsatTarget { get; init; } = 4m;
    public int CsatLookbackDays { get; init; } = 180;
    /// <summary>Days since the last logged activity/contact: no penalty up to WarnDays, full at FullDays.</summary>
    public int InactivityWarnDays { get; init; } = 30;
    public int InactivityFullDays { get; init; } = 90;
    /// <summary>Warranty / maintenance of a signed contract ending within this many days.</summary>
    public int ExpiringWithinDays { get; init; } = 60;
    public int HealthyMinScore { get; init; } = 70;
    public int AtRiskMinScore { get; init; } = 40;
    /// <summary>Upsell: recorded active users ≥ this percent of the licensed quantity.</summary>
    public int LicenceUsageThresholdPercent { get; init; } = 90;
    /// <summary>Low usage: lowest active users / licensed quantity below this percent; full penalty at 0%.</summary>
    public int LowUsageThresholdPercent { get; init; } = 30;
    /// <summary>Low usage: only usage figures recorded within this many days count.</summary>
    public int UsageLookbackDays { get; init; } = 90;

    public int Weight(string factor) => factor switch
    {
        HealthFactorCodes.OverdueDebt => WeightOverdueDebt,
        HealthFactorCodes.SlaBreaches => WeightSlaBreaches,
        HealthFactorCodes.OpenTickets => WeightOpenTickets,
        HealthFactorCodes.LowCsat => WeightLowCsat,
        HealthFactorCodes.LateProjects => WeightLateProjects,
        HealthFactorCodes.Inactivity => WeightInactivity,
        HealthFactorCodes.ExpiringServices => WeightExpiringServices,
        HealthFactorCodes.LowUsage => WeightLowUsage,
        _ => 0
    };

    public int TotalWeight => HealthFactorCodes.All.Sum(Weight);

    /// <summary>Throws <see cref="ValidationException"/> listing every invalid field.</summary>
    public void Validate()
    {
        var e = new Dictionary<string, string[]>();
        void Range(string field, decimal v, decimal min, decimal max)
        {
            if (v < min || v > max) e[field] = new[] { $"{field} must be between {min} and {max}." };
        }
        Range("weightOverdueDebt", WeightOverdueDebt, 0, 100);
        Range("weightSlaBreaches", WeightSlaBreaches, 0, 100);
        Range("weightOpenTickets", WeightOpenTickets, 0, 100);
        Range("weightLowCsat", WeightLowCsat, 0, 100);
        Range("weightLateProjects", WeightLateProjects, 0, 100);
        Range("weightInactivity", WeightInactivity, 0, 100);
        Range("weightExpiringServices", WeightExpiringServices, 0, 100);
        Range("weightLowUsage", WeightLowUsage, 0, 100);
        if (TotalWeight != 100) e["weights"] = new[] { $"The weights must add up to 100 (currently {TotalWeight})." };
        Range("overdueDaysForFullPenalty", OverdueDaysForFullPenalty, 1, 3650);
        Range("openTicketsForFullPenalty", OpenTicketsForFullPenalty, 1, 1000);
        Range("slaBreachesForFullPenalty", SlaBreachesForFullPenalty, 1, 1000);
        Range("slaLookbackDays", SlaLookbackDays, 1, 3650);
        Range("csatTarget", CsatTarget, 1.5m, 5);
        Range("csatLookbackDays", CsatLookbackDays, 1, 3650);
        Range("inactivityWarnDays", InactivityWarnDays, 0, 3650);
        Range("inactivityFullDays", InactivityFullDays, 1, 3650);
        if (InactivityFullDays <= InactivityWarnDays) e["inactivityFullDays"] = new[] { "inactivityFullDays must be greater than inactivityWarnDays." };
        Range("expiringWithinDays", ExpiringWithinDays, 1, 3650);
        Range("healthyMinScore", HealthyMinScore, 1, 100);
        Range("atRiskMinScore", AtRiskMinScore, 0, 99);
        if (AtRiskMinScore >= HealthyMinScore) e["atRiskMinScore"] = new[] { "atRiskMinScore must be lower than healthyMinScore." };
        Range("licenceUsageThresholdPercent", LicenceUsageThresholdPercent, 1, 100);
        Range("lowUsageThresholdPercent", LowUsageThresholdPercent, 1, 100);
        Range("usageLookbackDays", UsageLookbackDays, 1, 3650);
        if (e.Count > 0) throw new ValidationException("Invalid customer health settings.", e);
    }
}

/// <summary>Real figures of one customer that feed the health score (computed from receivables, tickets, projects, activities, contracts).</summary>
public sealed record HealthMetrics
{
    public decimal OverdueAmount { get; init; }
    public int OverdueInstallments { get; init; }
    public int MaxOverdueDays { get; init; }
    public int OpenTickets { get; init; }
    public int SlaBreachedTickets { get; init; }
    public decimal? CsatAverage { get; init; }
    public int CsatResponses { get; init; }
    public int LateProjects { get; init; }
    public int AmberProjects { get; init; }
    /// <summary>Days since the last activity logged for the customer (or since the customer was created when none exists).</summary>
    public int DaysSinceLastContact { get; init; }
    public DateTime? LastContactAt { get; init; }
    public int ExpiringServices { get; init; }
    public DateTime? NextServiceExpiry { get; init; }
    /// <summary>Lowest active users / licensed quantity (%) among active licensed products with usage recorded in the look-back window.</summary>
    public decimal? LowestUsagePercent { get; init; }
}

/// <summary>One factor of a score: its weight, the points it took off (0..weight), the observed value and the severity (0..1).</summary>
public sealed record HealthFactor(string Code, int Weight, decimal Penalty, decimal Severity, decimal? Value);

public sealed record HealthResult(int Score, string Band, IReadOnlyList<HealthFactor> Factors);

/// <summary>Pure scoring function (no I/O) so the rules are unit-testable and documented in one place.</summary>
public static class HealthScorer
{
    public static HealthResult Score(HealthMetrics m, HealthSettings s)
    {
        var factors = new List<HealthFactor>
        {
            F(HealthFactorCodes.OverdueDebt, s, m.OverdueAmount > 0 ? Math.Max(0.25m, Ratio(m.MaxOverdueDays, s.OverdueDaysForFullPenalty)) : 0, m.OverdueAmount),
            F(HealthFactorCodes.SlaBreaches, s, Ratio(m.SlaBreachedTickets, s.SlaBreachesForFullPenalty), m.SlaBreachedTickets),
            F(HealthFactorCodes.OpenTickets, s, Ratio(m.OpenTickets, s.OpenTicketsForFullPenalty), m.OpenTickets),
            F(HealthFactorCodes.LowCsat, s, m.CsatResponses > 0 && m.CsatAverage is { } avg && avg < s.CsatTarget
                ? Clamp((s.CsatTarget - avg) / (s.CsatTarget - 1m)) : 0, m.CsatAverage),
            F(HealthFactorCodes.LateProjects, s, m.LateProjects > 0 ? 1m : m.AmberProjects > 0 ? 0.5m : 0, m.LateProjects + m.AmberProjects),
            F(HealthFactorCodes.Inactivity, s, m.DaysSinceLastContact <= s.InactivityWarnDays ? 0
                : Clamp((decimal)(m.DaysSinceLastContact - s.InactivityWarnDays) / (s.InactivityFullDays - s.InactivityWarnDays)), m.DaysSinceLastContact),
            F(HealthFactorCodes.ExpiringServices, s, m.ExpiringServices > 0 ? 1m : 0, m.ExpiringServices),
            F(HealthFactorCodes.LowUsage, s, m.LowestUsagePercent is { } pct && pct < s.LowUsageThresholdPercent
                ? Clamp((s.LowUsageThresholdPercent - pct) / s.LowUsageThresholdPercent) : 0, m.LowestUsagePercent),
        };
        var score = (int)Math.Clamp(Math.Round(100m - factors.Sum(f => f.Penalty), MidpointRounding.AwayFromZero), 0, 100);
        return new HealthResult(score, BandOf(score, s), factors.OrderByDescending(f => f.Penalty).ThenBy(f => Array.IndexOf(HealthFactorCodes.All, f.Code)).ToList());
    }

    public static string BandOf(int score, HealthSettings s) =>
        score >= s.HealthyMinScore ? HealthBands.Healthy : score >= s.AtRiskMinScore ? HealthBands.AtRisk : HealthBands.Critical;

    private static HealthFactor F(string code, HealthSettings s, decimal severity, decimal? value)
    {
        var w = s.Weight(code);
        severity = Clamp(severity);
        return new HealthFactor(code, w, Math.Round(w * severity, 1, MidpointRounding.AwayFromZero), Math.Round(severity, 3), value);
    }

    private static decimal Ratio(int value, int full) => full <= 0 ? 0 : Clamp((decimal)value / full);
    private static decimal Clamp(decimal v) => Math.Clamp(v, 0m, 1m);
}
