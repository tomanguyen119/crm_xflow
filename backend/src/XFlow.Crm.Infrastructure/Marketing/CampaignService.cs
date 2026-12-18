using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Marketing;

/// <summary>
/// Marketing campaigns: definition (channel, template, segment, A/B subjects, tracked links, throttle, budget), audience snapshot,
/// approval above Marketing:ApprovalThreshold, scheduling and the status flow DRAFT→SCHEDULED→SENDING→COMPLETED (+PAUSED, CANCELLED),
/// recipients and statistics. Sending itself is done by <see cref="CampaignSender"/> through MessageService.
/// </summary>
public sealed partial class CampaignService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly MarketingOptions _opt;
    private readonly PublicUrlResolver _urls;
    private readonly ILogger<CampaignService> _log;

    private readonly Email.SendingDomainStore? _domains;

    public CampaignService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, MarketingOptions opt, PublicUrlResolver urls,
        ILogger<CampaignService> log, Email.SendingDomainStore? domains = null)
    { _db = db; _user = user; _audit = audit; _clock = clock; _opt = opt; _urls = urls; _log = log; _domains = domains; }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_\-]{2,49}$")] private static partial Regex CodeRegex();
    [GeneratedRegex(@"^[A-Z0-9]{1,10}$")] private static partial Regex VariantKeyRegex();
    [GeneratedRegex(@"^[A-Za-z0-9_]{1,50}$")] private static partial Regex LinkKeyRegex();
    [GeneratedRegex(@"^[a-z]{2}$")] private static partial Regex LanguageRegex();
    [GeneratedRegex(@"\{\{\s*link\.([A-Za-z0-9_]+)\s*\}\}")] private static partial Regex LinkPlaceholderRegex();
    [GeneratedRegex(@"\{\{\s*openPixelUrl\s*\}\}")] private static partial Regex PixelPlaceholderRegex();
    [GeneratedRegex(@"\{\{[^}]*\}\}")] private static partial Regex PlaceholderRegex();
    [GeneratedRegex(@"https?://\S", RegexOptions.IgnoreCase)] private static partial Regex BareUrlRegex();

    private sealed record CampaignRow(long Id, string Code, string Name, string? Objective, string Channel, long TemplateId, string Language, long? SegmentId,
        DateTime? ScheduledAt, int ThrottlePerMinute, decimal? Budget, decimal? ActualCost, string Currency, long? OwnerUserId, string Status,
        int AudienceCount, DateTime? AudienceBuiltAt, int? AudienceMatched, string? ExclusionsJson, bool ApprovalRequired, long? ApprovedBy,
        DateTime? ApprovedAt, string? ApprovalNote, DateTime? StartedAt, DateTime? CompletedAt, DateTime? PausedAt, string? PauseReason,
        DateTime? CancelledAt, string? CancelReason, DateTime CreatedAt, long? CreatedBy, DateTime? UpdatedAt, byte[] RowVersion, bool AutoTracking);

    private const string CampaignColumns = @"Id, Code, Name, Objective, Channel, TemplateId, Language, SegmentId, ScheduledAt, ThrottlePerMinute, Budget, ActualCost,
    Currency, OwnerUserId, Status, AudienceCount, AudienceBuiltAt, AudienceMatched, ExclusionsJson, ApprovalRequired, ApprovedBy, ApprovedAt, ApprovalNote,
    StartedAt, CompletedAt, PausedAt, PauseReason, CancelledAt, CancelReason, CreatedAt, CreatedBy, UpdatedAt, RowVersion, AutoTracking";

    /// <summary>Loads a campaign the caller may see (data scope on OwnerUserId; out of scope → 404).</summary>
    private async Task<CampaignRow> LoadAsync(SqlConnection c, IDbTransaction? tx, long id, CancellationToken ct, bool forUpdate = false)
    {
        var (scope, p) = DataScopeFilter.For(_user, "OwnerUserId");
        p.Add("id", id);
        var row = await c.QuerySingleOrDefaultAsync<CampaignRow>(new CommandDefinition(
            $"SELECT {CampaignColumns} FROM mkt.Campaigns {(forUpdate ? "WITH (UPDLOCK, ROWLOCK)" : "")} WHERE Id=@id AND IsDeleted=0 AND {scope}",
            p, tx, cancellationToken: ct));
        return row ?? throw new NotFoundException("Campaign", id);
    }

    // =============================================================================================== queries
    public async Task<PagedResult<CampaignListItem>> ListAsync(CampaignListQuery q, CancellationToken ct)
    {
        var page = new PageRequest(q.Page, q.PageSize, q.Search, q.SortBy, q.SortDesc);
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        var where = new List<string> { "c.IsDeleted = 0", scope };
        if (!string.IsNullOrWhiteSpace(q.Search)) { where.Add("(c.Name LIKE @q OR c.Code LIKE @q OR c.Objective LIKE @q)"); p.Add("q", $"%{q.Search.Trim()}%"); }
        if (!string.IsNullOrWhiteSpace(q.Status)) { where.Add("c.Status = @status"); p.Add("status", q.Status.Trim().ToUpperInvariant()); }
        if (!string.IsNullOrWhiteSpace(q.Channel)) { where.Add("c.Channel = @channel"); p.Add("channel", q.Channel.Trim().ToUpperInvariant()); }
        if (q.OwnerUserId is not null) { where.Add("c.OwnerUserId = @owner"); p.Add("owner", q.OwnerUserId); }
        if (q.SegmentId is not null) { where.Add("c.SegmentId = @segment"); p.Add("segment", q.SegmentId); }
        p.Add("offset", page.Offset); p.Add("take", page.SafePageSize);
        var order = q.SortBy?.ToLowerInvariant() switch
        {
            "name" => "c.Name", "status" => "c.Status", "scheduledat" => "c.ScheduledAt", "audiencecount" => "c.AudienceCount", _ => "c.CreatedAt"
        } + (q.SortDesc ? " DESC" : " ASC");
        var w = string.Join(" AND ", where);
        await using var c = await _db.OpenAsync(ct);
        using var grid = await c.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) FROM mkt.Campaigns c WHERE {w};
