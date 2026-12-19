using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging.ZaloSms;

public sealed record CallbackResult(int StatusCode, string Outcome, string? Note = null);

public sealed class InboundMessageDto
{
    public long Id { get; set; }
    public string Channel { get; set; } = "";
    public string? ProviderUserId { get; set; }
    public string? Phone { get; set; }
    public string? EntityType { get; set; }
    public long? EntityId { get; set; }
    public string? EntityName { get; set; }
    public long? CustomerId { get; set; }
    public string MessageType { get; set; } = "";
    public string? Text { get; set; }
    public long? RelatedDeliveryLogId { get; set; }
    public long? CampaignId { get; set; }
    public long? ActivityId { get; set; }
    public DateTime ReceivedAt { get; set; }
}

/// <summary>
/// Provider callbacks: the Zalo OA webhook (signature X-ZEvent-Signature) and the eSMS delivery report (per-message signed CallbackUrl).
/// Delivery reports move the delivery log to DELIVERED / FAILED; customer messages sent to the OA are recorded as replies: an inbound
/// message row, a ZALO activity on the lead / contact and the domain event message.replied.
/// </summary>
public sealed class MessagingCallbackService
{
    public const int MaxBodyBytes = 256 * 1024;
    private static readonly string[] InboundEvents =
    {
        "user_send_text", "user_send_image", "user_send_link", "user_send_audio", "user_send_video", "user_send_sticker", "user_send_location",
        "user_send_business_card", "user_send_file", "user_send_gif",
    };
    private readonly IDbConnectionFactory _db;
    private readonly IProviderSettingsStore _settings;
    private readonly IEventPublisher _events;
    private readonly ZaloSmsKeys _keys;
    private readonly IClock _clock;
    private readonly ILogger<MessagingCallbackService> _log;

    public MessagingCallbackService(IDbConnectionFactory db, IProviderSettingsStore settings, IEventPublisher events, ZaloSmsKeys keys, IClock clock,
        ILogger<MessagingCallbackService> log)
    { _db = db; _settings = settings; _events = events; _keys = keys; _clock = clock; _log = log; }

    // ------------------------------------------------------------------ Zalo OA webhook
    public async Task<CallbackResult> ZaloWebhookAsync(string rawBody, string? signature, CancellationToken ct)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        if (string.IsNullOrWhiteSpace(s["oaSecretKey"]) || string.IsNullOrWhiteSpace(s["appId"]))
        {
            _log.LogWarning("Zalo webhook received but appId / oaSecretKey are not configured; rejected");
            return new CallbackResult(503, "NOT_CONFIGURED");
        }
        JsonElement root;
        try { using var doc = JsonDocument.Parse(rawBody); root = doc.RootElement.Clone(); }
        catch (JsonException) { return new CallbackResult(400, "INVALID_JSON"); }
        if (root.ValueKind != JsonValueKind.Object) return new CallbackResult(400, "INVALID_JSON");
        var timestamp = Str(root, "timestamp");
        var appId = Str(root, "app_id") ?? s["appId"]!;
        if (appId != s["appId"] || !ZaloWebhookSignature.Verify(signature, appId, rawBody, timestamp, s["oaSecretKey"]!))
        {
            _log.LogWarning("Zalo webhook with an invalid signature rejected");
            return new CallbackResult(401, "INVALID_SIGNATURE");
        }
        var eventName = Str(root, "event_name") ?? "unknown";
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawBody));
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.ProviderCallbacks WITH (UPDLOCK, HOLDLOCK) WHERE Provider='ZALO_OA' AND PayloadHash=@hash",
                new { hash }, tx, cancellationToken: ct)) > 0)
        { await tx.RollbackAsync(ct); return new CallbackResult(200, "DUPLICATE"); }

        var occurredAt = long.TryParse(timestamp, out var ms) && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : _clock.UtcNow;
        (string Outcome, long? LogId, string? Note) r = eventName switch
        {
            "user_received_message" => await ZnsDeliveredAsync(conn, tx, root, ct),
            "user_submit_info" => await SubmitInfoAsync(conn, tx, root, ct),
            "follow" or "unfollow" => await FollowAsync(conn, tx, root, eventName == "follow", ct),
            _ when InboundEvents.Contains(eventName) => await InboundAsync(conn, tx, root, eventName, occurredAt, ct),
            _ => ("IGNORED", null, null)
        };
        await conn.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.ProviderCallbacks (Provider, EventName, PayloadHash, PayloadJson, DeliveryLogId, Outcome, Note)
