using System.Text.Json;
using Cronos;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Infrastructure.Discovery;

public sealed class DiscoveryOptions
{
    /// <summary>How often the background worker looks for due campaigns.</summary>
    public int WorkerIntervalSeconds { get; set; } = 60;
    /// <summary>Raw provider payloads are purged after this many days (provider terms usually limit caching).</summary>
    public int RawRetentionDays { get; set; } = 30;
    /// <summary>Connector request log rows (discovery.SourceRequestLogs) are deleted after this many days (min 7).</summary>
    public int RequestLogRetentionDays { get; set; } = 180;
    /// <summary>Time zone used for cron schedules and for the daily limit day boundary.</summary>
    public string TimeZone { get; set; } = "Asia/Ho_Chi_Minh";
    /// <summary>A run holds a lock on its campaign for at most this long (protects against crashed runs).</summary>
    public int RunLockMinutes { get; set; } = 30;
    /// <summary>When true the website analyser uses the system HTTP proxy (SSRF guard then relies on the DNS pre-check only).</summary>
    public bool WebsiteUseProxy { get; set; }

    public TimeZoneInfo ResolveTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("UTC+07", TimeSpan.FromHours(7), "UTC+07", "UTC+07");
        }
    }
}

#pragma warning disable CS8618
/// <summary>Row of discovery.Campaigns.</summary>
public sealed class CampaignRow
{
    public long Id { get; set; } public string Code { get; set; } public string Name { get; set; } public string ProductLine { get; set; }
    public string SourceCodesCsv { get; set; } public bool EnrichWebsite { get; set; }
    public string? IndustriesJson { get; set; } public string? ProvincesJson { get; set; } public string? KeywordsJson { get; set; }
    public int? CompanySizeMin { get; set; } public int? CompanySizeMax { get; set; }
    public int TargetCount { get; set; } public int DailyLimit { get; set; } public decimal? Budget { get; set; } public decimal? CostPerRequest { get; set; }
    public string ScheduleType { get; set; } public string? ScheduleCron { get; set; } public int? ScheduleIntervalMinutes { get; set; } public DateTime? NextRunAt { get; set; }
    public string Status { get; set; } public string? StatusReason { get; set; } public bool RequireReview { get; set; } public int AutoImportMinScore { get; set; }
    public long? DefaultOwnerUserId { get; set; } public int NextQueryIndex { get; set; } public string? NextPageToken { get; set; }
    public int TotalFound { get; set; } public int TotalDuplicates { get; set; } public int TotalImported { get; set; } public int TotalRequests { get; set; }
    public decimal CostSpent { get; set; } public DateTime? LastRunAt { get; set; } public DateTime CreatedAt { get; set; } public byte[] RowVersion { get; set; }

    public IReadOnlyList<string> Industries => DiscoveryJson.List(IndustriesJson);
    public IReadOnlyList<string> Provinces => DiscoveryJson.List(ProvincesJson);
    public IReadOnlyList<string> Keywords => DiscoveryJson.List(KeywordsJson);
    public IReadOnlyList<string> SourceCodes => SourceCodesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public const string Columns = @"Id, Code, Name, ProductLine, SourceCodesCsv, EnrichWebsite, IndustriesJson, ProvincesJson, KeywordsJson, CompanySizeMin,
CompanySizeMax, TargetCount, DailyLimit, Budget, CostPerRequest, ScheduleType, ScheduleCron, ScheduleIntervalMinutes, NextRunAt, Status, StatusReason,
RequireReview, AutoImportMinScore, DefaultOwnerUserId, NextQueryIndex, NextPageToken, TotalFound, TotalDuplicates, TotalImported, TotalRequests,
CostSpent, LastRunAt, CreatedAt, RowVersion";
}