SELECT c.Id, c.Code, c.Name, c.Channel, c.Status, c.TemplateId, t.Name AS TemplateName, c.SegmentId, s.Name AS SegmentName, c.ScheduledAt, c.StartedAt,
       c.CompletedAt, c.AudienceCount,
       (SELECT COUNT(*) FROM mkt.CampaignRecipients r WHERE r.CampaignId = c.Id AND r.Status = 'SENT') AS SentCount,
       c.ApprovalRequired, c.ApprovedAt, c.OwnerUserId, u.FullName AS OwnerName, c.Budget, c.CreatedAt
FROM mkt.Campaigns c JOIN mkt.MessageTemplates t ON t.Id = c.TemplateId
LEFT JOIN mkt.Segments s ON s.Id = c.SegmentId LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId
WHERE {w} ORDER BY {order}, c.Id DESC OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY;", p, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var items = (await grid.ReadAsync<CampaignListItem>()).ToList();
        return new PagedResult<CampaignListItem>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<object> GetAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var r = await LoadAsync(c, null, id, ct);
        var template = await c.QuerySingleAsync<(long Id, string Code, string Name, string Channel, string Purpose, string Language, string? Subject, string Body, bool IsActive, bool IsDeleted)>(
            new CommandDefinition("SELECT Id, Code, Name, Channel, Purpose, Language, Subject, Body, IsActive, IsDeleted FROM mkt.MessageTemplates WHERE Id=@TemplateId",
                new { r.TemplateId }, cancellationToken: ct));
        var segment = r.SegmentId is null ? null : await c.QuerySingleOrDefaultAsync(new CommandDefinition(
            "SELECT Id, Name, EntityType, LastCount FROM mkt.Segments WHERE Id=@SegmentId", new { r.SegmentId }, cancellationToken: ct));
        var variants = await VariantsAsync(c, null, id, ct);
        var allLinks = await LinksAsync(c, null, id, ct);
        var links = allLinks.Where(l => !l.IsAuto).ToList();
        var counts = (await c.QueryAsync<(string Status, int N)>(new CommandDefinition(
            "SELECT Status, COUNT(*) FROM mkt.CampaignRecipients WHERE CampaignId=@id GROUP BY Status", new { id }, cancellationToken: ct)))
            .ToDictionary(x => x.Status, x => x.N);
        var owner = r.OwnerUserId is null ? null : await c.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT FullName FROM sec.Users WHERE Id=@OwnerUserId", new { r.OwnerUserId }, cancellationToken: ct));
        var approver = r.ApprovedBy is null ? null : await c.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT FullName FROM sec.Users WHERE Id=@ApprovedBy", new { r.ApprovedBy }, cancellationToken: ct));
        var requiresApproval = r.ApprovalRequired || r.AudienceCount > _opt.ApprovalThreshold;
        return new
        {
            r.Id, r.Code, r.Name, r.Objective, r.Channel, r.TemplateId, r.Language, r.SegmentId, r.ScheduledAt, r.ThrottlePerMinute, r.Budget,
            r.ActualCost, r.Currency, r.OwnerUserId, ownerName = owner, r.Status, r.StartedAt, r.CompletedAt, r.PausedAt, r.PauseReason, r.CancelledAt,
            r.CancelReason, r.CreatedAt, r.UpdatedAt, rowVersion = RowVersions.ToBase64(r.RowVersion), r.AutoTracking,
            template = new { template.Id, template.Code, template.Name, template.Channel, template.Purpose, template.Language, template.Subject,
                             isUsable = template.IsActive && !template.IsDeleted },
            segment,
            variants, links,
            autoLinks = allLinks.Where(l => l.IsAuto).ToList(),
            audience = new
            {
                count = r.AudienceCount, builtAt = r.AudienceBuiltAt, matched = r.AudienceMatched,
                excluded = ReasonCount.From(r.ExclusionsJson is null ? null : JsonSerializer.Deserialize<Dictionary<string, int>>(r.ExclusionsJson)),
                byStatus = new
                {
                    queued = counts.GetValueOrDefault(RecipientStatuses.Queued), sent = counts.GetValueOrDefault(RecipientStatuses.Sent),
                    skipped = counts.GetValueOrDefault(RecipientStatuses.Skipped), failed = counts.GetValueOrDefault(RecipientStatuses.Failed)
                }
            },
            approval = new
            {
                required = requiresApproval, threshold = _opt.ApprovalThreshold, approvedBy = r.ApprovedBy, approvedByName = approver, r.ApprovedAt,
                note = r.ApprovalNote
            },
            allowedActions = AllowedActions(r, requiresApproval),
            trackingWarnings = TrackingWarnings(r.Channel, template.Subject, template.Body, links.Select(l => l.Key).ToList(), r.AutoTracking)
        };
    }

    private IReadOnlyList<string> AllowedActions(CampaignRow r, bool requiresApproval)
    {
        var a = new List<string>();
        switch (r.Status)
        {
            case CampaignStatuses.Draft:
                a.AddRange(new[] { "update", "build_audience", "delete", "cancel" });
                if (r.AudienceBuiltAt is not null && r.AudienceCount > 0)
                {
                    if (requiresApproval && r.ApprovedAt is null) a.Add("approve");
                    else a.Add("schedule");
                }
                break;
            case CampaignStatuses.Scheduled: a.AddRange(new[] { "unschedule", "pause", "cancel" }); break;
            case CampaignStatuses.Sending: a.AddRange(new[] { "pause", "cancel" }); break;
            case CampaignStatuses.Paused: a.AddRange(new[] { "resume", "cancel" }); break;
            case CampaignStatuses.Cancelled: a.Add("delete"); break;
        }
        a.Add("update_cost");
        return a;
    }

    /// <summary>
    /// Template / link mismatches that make tracking or rendering incomplete. With <paramref name="autoTracking"/> (EMAIL) every absolute
    /// http(s) href is tracked and the open pixel is injected, so only what really cannot be tracked is reported: undefined or unused
    /// campaign links and relative/malformed hrefs. Without it (and for SMS) links must use {{link.key}} and e-mails need the pixel placeholder.
    /// </summary>
    public static IReadOnlyList<string> TrackingWarnings(string channel, string? subject, string body, IReadOnlyCollection<string> linkKeys, bool autoTracking = false)
    {
        var w = new List<string>();
        var text = (subject ?? "") + "\n" + body;
        var used = LinkPlaceholderRegex().Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var u in used.Where(u => !linkKeys.Contains(u, StringComparer.OrdinalIgnoreCase)))
            w.Add($"Template uses {{{{link.{u}}}}} but the campaign has no link '{u}' (it would render empty).");
        foreach (var k in linkKeys.Where(k => !used.Contains(k)))
            w.Add($"Link '{k}' is not used by the template (add {{{{link.{k}}}}} to track clicks on it).");
        if (channel == Channels.Email && autoTracking)
        {
            foreach (var h in CampaignAutoTracking.UntrackableHrefs(body))
                w.Add($"Link '{(h.Length > 100 ? h[..100] + "…" : h)}' is not an absolute http(s) URL – clicks on it cannot be tracked.");
        }
        else if (channel == Channels.Email)
        {
            if (!PixelPlaceholderRegex().IsMatch(body))
                w.Add("Template has no <img src=\"{{openPixelUrl}}\"> and automatic tracking is off – opens cannot be tracked.");
            var untracked = HtmlLinkRewriter.FindHrefs(body).Count(h => CampaignLinkBuilder.ParseDestination(h.Url) is not null);
            if (untracked > 0)
                w.Add($"{untracked} link(s) of the template point directly to a URL and automatic tracking is off – clicks on them are not tracked.");
        }
        else if (BareUrlRegex().IsMatch(PlaceholderRegex().Replace(body, "")))
            w.Add("The SMS text contains a URL that is not a campaign link – use {{link.<key>}} to track clicks on it.");
        return w;
    }

    private static IReadOnlyList<string> UndefinedLinkPlaceholders(string? subject, string body, IReadOnlyCollection<string> linkKeys) =>
        LinkPlaceholderRegex().Matches((subject ?? "") + "\n" + body).Select(m => m.Groups[1].Value)
            .Where(u => !linkKeys.Contains(u, StringComparer.OrdinalIgnoreCase)).Distinct().ToList();

    internal static async Task<List<CampaignVariantDto>> VariantsAsync(SqlConnection c, IDbTransaction? tx, long id, CancellationToken ct) =>
        (await c.QueryAsync<CampaignVariantDto>(new CommandDefinition(
            "SELECT VariantKey AS [Key], Subject, SplitPercent FROM mkt.CampaignVariants WHERE CampaignId=@id ORDER BY VariantKey", new { id }, tx, cancellationToken: ct))).ToList();

    internal static async Task<List<CampaignLinkDto>> LinksAsync(SqlConnection c, IDbTransaction? tx, long id, CancellationToken ct) =>
        (await c.QueryAsync<CampaignLinkDto>(new CommandDefinition(
            "SELECT Id, LinkKey AS [Key], Url, TargetUrl, AppendUtm, IsAuto FROM mkt.CampaignLinks WHERE CampaignId=@id ORDER BY IsAuto, LinkKey", new { id }, tx, cancellationToken: ct))).ToList();

    public async Task<PagedResult<CampaignRecipientItem>> RecipientsAsync(long id, PageRequest page, string? status, string? variant, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAsync(c, null, id, ct);
        var p = new DynamicParameters(new { id });
        var where = new List<string> { "CampaignId = @id" };
        if (!string.IsNullOrWhiteSpace(status)) { where.Add("Status = @status"); p.Add("status", status.Trim().ToUpperInvariant()); }
        if (!string.IsNullOrWhiteSpace(variant)) { where.Add("VariantKey = @variant"); p.Add("variant", variant.Trim().ToUpperInvariant()); }
        if (!string.IsNullOrWhiteSpace(page.Search)) { where.Add("(Recipient LIKE @q OR FullName LIKE @q)"); p.Add("q", $"%{page.Search.Trim()}%"); }
        p.Add("offset", page.Offset); p.Add("take", page.SafePageSize);
        var w = string.Join(" AND ", where);
        using var grid = await c.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE {w};
SELECT Id, Recipient, EntityType, EntityId, LeadId, ContactId, CustomerId, FullName, VariantKey, Status, SkipReason, Error, SentAt, FirstOpenedAt, OpenCount,
       FirstClickedAt, ClickCount
FROM mkt.CampaignRecipients WHERE {w} ORDER BY Id OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY;", p, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        return new PagedResult<CampaignRecipientItem>((await grid.ReadAsync<CampaignRecipientItem>()).ToList(), total, page.SafePage, page.SafePageSize);
    }

    // =============================================================================================== create / update
    private sealed record ValidCampaign(string Name, string? Code, string? Objective, string Channel, long TemplateId, string Language, long? SegmentId,
        int Throttle, decimal? Budget, decimal? ActualCost, string Currency, long? OwnerUserId, List<CampaignVariantInput> Variants, List<(string Key, Uri Url, bool AppendUtm)> Links);

    private async Task<ValidCampaign> ValidateAsync(SqlConnection c, IDbTransaction tx, CampaignInput i, long? existingId, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        void Err(string k, string m) => errors[k] = new[] { m };

        var name = i.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) Err("name", "Name is required (max 200 characters)");
        var code = string.IsNullOrWhiteSpace(i.Code) ? null : i.Code.Trim();
        if (code is not null && !CodeRegex().IsMatch(code)) Err("code", "Code must be 3-50 characters: letters, digits, '-' or '_' (it is used as utm_campaign)");
        var objective = string.IsNullOrWhiteSpace(i.Objective) ? null : i.Objective.Trim();
        if (objective is { Length: > 1000 }) Err("objective", "Objective is too long (max 1000)");
        var channel = i.Channel?.Trim().ToUpperInvariant() ?? "";
        if (channel == Channels.Zalo)
            Err("channel", "ZALO cannot be used for marketing campaigns: Zalo ZNS only allows approved transactional templates (MessageService policy)");
        else if (!CampaignChannels.Allowed.Contains(channel)) Err("channel", "channel must be EMAIL or SMS");
        var language = string.IsNullOrWhiteSpace(i.Language) ? "vi" : i.Language.Trim().ToLowerInvariant();
        if (!LanguageRegex().IsMatch(language)) Err("language", "language must be a 2-letter code (vi, en)");
        var throttle = i.ThrottlePerMinute ?? 60;
        if (throttle is < 1 or > 10000) Err("throttlePerMinute", "throttlePerMinute must be between 1 and 10000");
        if (i.Budget is < 0) Err("budget", "budget must be >= 0");
        if (i.ActualCost is < 0) Err("actualCost", "actualCost must be >= 0");
        var currency = string.IsNullOrWhiteSpace(i.Currency) ? "VND" : i.Currency.Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)) Err("currency", "currency must be an ISO 4217 code");

        if (i.TemplateId is null) Err("templateId", "templateId is required");
        else
        {
            var t = await c.QuerySingleOrDefaultAsync<(long Id, string Channel, bool IsActive)>(new CommandDefinition(
                "SELECT Id, Channel, IsActive FROM mkt.MessageTemplates WHERE Id=@id AND IsDeleted=0", new { id = i.TemplateId }, tx, cancellationToken: ct));
            if (t.Id == 0) Err("templateId", "Template not found");
            else if (!t.IsActive) Err("templateId", "Template is inactive");
            else if (channel.Length > 0 && t.Channel != channel) Err("templateId", $"Template channel {t.Channel} does not match campaign channel {channel}");
        }
        if (i.SegmentId is not null && await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.Segments WHERE Id=@id AND IsDeleted=0", new { id = i.SegmentId }, tx, cancellationToken: ct)) == 0)
            Err("segmentId", "Segment not found");
        var owner = i.OwnerUserId ?? _user.UserId;
        if (i.OwnerUserId is not null && await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE Id=@id AND IsDeleted=0 AND IsActive=1 AND UserType='STAFF'", new { id = i.OwnerUserId }, tx, cancellationToken: ct)) == 0)
            Err("ownerUserId", "Owner must be an active staff user");

        var variants = (i.Variants ?? new()).ToList();
        if (variants.Count > 0)
        {
            if (channel != Channels.Email) Err("variants", "A/B subject variants are only available for EMAIL campaigns");
            else if (variants.Count is < 2 or > 5) Err("variants", "Use 2 to 5 subject variants");
            else
            {
                foreach (var v in variants) { v.Key = v.Key?.Trim().ToUpperInvariant(); v.Subject = v.Subject?.Trim(); }
                if (variants.Any(v => v.Key is null || !VariantKeyRegex().IsMatch(v.Key))) Err("variants", "Variant keys must be 1-10 letters/digits (A, B, ...)");
                else if (variants.Select(v => v.Key).Distinct().Count() != variants.Count) Err("variants", "Variant keys must be unique");
                else if (variants.Any(v => string.IsNullOrWhiteSpace(v.Subject) || v.Subject.Length > 300)) Err("variants", "Each variant needs a subject (max 300 characters)");
                else if (variants.Any(v => v.SplitPercent is < 1 or > 99) || variants.Sum(v => v.SplitPercent) != 100)
                    Err("variants", "Split percentages must each be 1-99 and add up to 100");
            }
        }
        var links = new List<(string, Uri, bool)>();
        var linkInputs = i.Links ?? new();
        if (linkInputs.Count > 50) Err("links", "At most 50 links");
        else
            foreach (var l in linkInputs)
            {
                var key = l.Key?.Trim() ?? "";
                if (!LinkKeyRegex().IsMatch(key)) { Err("links", $"Link key '{key}' must be 1-50 letters, digits or '_'"); break; }
                if (links.Any(x => string.Equals(x.Item1, key, StringComparison.OrdinalIgnoreCase))) { Err("links", $"Duplicate link key '{key}'"); break; }
                var uri = CampaignLinkBuilder.ParseDestination(l.Url);
                if (uri is null) { Err("links", $"Link '{key}' must be an absolute http(s) URL (max 2000 characters)"); break; }
                links.Add((key, uri, l.AppendUtm));
            }
        if (errors.Count == 0 && code is not null && await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.Campaigns WITH (UPDLOCK, HOLDLOCK) WHERE Code=@code AND (@existingId IS NULL OR Id<>@existingId)",
                new { code, existingId }, tx, cancellationToken: ct)) > 0)
            Err("code", $"Campaign code '{code}' is already used");
        if (errors.Count > 0) throw new ValidationException("Campaign is invalid", errors);
        return new ValidCampaign(name!, code, objective, channel, i.TemplateId!.Value, language, i.SegmentId, throttle, i.Budget, i.ActualCost, currency,
            owner, variants, links);
    }

    public async Task<long> CreateAsync(CampaignInput input, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var v = await ValidateAsync(c, tx, input, null, ct);
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.Campaigns (Code, Name, Objective, Channel, TemplateId, Language, SegmentId, ThrottlePerMinute, Budget, ActualCost, Currency, OwnerUserId, AutoTracking, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@code, @Name, @Objective, @Channel, @TemplateId, @Language, @SegmentId, @Throttle, @Budget, @ActualCost, @Currency, @OwnerUserId, @autoTracking, @uid)",
            new { code = v.Code ?? "tmp-" + Guid.NewGuid().ToString("N"), v.Name, v.Objective, v.Channel, v.TemplateId, v.Language, v.SegmentId, v.Throttle,
                  v.Budget, v.ActualCost, v.Currency, v.OwnerUserId, autoTracking = input.AutoTracking ?? true, uid = _user.UserId }, tx, cancellationToken: ct));
        if (v.Code is null)
            await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.Campaigns SET Code = CONCAT('CMP', RIGHT(CONCAT('000000', Id), 6)) WHERE Id=@id",
                new { id }, tx, cancellationToken: ct));
        var code = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM mkt.Campaigns WHERE Id=@id", new { id }, tx, cancellationToken: ct)) ?? "";
        await WriteChildrenAsync(c, tx, id, code, v, ct);
        await _audit.WriteAsync(c, tx, "campaign.created", CampaignEventTypes.EntityType, id, null,
            new { code, v.Name, v.Channel, v.TemplateId, v.SegmentId, v.Throttle, v.Budget, variants = v.Variants.Count, links = v.Links.Count,
                  autoTracking = input.AutoTracking ?? true }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Campaign {CampaignId} {Code} created by {UserId}", id, code, _user.UserId);
        return id;
    }

    public async Task UpdateAsync(long id, CampaignInput input, CancellationToken ct)
    {
        var rv = RowVersions.Parse(input.RowVersion);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var before = await LoadAsync(c, tx, id, ct, forUpdate: true);
        if (before.Status != CampaignStatuses.Draft)
            throw new BusinessRuleException("campaign_not_editable", $"Only DRAFT campaigns can be edited (status {before.Status}). Unschedule or pause it first.");
        var v = await ValidateAsync(c, tx, input, id, ct);
        var oldVariants = await VariantsAsync(c, tx, id, ct);
        var variantsChanged = oldVariants.Count != v.Variants.Count ||
                              oldVariants.Zip(v.Variants.OrderBy(x => x.Key)).Any(z => z.First.Key != z.Second.Key || z.First.SplitPercent != z.Second.SplitPercent);
        var audienceInvalid = before.Channel != v.Channel || before.SegmentId != v.SegmentId || variantsChanged;
        var n = await c.ExecuteAsync(new CommandDefinition(@"
UPDATE mkt.Campaigns SET Code=COALESCE(@code, Code), Name=@Name, Objective=@Objective, Channel=@Channel, TemplateId=@TemplateId, Language=@Language,
    SegmentId=@SegmentId, ThrottlePerMinute=@Throttle, Budget=@Budget, ActualCost=@ActualCost, Currency=@Currency, OwnerUserId=@OwnerUserId,
    AutoTracking=@autoTracking, ApprovedBy=NULL, ApprovedAt=NULL, ApprovalNote=NULL, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id AND RowVersion=@rv",
            new { id, rv, code = v.Code, v.Name, v.Objective, v.Channel, v.TemplateId, v.Language, v.SegmentId, v.Throttle, v.Budget, v.ActualCost,
                  v.Currency, v.OwnerUserId, autoTracking = input.AutoTracking ?? before.AutoTracking, uid = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The campaign was changed by someone else. Reload and try again.");
        var code = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM mkt.Campaigns WHERE Id=@id", new { id }, tx, cancellationToken: ct)) ?? "";
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.CampaignVariants WHERE CampaignId=@id; DELETE FROM mkt.CampaignLinks WHERE CampaignId=@id",
            new { id }, tx, cancellationToken: ct));
        await WriteChildrenAsync(c, tx, id, code, v, ct);
        if (audienceInvalid) await ClearAudienceAsync(c, tx, id, ct);
        await _audit.WriteAsync(c, tx, "campaign.updated", CampaignEventTypes.EntityType, id,
            new { before.Code, before.Name, before.Channel, before.TemplateId, before.SegmentId, before.ThrottlePerMinute, before.Budget, before.AutoTracking },
            new { code, v.Name, v.Channel, v.TemplateId, v.SegmentId, v.Throttle, v.Budget, autoTracking = input.AutoTracking ?? before.AutoTracking, audienceCleared = audienceInvalid, approvalReset = before.ApprovedAt is not null }, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task WriteChildrenAsync(SqlConnection c, SqlTransaction tx, long id, string code, ValidCampaign v, CancellationToken ct)
    {
        foreach (var x in v.Variants)
            await c.ExecuteAsync(new CommandDefinition("INSERT INTO mkt.CampaignVariants (CampaignId, VariantKey, Subject, SplitPercent) VALUES (@id, @Key, @Subject, @SplitPercent)",
                new { id, x.Key, x.Subject, x.SplitPercent }, tx, cancellationToken: ct));
        foreach (var (key, url, appendUtm) in v.Links)
            await c.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.CampaignLinks (CampaignId, LinkKey, Url, TargetUrl, AppendUtm) VALUES (@id, @key, @url, @target, @appendUtm)",
                new { id, key, url = url.OriginalString, target = appendUtm ? CampaignLinkBuilder.WithUtm(url, code, v.Channel) : url.AbsoluteUri, appendUtm },
                tx, cancellationToken: ct));
    }

    private static Task ClearAudienceAsync(SqlConnection c, SqlTransaction tx, long id, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(@"
DELETE FROM mkt.CampaignRecipients WHERE CampaignId=@id;
UPDATE mkt.Campaigns SET AudienceCount=0, AudienceBuiltAt=NULL, AudienceMatched=NULL, AudienceDefinitionJson=NULL, ExclusionsJson=NULL, ApprovalRequired=0,
    ApprovedBy=NULL, ApprovedAt=NULL, ApprovalNote=NULL WHERE Id=@id", new { id }, tx, cancellationToken: ct));

    public async Task UpdateCostAsync(long id, CostInput input, CancellationToken ct)
    {
        if (input.ActualCost is null or < 0) throw ValidationException.For("actualCost", "actualCost must be >= 0");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var before = await LoadAsync(c, tx, id, ct, forUpdate: true);
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.Campaigns SET ActualCost=@cost, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, cost = input.ActualCost, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "campaign.cost_updated", CampaignEventTypes.EntityType, id, new { before.ActualCost }, new { input.ActualCost }, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await LoadAsync(c, tx, id, ct, forUpdate: true);
        if (r.Status is not (CampaignStatuses.Draft or CampaignStatuses.Cancelled))
            throw new BusinessRuleException("campaign_not_deletable", "Only DRAFT or CANCELLED campaigns can be deleted.");
        var sent = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE CampaignId=@id AND Status='SENT'",
            new { id }, tx, cancellationToken: ct));
        if (sent > 0) throw new BusinessRuleException("campaign_has_sends", "The campaign already sent messages; it is kept for statistics.");
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.Campaigns SET IsDeleted=1, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "campaign.deleted", CampaignEventTypes.EntityType, id, new { r.Code, r.Name, r.Status }, null, ct);
        await tx.CommitAsync(ct);
    }

    // =============================================================================================== audience snapshot
    /// <summary>
    /// Materialises the campaign's segment into mkt.CampaignRecipients (replacing a previous snapshot of a DRAFT campaign). People without
    /// a valid address for the channel, without marketing consent, unsubscribed (channel or ALL) or duplicated are excluded and counted.
    /// </summary>
    public async Task<AudienceBuildResult> BuildAudienceAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var r = await LoadAsync(c, tx, id, ct, forUpdate: true);
        if (r.Status != CampaignStatuses.Draft)
            throw new BusinessRuleException("campaign_not_editable", $"The audience can only be built for DRAFT campaigns (status {r.Status}).");
        if (r.SegmentId is null) throw new BusinessRuleException("segment_required", "Select a segment before building the audience.");
        var segment = await SegmentService.LoadAsync(c, tx, r.SegmentId.Value, ct);
        var def = new SegmentDefinition(segment.EntityType, segment.Match, segment.Rules);
        var compiled = SegmentRuleCompiler.Compile(def, VietnamTime.Today(_clock));
        var rows = await AudienceQuery.AllAsync(c, tx, compiled, _opt.MaxAudience, ct);
        if (rows.Count > _opt.MaxAudience)
            throw new BusinessRuleException("audience_too_large", $"The segment matches more than {_opt.MaxAudience} people (Marketing:MaxAudience). Narrow it down.");
        var eval = await AudienceQuery.EvaluateAsync(c, tx, rows, r.Channel, ct);
        var variants = (await VariantsAsync(c, tx, id, ct)).Select(v => new VariantAssigner.Variant(v.Key, v.SplitPercent)).ToList();

        await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.CampaignRecipients WHERE CampaignId=@id", new { id }, tx, cancellationToken: ct));
        var table = new DataTable();
        foreach (var (col, type) in new (string, Type)[] { ("CampaignId", typeof(long)), ("Recipient", typeof(string)), ("EntityType", typeof(string)),
                     ("EntityId", typeof(long)), ("LeadId", typeof(long)), ("ContactId", typeof(long)), ("CustomerId", typeof(long)), ("FullName", typeof(string)),
                     ("VariantKey", typeof(string)), ("Status", typeof(string)) })
            table.Columns.Add(col, type);
        var variantCounts = variants.ToDictionary(v => v.Key, _ => 0);
        foreach (var e in eval.Eligible)
        {
            var variant = VariantAssigner.Assign(id, e.Recipient, variants);
            if (variant is not null) variantCounts[variant]++;
            var name = e.Row.FullName is { Length: > 200 } fn ? fn[..200] : e.Row.FullName;
            table.Rows.Add(id, e.Recipient, e.Row.EntityType, e.Row.EntityId, (object?)e.Row.LeadId ?? DBNull.Value, (object?)e.Row.ContactId ?? DBNull.Value,
                (object?)e.Row.CustomerId ?? DBNull.Value, (object?)name ?? DBNull.Value, (object?)variant ?? DBNull.Value, RecipientStatuses.Queued);
        }
        if (table.Rows.Count > 0)
        {
            using var bulk = new SqlBulkCopy(c, SqlBulkCopyOptions.CheckConstraints, tx) { DestinationTableName = "mkt.CampaignRecipients", BatchSize = 5000, BulkCopyTimeout = 300 };
            foreach (DataColumn col in table.Columns) bulk.ColumnMappings.Add(col.ColumnName, col.ColumnName);
            await bulk.WriteToServerAsync(table, ct);
        }
        var approvalRequired = eval.Eligible.Count > _opt.ApprovalThreshold;
        var exclusionsJson = JsonSerializer.Serialize(eval.Excluded);
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE mkt.Campaigns SET AudienceCount=@count, AudienceBuiltAt=@now, AudienceMatched=@matched, AudienceDefinitionJson=@def, ExclusionsJson=@exclusionsJson,
    ApprovalRequired=@approvalRequired, ApprovedBy=NULL, ApprovedAt=NULL, ApprovalNote=NULL, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id",
            new { id, count = eval.Eligible.Count, now = _clock.UtcNow, matched = eval.Matched, def = JsonSerializer.Serialize(def, Json), exclusionsJson,
                  approvalRequired, uid = _user.UserId }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.Segments SET LastCount=@matched, LastCountedAt=@now WHERE Id=@sid",
            new { matched = eval.Matched, now = _clock.UtcNow, sid = r.SegmentId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "campaign.audience_built", CampaignEventTypes.EntityType, id, new { previousCount = r.AudienceCount },
            new { segmentId = r.SegmentId, matched = eval.Matched, audience = eval.Eligible.Count, excluded = eval.Excluded, approvalRequired }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Campaign {CampaignId} audience built: {Matched} matched, {Audience} eligible", id, eval.Matched, eval.Eligible.Count);
        return new AudienceBuildResult(id, eval.Matched, eval.Eligible.Count, ReasonCount.From(eval.Excluded), approvalRequired, _opt.ApprovalThreshold,
            variantCounts.Select(kv => new VariantCount(kv.Key, kv.Value)).ToList());
    }

    // =============================================================================================== approval & status flow
    public async Task ApproveAsync(long id, ApproveInput input, CancellationToken ct)
    {
        if (!_user.Has(MarketingPermissions.CampaignsApprove)) throw new ForbiddenException("Approving campaigns requires campaigns.approve.");
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (note is { Length: > 1000 }) throw ValidationException.For("note", "Note is too long (max 1000)");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await LoadAsync(c, tx, id, ct, forUpdate: true);
        if (r.Status != CampaignStatuses.Draft) throw new BusinessRuleException("campaign_not_draft", $"Only DRAFT campaigns can be approved (status {r.Status}).");
        if (r.AudienceBuiltAt is null || r.AudienceCount == 0)
            throw new BusinessRuleException("audience_not_built", "Build a non-empty audience before approving the campaign.");
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.Campaigns SET ApprovedBy=@uid, ApprovedAt=@now, ApprovalNote=@note, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id", new { id, uid = _user.UserId, now = _clock.UtcNow, note }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "campaign.approved", CampaignEventTypes.EntityType, id, null, new { r.AudienceCount, note }, ct);
        await tx.CommitAsync(ct);
    }

    public async Task ScheduleAsync(long id, ScheduleInput input, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        if (input.SendAt is { } at && at.ToUniversalTime() < now.AddMinutes(-1))
            throw ValidationException.For("sendAt", "sendAt must be in the future (leave it empty to send now)");
        if (input.SendAt is { } far && far.ToUniversalTime() > now.AddDays(365)) throw ValidationException.For("sendAt", "sendAt must be within one year");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await LoadAsync(c, tx, id, ct, forUpdate: true);
        if (r.Status != CampaignStatuses.Draft) throw new BusinessRuleException("invalid_status_transition", $"Only DRAFT campaigns can be scheduled (status {r.Status}).");
        if (r.AudienceBuiltAt is null) throw new BusinessRuleException("audience_not_built", "Build the audience before scheduling.");
        var queued = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE CampaignId=@id AND Status='QUEUED'",
            new { id }, tx, cancellationToken: ct));
        if (queued == 0) throw new BusinessRuleException("audience_empty", "The audience has no eligible recipients.");
        if ((r.ApprovalRequired || queued > _opt.ApprovalThreshold) && r.ApprovedAt is null)
            throw new BusinessRuleException("approval_required",
                $"The campaign has {queued} recipients (more than {_opt.ApprovalThreshold}); it must be approved by a campaigns.approve holder first.");
        var t = await c.QuerySingleAsync<(string Channel, bool IsActive, bool IsDeleted, string? Subject, string Body)>(new CommandDefinition(
            "SELECT Channel, IsActive, IsDeleted, Subject, Body FROM mkt.MessageTemplates WHERE Id=@TemplateId", new { r.TemplateId }, tx, cancellationToken: ct));
        if (!t.IsActive || t.IsDeleted || t.Channel != r.Channel) throw new BusinessRuleException("template_unusable", "The campaign template is inactive, deleted or of another channel.");
        var links = (await LinksAsync(c, tx, id, ct)).Where(l => !l.IsAuto).ToList();
        var undefined = UndefinedLinkPlaceholders(t.Subject, t.Body, links.Select(l => l.Key).ToList())
            .Concat((await VariantsAsync(c, tx, id, ct)).SelectMany(v => UndefinedLinkPlaceholders(v.Subject, "", links.Select(l => l.Key).ToList()))).Distinct().ToList();
        if (undefined.Count > 0)
            throw new BusinessRuleException("undefined_link_placeholder", $"The template uses links that the campaign does not define: {string.Join(", ", undefined)}.");
        if (r.Channel == Channels.Email && _domains is not null && await _domains.MarketingBlockAsync(ct) is { } domainProblem)
            throw new BusinessRuleException("sending_domain_unverified", domainProblem);
        var baseUrl = await _urls.GetAsync(ct);
        if ((r.Channel == Channels.Email || links.Count > 0) && baseUrl is null)
            throw new BusinessRuleException("public_base_url_required",
                "Tracked links, the open pixel and the unsubscribe link need a public base URL (Messaging:PublicBaseUrl or messaging.email.publicBaseUrl).");
        // automatic tracking: register the template's static links now; links built from placeholders are registered when rendered
        var autoLinks = 0;
        if (r.Channel == Channels.Email && r.AutoTracking && baseUrl is not null)
            foreach (var url in CampaignAutoTracking.StaticTrackableUrls(t.Body, baseUrl))
            {
                await CampaignLinkStore.EnsureAutoLinkAsync(c, tx, id, r.Code, r.Channel, url, ct);
                autoLinks++;
            }
        var sendAt = input.SendAt?.ToUniversalTime();
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.Campaigns SET Status='SCHEDULED', ScheduledAt=@sendAt, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, sendAt, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "campaign.scheduled", CampaignEventTypes.EntityType, id, new { r.Status },
            new { status = CampaignStatuses.Scheduled, sendAt, recipients = queued, autoTracking = r.Channel == Channels.Email && r.AutoTracking, autoLinks }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Campaign {CampaignId} scheduled for {SendAt} with {Recipients} recipients", id, sendAt?.ToString("O") ?? "now", queued);
    }

    public Task UnscheduleAsync(long id, CancellationToken ct) => TransitionAsync(id, CampaignStatuses.Draft, null, ct);
    public Task PauseAsync(long id, ReasonInput input, CancellationToken ct) => TransitionAsync(id, CampaignStatuses.Paused, input.Reason, ct);
    public Task ResumeAsync(long id, CancellationToken ct) => TransitionAsync(id, null, null, ct);

    public async Task CancelAsync(long id, ReasonInput input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw ValidationException.For("reason", "A reason is required (max 1000 characters)");
        await TransitionAsync(id, CampaignStatuses.Cancelled, reason, ct);
    }

    /// <param name="target">null = resume (back to SENDING if it already started, else SCHEDULED).</param>
    private async Task TransitionAsync(long id, string? target, string? reason, CancellationToken ct)
    {
        if (reason is { Length: > 1000 }) throw ValidationException.For("reason", "Reason is too long (max 1000)");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await LoadAsync(c, tx, id, ct, forUpdate: true);
        var to = target ?? (r.Status != CampaignStatuses.Paused ? "" : r.StartedAt is null ? CampaignStatuses.Scheduled : CampaignStatuses.Sending);
        if (!CampaignStatuses.CanTransition(r.Status, to) || (target is null && r.Status != CampaignStatuses.Paused))
            throw new BusinessRuleException("invalid_status_transition", $"A {r.Status} campaign cannot be {(target is null ? "resumed" : "moved to " + target)}.");
        var now = _clock.UtcNow;
        var sql = to switch
        {
            CampaignStatuses.Paused => "Status='PAUSED', PausedAt=@now, PauseReason=@reason",
            CampaignStatuses.Cancelled => "Status='CANCELLED', CancelledAt=@now, CancelReason=@reason",
            CampaignStatuses.Draft => "Status='DRAFT', ScheduledAt=NULL",
            _ => "Status=@to, PausedAt=NULL, PauseReason=NULL"
        };
        await c.ExecuteAsync(new CommandDefinition($"UPDATE mkt.Campaigns SET {sql}, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, to, now, reason, uid = _user.UserId }, tx, cancellationToken: ct));
        var skipped = 0;
        if (to == CampaignStatuses.Cancelled)
            skipped = await c.ExecuteAsync(new CommandDefinition(
                "UPDATE mkt.CampaignRecipients SET Status='SKIPPED', SkipReason=@skip, LockedUntil=NULL WHERE CampaignId=@id AND Status='QUEUED'",
                new { id, skip = CampaignSkipReasons.Cancelled }, tx, cancellationToken: ct));
        var action = to switch
        {
            CampaignStatuses.Paused => "campaign.paused", CampaignStatuses.Cancelled => "campaign.cancelled", CampaignStatuses.Draft => "campaign.unscheduled",
            _ => "campaign.resumed"
        };
        await _audit.WriteAsync(c, tx, action, CampaignEventTypes.EntityType, id, new { r.Status }, new { status = to, reason, skippedRecipients = skipped }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Campaign {CampaignId} {From} → {To}", id, r.Status, to);
    }

    // =============================================================================================== statistics
    public async Task<object> StatsAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var r = await LoadAsync(c, null, id, ct);
        var totals = await c.QuerySingleAsync<(int Audience, int Queued, int Sent, int Skipped, int Failed, int UniqueOpens, int UniqueClicks, int TotalOpens, int TotalClicks)>(
            new CommandDefinition(@"
SELECT COUNT(*),
       COALESCE(SUM(CASE WHEN Status='QUEUED' THEN 1 ELSE 0 END), 0), COALESCE(SUM(CASE WHEN Status='SENT' THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN Status='SKIPPED' THEN 1 ELSE 0 END), 0), COALESCE(SUM(CASE WHEN Status='FAILED' THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN FirstOpenedAt IS NOT NULL THEN 1 ELSE 0 END), 0), COALESCE(SUM(CASE WHEN FirstClickedAt IS NOT NULL THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(OpenCount), 0), COALESCE(SUM(ClickCount), 0)
FROM mkt.CampaignRecipients WHERE CampaignId=@id", new { id }, cancellationToken: ct));
        var skippedByReason = (await c.QueryAsync<(string Reason, int N)>(new CommandDefinition(@"
SELECT COALESCE(SkipReason, 'UNKNOWN'), COUNT(*) FROM mkt.CampaignRecipients WHERE CampaignId=@id AND Status='SKIPPED' GROUP BY SkipReason",
            new { id }, cancellationToken: ct))).Select(x => new ReasonCount(x.Reason, x.N)).ToList();
        var unsubscribes = await c.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(DISTINCT r.Id) FROM mkt.CampaignRecipients r
JOIN mkt.UnsubscribeRecords u ON u.Recipient = r.Recipient AND u.Channel IN (@Channel, 'ALL') AND u.CreatedAt >= r.SentAt
WHERE r.CampaignId=@id AND r.SentAt IS NOT NULL", new { id, r.Channel }, cancellationToken: ct));
        var leads = await c.QuerySingleAsync<(int Created, int Converted, int Returning)>(new CommandDefinition(@"
SELECT COALESCE(SUM(CASE WHEN Status <> 'DUPLICATE' THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN Status = 'CONVERTED' OR ConvertedAt IS NOT NULL THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN Status = 'DUPLICATE' THEN 1 ELSE 0 END), 0)
FROM crm.Leads WHERE UtmCampaign=@Code AND IsDeleted=0", new { r.Code }, cancellationToken: ct));
        var messageCost = await c.ExecuteScalarAsync<decimal?>(new CommandDefinition(
            "SELECT SUM(Cost) FROM mkt.MessageDeliveryLogs WHERE EntityType='CAMPAIGN' AND EntityId=@id", new { id }, cancellationToken: ct)) ?? 0m;
        var variants = await c.QueryAsync(new CommandDefinition(@"
SELECT v.VariantKey AS [Key], v.Subject, v.SplitPercent, COUNT(r.Id) AS Audience,
       COALESCE(SUM(CASE WHEN r.Status='SENT' THEN 1 ELSE 0 END), 0) AS Sent,
       COALESCE(SUM(CASE WHEN r.FirstOpenedAt IS NOT NULL THEN 1 ELSE 0 END), 0) AS UniqueOpens,
       COALESCE(SUM(CASE WHEN r.FirstClickedAt IS NOT NULL THEN 1 ELSE 0 END), 0) AS UniqueClicks
FROM mkt.CampaignVariants v LEFT JOIN mkt.CampaignRecipients r ON r.CampaignId = v.CampaignId AND r.VariantKey = v.VariantKey
WHERE v.CampaignId=@id GROUP BY v.VariantKey, v.Subject, v.SplitPercent ORDER BY v.VariantKey", new { id }, cancellationToken: ct));
        var links = await c.QueryAsync(new CommandDefinition(@"
SELECT l.LinkKey AS [Key], l.Url, l.IsAuto, COUNT(e.Id) AS TotalClicks, COUNT(DISTINCT e.RecipientId) AS UniqueClicks
FROM mkt.CampaignLinks l LEFT JOIN mkt.CampaignEvents e ON e.LinkId = l.Id AND e.EventType='CLICK'
WHERE l.CampaignId=@id GROUP BY l.LinkKey, l.Url, l.IsAuto ORDER BY l.IsAuto, l.LinkKey", new { id }, cancellationToken: ct));

        static decimal? Rate(int num, int den) => den == 0 ? null : Math.Round((decimal)num / den, 4);
        var totalCost = (r.ActualCost ?? 0m) + messageCost;
        return new
        {
            campaignId = id, r.Code, r.Status, r.Channel,
            audience = totals.Audience, queued = totals.Queued, sent = totals.Sent, skipped = totals.Skipped, skippedByReason, failed = totals.Failed,
            excludedFromAudience = ReasonCount.From(r.ExclusionsJson is null ? null : JsonSerializer.Deserialize<Dictionary<string, int>>(r.ExclusionsJson)),
            uniqueOpens = totals.UniqueOpens, uniqueClicks = totals.UniqueClicks, totalOpens = totals.TotalOpens, totalClicks = totals.TotalClicks,
            openRate = Rate(totals.UniqueOpens, totals.Sent),
            ctr = Rate(totals.UniqueClicks, totals.Sent),
            clickToOpenRate = Rate(totals.UniqueClicks, totals.UniqueOpens),
            unsubscribes,
            unsubscribeRate = Rate(unsubscribes, totals.Sent),
            leadsCreated = leads.Created, leadsConverted = leads.Converted, returningLeads = leads.Returning,
            conversionRate = Rate(leads.Converted, leads.Created),
            budget = r.Budget, actualCost = r.ActualCost, messageCost, totalCost, r.Currency,
            costPerLead = leads.Created == 0 ? (decimal?)null : Math.Round(totalCost / leads.Created, 2),
            budgetUsedPercent = r.Budget is > 0 ? Math.Round(totalCost / r.Budget.Value * 100, 2) : (decimal?)null,
            variants, links,
            r.StartedAt, r.CompletedAt
        };
    }
}