VALUES ('ZALO_OA', @eventName, @hash, @rawBody, @logId, @outcome, @note)",
            new { eventName = Cut(eventName, 60), hash, rawBody = Cut(rawBody, 20000), logId = r.LogId, outcome = r.Outcome, note = Cut(r.Note, 500) }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new CallbackResult(200, r.Outcome, r.Note);
    }

    private async Task<(string, long?, string?)> ZnsDeliveredAsync(SqlConnection conn, SqlTransaction tx, JsonElement root, CancellationToken ct)
    {
        var msg = root.TryGetProperty("message", out var m) ? m : default;
        var msgId = msg.ValueKind == JsonValueKind.Object ? Str(msg, "msg_id") : null;
        var tracking = msg.ValueKind == JsonValueKind.Object ? Str(msg, "tracking_id") : null;
        long? trackedId = tracking is not null && tracking.StartsWith("xflow-") && long.TryParse(tracking[6..], out var t) ? t : null;
        var log = await conn.QuerySingleOrDefaultAsync<(long Id, string Status, string Recipient)?>(new CommandDefinition(@"
SELECT TOP 1 Id, Status, Recipient FROM mkt.MessageDeliveryLogs WITH (UPDLOCK)
WHERE Channel='ZALO' AND ((@msgId IS NOT NULL AND ProviderMessageId=@msgId) OR Id=@trackedId) ORDER BY Id DESC",
            new { msgId, trackedId }, tx, cancellationToken: ct));
        if (log is null) return ("UNMATCHED", null, $"msg_id {msgId}");
        if (log.Value.Status is "QUEUED" or "SENT")
            await conn.ExecuteAsync(new CommandDefinition("UPDATE mkt.MessageDeliveryLogs SET Status='DELIVERED' WHERE Id=@id", new { id = log.Value.Id }, tx, cancellationToken: ct));
        // the recipient's Zalo user id ↔ phone (used to attribute the user's later messages)
        if (root.TryGetProperty("recipient", out var rc) && Str(rc, "id") is { } uid)
            await UpsertZaloUserAsync(conn, tx, uid, log.Value.Recipient, "ZNS_DELIVERY", null, ct);
        return ("APPLIED", log.Value.Id, null);
    }

    private async Task<(string, long?, string?)> SubmitInfoAsync(SqlConnection conn, SqlTransaction tx, JsonElement root, CancellationToken ct)
    {
        var uid = root.TryGetProperty("sender", out var snd) ? Str(snd, "id") : null;
        var phone = root.TryGetProperty("info", out var info) ? RecipientNormalizer.NormalizeVnPhone(Str(info, "phone") ?? "") : null;
        if (uid is null || phone is null) return ("IGNORED", null, "no user id / phone");
        await UpsertZaloUserAsync(conn, tx, uid, phone, "SUBMIT_INFO", null, ct);
        return ("APPLIED", null, null);
    }

    private async Task<(string, long?, string?)> FollowAsync(SqlConnection conn, SqlTransaction tx, JsonElement root, bool follow, CancellationToken ct)
    {
        var uid = root.TryGetProperty("follower", out var f) ? Str(f, "id") : null;
        if (uid is null) return ("IGNORED", null, null);
        await UpsertZaloUserAsync(conn, tx, uid, null, "FOLLOW", follow, ct);
        return ("APPLIED", null, null);
    }

    private static Task UpsertZaloUserAsync(SqlConnection conn, SqlTransaction tx, string uid, string? phone, string source, bool? follower, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"
MERGE mkt.ZaloUsers WITH (HOLDLOCK) AS t USING (SELECT @uid AS ZaloUserId) AS s ON t.ZaloUserId = s.ZaloUserId
WHEN MATCHED THEN UPDATE SET Phone = COALESCE(@phone, t.Phone), Source = CASE WHEN @phone IS NULL THEN t.Source ELSE @source END,
    IsFollower = COALESCE(@follower, t.IsFollower), LastSeenAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT (ZaloUserId, Phone, Source, IsFollower) VALUES (@uid, @phone, @source, @follower);",
            new { uid = Cut(uid, 64), phone, source, follower }, tx, cancellationToken: ct));

    private sealed class Target
    {
        public string EntityType { get; set; } = "";
        public long EntityId { get; set; }
        public long? CustomerId { get; set; }
        public long? CampaignId { get; set; }
        public long? DeliveryLogId { get; set; }
    }

    private async Task<(string, long?, string?)> InboundAsync(SqlConnection conn, SqlTransaction tx, JsonElement root, string eventName, DateTime occurredAt, CancellationToken ct)
    {
        var uid = root.TryGetProperty("sender", out var snd) ? Str(snd, "id") : null;
        var msg = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
        var msgId = msg.ValueKind == JsonValueKind.Object ? Str(msg, "msg_id") : null;
        var text = msg.ValueKind == JsonValueKind.Object ? Str(msg, "text") : null;
        var attachments = msg.ValueKind == JsonValueKind.Object && msg.TryGetProperty("attachments", out var at) ? at.GetRawText() : null;
        if (msgId is not null && await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.InboundMessages WHERE Channel='ZALO' AND ProviderMessageId=@msgId", new { msgId }, tx, cancellationToken: ct)) > 0)
            return ("IGNORED", null, "duplicate message");
        if (uid is not null) await UpsertZaloUserAsync(conn, tx, uid, null, "MESSAGE", null, ct);
        var phone = uid is null ? null : await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT Phone FROM mkt.ZaloUsers WHERE ZaloUserId=@uid", new { uid }, tx, cancellationToken: ct));
        var target = phone is null ? null : await ResolveTargetAsync(conn, tx, phone, ct);
        long? activityId = null;
        if (target is not null)
        {
            var preview = string.IsNullOrWhiteSpace(text) ? $"[{eventName.Replace("user_send_", "")}]" : text;
            activityId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt, UserId, CreatedAt, Status, CompletedAt)
OUTPUT INSERTED.Id VALUES (@EntityType, @EntityId, @CustomerId, 'ZALO', @subject, @content, @occurredAt, NULL, SYSUTCDATETIME(), 'DONE', @occurredAt)",
                new { target.EntityType, target.EntityId, target.CustomerId, subject = Cut("Khách trả lời qua Zalo OA: " + preview, 300), content = text ?? attachments, occurredAt },
                tx, cancellationToken: ct));
        }
        var inboundId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.InboundMessages (Channel, ProviderUserId, ProviderMessageId, Phone, EntityType, EntityId, CustomerId, MessageType, Text, AttachmentsJson,
    RelatedDeliveryLogId, CampaignId, ActivityId, ReceivedAt)
