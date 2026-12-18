using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Integration;

/// <summary>Comma/space/semicolon separated list of IP addresses and CIDR ranges (IPv4 and IPv6). Empty = any address.</summary>
public sealed class IpAllowlist
{
    private readonly List<System.Net.IPNetwork> _networks;
    private IpAllowlist(List<System.Net.IPNetwork> networks) => _networks = networks;

    public bool AllowsAny => _networks.Count == 0;

    /// <summary>Parses the list; invalid entries are returned in <paramref name="invalid"/>.</summary>
    public static IpAllowlist Parse(string? csv, out List<string> invalid)
    {
        invalid = new List<string>();
        var list = new List<System.Net.IPNetwork>();
        foreach (var raw in (csv ?? "").Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = raw.Trim();
            if (entry.Contains('/'))
            {
                if (System.Net.IPNetwork.TryParse(entry, out var net)) list.Add(net); else invalid.Add(entry);
            }
            else if (IPAddress.TryParse(entry, out var ip))
            {
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                list.Add(new System.Net.IPNetwork(ip, ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128));
            }
            else invalid.Add(entry);
        }
        return new IpAllowlist(list);
    }

    public static IpAllowlist Parse(string? csv) => Parse(csv, out _);

    public bool IsAllowed(IPAddress? ip)
    {
        if (AllowsAny) return true;
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return _networks.Any(n => n.BaseAddress.AddressFamily == ip.AddressFamily && n.Contains(ip));
    }
}

/// <summary>Removes secrets from payloads before they are logged or stored.</summary>
public static class PayloadSanitizer
{
    private static readonly string[] SensitiveFragments =
        { "password", "passwd", "secret", "token", "apikey", "authorization", "cardnumber", "cvv", "signature" };
    private static readonly HashSet<string> SensitiveExact = new(StringComparer.OrdinalIgnoreCase) { "otp", "pin", "cvc", "totp", "otpcode", "pincode" };

    public const string Redacted = "***";

    public static bool IsSensitiveName(string name)
    {
        var n = name.Replace("-", "").Replace("_", "").ToLowerInvariant();
        return SensitiveExact.Contains(n) || SensitiveFragments.Any(n.Contains);
    }

    /// <summary>Returns the JSON with sensitive properties replaced by "***". Non-JSON input is returned as a JSON string (truncated).</summary>
    public static string Sanitize(string? json, int maxLength = 65536)
    {
        if (string.IsNullOrWhiteSpace(json)) return "{}";
        JsonNode? node;
        try { node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException) { return JsonSerializer.Serialize(new { raw = Truncate(json, Math.Min(maxLength, 4000)) }); }
        Scrub(node);
        var s = node?.ToJsonString() ?? "null";
        return s.Length <= maxLength ? s : JsonSerializer.Serialize(new { truncated = true, raw = Truncate(s, maxLength - 100) });
    }

    private static void Scrub(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (IsSensitiveName(key)) o[key] = Redacted;
                    else Scrub(o[key]);
                }
                break;
            case JsonArray a:
                foreach (var item in a) Scrub(item);
                break;
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>Idempotency-Key header rules.</summary>
public static partial class IdempotencyKeys
{
    public static bool IsValid(string? key) => key is not null && KeyRegex().IsMatch(key);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:\-]{0,99}$")] private static partial Regex KeyRegex();
}

/// <summary>Maps internal CRM state to the small, non-sensitive status vocabulary sent back to the websites.</summary>
public static class SyncStatusMapper
{
    /// <summary>Event types synchronised back to the websites (default set when an app has no SyncEventsCsv).</summary>
    public static readonly string[] DefaultSyncEvents =
    {
        EventTypes.LeadStatusChanged, EventTypes.LeadConverted, EventTypes.OpportunityStageChanged, EventTypes.OpportunityWon,
        EventTypes.ContractSigned, EventTypes.PaymentConfirmed, EventTypes.ContractDeploymentReady
    };

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["received"] = "Đã tiếp nhận yêu cầu",
        ["contacted"] = "Đã liên hệ",
        ["consulting"] = "Đang tư vấn",
        ["qualified"] = "Đã xác định nhu cầu",
        ["not_qualified"] = "Chưa phù hợp",
        ["converted"] = "Đã chuyển thành cơ hội",
        ["demo"] = "Demo sản phẩm",
        ["proposal"] = "Đang báo giá / đề xuất",
        ["contract_pending"] = "Chờ ký hợp đồng",
        ["won"] = "Đã chốt",
        ["closed_lost"] = "Đã đóng",
        ["contract_signed"] = "Đã ký hợp đồng",
        ["payment_confirmed"] = "Đã xác nhận thanh toán",
        ["deployment"] = "Sẵn sàng triển khai",
    };

    public static string? FromLeadStatus(string? status) => status?.ToUpperInvariant() switch
    {
        LeadStatuses.New => "received",
        LeadStatuses.Contacted => "contacted",
        LeadStatuses.Nurturing => "consulting",
        LeadStatuses.Qualified => "qualified",
        LeadStatuses.Unqualified => "not_qualified",
        LeadStatuses.Converted => "converted",
        _ => null // DUPLICATE and unknown values are never synced
    };

    public static string? FromOpportunityStage(string? stage) => stage?.ToUpperInvariant() switch
    {
        OpportunityStages.New or OpportunityStages.Contacted or OpportunityStages.Discovery or OpportunityStages.NeedsIdentified
            or OpportunityStages.Consulted => "consulting",
        OpportunityStages.Demo => "demo",
        OpportunityStages.Quoting or OpportunityStages.QuoteSent or OpportunityStages.Negotiation => "proposal",
        OpportunityStages.AwaitingSignature => "contract_pending",
        OpportunityStages.Won => "won",
        OpportunityStages.Lost => "closed_lost",
        _ => null
    };

    /// <summary>Status for events whose meaning does not depend on entity state.</summary>
    public static string? FixedStatusFor(string eventType) => eventType switch
    {
        EventTypes.LeadConverted => "converted",
        EventTypes.OpportunityWon => "won",
        EventTypes.ContractSigned => "contract_signed",
        EventTypes.PaymentConfirmed => "payment_confirmed",
        EventTypes.ContractDeploymentReady => "deployment",
        _ => null
    };

    public static IReadOnlyList<string> ParseEventsCsv(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? DefaultSyncEvents
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
}

/// <summary>Outbound delivery retry policy: 1m, 5m, 15m, 1h, 6h, then every 6h; DEAD after MaxAttempts.</summary>
public static class SyncRetryPolicy
{
    public const int MaxAttempts = 8;
    public static readonly TimeSpan[] Backoff =
        { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(6) };

    /// <summary>Delay before the next attempt after <paramref name="attemptsSoFar"/> failed attempts (1-based).</summary>
    public static TimeSpan DelayAfter(int attemptsSoFar) => Backoff[Math.Clamp(attemptsSoFar - 1, 0, Backoff.Length - 1)];
}