public sealed class CampaignRunDto
{
    public long Id { get; set; } public long CampaignId { get; set; } public string TriggerType { get; set; } public string Status { get; set; }
    public string? StopReason { get; set; } public int RequestCount { get; set; } public decimal Cost { get; set; } public int FoundCount { get; set; }
    public int NewCount { get; set; } public int DuplicateCount { get; set; } public int SkippedCount { get; set; } public int ImportedCount { get; set; }
    public string? Message { get; set; } public DateTime StartedAt { get; set; } public DateTime? FinishedAt { get; set; }
}

public sealed class GroupStat
{
    public string? Key { get; set; } public int Found { get; set; } public int Valid { get; set; } public int Potential { get; set; } public int Imported { get; set; }
}

public sealed class CampaignStats
{
    public int Found { get; set; } public int Valid { get; set; } public int Duplicates { get; set; } public int Verified { get; set; }
    public int PendingReview { get; set; } public int Approved { get; set; } public int Rejected { get; set; } public int Imported { get; set; }
    public int Potential { get; set; } public decimal AverageFitScore { get; set; }
    public int Requests { get; set; } public decimal Cost { get; set; }
    public decimal CostPerValidCompany => Valid == 0 ? 0 : Math.Round(Cost / Valid, 2);
    public int LeadsCreated { get; set; } public int OpportunitiesCreated { get; set; } public int OpportunitiesWon { get; set; } public decimal WonValue { get; set; }
    public decimal LeadToOpportunityRate => LeadsCreated == 0 ? 0 : Math.Round(100m * OpportunitiesCreated / LeadsCreated, 2);
    public IReadOnlyList<GroupStat> BySource { get; set; } = Array.Empty<GroupStat>();
    public IReadOnlyList<GroupStat> ByIndustry { get; set; } = Array.Empty<GroupStat>();
    public IReadOnlyList<GroupStat> ByProvince { get; set; } = Array.Empty<GroupStat>();
}
#pragma warning restore CS8618

public sealed record CampaignDto(
    long Id, string Code, string Name, string ProductLine, IReadOnlyList<string> SourceCodes, bool EnrichWebsite,
    IReadOnlyList<string> Industries, IReadOnlyList<string> Provinces, IReadOnlyList<string> Keywords, int? CompanySizeMin, int? CompanySizeMax,
    int TargetCount, int DailyLimit, decimal? Budget, decimal? CostPerRequest, string ScheduleType, string? ScheduleCron, int? ScheduleIntervalMinutes,
    DateTime? NextRunAt, string Status, string? StatusReason, bool RequireReview, int AutoImportMinScore, long? DefaultOwnerUserId,
    int TotalFound, int TotalDuplicates, int TotalImported, int TotalRequests, decimal CostSpent, DateTime? LastRunAt, DateTime CreatedAt, string RowVersion)
{
    public static CampaignDto From(CampaignRow r) => new(r.Id, r.Code, r.Name, r.ProductLine, r.SourceCodes, r.EnrichWebsite, r.Industries, r.Provinces,
        r.Keywords, r.CompanySizeMin, r.CompanySizeMax, r.TargetCount, r.DailyLimit, r.Budget, r.CostPerRequest, r.ScheduleType, r.ScheduleCron,
        r.ScheduleIntervalMinutes, r.NextRunAt, r.Status, r.StatusReason, r.RequireReview, r.AutoImportMinScore, r.DefaultOwnerUserId, r.TotalFound,
        r.TotalDuplicates, r.TotalImported, r.TotalRequests, r.CostSpent, r.LastRunAt, r.CreatedAt, Convert.ToBase64String(r.RowVersion));
}

public sealed record CampaignDetailDto(CampaignDto Campaign, CampaignStats Stats, IReadOnlyList<CampaignRunDto> RecentRuns);

