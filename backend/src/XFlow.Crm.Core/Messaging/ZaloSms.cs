using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XFlow.Crm.Core.Messaging;

/// <summary>Events and codes of the Zalo / SMS package.</summary>
public static class ZaloSmsCodes
{
    /// <summary>A customer replied (Zalo OA message) to the CRM. Entity: LEAD, or CUSTOMER (payload.contactId) for contacts.</summary>
    public const string MessageReplied = "message.replied";
    public const string NotificationType = "MESSAGING_ALERT";

    public static class ConnectionStatuses
    {
        public const string Connected = "CONNECTED", RefreshFailed = "REFRESH_FAILED", Expired = "EXPIRED", Disconnected = "DISCONNECTED";
    }

    public static class ReminderChannels
    {
        public const string Zalo = "ZALO", Sms = "SMS", ZaloThenSms = "ZALO_THEN_SMS";
        public static readonly string[] All = { Zalo, Sms, ZaloThenSms };
    }

    public static class OtpPurposes
    {
        public const string PortalPhone = "PORTAL_PHONE";
        public static readonly string[] All = { PortalPhone };
    }

    public const string AppointmentTemplate = "CUSTOMER_APPOINTMENT_REMINDER", PaymentTemplate = "CUSTOMER_PAYMENT_REMINDER", OtpTemplate = "OTP_VERIFY";

    /// <summary>Published by the customer reminder scanner once per (appointment / installment, window, opted-in contact); the seeded system
    /// workflows CUSTOMER_APPOINTMENT_REMINDER_FLOW / CUSTOMER_PAYMENT_REMINDER_FLOW send the Zalo / SMS message. Entity: CONTACT.</summary>
    public const string AppointmentReminderDue = "contact.appointment_reminder_due", PaymentReminderDue = "contact.payment_reminder_due";
}

/// <summary>SMS provider adapters behind <see cref="ISmsProvider"/> (the active one is chosen in core.Settings messaging.sms.routing).</summary>
public static class SmsProviderCodes
{
    public const string Esms = "ESMS", SpeedSms = "SPEEDSMS";
    public static readonly string[] All = { Esms, SpeedSms };
}

/// <summary>OAuth 2.0 PKCE helpers (RFC 7636, S256) as required by the Zalo OA v4 permission flow.</summary>
public static class Pkce
{
    /// <summary>43-character URL-safe random verifier.</summary>
    public static string CreateVerifier() => B64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>code_challenge = BASE64URL(SHA256(ASCII(code_verifier))) without padding.</summary>
    public static string Challenge(string verifier) => B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string CreateState() => B64Url(RandomNumberGenerator.GetBytes(24));

    public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Zalo OA webhook signature: header X-ZEvent-Signature = "mac=" + hex(SHA256(appId + rawBody + timestamp + oaSecretKey)).</summary>
public static class ZaloWebhookSignature
{
    public static string Compute(string appId, string rawBody, string timestamp, string oaSecretKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(appId + rawBody + timestamp + oaSecretKey))).ToLowerInvariant();

    public static bool Verify(string? header, string appId, string rawBody, string? timestamp, string oaSecretKey)
    {
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(oaSecretKey)) return false;
        var given = header.Trim();
        if (given.StartsWith("mac=", StringComparison.OrdinalIgnoreCase)) given = given[4..];
        var expected = Compute(appId, rawBody, timestamp, oaSecretKey);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given.ToLowerInvariant()), Encoding.ASCII.GetBytes(expected));
    }
}

/// <summary>SMS segment arithmetic (GSM-7: 160 / 153 per part; Unicode: 70 / 67 per part).</summary>
public static class SmsSegments
{
    public static bool IsUnicode(string text) => text.Any(c => c > 127);

    public static int Count(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 1;
        var len = text.Length;
        if (IsUnicode(text)) return len <= 70 ? 1 : (len + 66) / 67;
        return len <= 160 ? 1 : (len + 152) / 153;
    }
}

