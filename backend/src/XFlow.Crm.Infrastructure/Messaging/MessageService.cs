using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging;

public sealed class MessagingOptions
{
    public int MarketingCapPerWeek { get; set; } = 3;
    public string? PublicBaseUrl { get; set; }
    /// <summary>Allow the SMTP host to resolve to a private / loopback address (on-premise mail relay). Default false: only public hosts.</summary>
    public bool AllowPrivateSmtpHosts { get; set; }
}

/// <summary>HMAC key for unsubscribe links (Messaging:UnsubscribeSecret, or derived from Security:DataEncryptionKey).</summary>
public sealed class UnsubscribeKey
{
    public UnsubscribeKey(IConfiguration cfg)
    {
        var explicitSecret = cfg["Messaging:UnsubscribeSecret"];
        var baseKey = !string.IsNullOrWhiteSpace(explicitSecret) ? explicitSecret : cfg["Security:DataEncryptionKey"] ?? "";
        if (baseKey.Length < 16) throw new InvalidOperationException("Security:DataEncryptionKey (or Messaging:UnsubscribeSecret) must be configured");
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(baseKey));
        Key = h.ComputeHash(Encoding.UTF8.GetBytes("xflow-crm/unsubscribe/v1"));
    }
    public byte[] Key { get; }
}

public sealed record MessageTemplateRow(long Id, string Code, string Channel, string Purpose, string Language, string Name, string? Subject,
    string Body, string? ProviderTemplateId, bool IsActive);

public sealed record RenderedMessage(string? Subject, string Body);

/// <summary>Template rendering shared by sending and the preview endpoint.</summary>
public static class MessageRenderer
{
    public static RenderedMessage Render(MessageTemplateRow t, IReadOnlyDictionary<string, object?> ctx)
    {
        var subject = t.Subject is null ? null : TemplateRenderer.Render(t.Subject, ctx);
        if (t.Channel == Channels.Email) return new(subject, RenderHtml(t.Body, ctx));
        if (t.Channel == Channels.Zalo)
        {
            var data = RenderZaloData(t.Body, ctx);
            return new(subject, JsonSerializer.Serialize(data, RelaxedJson));
        }
        return new(subject, TemplateRenderer.Render(t.Body, ctx));
    }

    private static readonly JsonSerializerOptions RelaxedJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly System.Text.RegularExpressions.Regex Placeholder = new(@"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Renders an HTML template: values are escaped (&amp; &lt; &gt; &quot; &#39;) while Vietnamese text stays readable.</summary>
    public static string RenderHtml(string template, IReadOnlyDictionary<string, object?> ctx) =>
        Placeholder.Replace(template, m => EscapeHtml(TemplateRenderer.Format(TemplateRenderer.Resolve(ctx, m.Groups[1].Value.Trim()))));

    public static string EscapeHtml(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");

    /// <summary>ZALO template Body is a JSON object of ZNS parameters, e.g. {"customer_name":"{{customerName}}"}.</summary>
    public static Dictionary<string, string> RenderZaloData(string body, IReadOnlyDictionary<string, object?> ctx)
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("ZALO template body must be a JSON object of ZNS parameters");
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name,
            p => TemplateRenderer.Render(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText(), ctx));
    }
}

/// <summary>
/// The single entry point for outbound customer messages (email / Zalo ZNS / SMS). Enforces recipient validation, unsubscribe,
/// marketing consent, weekly frequency cap, SMS daily budget and idempotency (DedupeKey), renders the template and logs every
/// attempt to mkt.MessageDeliveryLogs.
/// </summary>
public sealed class MessageService : IMessageDispatcher
{
    private readonly IDbConnectionFactory _db;
    private readonly IEmailProvider _email;
    private readonly IZaloProvider _zalo;
    private readonly ISmsProvider _sms;
    private readonly IProviderSettingsStore _settings;
    private readonly UnsubscribeKey _unsubKey;
    private readonly MessagingOptions _opt;
    private readonly IClock _clock;
    private readonly ILogger<MessageService> _log;
    private readonly ZaloSms.ISmsBudgetGuard? _smsBudget;