public sealed record CampaignRequest
{
    public string? Name { get; init; }
    public string? ProductLine { get; init; }
    public string[]? SourceCodes { get; init; }
    public bool EnrichWebsite { get; init; } = true;
    public string[]? Industries { get; init; }
    public string[]? Provinces { get; init; }
    public string[]? Keywords { get; init; }
    public int? CompanySizeMin { get; init; }
    public int? CompanySizeMax { get; init; }
    public int TargetCount { get; init; }
    public int DailyLimit { get; init; }
    public decimal? Budget { get; init; }
    public decimal? CostPerRequest { get; init; }
    public string? ScheduleType { get; init; }
    public string? ScheduleCron { get; init; }
    public int? ScheduleIntervalMinutes { get; init; }
    public bool RequireReview { get; init; } = true;
    public int? AutoImportMinScore { get; init; }
    public long? DefaultOwnerUserId { get; init; }
    public string? RowVersion { get; init; }
}

#pragma warning disable CS8618
public sealed class ResultRow
{
    public long Id { get; set; } public long CampaignId { get; set; } public string CampaignCode { get; set; } public long? RunId { get; set; }
    public string SourceCode { get; set; } public string ExternalId { get; set; } public string CompanyName { get; set; }
    public string? Address { get; set; } public string? Province { get; set; } public string? Phone { get; set; } public string? Website { get; set; }
    public string? WebsiteDomain { get; set; } public string? Email { get; set; } public string? EmailSourceUrl { get; set; } public string? PhoneSourceUrl { get; set; }
    public string? TaxCode { get; set; } public string? IndustryGuess { get; set; } public string? IndustrySource { get; set; } public string? BusinessStatus { get; set; }
    public string? WebsiteTitle { get; set; } public string? WebsiteDescription { get; set; } public string? WebsiteSignalsJson { get; set; }
    public bool WebsiteVerified { get; set; } public string? WebsiteCheckNote { get; set; } public string? SourceUrl { get; set; } public DateTime CollectedAt { get; set; }
    public decimal Confidence { get; set; } public string? RawJson { get; set; } public int FitScore { get; set; } public string FitGrade { get; set; }
    public string? FitReasonsJson { get; set; } public string? SuggestedPitch { get; set; } public string Status { get; set; }
    public string? DuplicateEntityType { get; set; } public long? DuplicateEntityId { get; set; } public string? DuplicateReason { get; set; }
    public long? LeadId { get; set; } public string? LeadCode { get; set; } public long? ReviewedBy { get; set; } public DateTime? ReviewedAt { get; set; }
    public string? RejectReason { get; set; } public string? ImportError { get; set; }
    public bool? RegistryVerified { get; set; } public string? RegistryName { get; set; } public string? RegistryNote { get; set; }
    // campaign facts needed for import
    public string ProductLine { get; set; } public long? DefaultOwnerUserId { get; set; }

    public const string Select = @"SELECT r.Id, r.CampaignId, dc.Code AS CampaignCode, r.RunId, r.SourceCode, r.ExternalId, r.CompanyName, r.Address, r.Province,
r.Phone, r.Website, r.WebsiteDomain, r.Email, r.EmailSourceUrl, r.PhoneSourceUrl, r.TaxCode, r.IndustryGuess, r.IndustrySource, r.BusinessStatus,
r.WebsiteTitle, r.WebsiteDescription, r.WebsiteSignalsJson, r.WebsiteVerified, r.WebsiteCheckNote, r.SourceUrl, r.CollectedAt, r.Confidence, {raw} AS RawJson,
r.FitScore, r.FitGrade, r.FitReasonsJson, r.SuggestedPitch, r.Status, r.DuplicateEntityType, r.DuplicateEntityId, r.DuplicateReason, r.LeadId,
l.Code AS LeadCode, r.ReviewedBy, r.ReviewedAt, r.RejectReason, r.ImportError, r.RegistryVerified, r.RegistryName, r.RegistryNote,
dc.ProductLine, dc.DefaultOwnerUserId
FROM discovery.Results r
JOIN discovery.Campaigns dc ON dc.Id = r.CampaignId
LEFT JOIN crm.Leads l ON l.Id = r.LeadId";
}
#pragma warning restore CS8618