/// <summary>Monthly SMS budget policy (pure).</summary>
public sealed record SmsBudgetDecision(bool Block, bool OverBudget, string? Reason);

public static class SmsBudgetPolicy
{
    /// <summary>
    /// MARKETING messages are blocked once the month's spend + this message's cost would exceed the budget, or the message count would
    /// exceed the monthly limit. TRANSACTIONAL messages (OTP, reminders, service notices) are never blocked here; OverBudget is reported
    /// so the caller logs the overrun. Null budget / limit = unlimited.
    /// </summary>
    public static SmsBudgetDecision Evaluate(string purpose, decimal spent, int sentCount, decimal messageCost, decimal? monthlyBudget, int? monthlyLimit)
    {
        string? reason = null;
        if (monthlyBudget is { } b && spent + messageCost > b) reason = "BUDGET";
        else if (monthlyLimit is { } l && sentCount + 1 > l) reason = "COUNT";
        if (reason is null) return new(false, false, null);
        return new(purpose == MessagePurposes.Marketing, true, reason);
    }
}

/// <summary>OTP codes: 6 random digits, stored as HMAC-SHA256(key, purpose|phone|code) only.</summary>
public static class OtpCodes
{
    public static string Generate() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static byte[] Hash(byte[] key, string purpose, string phone, string code)
    {
        using var h = new HMACSHA256(key);
        return h.ComputeHash(Encoding.UTF8.GetBytes($"{purpose}|{phone}|{code.Trim()}"));
    }

    public static bool Matches(byte[] key, string purpose, string phone, string code, byte[] stored) =>
        code.Length is > 0 and <= 10 && CryptographicOperations.FixedTimeEquals(Hash(key, purpose, phone, code), stored);
}

/// <summary>A parameter of an approved ZNS template (Zalo template detail API, listParams).</summary>
public sealed record ZnsParam(string Name, bool Require, string? Type, int? MaxLength, int? MinLength, bool AcceptNull);

public static class ZnsParams
{
    public static IReadOnlyList<ZnsParam> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<ZnsParam>();
        using var doc = JsonDocument.Parse(json);
        return FromElement(doc.RootElement);
    }

    public static IReadOnlyList<ZnsParam> FromElement(JsonElement arr)
    {
        if (arr.ValueKind != JsonValueKind.Array) return Array.Empty<ZnsParam>();
        var list = new List<ZnsParam>();
        foreach (var p in arr.EnumerateArray())
        {
            var name = Str(p, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            list.Add(new ZnsParam(name, Bool(p, "require"), Str(p, "type"), Int(p, "maxLength"), Int(p, "minLength"), Bool(p, "acceptNull")));
        }
        return list;
    }

    /// <summary>Errors of the data sent for a template: unknown parameters, missing required ones, length limits.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<ZnsParam> spec, IReadOnlyDictionary<string, string> data)
    {
        var errors = new List<string>();
        foreach (var k in data.Keys.Where(k => spec.All(p => p.Name != k))) errors.Add($"'{k}' is not a parameter of the ZNS template");
        foreach (var p in spec)
        {
            data.TryGetValue(p.Name, out var v);
            if (string.IsNullOrWhiteSpace(v))
            {
                if (p.Require && !p.AcceptNull) errors.Add($"'{p.Name}' is required");
                continue;
            }
            if (p.MaxLength is { } max && max > 0 && v.Length > max) errors.Add($"'{p.Name}' exceeds {max} characters");
            if (p.MinLength is { } min && v.Length < min) errors.Add($"'{p.Name}' is shorter than {min} characters");
        }
        return errors;
    }

    private static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Null ? null : v.GetRawText()) : null;
    private static bool Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b) && b));
    private static int? Int(JsonElement e, string n) => e.TryGetProperty(n, out var v)
        ? v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var j) ? j : null
        : null;
}
