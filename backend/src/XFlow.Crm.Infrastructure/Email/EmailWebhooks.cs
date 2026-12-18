using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Email;

public static class EmailEventTypes
{
    public const string Delivered = "DELIVERED", HardBounce = "HARD_BOUNCE", SoftBounce = "SOFT_BOUNCE", Complaint = "COMPLAINT", Open = "OPEN",
        Click = "CLICK", Deferred = "DEFERRED", Dropped = "DROPPED", Unsubscribe = "UNSUBSCRIBE", Other = "OTHER";
}

/// <summary>A provider event normalised across SendGrid / SES / Mailgun.</summary>
public sealed record EmailEvent(string Provider, string EventKey, string Type, string? RawType, string? Recipient, string? ProviderMessageId,
    long? LogId, string? Detail, DateTime? OccurredAt);

/// <summary>Webhook rejected: bad or missing signature, stale timestamp, verification not configured (→ 401).</summary>
public sealed class WebhookRejectedException : Exception
{
    public WebhookRejectedException(string message) : base(message) { }
}

public sealed record WebhookResult(int Received, int Applied, int Duplicates, string? Note = null);

public sealed record EmailEventItem(long Id, string Provider, string EventType, string? RawType, string? Recipient, string? ProviderMessageId,
    long? DeliveryLogId, string Outcome, string? Detail, DateTime? OccurredAt, DateTime ReceivedAt);

/// <summary>Fetches the X.509 certificate SNS signs messages with (SigningCertURL, validated to be an SNS host). Cached per URL.</summary>
public interface ISnsCertificateSource
{
    Task<X509Certificate2> GetAsync(Uri url, CancellationToken ct);
}

public sealed class HttpSnsCertificateSource : ISnsCertificateSource
{
    private static readonly ConcurrentDictionary<string, X509Certificate2> Cache = new();
    private readonly IHttpClientFactory _http;
    public HttpSnsCertificateSource(IHttpClientFactory http) => _http = http;

    public async Task<X509Certificate2> GetAsync(Uri url, CancellationToken ct)
    {
        if (Cache.TryGetValue(url.AbsoluteUri, out var c)) return c;
        var pem = await _http.CreateClient(EmailProviders.HttpClientName).GetStringAsync(url, ct);
        var cert = X509Certificate2.CreateFromPem(pem);
        Cache[url.AbsoluteUri] = cert;
        return cert;
    }
}

/// <summary>
/// Provider delivery webhooks. Each request is authenticated the way the provider documents it:
/// SendGrid — Signed Event Webhook (ECDSA P-256 / SHA-256 over timestamp + raw body, base64 DER signature, public key from settings);
/// Amazon SES — SNS message signature (SignatureVersion 1 SHA1withRSA / 2 SHA256withRSA, certificate from an sns.*.amazonaws.com URL) and the configured topic ARN;
/// Mailgun — HMAC-SHA256(webhook signing key, timestamp + token) in hex.
/// Events update mkt.MessageDeliveryLogs and drive the suppression list.
/// </summary>
public sealed class EmailWebhookService
{
    private static readonly Regex SnsHost = new(@"^sns\.[a-z0-9-]+\.amazonaws\.com(\.cn)?$", RegexOptions.Compiled);
    private readonly IDbConnectionFactory _db;
    private readonly IProviderSettingsStore _settings;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly EmailPlatformOptions _opt;
    private readonly ISnsCertificateSource _certs;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<EmailWebhookService> _log;

    public EmailWebhookService(IDbConnectionFactory db, IProviderSettingsStore settings, IAuditWriter audit, IClock clock, EmailPlatformOptions opt,
        ISnsCertificateSource certs, IHttpClientFactory http, ILogger<EmailWebhookService> log)
    { _db = db; _settings = settings; _audit = audit; _clock = clock; _opt = opt; _certs = certs; _http = http; _log = log; }