OUTPUT INSERTED.Id VALUES ('ZALO', @uid, @msgId, @phone, @entityType, @entityId, @customerId, @eventName, @text, @attachments, @logId, @campaignId, @activityId, @occurredAt)",
            new
            {
                uid = Cut(uid, 64), msgId = Cut(msgId, 100), phone, entityType = target?.EntityType, entityId = target?.EntityId, customerId = target?.CustomerId,
                eventName, text = Cut(text, 4000), attachments, logId = target?.DeliveryLogId, campaignId = target?.CampaignId, activityId, occurredAt
            }, tx, cancellationToken: ct));
        if (target is null) return ("INBOUND", null, phone is null ? "unknown Zalo user" : "phone not found in CRM");
        if (target.EntityType == "LEAD")
            await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Leads SET LastActivityAt=@occurredAt WHERE Id=@id AND (LastActivityAt IS NULL OR LastActivityAt < @occurredAt)",
                new { occurredAt, id = target.EntityId }, tx, cancellationToken: ct));
        var (evtType, evtId) = target.EntityType == "CONTACT" && target.CustomerId is { } cid ? ("CUSTOMER", cid) : (target.EntityType, target.EntityId);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(ZaloSmsCodes.MessageReplied, evtType, evtId, new
        {
            channel = Channels.Zalo, inboundMessageId = inboundId, text = Cut(text, 1000), messageType = eventName,
            leadId = target.EntityType == "LEAD" ? target.EntityId : (long?)null, contactId = target.EntityType == "CONTACT" ? target.EntityId : (long?)null,
            deliveryLogId = target.DeliveryLogId, campaignId = target.CampaignId, activityId
        }), ct);
        _log.LogInformation("Zalo reply {InboundId} recorded on {EntityType} {EntityId}", inboundId, target.EntityType, target.EntityId);
        return ("INBOUND", target.DeliveryLogId, null);
    }

    /// <summary>
    /// The person behind a phone: the lead / contact of the latest message sent to it on Zalo in the last 30 days (campaign recipients
    /// resolved through mkt.CampaignRecipients), otherwise a contact, otherwise the most recent open lead with that phone.
    /// </summary>
    private static async Task<Target?> ResolveTargetAsync(SqlConnection conn, SqlTransaction tx, string phone, CancellationToken ct)
    {
        var crmPhone = "0" + phone[2..];
        var t = await conn.QueryFirstOrDefaultAsync<Target>(new CommandDefinition(@"
SELECT TOP 1 x.EntityType, x.EntityId, x.CustomerId, x.CampaignId, x.DeliveryLogId FROM (
    SELECT CASE WHEN l.EntityType='CAMPAIGN' THEN CASE WHEN cr.ContactId IS NOT NULL THEN 'CONTACT' WHEN cr.LeadId IS NOT NULL THEN 'LEAD' END ELSE l.EntityType END AS EntityType,
           CASE WHEN l.EntityType='CAMPAIGN' THEN COALESCE(cr.ContactId, cr.LeadId) ELSE l.EntityId END AS EntityId,
           CASE WHEN l.EntityType='CAMPAIGN' THEN cr.CustomerId WHEN l.EntityType='CONTACT' THEN ct.CustomerId END AS CustomerId,
           CASE WHEN l.EntityType='CAMPAIGN' THEN l.EntityId END AS CampaignId, l.Id AS DeliveryLogId
    FROM mkt.MessageDeliveryLogs l
    LEFT JOIN mkt.CampaignRecipients cr ON l.EntityType='CAMPAIGN' AND cr.DeliveryLogId = l.Id
    LEFT JOIN crm.Contacts ct ON l.EntityType='CONTACT' AND ct.Id = l.EntityId
    WHERE l.Channel='ZALO' AND l.Recipient=@phone AND l.Status IN ('SENT','DELIVERED') AND l.CreatedAt >= DATEADD(DAY, -30, SYSUTCDATETIME())
) x WHERE x.EntityType IN ('LEAD','CONTACT') AND x.EntityId IS NOT NULL ORDER BY x.DeliveryLogId DESC", new { phone }, tx, cancellationToken: ct));
        if (t is not null) return t;
        t = await conn.QueryFirstOrDefaultAsync<Target>(new CommandDefinition(@"
SELECT TOP 1 'CONTACT' AS EntityType, Id AS EntityId, CustomerId FROM crm.Contacts WHERE IsDeleted=0 AND NormalizedPhone=@crmPhone ORDER BY IsPrimary DESC, Id DESC",
            new { crmPhone }, tx, cancellationToken: ct));
        return t ?? await conn.QueryFirstOrDefaultAsync<Target>(new CommandDefinition(@"
SELECT TOP 1 'LEAD' AS EntityType, Id AS EntityId, CustomerId FROM crm.Leads WHERE IsDeleted=0 AND NormalizedPhone=@crmPhone
ORDER BY CASE WHEN Status IN ('CONVERTED','DUPLICATE','UNQUALIFIED') THEN 1 ELSE 0 END, Id DESC", new { crmPhone }, tx, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ eSMS delivery report
    /// <summary>
    /// eSMS calls the CallbackUrl given at send time with SMSID, SendStatus (5 = sent, 4 = rejected, 6 = deleted / failed), SendSuccess,
    /// SendFailed, TotalPrice and RequestId. The query token must be the HMAC of RequestId; the price replaces the estimated cost.
    /// </summary>
    public async Task<CallbackResult> EsmsCallbackAsync(string? token, IReadOnlyDictionary<string, string?> fields, string rawPayload, CancellationToken ct)
    {
        string? F(string n) => fields.FirstOrDefault(kv => string.Equals(kv.Key, n, StringComparison.OrdinalIgnoreCase)).Value;
        var requestId = F("RequestId");
        if (!_keys.VerifySmsCallbackToken(requestId, token))
        {
            _log.LogWarning("eSMS callback with an invalid token rejected (RequestId {RequestId})", requestId);
            return new CallbackResult(401, "INVALID_SIGNATURE");
        }
        long? logId = requestId!.StartsWith("xflow-") && long.TryParse(requestId[6..], out var id) ? id : null;
        var status = int.TryParse(F("SendStatus"), out var st) ? st : (int?)null;
        var success = int.TryParse(F("SendSuccess"), out var ok) ? ok : 0;
        var failed = int.TryParse(F("SendFailed"), out var fl) ? fl : 0;
        decimal? price = decimal.TryParse(F("TotalPrice"), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : null;
        var newStatus = status == 5 && success > 0 ? DeliveryStatuses.Delivered
            : status is 4 or 6 || (status == 5 && failed > 0) ? DeliveryStatuses.Failed : null;

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawPayload));
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.ProviderCallbacks WITH (UPDLOCK, HOLDLOCK) WHERE Provider='ESMS' AND PayloadHash=@hash",
                new { hash }, tx, cancellationToken: ct)) > 0)
        { await tx.RollbackAsync(ct); return new CallbackResult(200, "DUPLICATE"); }
        var log = logId is null ? null : await conn.QuerySingleOrDefaultAsync<(long Id, string Status)?>(new CommandDefinition(
            "SELECT Id, Status FROM mkt.MessageDeliveryLogs WITH (UPDLOCK) WHERE Id=@logId AND Channel='SMS'", new { logId }, tx, cancellationToken: ct));
        string outcome;
        if (log is null) outcome = "UNMATCHED";
        else
        {
            outcome = newStatus is null && price is null ? "IGNORED" : "APPLIED";
            await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.MessageDeliveryLogs SET
    Status = CASE WHEN @newStatus IS NOT NULL AND Status IN ('QUEUED','SENT') THEN @newStatus ELSE Status END,
    Error = CASE WHEN @newStatus='FAILED' AND Status IN ('QUEUED','SENT') THEN @error ELSE Error END,
    Cost = COALESCE(@price, Cost) WHERE Id=@id",
                new { newStatus, price, id = log.Value.Id, error = $"eSMS delivery report: SendStatus {status}, failed {failed}" }, tx, cancellationToken: ct));
        }
        await conn.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.ProviderCallbacks (Provider, EventName, PayloadHash, PayloadJson, DeliveryLogId, Outcome, Note)
