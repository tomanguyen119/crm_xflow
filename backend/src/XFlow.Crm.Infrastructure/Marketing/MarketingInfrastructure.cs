using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Marketing;

/// <summary>Configuration section "Marketing".</summary>
public sealed class MarketingOptions
{
    /// <summary>Campaigns with more recipients than this need approval by a campaigns.approve holder before they can be scheduled.</summary>
    public int ApprovalThreshold { get; set; } = 500;
    /// <summary>Largest audience a snapshot may hold.</summary>
    public int MaxAudience { get; set; } = 100_000;
    /// <summary>Send worker poll interval.</summary>
    public int WorkerIntervalSeconds { get; set; } = 15;
    /// <summary>Most recipients one worker tick handles per campaign (on top of the per-minute throttle).</summary>
    public int MaxBatchPerTick { get; set; } = 500;
    /// <summary>Claim lease of a recipient being sent; an expired lease means the worker died mid-send.</summary>
    public int LeaseMinutes { get; set; } = 5;
}

/// <summary>
/// HMAC key of open/click tracking tokens. Same secret mechanism as unsubscribe links: Marketing:TrackingSecret, else derived from
/// Security:DataEncryptionKey with a purpose label (so tracking and unsubscribe tokens are never interchangeable).
/// </summary>
public sealed class CampaignTrackingKey
{
    public CampaignTrackingKey(IConfiguration cfg)
    {
        var explicitSecret = cfg["Marketing:TrackingSecret"];
        var baseKey = !string.IsNullOrWhiteSpace(explicitSecret) ? explicitSecret : cfg["Security:DataEncryptionKey"] ?? "";
        if (baseKey.Length < 16) throw new InvalidOperationException("Security:DataEncryptionKey (or Marketing:TrackingSecret) must be configured");
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(baseKey));
        Key = h.ComputeHash(Encoding.UTF8.GetBytes("xflow-crm/campaign-tracking/v1"));
    }
    public byte[] Key { get; }
}

/// <summary>Public base URL used in tracked links (same source as MessageService's unsubscribe links).</summary>
public sealed class PublicUrlResolver
{
    private readonly MessagingOptions _opt;
    private readonly IProviderSettingsStore _settings;
    public PublicUrlResolver(MessagingOptions opt, IProviderSettingsStore settings) { _opt = opt; _settings = settings; }

    public async Task<string?> GetAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_opt.PublicBaseUrl)) return _opt.PublicBaseUrl.TrimEnd('/');
        var s = await _settings.GetAsync(ProviderSchemas.Email, ct);
        return string.IsNullOrWhiteSpace(s["publicBaseUrl"]) ? null : s["publicBaseUrl"]!.TrimEnd('/');
    }
}

/// <summary>One person matched by a segment (uniform shape for LEAD / CONTACT / CUSTOMER segments).</summary>
public sealed class AudienceRow
{
    public string EntityType { get; set; } = "";
    public long EntityId { get; set; }
    public long? LeadId { get; set; }
    public long? ContactId { get; set; }
    public long? CustomerId { get; set; }
    public string? FullName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public bool MarketingConsent { get; set; }
    public string? CompanyName { get; set; }
    public long? OwnerUserId { get; set; }
}

public sealed record EligibleRecipient(AudienceRow Row, string Recipient);

/// <summary>Count per UPPER_SNAKE reason (returned as a list so reason codes keep their exact spelling in camelCase JSON).</summary>
public sealed record ReasonCount(string Reason, int Count)
{
    public static IReadOnlyList<ReasonCount> From(IReadOnlyDictionary<string, int>? d) =>
        d is null ? Array.Empty<ReasonCount>() : d.Select(kv => new ReasonCount(kv.Key, kv.Value)).ToList();
}

public sealed record VariantCount(string Key, int Count);

/// <summary>Result of applying channel eligibility (address, consent, unsubscribe, de-duplication) to a segment's rows.</summary>
public sealed record AudienceEvaluation(int Matched, IReadOnlyList<EligibleRecipient> Eligible, IReadOnlyDictionary<string, int> Excluded);

/// <summary>Runs compiled segments and applies the audience exclusion rules shared by preview and the campaign snapshot.</summary>
public static class AudienceQuery
{
    public static async Task<int> CountAsync(IDbConnection conn, IDbTransaction? tx, CompiledSegment seg, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) {seg.FromWhereSql}", Params(seg), tx, commandTimeout: 120, cancellationToken: ct));

    public static async Task<IReadOnlyList<AudienceRow>> SampleAsync(IDbConnection conn, CompiledSegment seg, int take, CancellationToken ct)
    {
        var p = Params(seg);
        p.Add("__take", take);
        return (await conn.QueryAsync<AudienceRow>(new CommandDefinition(
            $"SELECT TOP (@__take) {SegmentRuleCompiler.SelectColumns(seg.EntityType)} {seg.FromWhereSql} ORDER BY {SegmentRuleCompiler.OrderBy(seg.EntityType)}",
            p, commandTimeout: 120, cancellationToken: ct))).ToList();
    }