    public MessageService(IDbConnectionFactory db, IEmailProvider email, IZaloProvider zalo, ISmsProvider sms, IProviderSettingsStore settings,
        UnsubscribeKey unsubKey, MessagingOptions opt, IClock clock, ILogger<MessageService> log, ZaloSms.ISmsBudgetGuard? smsBudget = null)
    { _db = db; _email = email; _zalo = zalo; _sms = sms; _settings = settings; _unsubKey = unsubKey; _opt = opt; _clock = clock; _log = log; _smsBudget = smsBudget; }

    public Task<SendResult> SendAsync(OutboundMessage message, CancellationToken ct = default) => SendAsync(message, new SendOptions(), ct);

    public async Task<SendResult> SendAsync(OutboundMessage m, SendOptions options, CancellationToken ct = default)
    {
        if (!Channels.Sendable.Contains(m.Channel)) throw ValidationException.For("channel", $"Unknown channel '{m.Channel}'");
        if (!MessagePurposes.All.Contains(m.Purpose)) throw ValidationException.For("purpose", $"Unknown purpose '{m.Purpose}'");

        await using var conn = await _db.OpenAsync(ct);
        if (m.DedupeKey is not null && await FindByDedupeAsync(conn, null, m.DedupeKey, ct) is { } existing) return existing;

        var template = await LoadTemplateAsync(conn, m.TemplateCode, m.Channel, m.Language, ct);
        var purpose = template?.Purpose == MessagePurposes.Marketing ? MessagePurposes.Marketing : m.Purpose;
        var recipient = RecipientNormalizer.Normalize(m.Channel, m.Recipient);
        var log = new LogRow(m, purpose, recipient ?? (string.IsNullOrWhiteSpace(m.Recipient) ? "(empty)" : m.Recipient!.Trim()));

        if (recipient is null) return await FinishEarlyAsync(conn, log, DeliveryStatuses.Failed, null, "Invalid or missing recipient", ct);
        if (template is null)
            return await FinishEarlyAsync(conn, log, DeliveryStatuses.Failed, null, $"Template '{m.TemplateCode}' ({m.Channel}/{m.Language}) not found or inactive", ct);

        // render (unsubscribe link available to marketing templates as {{unsubscribeUrl}})
        var ctx = new Dictionary<string, object?>(m.Context, StringComparer.OrdinalIgnoreCase);
        string? unsubscribeUrl = null;
        if (purpose == MessagePurposes.Marketing)
        {
            var baseUrl = await PublicBaseUrlAsync(ct);
            if (baseUrl is not null) unsubscribeUrl = $"{baseUrl.TrimEnd('/')}/api/public/unsubscribe?token={UnsubscribeToken.Create(_unsubKey.Key, m.Channel, recipient)}";
            ctx["unsubscribeUrl"] = unsubscribeUrl;
        }
        RenderedMessage rendered;
        var effectiveTemplate = m.Channel == Channels.Email && !string.IsNullOrWhiteSpace(m.SubjectOverride) ? template with { Subject = m.SubjectOverride } : template;
        try { rendered = MessageRenderer.Render(effectiveTemplate, ctx); }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return await FinishEarlyAsync(conn, log, DeliveryStatuses.Failed, null, "Template render failed: " + ex.Message, ct);
        }
        if (m.Channel == Channels.Email && options.EmailBodyTransformer is { } transformer)
            rendered = rendered with { Body = await transformer.TransformAsync(rendered.Body, unsubscribeUrl, ct) };
        log = log with { Subject = rendered.Subject, Body = rendered.Body, Recipient = recipient };
        if (purpose == MessagePurposes.Marketing && m.Channel == Channels.Email && unsubscribeUrl is not null && !rendered.Body.Contains(unsubscribeUrl))
            log = log with { Body = rendered.Body + $"<p style=\"font-size:12px;color:#888\">Không muốn nhận email này? <a href=\"{System.Net.WebUtility.HtmlEncode(unsubscribeUrl)}\">Hủy đăng ký</a></p>" };

