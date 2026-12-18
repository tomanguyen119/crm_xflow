namespace XFlow.Crm.Core.Discovery;

/// <summary>Permissions of the discovery module (seeded by migration 0700).</summary>
public static class DiscoveryPermissions
{
    public const string View = "discovery.view", Manage = "discovery.manage";
}

public static class DiscoverySourceCodes
{
    public const string GooglePlaces = "GOOGLE_PLACES", WebsiteAnalyzer = "WEBSITE_ANALYZER";
}

public static class DiscoverySourceRoles
{
    /// <summary>Produces new company candidates (Places API, business directories, partner data feeds).</summary>
    public const string Search = "SEARCH";
    /// <summary>Adds facts to a candidate that another source found (e.g. public homepage analysis).</summary>
    public const string Enrichment = "ENRICHMENT";
}

public static class CampaignStatuses
{
    public const string Draft = "DRAFT", Running = "RUNNING", Paused = "PAUSED", Completed = "COMPLETED";
}

public static class CampaignScheduleTypes
{
    public const string Manual = "MANUAL", Interval = "INTERVAL", Cron = "CRON";
    public static readonly string[] All = { Manual, Interval, Cron };
}

public static class DiscoveryResultStatuses
{
    public const string New = "NEW", Duplicate = "DUPLICATE", Approved = "APPROVED", Rejected = "REJECTED", Imported = "IMPORTED";
    public static readonly string[] All = { New, Duplicate, Approved, Rejected, Imported };
}

public static class DiscoveryRunStopReasons
{
    public const string DailyLimit = "DAILY_LIMIT", TargetReached = "TARGET_REACHED", BudgetExhausted = "BUDGET_EXHAUSTED",
        QueriesExhausted = "QUERIES_EXHAUSTED", SourceNotConfigured = "SOURCE_NOT_CONFIGURED", Error = "ERROR";
}