VALUES ('ESMS', @ev, @hash, @rawPayload, @logId, @outcome, @note)",
            new { ev = $"SendStatus:{status}", hash, rawPayload = Cut(rawPayload, 20000), logId = log?.Id, outcome, note = newStatus }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new CallbackResult(200, outcome, newStatus);
    }

    // ------------------------------------------------------------------ SpeedSMS delivery report
    /// <summary>
    /// SpeedSMS posts delivery reports to the URL configured in its dashboard (shown on the provider settings screen, query token = HMAC):
    /// JSON <c>{type:"report", tranId, phone, status}</c>, status 0 = delivered, any other value = failed. The log is found by provider
    /// SPEEDSMS + transaction id (+ phone). Duplicate payloads are ignored.
    /// </summary>
    public async Task<CallbackResult> SpeedSmsCallbackAsync(string? token, string rawPayload, CancellationToken ct)
    {
        if (!_keys.VerifySpeedSmsCallbackToken(token))
        {
            _log.LogWarning("SpeedSMS callback with an invalid token rejected");
            return new CallbackResult(401, "INVALID_SIGNATURE");
        }
        JsonElement root;
        try { using var doc = JsonDocument.Parse(rawPayload); root = doc.RootElement.Clone(); }
        catch (JsonException) { return new CallbackResult(400, "INVALID_PAYLOAD"); }
        var type = Str(root, "type");
        var tranId = Str(root, "tranId");
        var phone = RecipientNormalizer.NormalizeVnPhone(Str(root, "phone") ?? "");
        var status = int.TryParse(Str(root, "status"), out var st) ? st : (int?)null;
        string? newStatus = type is null or "report" && status is not null ? (status == 0 ? DeliveryStatuses.Delivered : DeliveryStatuses.Failed) : null;

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawPayload));
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.ProviderCallbacks WITH (UPDLOCK, HOLDLOCK) WHERE Provider='SPEEDSMS' AND PayloadHash=@hash",
                new { hash }, tx, cancellationToken: ct)) > 0)
        { await tx.RollbackAsync(ct); return new CallbackResult(200, "DUPLICATE"); }
        var log = string.IsNullOrEmpty(tranId) ? null : await conn.QueryFirstOrDefaultAsync<(long Id, string Status)?>(new CommandDefinition(@"
SELECT TOP 1 Id, Status FROM mkt.MessageDeliveryLogs WITH (UPDLOCK)
WHERE Channel='SMS' AND Provider='SPEEDSMS' AND ProviderMessageId=@tranId AND (@phone IS NULL OR Recipient=@phone) ORDER BY Id DESC",
            new { tranId, phone }, tx, cancellationToken: ct));
        string outcome;
        if (log is null) outcome = "UNMATCHED";
        else if (newStatus is null) outcome = "IGNORED";
        else
        {
            outcome = "APPLIED";
            await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.MessageDeliveryLogs SET
    Status = CASE WHEN Status IN ('QUEUED','SENT') THEN @newStatus ELSE Status END,
    Error = CASE WHEN @newStatus='FAILED' AND Status IN ('QUEUED','SENT') THEN @error ELSE Error END WHERE Id=@id",
                new { newStatus, id = log.Value.Id, error = $"SpeedSMS delivery report: status {status}" }, tx, cancellationToken: ct));
        }
        await conn.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.ProviderCallbacks (Provider, EventName, PayloadHash, PayloadJson, DeliveryLogId, Outcome, Note)