        // policy checks + QUEUED claim inside one transaction serialised per recipient (frequency cap race)
        string? blockReason;
        long logId;
        await using (var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct))
        {
            // the person behind the address: consent is the consent recorded for THIS address (not a flag passed by the caller),
            // and the weekly cap counts marketing sent to any of the person's addresses on any channel
            var audience = await ResolveAudienceAsync(conn, tx, m.Channel, recipient, ct);
            foreach (var address in audience.Addresses) // sorted: one lock order for every sender
                await conn.ExecuteAsync(new CommandDefinition("EXEC sp_getapplock @Resource=@r, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000",
                    new { r = "msg:" + address }, tx, cancellationToken: ct));
            if (m.DedupeKey is not null && await FindByDedupeAsync(conn, tx, m.DedupeKey, ct) is { } dup) { await tx.RollbackAsync(ct); return dup; }

            var unsub = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT Channel FROM mkt.UnsubscribeRecords WHERE Recipient=@recipient AND Channel IN (@ch, 'ALL')",
                new { recipient, ch = m.Channel }, tx, cancellationToken: ct))).ToList();
            var sinceWeek = _clock.UtcNow.AddDays(-7);
            var marketingCount = purpose == MessagePurposes.Marketing
                ? await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"SELECT COUNT(*) FROM mkt.MessageDeliveryLogs
