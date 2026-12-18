using System.Security.Cryptography;
using System.Text;

namespace XFlow.Crm.Core.Marketing;

public static class MarketingPermissions
{
    public const string CampaignsView = "campaigns.view", CampaignsManage = "campaigns.manage", CampaignsApprove = "campaigns.approve",
        SegmentsManage = "segments.manage";
}

/// <summary>Enum-like values of the mkt.Campaigns / mkt.CampaignRecipients tables (CHECK constraints of migration 0600).</summary>
public static class CampaignStatuses
{
    public const string Draft = "DRAFT", Scheduled = "SCHEDULED", Sending = "SENDING", Paused = "PAUSED", Completed = "COMPLETED", Cancelled = "CANCELLED";
    public static readonly string[] All = { Draft, Scheduled, Sending, Paused, Completed, Cancelled };

    /// <summary>Allowed manual transitions (SCHEDULED→SENDING and SENDING→COMPLETED are performed by the send worker).</summary>
    public static bool CanTransition(string from, string to) => (from, to) switch
    {
        (Draft, Scheduled) => true,
        (Scheduled, Draft) => true,                    // unschedule
        (Scheduled, Sending) or (Sending, Completed) => true,
        (Scheduled or Sending, Paused) => true,
        (Paused, Scheduled or Sending) => true,        // resume
        (Draft or Scheduled or Sending or Paused, Cancelled) => true,
        _ => false
    };
}

public static class RecipientStatuses
{
    public const string Queued = "QUEUED", Sent = "SENT", Skipped = "SKIPPED", Failed = "FAILED";
    public static readonly string[] All = { Queued, Sent, Skipped, Failed };
}

/// <summary>Reasons a person matched by the segment is not put into the campaign audience snapshot.</summary>
public static class AudienceExclusions
{
    public const string NoAddress = "NO_ADDRESS", NoConsent = "NO_CONSENT", Unsubscribed = "UNSUBSCRIBED", Duplicate = "DUPLICATE";
    public static readonly string[] All = { NoAddress, NoConsent, Unsubscribed, Duplicate };
}

/// <summary>Skip reasons written by the campaign sender itself (MessageService block reasons are stored as they are).</summary>
public static class CampaignSkipReasons
{
    public const string Cancelled = "CAMPAIGN_CANCELLED", Interrupted = "INTERRUPTED";
}

public static class CampaignEventTypes
{
    public const string Sent = "campaign.sent", LinkClicked = "campaign.link_clicked";
    public const string EntityType = "CAMPAIGN";
}

public static class CampaignChannels
{
    /// <summary>
    /// Channels a marketing campaign may use. ZALO ZNS is excluded: MessageService only allows TRANSACTIONAL ZNS templates,
    /// so every marketing Zalo message would be blocked with ZALO_TEMPLATE_REQUIRED.
    /// </summary>
    public static readonly string[] Allowed = { "EMAIL", "SMS" };
}

/// <summary>Deterministic A/B assignment: the same campaign + recipient always lands in the same variant.</summary>
public static class VariantAssigner
{
    public sealed record Variant(string Key, int SplitPercent);

    /// <summary>Returns the variant key for a recipient, or null when the campaign has no variants. Splits must sum to 100.</summary>
    public static string? Assign(long campaignId, string recipient, IReadOnlyList<Variant> variants)
    {
        if (variants.Count == 0) return null;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{campaignId}|{recipient}"));
        var bucket = (int)(BitConverter.ToUInt32(hash, 0) % 100);   // 0..99
        var cumulative = 0;
        foreach (var v in variants)
        {
            cumulative += v.SplitPercent;
            if (bucket < cumulative) return v.Key;
        }
        return variants[^1].Key;
    }
}

/// <summary>
/// Signed open/click tracking token: base64url(payload) + "." + base64url(HMAC-SHA256(key, payload)[..16]).
/// Payload "o:{recipientId}" (open pixel) or "c:{recipientId}:{linkId}" (click). The token never carries a URL: the click
/// endpoint only redirects to a link stored with the recipient's campaign.
/// </summary>
public static class TrackingToken
{
    public sealed record Parsed(char Kind, long RecipientId, long? LinkId);

    public static string ForOpen(byte[] key, long recipientId) => Create(key, $"o:{recipientId}");
    public static string ForClick(byte[] key, long recipientId, long linkId) => Create(key, $"c:{recipientId}:{linkId}");

    public static Parsed? Verify(byte[] key, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        try
        {
            var payload = FromB64(parts[0]);
            var sig = FromB64(parts[1]);
            if (sig.Length != 16 || !CryptographicOperations.FixedTimeEquals(sig, Mac(key, payload))) return null;
            var s = Encoding.ASCII.GetString(payload).Split(':');
            if (s is ["o", var r] && long.TryParse(r, out var rid)) return new Parsed('o', rid, null);
            if (s is ["c", var r2, var l] && long.TryParse(r2, out var rid2) && long.TryParse(l, out var lid)) return new Parsed('c', rid2, lid);
            return null;
        }
        catch (FormatException) { return null; }
    }

    private static string Create(byte[] key, string payload)
    {
        var bytes = Encoding.ASCII.GetBytes(payload);
        return $"{B64(bytes)}.{B64(Mac(key, bytes))}";
    }

    private static byte[] Mac(byte[] key, byte[] payload) { using var h = new HMACSHA256(key); return h.ComputeHash(payload)[..16]; }
    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

/// <summary>Builds the tracked destination of a campaign link: appends utm_source/utm_medium/utm_campaign unless already present.</summary>
public static class CampaignLinkBuilder
{
    /// <summary>Validates an absolute http(s) URL; returns null when invalid.</summary>
    public static Uri? ParseDestination(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2000) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return null;
        if (string.IsNullOrEmpty(u.Host) || !string.IsNullOrEmpty(u.UserInfo)) return null;
        return u;
    }

    public static string WithUtm(Uri url, string campaignCode, string channel)
    {
        var query = url.Query.TrimStart('?');
        var existing = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)[0].ToLowerInvariant()).ToHashSet();
        var add = new List<string>();
        if (!existing.Contains("utm_source")) add.Add("utm_source=xflow-crm");
        if (!existing.Contains("utm_medium")) add.Add("utm_medium=" + Uri.EscapeDataString(channel.ToLowerInvariant()));
        if (!existing.Contains("utm_campaign")) add.Add("utm_campaign=" + Uri.EscapeDataString(campaignCode));
        if (add.Count == 0) return url.AbsoluteUri;
        var b = new UriBuilder(url) { Query = string.Join('&', new[] { query }.Where(q => q.Length > 0).Concat(add)) };
        return b.Uri.AbsoluteUri;
    }
}