    public async Task<PagedResult<EmailEventItem>> ListEventsAsync(PageRequest page, string? provider, string? eventType, long? deliveryLogId, CancellationToken ct)
    {
        const string where = @"(@provider IS NULL OR Provider=@provider) AND (@eventType IS NULL OR EventType=@eventType)
 AND (@deliveryLogId IS NULL OR DeliveryLogId=@deliveryLogId) AND (@search IS NULL OR Recipient LIKE @like)";
        var p = new { provider, eventType, deliveryLogId, search = page.Search, like = $"%{page.Search}%", page.Offset, size = page.SafePageSize };
        await using var c = await _db.OpenAsync(ct);
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.EmailProviderEvents WHERE {where}", p, cancellationToken: ct));
        var items = await c.QueryAsync<EmailEventItem>(new CommandDefinition($@"SELECT Id, Provider, EventType, RawType, Recipient, ProviderMessageId, DeliveryLogId,
    Outcome, Detail, OccurredAt, ReceivedAt FROM mkt.EmailProviderEvents WHERE {where} ORDER BY Id DESC OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<EmailEventItem>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    // ------------------------------------------------------------------ SendGrid
    public async Task<WebhookResult> HandleSendGridAsync(byte[] body, string? signature, string? timestamp, CancellationToken ct)
    {
        var s = await _settings.GetAsync(ProviderSchemas.EmailSendGrid, ct);
        var key = s["webhookVerificationKey"];
        if (string.IsNullOrWhiteSpace(key)) throw new WebhookRejectedException("SendGrid webhook verification key is not configured");
        if (string.IsNullOrWhiteSpace(signature) || string.IsNullOrWhiteSpace(timestamp)) throw new WebhookRejectedException("Missing SendGrid signature headers");
        CheckTimestamp(timestamp);
        if (!VerifySendGrid(key, signature, timestamp, body)) throw new WebhookRejectedException("Invalid SendGrid signature");
        var events = ParseSendGrid(body);
        return await ApplyAsync(events, ct);
    }

    public static bool VerifySendGrid(string publicKeyBase64, string signatureBase64, string timestamp, byte[] body)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            var data = Encoding.UTF8.GetBytes(timestamp).Concat(body).ToArray();
            return ecdsa.VerifyData(data, Convert.FromBase64String(signatureBase64), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }

    public static IReadOnlyList<EmailEvent> ParseSendGrid(byte[] body)
    {
        var list = new List<EmailEvent>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var evt = Str(e, "event") ?? "";
            var type = evt switch
            {
                "delivered" => EmailEventTypes.Delivered,
                "bounce" => Str(e, "type") == "blocked" ? EmailEventTypes.SoftBounce : EmailEventTypes.HardBounce,
                "dropped" => EmailEventTypes.Dropped,
                "deferred" => EmailEventTypes.Deferred,
                "spamreport" => EmailEventTypes.Complaint,
                "open" => EmailEventTypes.Open,
                "click" => EmailEventTypes.Click,
                "unsubscribe" or "group_unsubscribe" => EmailEventTypes.Unsubscribe,
                _ => EmailEventTypes.Other
            };
            var sgId = Str(e, "sg_message_id");
            var messageId = sgId is null ? null : Regex.Replace(sgId, @"\.(filter|recvd|ismtpd).*$", "");
            var at = e.TryGetProperty("timestamp", out var ts) && ts.TryGetInt64(out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime : (DateTime?)null;
            var key = Str(e, "sg_event_id") ?? $"{sgId}:{evt}:{at:O}";
            list.Add(new EmailEvent(EmailProviders.SendGrid, key, type, evt, Str(e, "email"), messageId, LogIdOf(Str(e, EmailProviders.LogIdArg)),
                Str(e, "reason") ?? Str(e, "response") ?? Str(e, "status"), at));
        }
        return list;
    }

    // ------------------------------------------------------------------ Amazon SES (SNS)
    public async Task<WebhookResult> HandleSesAsync(byte[] body, CancellationToken ct)
    {
        var s = await _settings.GetAsync(ProviderSchemas.EmailSes, ct);
        var topic = s["snsTopicArn"];
        if (string.IsNullOrWhiteSpace(topic)) throw new WebhookRejectedException("SES snsTopicArn is not configured");
        JsonElement m;
        try { using var doc = JsonDocument.Parse(body); m = doc.RootElement.Clone(); }
        catch (JsonException) { throw new WebhookRejectedException("Body is not an SNS message"); }
        if (m.ValueKind != JsonValueKind.Object) throw new WebhookRejectedException("Body is not an SNS message");
        if (!string.Equals(Str(m, "TopicArn"), topic, StringComparison.Ordinal)) throw new WebhookRejectedException("SNS topic does not match snsTopicArn");
        await VerifySnsAsync(m, ct);

        var type = Str(m, "Type");
        if (type == "SubscriptionConfirmation")
        {
            var url = new Uri(Str(m, "SubscribeURL") ?? throw new WebhookRejectedException("Missing SubscribeURL"));
            if (url.Scheme != Uri.UriSchemeHttps || !SnsHost.IsMatch(url.Host)) throw new WebhookRejectedException("SubscribeURL is not an SNS endpoint");
            using var res = await _http.CreateClient(EmailProviders.HttpClientName).GetAsync(url, ct);
            _log.LogInformation("SNS subscription to {Topic} confirmed: HTTP {Status}", topic, (int)res.StatusCode);
            await using var c = await _db.OpenAsync(ct);
            await _audit.WriteAsync(c, null, "email_webhook.sns_subscription_confirmed", "SETTINGS", null, null, new { topic, status = (int)res.StatusCode }, ct);
            return new WebhookResult(0, 0, 0, res.IsSuccessStatusCode ? "Subscription confirmed" : $"Subscription confirmation returned HTTP {(int)res.StatusCode}");
        }
        if (type != "Notification") return new WebhookResult(0, 0, 0, $"Ignored SNS message type {type}");
        return await ApplyAsync(ParseSes(Str(m, "MessageId") ?? Guid.NewGuid().ToString(), Str(m, "Message") ?? "{}"), ct);
    }

    /// <summary>SNS string to sign: the documented fields in order, each as "Name\nValue\n" (Subject only when present).</summary>
    public static string SnsStringToSign(JsonElement m)
    {
        var type = Str(m, "Type");
        var fields = type is "SubscriptionConfirmation" or "UnsubscribeConfirmation"
            ? new[] { "Message", "MessageId", "SubscribeURL", "Timestamp", "Token", "TopicArn", "Type" }
            : new[] { "Message", "MessageId", "Subject", "Timestamp", "TopicArn", "Type" };
        var sb = new StringBuilder();
        foreach (var f in fields)
        {
            var v = Str(m, f);
            if (v is null) continue;
            sb.Append(f).Append('\n').Append(v).Append('\n');
        }
        return sb.ToString();
    }

    private async Task VerifySnsAsync(JsonElement m, CancellationToken ct)
    {
        var certUrl = Str(m, "SigningCertURL") ?? Str(m, "SigningCertUrl");
        if (certUrl is null || !Uri.TryCreate(certUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || !SnsHost.IsMatch(url.Host)
            || !url.AbsolutePath.EndsWith(".pem", StringComparison.Ordinal))
            throw new WebhookRejectedException("SigningCertURL is not an SNS certificate URL");
        var version = Str(m, "SignatureVersion");
        var hash = version switch { "1" => HashAlgorithmName.SHA1, "2" => HashAlgorithmName.SHA256, _ => throw new WebhookRejectedException("Unsupported SNS SignatureVersion") };
        byte[] signature;
        try { signature = Convert.FromBase64String(Str(m, "Signature") ?? ""); }
        catch (FormatException) { throw new WebhookRejectedException("Invalid SNS signature"); }
        X509Certificate2 cert;
        try { cert = await _certs.GetAsync(url, ct); }
        catch (Exception ex) when (ex is HttpRequestException or CryptographicException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Could not load the SNS signing certificate {Url}", url);
            throw new WebhookRejectedException("SNS signing certificate unavailable");
        }
        using var rsa = cert.GetRSAPublicKey() ?? throw new WebhookRejectedException("SNS certificate has no RSA key");
        if (!rsa.VerifyData(Encoding.UTF8.GetBytes(SnsStringToSign(m)), signature, hash, RSASignaturePadding.Pkcs1))
            throw new WebhookRejectedException("Invalid SNS signature");
        if (DateTime.TryParse(Str(m, "Timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            && Math.Abs((_clock.UtcNow - t).TotalHours) > 1)
            throw new WebhookRejectedException("SNS message is too old");
    }

    public static IReadOnlyList<EmailEvent> ParseSes(string snsMessageId, string messageJson)
    {
        var list = new List<EmailEvent>();
        using var doc = JsonDocument.Parse(messageJson);
        var r = doc.RootElement;
        var evt = Str(r, "eventType") ?? Str(r, "notificationType") ?? "";
        var mail = r.TryGetProperty("mail", out var mm) ? mm : default;
        var messageId = Str(mail, "messageId");
        long? logId = null;
        if (mail.ValueKind == JsonValueKind.Object && mail.TryGetProperty("tags", out var tags) && tags.TryGetProperty(EmailProviders.LogIdArg, out var tv)
            && tv.ValueKind == JsonValueKind.Array && tv.GetArrayLength() > 0)
            logId = LogIdOf(tv[0].GetString());
        var destination = mail.ValueKind == JsonValueKind.Object && mail.TryGetProperty("destination", out var dst) && dst.ValueKind == JsonValueKind.Array && dst.GetArrayLength() > 0
            ? dst[0].GetString() : null;

        void Add(string type, string? recipient, string? detail, string? at) =>
            list.Add(new EmailEvent(EmailProviders.Ses, $"{snsMessageId}:{recipient}", type, evt, recipient, messageId, logId, detail, ParseTime(at)));

        switch (evt)
        {
            case "Bounce":
            {
                var b = r.GetProperty("bounce");
                var hard = Str(b, "bounceType") == "Permanent";
                foreach (var x in Arr(b, "bouncedRecipients"))
                    Add(hard ? EmailEventTypes.HardBounce : EmailEventTypes.SoftBounce, Str(x, "emailAddress"),
                        $"{Str(b, "bounceType")}/{Str(b, "bounceSubType")}: {Str(x, "diagnosticCode") ?? Str(x, "status")}", Str(b, "timestamp"));
                break;
            }
            case "Complaint":
            {
                var cpl = r.GetProperty("complaint");
                foreach (var x in Arr(cpl, "complainedRecipients"))
                    Add(EmailEventTypes.Complaint, Str(x, "emailAddress"), Str(cpl, "complaintFeedbackType"), Str(cpl, "timestamp"));
                break;
            }
            case "Delivery":
            {
                var d = r.GetProperty("delivery");
                foreach (var x in Arr(d, "recipients")) Add(EmailEventTypes.Delivered, x.GetString(), Str(d, "smtpResponse"), Str(d, "timestamp"));
                break;
            }
            case "Open": Add(EmailEventTypes.Open, destination, null, r.TryGetProperty("open", out var o) ? Str(o, "timestamp") : null); break;
            case "Click": Add(EmailEventTypes.Click, destination, r.TryGetProperty("click", out var k) ? Str(k, "link") : null, r.TryGetProperty("click", out var k2) ? Str(k2, "timestamp") : null); break;
            case "Reject" or "Rendering Failure":
                Add(EmailEventTypes.Dropped, destination, r.TryGetProperty("reject", out var rj) ? Str(rj, "reason") : evt, null); break;
            case "DeliveryDelay": Add(EmailEventTypes.Deferred, destination, r.TryGetProperty("deliveryDelay", out var dd) ? Str(dd, "delayType") : null, null); break;
            case "Subscription": Add(EmailEventTypes.Unsubscribe, destination, null, null); break;
            default: Add(EmailEventTypes.Other, destination, null, null); break;
        }
        return list;
    }

    // ------------------------------------------------------------------ Mailgun
    public async Task<WebhookResult> HandleMailgunAsync(byte[] body, CancellationToken ct)
    {
        var s = await _settings.GetAsync(ProviderSchemas.EmailMailgun, ct);
        var key = s["webhookSigningKey"];
        if (string.IsNullOrWhiteSpace(key)) throw new WebhookRejectedException("Mailgun webhook signing key is not configured");
        JsonElement r;
        try { using var doc = JsonDocument.Parse(body); r = doc.RootElement.Clone(); }
        catch (JsonException) { throw new WebhookRejectedException("Body is not a Mailgun webhook"); }
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("signature", out var sig)) throw new WebhookRejectedException("Missing Mailgun signature");
        var timestamp = Str(sig, "timestamp") ?? ""; var token = Str(sig, "token") ?? ""; var signature = Str(sig, "signature") ?? "";
        CheckTimestamp(timestamp);
        if (!VerifyMailgun(key, timestamp, token, signature)) throw new WebhookRejectedException("Invalid Mailgun signature");
        return await ApplyAsync(ParseMailgun(r), ct);
    }

    public static bool VerifyMailgun(string signingKey, string timestamp, string token, string signature)
    {
        var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes(timestamp + token))).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature.ToLowerInvariant()));
    }

    public static IReadOnlyList<EmailEvent> ParseMailgun(JsonElement r)
    {
        if (!r.TryGetProperty("event-data", out var e)) return Array.Empty<EmailEvent>();
        var evt = Str(e, "event") ?? "";
        var permanent = Str(e, "severity") != "temporary";
        var type = evt switch
        {
            "delivered" => EmailEventTypes.Delivered,
            "failed" => permanent ? EmailEventTypes.HardBounce : EmailEventTypes.SoftBounce,
            "complained" => EmailEventTypes.Complaint,
            "opened" => EmailEventTypes.Open,
            "clicked" => EmailEventTypes.Click,
            "unsubscribed" => EmailEventTypes.Unsubscribe,
            "rejected" => EmailEventTypes.Dropped,
            _ => EmailEventTypes.Other
        };
        string? messageId = null;
        if (e.TryGetProperty("message", out var msg) && msg.TryGetProperty("headers", out var h)) messageId = Str(h, "message-id")?.Trim('<', '>');
        long? logId = e.TryGetProperty("user-variables", out var uv) ? LogIdOf(Str(uv, EmailProviders.LogIdArg)) : null;
        string? detail = null;
        if (e.TryGetProperty("delivery-status", out var ds))
            detail = $"{(ds.TryGetProperty("code", out var code) ? code.ToString() : "")} {Str(ds, "description") ?? Str(ds, "message")}".Trim();
        detail ??= Str(e, "reason");
        DateTime? at = e.TryGetProperty("timestamp", out var ts) && ts.TryGetDouble(out var unix)
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)(unix * 1000)).UtcDateTime : null;
        return new[] { new EmailEvent(EmailProviders.Mailgun, Str(e, "id") ?? Guid.NewGuid().ToString(), type, evt, Str(e, "recipient"), messageId, logId, detail, at) };
    }