public sealed record ResultDto(
    long Id, long CampaignId, string CampaignCode, string SourceCode, string ExternalId, string CompanyName, string? Address, string? Province,
    string? Phone, string? PhoneSourceUrl, string? Website, string? Email, string? EmailSourceUrl, string? TaxCode, string? IndustryGuess, string? IndustrySource,
    string? BusinessStatus, string? WebsiteTitle, string? WebsiteDescription, IReadOnlyList<string> WebsiteSignals, bool WebsiteVerified, string? WebsiteCheckNote,
    string? SourceUrl, DateTime CollectedAt, decimal Confidence, int FitScore, string FitGrade, IReadOnlyList<ScoreReason> FitReasons, string? SuggestedPitch,
    string Status, string? DuplicateEntityType, long? DuplicateEntityId, string? DuplicateReason, long? LeadId, string? LeadCode, long? ReviewedBy,
    DateTime? ReviewedAt, string? RejectReason, string? ImportError, JsonElement? Raw,
    bool? RegistryVerified = null, string? RegistryName = null, string? RegistryNote = null)
{
    public static ResultDto From(ResultRow r) => new(r.Id, r.CampaignId, r.CampaignCode, r.SourceCode, r.ExternalId, r.CompanyName, r.Address, r.Province,
        r.Phone, r.PhoneSourceUrl, r.Website, r.Email, r.EmailSourceUrl, r.TaxCode, r.IndustryGuess, r.IndustrySource, r.BusinessStatus, r.WebsiteTitle,
        r.WebsiteDescription, DiscoveryJson.List(r.WebsiteSignalsJson), r.WebsiteVerified, r.WebsiteCheckNote, r.SourceUrl, r.CollectedAt, r.Confidence,
        r.FitScore, r.FitGrade, DiscoveryJson.Reasons(r.FitReasonsJson), r.SuggestedPitch, r.Status, r.DuplicateEntityType, r.DuplicateEntityId,
        r.DuplicateReason, r.LeadId, r.LeadCode, r.ReviewedBy, r.ReviewedAt, r.RejectReason, r.ImportError,
        r.RawJson is null ? null : JsonDocument.Parse(r.RawJson).RootElement.Clone(), r.RegistryVerified, r.RegistryName, r.RegistryNote);
}

public sealed record ApproveResultRequest(long? OwnerUserId);
public sealed record RejectResultRequest(string? Reason);
public sealed record ApproveResultResponse(long ResultId, string Status, long LeadId, string LeadCode, bool IsDuplicateLead, int LeadScore, string LeadGrade);

public static class DiscoveryJson
{
    private static readonly JsonSerializerOptions Opts = new(JsonSerializerDefaults.Web);
    public static IReadOnlyList<string> List(string? json) =>
        string.IsNullOrWhiteSpace(json) ? Array.Empty<string>() : JsonSerializer.Deserialize<List<string>>(json, Opts) ?? new List<string>();
    public static IReadOnlyList<ScoreReason> Reasons(string? json) =>
        string.IsNullOrWhiteSpace(json) ? Array.Empty<ScoreReason>() : JsonSerializer.Deserialize<List<ScoreReason>>(json, Opts) ?? new List<ScoreReason>();
    public static string? Serialize<T>(IReadOnlyCollection<T>? items) => items is null || items.Count == 0 ? null : JsonSerializer.Serialize(items, Opts);
}

/// <summary>Next run time of a campaign schedule (cron evaluated in the configured time zone).</summary>
public static class DiscoverySchedule
{
    public static CronExpression? ParseCron(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron)) return null;
        var parts = cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return CronExpression.Parse(cron.Trim(), parts == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard);
    }

    public static DateTime? NextRun(string scheduleType, string? cron, int? intervalMinutes, DateTime fromUtc, TimeZoneInfo tz) => scheduleType switch
    {
        CampaignScheduleTypes.Interval when intervalMinutes is > 0 => fromUtc.AddMinutes(intervalMinutes.Value),
        CampaignScheduleTypes.Cron when ParseCron(cron) is { } expr => expr.GetNextOccurrence(DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc), tz),
        _ => null,
    };
}
