using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Contracts;

namespace XFlow.Crm.Core.Messaging;

public static class Channels
{
    public const string Email = "EMAIL", Zalo = "ZALO", Sms = "SMS", All = "ALL";
    public static readonly string[] Sendable = { Email, Zalo, Sms };
}

public static class MessagePurposes
{
    public const string Transactional = "TRANSACTIONAL", Marketing = "MARKETING";
    public static readonly string[] All = { Transactional, Marketing };
}

public static class DeliveryStatuses
{
    public const string Queued = "QUEUED", Sent = "SENT", Delivered = "DELIVERED", Failed = "FAILED", Blocked = "BLOCKED";
    /// <summary>Statuses that count as "a message reached / was handed to the provider" for frequency caps.</summary>
    public static readonly string[] CountedForCap = { "QUEUED", "SENT", "DELIVERED", "OPENED", "CLICKED" };
}

public static class BlockReasons
{
    public const string NoConsent = "NO_CONSENT", Unsubscribed = "UNSUBSCRIBED", FrequencyCap = "FREQUENCY_CAP", NoProvider = "NO_PROVIDER",
        TestRun = "TEST_RUN", DailyLimit = "DAILY_LIMIT", ZaloTemplateRequired = "ZALO_TEMPLATE_REQUIRED",
        /// <summary>The address is on the email suppression list (hard bounce, complaint, repeated soft bounces or manual).</summary>
        Suppressed = "SUPPRESSED",
        /// <summary>Marketing email whose sender domain is not a verified sending domain.</summary>
        DomainUnverified = "DOMAIN_UNVERIFIED",

        /// <summary>Marketing SMS blocked because the monthly SMS budget is used up.</summary>
        SmsBudget = "SMS_BUDGET";
}

/// <summary>Input facts for the send policy (pure, unit-testable).</summary>
public sealed record MessagePolicyInput(string Purpose, bool HasConsent, bool UnsubscribedChannel, bool UnsubscribedAll,
    int MarketingSentLast7Days, int MarketingCapPerWeek);

public static class MessagePolicy
{
    /// <summary>
    /// Returns the block reason or null when the message may be sent.
    /// TRANSACTIONAL (service notices: receipts, contract/maintenance notices) is blocked only by an "ALL" unsubscribe.
    /// MARKETING requires explicit consent, no unsubscribe on the channel (or ALL) and respects the weekly frequency cap.
    /// </summary>
    public static string? Evaluate(MessagePolicyInput i)
    {
        if (i.UnsubscribedAll) return BlockReasons.Unsubscribed;
        if (i.Purpose != MessagePurposes.Marketing) return null;
        if (i.UnsubscribedChannel) return BlockReasons.Unsubscribed;
        if (!i.HasConsent) return BlockReasons.NoConsent;
        if (IsFrequencyCapReached(i.MarketingSentLast7Days, i.MarketingCapPerWeek)) return BlockReasons.FrequencyCap;
        return null;
    }

    public static bool IsFrequencyCapReached(int sentInWindow, int capPerWeek) => capPerWeek >= 0 && sentInWindow >= capPerWeek;
}

public static partial class RecipientNormalizer
{
    /// <summary>Normalises a recipient for the channel; returns null when invalid. Email → lower-case address; phone → 84xxxxxxxxx.</summary>
    public static string? Normalize(string channel, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return channel == Channels.Email ? NormalizeEmail(raw) : NormalizeVnPhone(raw);
    }

    public static string? NormalizeEmail(string raw)
    {
        var s = raw.Trim();
        if (s.Length > 254 || s.Contains(' ') || !EmailRegex().IsMatch(s)) return null;
        try { return new MailAddress(s).Address.ToLowerInvariant(); } catch (FormatException) { return null; }
    }

    /// <summary>Vietnamese mobile number in international form without '+': 84 + 9 digits (e.g. 84912345678).</summary>
    public static string? NormalizeVnPhone(string raw)
    {
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (raw.TrimStart().StartsWith("+") && !digits.StartsWith("84")) return null; // foreign number
        if (digits.StartsWith("0084")) digits = digits[2..];
        if (digits.StartsWith("840") && digits.Length == 12) digits = "84" + digits[3..]; // "+84 0912…": trunk zero kept after the country code
        if (digits.StartsWith("84") && digits.Length == 11) return digits;
        if (digits.StartsWith("0") && digits.Length == 10) return "84" + digits[1..];
        if (digits.Length == 9 && digits[0] is '3' or '5' or '7' or '8' or '9') return "84" + digits;
        return null;
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$")] private static partial Regex EmailRegex();
}

/// <summary>Signed, non-expiring unsubscribe token: base64url("channel|recipient") + "." + base64url(HMAC-SHA256).</summary>
public static class UnsubscribeToken
{
    public static string Create(byte[] key, string channel, string recipient)
    {
        var payload = Encoding.UTF8.GetBytes($"{channel}|{recipient}");
        return $"{B64(payload)}.{B64(Mac(key, payload))}";
    }

