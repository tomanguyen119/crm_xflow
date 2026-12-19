namespace XFlow.Crm.Core.Discovery;

/// <summary>Permissions of the discovery module (seeded by migration 0700).</summary>
public static class DiscoveryPermissions
{
    public const string View = "discovery.view", Manage = "discovery.manage";
}

public static class DiscoverySourceCodes
{
    public const string GooglePlaces = "GOOGLE_PLACES", WebsiteAnalyzer = "WEBSITE_ANALYZER";
    /// <summary>Vietnamese enterprise register / tax-code lookup through a configurable licensed HTTP API (migration 1010).</summary>
    public const string BusinessRegistry = "BUSINESS_REGISTRY";
    /// <summary>Web search API (Google Programmable Search JSON API, Bing Web Search, Brave Search) finding company websites.</summary>
    public const string SearchEngine = "SEARCH_ENGINE";
    /// <summary>CSV / XLSX company lists uploaded by users (directories, association member lists, partner files).</summary>
    public const string FileImport = "FILE_IMPORT";
    /// <summary>Licensed JSON feeds / APIs (migration 1110): recruitment platforms, industry associations, forums, partner directories.</summary>
    public const string RecruitmentFeed = "RECRUITMENT_FEED", AssociationFeed = "ASSOCIATION_FEED", ForumFeed = "FORUM_FEED", PartnerFeed = "PARTNER_FEED";
    public static readonly string[] Feeds = { RecruitmentFeed, AssociationFeed, ForumFeed, PartnerFeed };
}

public static class DiscoverySourceRoles
{
    /// <summary>Produces new company candidates (Places API, business directories, partner data feeds).</summary>
    public const string Search = "SEARCH";
    /// <summary>Adds facts to a candidate that another source found (e.g. public homepage analysis).</summary>
    public const string Enrichment = "ENRICHMENT";
    /// <summary>Companies come from an uploaded file instead of a query (FILE_IMPORT).</summary>
    public const string Import = "IMPORT";
}

/// <summary>Kinds of calls recorded in discovery.SourceRequestLogs.</summary>
public static class DiscoverySourceOperations
{
    public const string Search = "SEARCH", Enrich = "ENRICH", Lookup = "LOOKUP", Test = "TEST", Import = "IMPORT";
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
        QueriesExhausted = "QUERIES_EXHAUSTED", SourceNotConfigured = "SOURCE_NOT_CONFIGURED", Error = "ERROR",
        /// <summary>The source's daily request quota is used up; the campaign stays RUNNING and resumes on the next Vietnam day.</summary>
        SourceQuota = "SOURCE_QUOTA",
        /// <summary>The source's per-minute rate limit would require a long wait; the campaign stays RUNNING and resumes at its next run.</summary>
        SourceRateLimited = "SOURCE_RATE_LIMIT",
        /// <summary>A file import finished.</summary>
        FileImported = "FILE_IMPORTED";
}