VALUES ('SPEEDSMS', @ev, @hash, @rawPayload, @logId, @outcome, @note)",
            new { ev = $"{type ?? "report"}:{status}", hash, rawPayload = Cut(rawPayload, 20000), logId = log?.Id, outcome, note = newStatus }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        if (outcome == "UNMATCHED") _log.LogInformation("SpeedSMS delivery report for transaction {TranId} did not match a message", tranId);
        return new CallbackResult(200, outcome, newStatus);
    }

    // ------------------------------------------------------------------ inbound list (admin)
    public async Task<PagedResult<InboundMessageDto>> ListInboundAsync(PageRequest page, bool? matched, CancellationToken ct)
    {
        var where = @"(@matched IS NULL OR (@matched = 1 AND i.EntityId IS NOT NULL) OR (@matched = 0 AND i.EntityId IS NULL))
 AND (@search IS NULL OR i.Text LIKE @like OR i.Phone LIKE @like)";
        var p = new { matched, search = page.Search, like = $"%{page.Search}%", page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.InboundMessages i WHERE {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<InboundMessageDto>(new CommandDefinition($@"SELECT i.Id, i.Channel, i.ProviderUserId, i.Phone, i.EntityType, i.EntityId,
    COALESCE(l.FullName, ct.FullName) AS EntityName, i.CustomerId, i.MessageType, i.Text, i.RelatedDeliveryLogId, i.CampaignId, i.ActivityId, i.ReceivedAt
FROM mkt.InboundMessages i
LEFT JOIN crm.Leads l ON i.EntityType='LEAD' AND l.Id = i.EntityId
LEFT JOIN crm.Contacts ct ON i.EntityType='CONTACT' AND ct.Id = i.EntityId
WHERE {where} ORDER BY i.Id DESC OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<InboundMessageDto>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    private static string? Str(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;

    private static string? Cut(string? s, int n) => s is null ? null : s.Length > n ? s[..n] : s;
}