WHERE Recipient IN @addresses AND Purpose='MARKETING' AND CreatedAt >= @sinceWeek AND Status IN @statuses",
                    new { addresses = audience.Addresses, sinceWeek, statuses = DeliveryStatuses.CountedForCap }, tx, cancellationToken: ct))
                : 0;
            blockReason = MessagePolicy.Evaluate(new MessagePolicyInput(purpose, audience.HasConsent, unsub.Contains(m.Channel),
                unsub.Contains(Channels.All), marketingCount, _opt.MarketingCapPerWeek));

            if (blockReason is null && m.Channel == Channels.Zalo && (purpose != MessagePurposes.Transactional || string.IsNullOrWhiteSpace(template.ProviderTemplateId)))
                blockReason = BlockReasons.ZaloTemplateRequired;
            if (blockReason is null && purpose == MessagePurposes.Marketing && m.Channel == Channels.Email && unsubscribeUrl is null && !options.DryRun)
            {
                log = log with { Error = "Marketing email requires messaging.email.publicBaseUrl (or Messaging:PublicBaseUrl) for the unsubscribe link" };
                blockReason = BlockReasons.NoProvider;
            }
            if (blockReason is null && m.Channel == Channels.Sms && !options.DryRun)
            {
                var limit = await _sms.GetDailyLimitAsync(ct);
                if (limit is not null)
                {
                    // the provider's daily quota counts Vietnamese calendar days (00:00 ICT), not UTC days
                    var dayStart = VietnamTime.StartOfTodayUtc(_clock.UtcNow);
                    var sentToday = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"SELECT COUNT(*) FROM mkt.MessageDeliveryLogs
WHERE Channel='SMS' AND CreatedAt >= @dayStart AND Status IN ('QUEUED','SENT','DELIVERED')", new { dayStart }, tx, cancellationToken: ct));
                    if (sentToday >= limit) blockReason = BlockReasons.DailyLimit;
                }
                // monthly SMS budget: marketing is blocked when exceeded, transactional is sent and the overrun logged
                if (blockReason is null && _smsBudget is not null)
                    blockReason = await _smsBudget.CheckAsync(conn, tx, purpose, recipient, log.Body, m.TemplateCode, ct);
            }

            if (options.DryRun)
            {
                log = log with { Error = blockReason is null ? "Test run: rendered, not sent" : $"Test run: would be blocked ({blockReason})" };
                blockReason = BlockReasons.TestRun;
            }
            var status = blockReason is null ? DeliveryStatuses.Queued : DeliveryStatuses.Blocked;
            try { logId = await InsertLogAsync(conn, tx, log, status, blockReason, ct); }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                await tx.RollbackAsync(ct);
                return (await FindByDedupeAsync(conn, null, m.DedupeKey!, ct))!;
            }
            await tx.CommitAsync(ct);
        }
        if (blockReason is not null) return new SendResult(logId, DeliveryStatuses.Blocked, blockReason, log.Error);

        // hand to provider (outside the transaction)
        try
        {
            var r = await DeliverAsync(m.Channel, template, log, unsubscribeUrl, logId, options.Attachments, ct);
            await UpdateLogAsync(conn, logId, DeliveryStatuses.Sent, null, null, r.Provider, r.ProviderMessageId, r.Cost, ct);
            return new SendResult(logId, DeliveryStatuses.Sent, null, null);
        }
        catch (ProviderNotConfiguredException ex)
        {
            await UpdateLogAsync(conn, logId, DeliveryStatuses.Blocked, BlockReasons.NoProvider, ex.Message, null, null, null, ct);
            return new SendResult(logId, DeliveryStatuses.Blocked, BlockReasons.NoProvider, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Message {LogId} to {Channel} failed", logId, m.Channel);
            var err = ex.Message.Length > 1900 ? ex.Message[..1900] : ex.Message;
            await UpdateLogAsync(conn, logId, DeliveryStatuses.Failed, null, err, null, null, null, ct);
            return new SendResult(logId, DeliveryStatuses.Failed, null, err);
        }
    }

    private async Task<ProviderSendResult> DeliverAsync(string channel, MessageTemplateRow t, LogRow log, string? unsubscribeUrl, long logId,
        IReadOnlyList<EmailAttachment>? attachments, CancellationToken ct)
    {
        switch (channel)
        {
            case Channels.Email:
                var headers = new Dictionary<string, string> { ["X-XFlow-Message-Id"] = logId.ToString() };
                if (unsubscribeUrl is not null)
                {
                    headers["List-Unsubscribe"] = $"<{unsubscribeUrl}>";
                    headers["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click";
                }
                return await _email.SendAsync(new EmailEnvelope(log.Recipient, null, log.Subject ?? t.Name, log.Body!, headers, attachments), ct);
            case Channels.Zalo:
                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(log.Body!)!;
                return await _zalo.SendAsync(new ZaloEnvelope(log.Recipient, t.ProviderTemplateId!, data, $"xflow-{logId}"), ct);
            default:
                return await _sms.SendAsync(new SmsEnvelope(log.Recipient, log.Body!, $"xflow-{logId}", log.Purpose), ct);
        }
    }

    private async Task<string?> PublicBaseUrlAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_opt.PublicBaseUrl)) return _opt.PublicBaseUrl;
        var s = await _settings.GetAsync(ProviderSchemas.Email, ct);
        return string.IsNullOrWhiteSpace(s["publicBaseUrl"]) ? null : s["publicBaseUrl"];
    }

    private sealed record Audience(bool HasConsent, IReadOnlyList<string> Addresses);
    private sealed class PersonAddressRow { public bool MarketingConsent { get; set; } public string? NormalizedEmail { get; set; } public string? NormalizedPhone { get; set; } }

    /// <summary>
    /// Finds the leads / contacts that hold the recipient address. Marketing consent is true when one of them recorded consent
    /// (the caller's context is not trusted: a workflow may send to an address other than the record it was triggered for).
    /// Addresses = the recipient plus every email / mobile of those records in recipient form, sorted, so the weekly marketing cap
    /// is per person across channels. Unsubscribe stays per address and channel (or ALL).
    /// </summary>
    private static async Task<Audience> ResolveAudienceAsync(SqlConnection conn, SqlTransaction tx, string channel, string recipient, CancellationToken ct)
    {
        var email = channel == Channels.Email ? recipient : null;
        var phone = channel == Channels.Email ? null : "0" + recipient[2..]; // 84912345678 -> 0912345678 (CRM form)
        var rows = (await conn.QueryAsync<PersonAddressRow>(new CommandDefinition(@"
SELECT MarketingConsent, NormalizedEmail, NormalizedPhone FROM crm.Leads WHERE IsDeleted=0 AND (NormalizedEmail=@email OR NormalizedPhone=@phone)
UNION ALL
SELECT MarketingConsent, NormalizedEmail, NormalizedPhone FROM crm.Contacts WHERE IsDeleted=0 AND (NormalizedEmail=@email OR NormalizedPhone=@phone)",
            new { email, phone }, tx, cancellationToken: ct))).ToList();
        var addresses = new SortedSet<string>(StringComparer.Ordinal) { recipient };
        foreach (var r in rows)
        {
            if (r.NormalizedEmail is not null && RecipientNormalizer.NormalizeEmail(r.NormalizedEmail) is { } e) addresses.Add(e);
            if (r.NormalizedPhone is not null && RecipientNormalizer.NormalizeVnPhone(r.NormalizedPhone) is { } p) addresses.Add(p);
        }
        return new Audience(rows.Any(r => r.MarketingConsent), addresses.ToList());
    }

    public static async Task<MessageTemplateRow?> LoadTemplateAsync(SqlConnection conn, string code, string channel, string language, CancellationToken ct) =>
        await conn.QueryFirstOrDefaultAsync<MessageTemplateRow>(new CommandDefinition(@"
SELECT TOP 1 Id, Code, Channel, Purpose, Language, Name, Subject, Body, ProviderTemplateId, IsActive
FROM mkt.MessageTemplates
WHERE Code=@code AND Channel=@channel AND IsDeleted=0 AND IsActive=1 AND Language IN (@language, 'vi')
ORDER BY CASE WHEN Language=@language THEN 0 ELSE 1 END", new { code, channel, language = string.IsNullOrWhiteSpace(language) ? "vi" : language }, cancellationToken: ct));

    private static async Task<SendResult?> FindByDedupeAsync(SqlConnection conn, SqlTransaction? tx, string key, CancellationToken ct)
    {
        var row = await conn.QueryFirstOrDefaultAsync<(long Id, string Status, string? BlockReason, string? Error)>(new CommandDefinition(
            "SELECT Id, Status, BlockReason, Error FROM mkt.MessageDeliveryLogs WHERE DedupeKey=@key", new { key }, tx, cancellationToken: ct));
        return row.Id == 0 ? null : new SendResult(row.Id, row.Status, row.BlockReason, row.Error);
    }

    private async Task<SendResult> FinishEarlyAsync(SqlConnection conn, LogRow log, string status, string? reason, string error, CancellationToken ct)
    {
        try
        {
            var id = await InsertLogAsync(conn, null, log with { Error = error }, status, reason, ct);
            return new SendResult(id, status, reason, error);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return (await FindByDedupeAsync(conn, null, log.Message.DedupeKey!, ct))!;
        }
    }

    private sealed record LogRow(OutboundMessage Message, string Purpose, string Recipient, string? Subject = null, string? Body = null, string? Error = null);

    private static Task<long> InsertLogAsync(SqlConnection conn, SqlTransaction? tx, LogRow l, string status, string? blockReason, CancellationToken ct) =>
        conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, TemplateCode, Subject, Body, EntityType, EntityId, WorkflowExecutionId, DedupeKey, Status, BlockReason, Error)
OUTPUT INSERTED.Id
VALUES (@Channel, @Purpose, @Recipient, @TemplateCode, @Subject, @Body, @EntityType, @EntityId, @WorkflowExecutionId, @DedupeKey, @status, @blockReason, @Error)",
            new
            {
                l.Message.Channel, l.Purpose, Recipient = l.Recipient.Length > 256 ? l.Recipient[..256] : l.Recipient, l.Message.TemplateCode,
                Subject = l.Subject is { Length: > 300 } ? l.Subject[..300] : l.Subject, l.Body, l.Message.EntityType, l.Message.EntityId,
                l.Message.WorkflowExecutionId, l.Message.DedupeKey, status, blockReason, l.Error
            }, tx, cancellationToken: ct));

    private static Task UpdateLogAsync(SqlConnection conn, long id, string status, string? blockReason, string? error, string? provider,
        string? providerMessageId, decimal? cost, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"
UPDATE mkt.MessageDeliveryLogs SET Status=@status, BlockReason=@blockReason, Error=@error, Provider=@provider, ProviderMessageId=@providerMessageId,
    Cost=@cost, SentAt=CASE WHEN @status='SENT' THEN SYSUTCDATETIME() ELSE SentAt END
WHERE Id=@id", new { id, status, blockReason, error, provider, providerMessageId, cost }, cancellationToken: CancellationToken.None));
}