    // ------------------------------------------------------------------ apply
    private sealed record LogRow(long Id, string Recipient, string Status, string? BounceType);

    public async Task<WebhookResult> ApplyAsync(IReadOnlyList<EmailEvent> events, CancellationToken ct)
    {
        int applied = 0, dup = 0;
        await using var c = await _db.OpenAsync(ct);
        foreach (var e in events)
        {
            var recipient = e.Recipient is null ? null : RecipientNormalizer.NormalizeEmail(e.Recipient);
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
            var log = await MatchLogAsync(c, tx, e, recipient, ct);
            var outcome = log is null ? "UNMATCHED" : "APPLIED";
            long eventId;
            try
            {
                eventId = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.EmailProviderEvents
    (Provider, EventKey, EventType, RawType, Recipient, ProviderMessageId, DeliveryLogId, Outcome, Detail, OccurredAt)
OUTPUT INSERTED.Id VALUES (@Provider, @key, @Type, @raw, @recipient, @msg, @logId, @outcome, @detail, @OccurredAt)",
                    new
                    {
                        e.Provider, key = SendingDomainService.Clip(e.EventKey, 200), e.Type, raw = SendingDomainService.Clip(e.RawType, 50), recipient,
                        msg = SendingDomainService.Clip(e.ProviderMessageId, 200), logId = log?.Id, outcome, detail = SendingDomainService.Clip(e.Detail, 1000), e.OccurredAt
                    }, tx, cancellationToken: ct));
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                await tx.RollbackAsync(ct);
                dup++;
                continue;
            }
            var at = e.OccurredAt ?? _clock.UtcNow;
            var finalOutcome = await ApplyOneAsync(c, tx, e, log, recipient, at, ct) ?? outcome;
            if (finalOutcome != outcome)
                await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.EmailProviderEvents SET Outcome=@finalOutcome WHERE Id=@eventId", new { finalOutcome, eventId }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            applied++;
        }
        if (events.Count > 0)
            _log.LogInformation("Email webhook {Provider}: {Received} event(s), {Applied} applied, {Duplicates} duplicate(s)", events[0].Provider, events.Count, applied, dup);
        return new WebhookResult(events.Count, applied, dup);
    }

    private static async Task<LogRow?> MatchLogAsync(SqlConnection c, SqlTransaction tx, EmailEvent e, string? recipient, CancellationToken ct)
    {
        if (e.LogId is { } id)
        {
            var byId = await c.QueryFirstOrDefaultAsync<LogRow>(new CommandDefinition(
                "SELECT Id, Recipient, Status, BounceType FROM mkt.MessageDeliveryLogs WITH (UPDLOCK) WHERE Id=@id AND Channel='EMAIL'", new { id }, tx, cancellationToken: ct));
            // the id travels through the provider: trust it only for the same recipient
            if (byId is not null && (recipient is null || string.Equals(byId.Recipient, recipient, StringComparison.OrdinalIgnoreCase))) return byId;
        }
        if (string.IsNullOrWhiteSpace(e.ProviderMessageId)) return null;
        return await c.QueryFirstOrDefaultAsync<LogRow>(new CommandDefinition(@"SELECT TOP 1 Id, Recipient, Status, BounceType FROM mkt.MessageDeliveryLogs WITH (UPDLOCK)
WHERE ProviderMessageId=@msg AND Channel='EMAIL' AND (@recipient IS NULL OR Recipient=@recipient) ORDER BY Id DESC",
            new { msg = e.ProviderMessageId, recipient }, tx, cancellationToken: ct));
    }

    /// <summary>Applies one event; returns a different outcome (SUPPRESSED / IGNORED) when relevant.</summary>
    private async Task<string?> ApplyOneAsync(SqlConnection c, SqlTransaction tx, EmailEvent e, LogRow? log, string? recipient, DateTime at, CancellationToken ct)
    {
        Task Update(string sql) => log is null ? Task.CompletedTask
            : c.ExecuteAsync(new CommandDefinition($"UPDATE mkt.MessageDeliveryLogs SET {sql}, LastEventAt=@at WHERE Id=@id",
                new { id = log.Id, at, detail = SendingDomainService.Clip(e.Detail, 1900) }, tx, cancellationToken: ct));
        Task<long?> Suppress(string reason) => recipient is null ? Task.FromResult<long?>(null)
            : SuppressionService.SuppressAsync(c, tx, _audit, recipient, reason, e.Detail, e.Provider, log?.Id, null, ct);

        switch (e.Type)
        {
            case EmailEventTypes.Delivered:
                await Update(@"Status=CASE WHEN Status IN ('QUEUED','SENT') OR (Status='BOUNCED' AND BounceType='SOFT') THEN 'DELIVERED' ELSE Status END,
    DeliveredAt=ISNULL(DeliveredAt, @at)");
                if (recipient is not null)
                    await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EmailSoftBounces WHERE Email=@recipient", new { recipient }, tx, cancellationToken: ct));
                return null;
            case EmailEventTypes.HardBounce:
                await Update("Status='BOUNCED', BounceType='HARD', BouncedAt=@at, Error=ISNULL(@detail, Error)");
                return await Suppress(SuppressionReasons.HardBounce) is not null ? "SUPPRESSED" : null;
            case EmailEventTypes.SoftBounce:
            {
                // count a message once even when the provider reports every retry
                var counted = log?.BounceType is not null;
                await Update(@"Status=CASE WHEN Status IN ('DELIVERED','OPENED','CLICKED') THEN Status ELSE 'BOUNCED' END,
    BounceType=ISNULL(BounceType, 'SOFT'), BouncedAt=ISNULL(BouncedAt, @at), Error=ISNULL(@detail, Error)");
                if (counted || recipient is null) return null;
                var count = await c.ExecuteScalarAsync<int>(new CommandDefinition(@"
MERGE mkt.EmailSoftBounces WITH (HOLDLOCK) AS t USING (SELECT @recipient AS Email) AS s ON t.Email = s.Email
WHEN MATCHED THEN UPDATE SET BounceCount = t.BounceCount + 1, LastBounceAt=@at, LastDetail=@detail
WHEN NOT MATCHED THEN INSERT (Email, BounceCount, FirstBounceAt, LastBounceAt, LastDetail) VALUES (@recipient, 1, @at, @at, @detail)
OUTPUT INSERTED.BounceCount;", new { recipient, at, detail = SendingDomainService.Clip(e.Detail, 1000) }, tx, cancellationToken: ct));
                var policy = await SuppressionService.GetPolicyAsync(c, tx, ct);
                if (count < policy.SoftBounceLimit) return null;
                return await SuppressionService.SuppressAsync(c, tx, _audit, recipient, SuppressionReasons.SoftBounceLimit,
                    $"{count} soft bounces (limit {policy.SoftBounceLimit}); last: {e.Detail}", e.Provider, log?.Id, null, ct) is not null ? "SUPPRESSED" : null;
            }
            case EmailEventTypes.Complaint:
                await Update("ComplainedAt=ISNULL(ComplainedAt, @at)");
                return await Suppress(SuppressionReasons.Complaint) is not null ? "SUPPRESSED" : null;
            case EmailEventTypes.Open:
                await Update("Status=CASE WHEN Status IN ('SENT','DELIVERED') THEN 'OPENED' ELSE Status END, OpenedAt=ISNULL(OpenedAt, @at)");
                return null;
            case EmailEventTypes.Click:
                await Update("Status=CASE WHEN Status IN ('SENT','DELIVERED','OPENED') THEN 'CLICKED' ELSE Status END, ClickedAt=ISNULL(ClickedAt, @at), OpenedAt=ISNULL(OpenedAt, @at)");
                return null;
            case EmailEventTypes.Dropped:
                await Update("Status=CASE WHEN Status IN ('QUEUED','SENT') THEN 'FAILED' ELSE Status END, Error=ISNULL(@detail, Error)");
                return null;
            case EmailEventTypes.Unsubscribe:
                if (recipient is null) return null;
                var exists = await c.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT COUNT(*) FROM mkt.UnsubscribeRecords WITH (UPDLOCK, HOLDLOCK) WHERE Channel='EMAIL' AND Recipient=@recipient", new { recipient }, tx, cancellationToken: ct));
                if (exists > 0) return null;
                var uid = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.UnsubscribeRecords (Channel, Recipient, Reason, Source)
OUTPUT INSERTED.Id VALUES ('EMAIL', @recipient, @reason, @source)", new { recipient, reason = $"Unsubscribed at {e.Provider}", source = e.Provider }, tx, cancellationToken: ct));
                await _audit.WriteAsync(c, tx, "UNSUBSCRIBE", "UNSUBSCRIBE", uid, null, new { channel = "EMAIL", recipient, source = e.Provider }, ct);
                return null;
            default:
                return log is null ? null : "IGNORED";
        }
    }

    // ------------------------------------------------------------------ helpers
    private void CheckTimestamp(string timestamp)
    {
        if (!long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix)) throw new WebhookRejectedException("Invalid webhook timestamp");
        var t = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
        if (Math.Abs((_clock.UtcNow - t).TotalMinutes) > _opt.WebhookToleranceMinutes) throw new WebhookRejectedException("Webhook timestamp outside the accepted window");
    }

    private static long? LogIdOf(string? v) => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static DateTime? ParseTime(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null
        } : null;
}
