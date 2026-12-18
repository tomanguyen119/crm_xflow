namespace XFlow.Crm.Infrastructure.Marketing;

public sealed class CampaignVariantInput
{
    public string? Key { get; set; }
    public string? Subject { get; set; }
    public int SplitPercent { get; set; }
}

public sealed class CampaignLinkInput
{
    public string? Key { get; set; }
    public string? Url { get; set; }
    public bool AppendUtm { get; set; } = true;
}

public sealed class CampaignInput
{
    public string? Name { get; set; }
    /// <summary>Optional; also the utm_campaign value. Generated (CMP000123) when empty.</summary>
    public string? Code { get; set; }
    public string? Objective { get; set; }
    public string? Channel { get; set; }
    public long? TemplateId { get; set; }
    public string? Language { get; set; }
    public long? SegmentId { get; set; }
    public int? ThrottlePerMinute { get; set; }
    public decimal? Budget { get; set; }
    public decimal? ActualCost { get; set; }
    public string? Currency { get; set; }
    public long? OwnerUserId { get; set; }
    public List<CampaignVariantInput>? Variants { get; set; }
    public List<CampaignLinkInput>? Links { get; set; }
    /// <summary>
    /// EMAIL only: rewrite every absolute http(s) link of the rendered e-mail to a click-tracking URL and inject the open pixel when the
    /// template has none. Default true on create; null on update keeps the stored value.
    /// </summary>
    public bool? AutoTracking { get; set; }
    public string? RowVersion { get; set; }
}

public sealed class CampaignListQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? Search { get; set; }
    public string? SortBy { get; set; }
    public bool SortDesc { get; set; } = true;
    public string? Status { get; set; }
    public string? Channel { get; set; }
    public long? OwnerUserId { get; set; }
    public long? SegmentId { get; set; }
}

public sealed class ScheduleInput
{
    /// <summary>UTC send time; null = send now.</summary>
    public DateTime? SendAt { get; set; }
}

public sealed class ReasonInput
{
    public string? Reason { get; set; }
}

public sealed class ApproveInput
{
    public string? Note { get; set; }
}

public sealed class CostInput
{
    public decimal? ActualCost { get; set; }
}

public sealed record CampaignListItem(long Id, string Code, string Name, string Channel, string Status, long TemplateId, string TemplateName,
    long? SegmentId, string? SegmentName, DateTime? ScheduledAt, DateTime? StartedAt, DateTime? CompletedAt, int AudienceCount,
    int SentCount, bool ApprovalRequired, DateTime? ApprovedAt, long? OwnerUserId, string? OwnerName, decimal? Budget, DateTime CreatedAt);

public sealed record CampaignVariantDto(string Key, string Subject, int SplitPercent);

/// <summary>A tracked link; IsAuto = registered automatically from an href of the e-mail (key "auto:…"), not defined by the marketer.</summary>
public sealed record CampaignLinkDto(long Id, string Key, string Url, string TargetUrl, bool AppendUtm, bool IsAuto);

public sealed record AudienceBuildResult(long CampaignId, int Matched, int AudienceCount, IReadOnlyList<ReasonCount> Excluded,
    bool ApprovalRequired, int ApprovalThreshold, IReadOnlyList<VariantCount> Variants);

public sealed record CampaignRecipientItem(long Id, string Recipient, string EntityType, long EntityId, long? LeadId, long? ContactId, long? CustomerId,
    string? FullName, string? VariantKey, string Status, string? SkipReason, string? Error, DateTime? SentAt, DateTime? FirstOpenedAt, int OpenCount,
    DateTime? FirstClickedAt, int ClickCount);