    public static (string Channel, string Recipient)? Verify(byte[] key, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        try
        {
            var payload = FromB64(parts[0]);
            var sig = FromB64(parts[1]);
            if (!CryptographicOperations.FixedTimeEquals(sig, Mac(key, payload))) return null;
            var s = Encoding.UTF8.GetString(payload).Split('|', 2);
            return s.Length == 2 && Channels.Sendable.Concat(new[] { Channels.All }).Contains(s[0]) ? (s[0], s[1]) : null;
        }
        catch (FormatException) { return null; }
    }

    private static byte[] Mac(byte[] key, byte[] payload) { using var h = new HMACSHA256(key); return h.ComputeHash(payload); }
    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

// ----------------------------- Provider adapters --------------------------------------------
public sealed class ProviderNotConfiguredException : Exception
{
    public ProviderNotConfiguredException(string message) : base(message) { }
}

/// <summary>Thrown by a provider for a definitive rejection (bad recipient, rejected template...). Other exceptions are treated as transient.</summary>
public sealed class ProviderRejectedException : Exception
{
    public ProviderRejectedException(string message) : base(message) { }
}

public sealed record ProviderSendResult(string Provider, string? ProviderMessageId, decimal? Cost = null);

/// <summary>File attached to an outbound email (e.g. the quotation PDF).</summary>
public sealed record EmailAttachment(string FileName, string ContentType, byte[] Content);

/// <param name="FromEmail">Sender address; null = the default sending domain's sender (or the SMTP settings' fromEmail).</param>
/// <param name="TextBody">Plain-text alternative; null = derived from the HTML.</param>
/// <param name="DeliveryLogId">mkt.MessageDeliveryLogs id, passed to API providers as a custom argument so delivery webhooks find the log.</param>
public sealed record EmailEnvelope(string To, string? ToName, string Subject, string HtmlBody, IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<EmailAttachment>? Attachments = null, string? FromEmail = null, string? FromName = null, string? ReplyTo = null,
    string? TextBody = null, long? DeliveryLogId = null);

public interface IEmailProvider
{
    Task<ProviderSendResult> SendAsync(EmailEnvelope email, CancellationToken ct = default);
}

/// <summary>Zalo OA ZNS: Phone in 84xxxxxxxxx format, TemplateId = MessageTemplates.ProviderTemplateId.</summary>
public sealed record ZaloEnvelope(string Phone, string TemplateId, IReadOnlyDictionary<string, string> TemplateData, string TrackingId);

public interface IZaloProvider
{
    Task<ProviderSendResult> SendAsync(ZaloEnvelope message, CancellationToken ct = default);
}

/// <summary>Purpose selects the brandname / SMS type (marketing brandname for MARKETING when configured).</summary>
public sealed record SmsEnvelope(string Phone, string Text, string RequestId, string Purpose = MessagePurposes.Transactional);

public interface ISmsProvider
{
    Task<ProviderSendResult> SendAsync(SmsEnvelope message, CancellationToken ct = default);
    /// <summary>Daily message budget (messaging.sms.dailyLimit); null = unlimited.</summary>
    Task<int?> GetDailyLimitAsync(CancellationToken ct = default);
}

/// <summary>
/// Post-render hook for EMAIL bodies: receives the rendered HTML (before the automatic unsubscribe footer is appended) and the
/// recipient's unsubscribe URL, returns the HTML that is logged and sent. Used by campaigns for automatic click/open tracking.
/// </summary>
public interface IEmailBodyTransformer
{
    Task<string> TransformAsync(string htmlBody, string? unsubscribeUrl, CancellationToken ct);
}

/// <summary>Options beyond <see cref="IMessageService"/>: test-run mode renders and logs without sending; optional EMAIL body transformer;
/// optional EMAIL attachments (ignored for other channels).</summary>
public sealed record SendOptions(bool DryRun = false, IEmailBodyTransformer? EmailBodyTransformer = null, IReadOnlyList<EmailAttachment>? Attachments = null);

public interface IMessageDispatcher : IMessageService
{
    Task<SendResult> SendAsync(OutboundMessage message, SendOptions options, CancellationToken ct = default);
}