    /// <summary>Loads up to <paramref name="max"/>+1 rows (the extra row detects an oversized audience).</summary>
    public static async Task<IReadOnlyList<AudienceRow>> AllAsync(IDbConnection conn, IDbTransaction? tx, CompiledSegment seg, int max, CancellationToken ct)
    {
        var p = Params(seg);
        p.Add("__take", max + 1);
        return (await conn.QueryAsync<AudienceRow>(new CommandDefinition(
            $"SELECT TOP (@__take) {SegmentRuleCompiler.SelectColumns(seg.EntityType)} {seg.FromWhereSql} ORDER BY {SegmentRuleCompiler.OrderBy(seg.EntityType)}",
            p, tx, commandTimeout: 300, cancellationToken: ct))).ToList();
    }

    public static DynamicParameters Params(CompiledSegment seg)
    {
        var p = new DynamicParameters();
        foreach (var kv in seg.Parameters) p.Add(kv.Key, kv.Value);
        return p;
    }

    /// <summary>
    /// Keeps people that can legally receive a MARKETING message on the channel: a valid address (normalised exactly like
    /// MessageService), marketing consent, not unsubscribed from the channel or ALL, one row per recipient (first wins).
    /// </summary>
    public static async Task<AudienceEvaluation> EvaluateAsync(IDbConnection conn, IDbTransaction? tx, IReadOnlyList<AudienceRow> rows, string channel,
        CancellationToken ct)
    {
        var excluded = AudienceExclusions.All.ToDictionary(x => x, _ => 0);
        var candidates = new List<EligibleRecipient>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var recipient = RecipientNormalizer.Normalize(channel, channel == Channels.Email ? r.Email : r.Phone);
            if (recipient is null) { excluded[AudienceExclusions.NoAddress]++; continue; }
            if (!r.MarketingConsent) { excluded[AudienceExclusions.NoConsent]++; continue; }
            if (!seen.Add(recipient)) { excluded[AudienceExclusions.Duplicate]++; continue; }
            candidates.Add(new EligibleRecipient(r, recipient));
        }
        var unsubscribed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in candidates.Select(c => c.Recipient).Chunk(1000))
        {
            var hits = await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT DISTINCT Recipient FROM mkt.UnsubscribeRecords WHERE Channel IN (@channel, 'ALL') AND Recipient IN @chunk",
                new { channel, chunk }, tx, cancellationToken: ct));
            foreach (var h in hits) unsubscribed.Add(h);
        }
        var eligible = new List<EligibleRecipient>(candidates.Count);
        foreach (var c in candidates)
        {
            if (unsubscribed.Contains(c.Recipient)) excluded[AudienceExclusions.Unsubscribed]++;
            else eligible.Add(c);
        }
        return new AudienceEvaluation(rows.Count, eligible, excluded);
    }
}

internal static class RowVersions
{
    public static string? ToBase64(byte[]? rv) => rv is null ? null : Convert.ToBase64String(rv);

    public static byte[] Parse(string? rowVersion)
    {
        if (string.IsNullOrWhiteSpace(rowVersion)) throw ValidationException.For("rowVersion", "rowVersion is required");
        try { return Convert.FromBase64String(rowVersion); }
        catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion is not valid base64"); }
    }
}

internal static class SqlErrors
{
    public static bool IsUniqueViolation(SqlException ex) => ex.Number is 2601 or 2627;
}

/// <summary>Storage of automatically tracked campaign links (mkt.CampaignLinks with IsAuto = 1).</summary>
public static class CampaignLinkStore
{
    /// <summary>
    /// Returns the id of the campaign link for an href found in the campaign e-mail, registering it (key "auto:…", UTM appended like
    /// marketer-defined links) when it is not stored yet. Only these stored targets are ever used by the click redirect.
    /// </summary>
    public static async Task<long> EnsureAutoLinkAsync(SqlConnection c, IDbTransaction? tx, long campaignId, string campaignCode, string channel, string url,
        CancellationToken ct)
    {
        var uri = CampaignLinkBuilder.ParseDestination(url) ?? throw new ArgumentException("Not a trackable absolute http(s) URL", nameof(url));
        var key = CampaignAutoTracking.KeyFor(url);
        const string select = "SELECT Id FROM mkt.CampaignLinks WHERE CampaignId=@campaignId AND LinkKey=@key";
        var existing = await c.ExecuteScalarAsync<long?>(new CommandDefinition(select, new { campaignId, key }, tx, cancellationToken: ct));
        if (existing is { } id) return id;
        try
        {
            return await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.CampaignLinks (CampaignId, LinkKey, Url, TargetUrl, AppendUtm, IsAuto) OUTPUT INSERTED.Id
VALUES (@campaignId, @key, @url, @target, 1, 1)",
                new { campaignId, key, url, target = CampaignLinkBuilder.WithUtm(uri, campaignCode, channel) }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // registered concurrently by another sender pass
            return await c.ExecuteScalarAsync<long>(new CommandDefinition(select, new { campaignId, key }, tx, cancellationToken: ct));
        }
    }
}
