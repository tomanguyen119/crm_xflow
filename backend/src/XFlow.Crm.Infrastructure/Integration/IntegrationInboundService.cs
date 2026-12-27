using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Processes public website calls: lead-type requests (→ ILeadIntakeService) and inbound webhook events.</summary>
public sealed partial class IntegrationInboundService
{
    public static readonly IReadOnlyDictionary<string, string> KnownWebhookEvents = new Dictionary<string, string>
    {
        ["trial.activated"] = "Kích hoạt dùng thử",
        ["account.created"] = "Tạo tài khoản trên website",
        ["customer.updated"] = "Cập nhật thông tin khách hàng",
    };

    private readonly IServiceProvider _sp;
    private readonly IDbConnectionFactory _db;
    private readonly IntegrationRequestLog _requests;
    private readonly IEventPublisher _events;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<IntegrationInboundService> _log;

    public IntegrationInboundService(IServiceProvider sp, IDbConnectionFactory db, IntegrationRequestLog requests, IEventPublisher events,
        IAuditWriter audit, IClock clock, ILogger<IntegrationInboundService> log)
    {
        _sp = sp; _db = db; _requests = requests; _events = events; _audit = audit; _clock = clock; _log = log;
    }

    private async Task<ValidationException> RejectAsync(IntegrationCaller caller, string endpoint, string? key, byte[] body,
        string message, IDictionary<string, string[]> errors, CancellationToken ct)
    {
        var summary = message + " " + string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}"));
        await _requests.LogRejectedAsync(caller.ApplicationId, endpoint, key, body, 400, summary, caller.IpAddress, caller.UserAgent, ct);
        return new ValidationException(message, errors);
    }

    private async Task<string> RequireKeyAsync(IntegrationCaller caller, string endpoint, string? key, byte[] body, CancellationToken ct)
    {
        if (IdempotencyKeys.IsValid(key)) return key!;
        throw await RejectAsync(caller, endpoint, key, body, "Idempotency-Key header is required.",
            new Dictionary<string, string[]> { ["Idempotency-Key"] = new[] { "Header Idempotency-Key là bắt buộc: 1-100 ký tự [A-Za-z0-9._:-] / required, 1-100 chars [A-Za-z0-9._:-]." } }, ct);
    }

    private static JsonObject Replay(IdempotencyDecision.Replay r)
    {
        var node = JsonNode.Parse(r.ResultJson) as JsonObject ?? new JsonObject();
        node["idempotentReplay"] = true;
        return node;
    }

    // ------------------------------------------------------------------ leads
    public async Task<InboundResult> SubmitLeadAsync(IntegrationCaller caller, string endpointSegment, byte[] body, string? idempotencyKey,
        CancellationToken ct = default)
    {
        if (!InboundRequestTypes.ByEndpoint.TryGetValue(endpointSegment, out var requestType))
            throw new NotFoundException("Endpoint", endpointSegment);
        var endpoint = endpointSegment.ToLowerInvariant();
        var key = await RequireKeyAsync(caller, endpoint, idempotencyKey, body, ct);

        InboundLeadPayload? payload;
        try { payload = JsonSerializer.Deserialize<InboundLeadPayload>(body, InboundLeadPayload.JsonOptions); }
        catch (JsonException ex)
        {
            throw await RejectAsync(caller, endpoint, key, body, "Malformed JSON body.",
                new Dictionary<string, string[]> { ["body"] = new[] { $"JSON không hợp lệ / invalid JSON: {ex.Message}" } }, ct);
        }
        if (payload is null)
            throw await RejectAsync(caller, endpoint, key, body, "Request body must be a JSON object.",
                new Dictionary<string, string[]> { ["body"] = new[] { "Body phải là JSON object / body must be a JSON object." } }, ct);

        var errors = InboundLeadValidator.Validate(payload, new DateTimeOffset(DateTime.SpecifyKind(_clock.UtcNow, DateTimeKind.Utc)));
        if (errors.Count > 0) throw await RejectAsync(caller, endpoint, key, body, "One or more fields are invalid.", errors, ct);

        var decision = await _requests.BeginAsync(caller, endpoint, key, body, ct);
        switch (decision)
        {
            case IdempotencyDecision.Replay r: return new InboundResult(200, Replay(r));
            case IdempotencyDecision.Conflict c: throw new ConflictException(c.Message);
        }
        var requestId = ((IdempotencyDecision.Proceed)decision).RequestId;

        try
        {
            var intake = _sp.GetRequiredService<ILeadIntakeService>();
            var cmd = InboundLeadValidator.ToCommand(payload, requestType, caller.ApplicationId, caller.Code, caller.ProductLine, caller.DefaultOwnerUserId);
            var result = await intake.IntakeAsync(cmd, ct);
            var tags = InboundLeadValidator.NormalizedTags(payload);
            if (tags.Count > 0) await TagLeadAsync(result.LeadId, tags, ct);
            var response = new JsonObject
            {
                ["requestId"] = requestId,
                ["leadCode"] = result.LeadCode,
                ["status"] = "accepted",
                ["duplicate"] = result.IsDuplicate,
            };
            if (requestType == RequestTypes.Trial)
                response["trialCode"] = await _sp.GetRequiredService<TrialService>().CreateFromWebsiteAsync(caller, requestId, payload, result.LeadId, ct);
            await _requests.CompleteAsync(requestId, 201, response.ToJsonString(), "LEAD", result.LeadId, result.IsDuplicate, ct);
            response["idempotentReplay"] = false;
            _log.LogInformation("Integration {App} {Endpoint}: request {RequestId} → lead {LeadCode} (duplicate={Duplicate})",
                caller.Code, endpoint, requestId, result.LeadCode, result.IsDuplicate);
            return new InboundResult(201, response);
        }
        catch (Exception ex)
        {
            var (status, httpStatus) = ex is ValidationException or BusinessRuleException
                ? (IntegrationRequestStatuses.Rejected, ex is ValidationException ? 400 : 422)
                : (IntegrationRequestStatuses.Failed, 500);
            await _requests.FailAsync(requestId, status, httpStatus, ex is AppException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
            if (httpStatus == 500) _log.LogError(ex, "Integration {App} {Endpoint}: lead intake failed for request {RequestId}", caller.Code, endpoint, requestId);
            throw;
        }
    }

    /// <summary>Puts the website's tags on the lead (idempotent; a duplicate submission tags the lead it was matched to).</summary>
    private async Task TagLeadAsync(long leadId, IReadOnlyList<string> tags, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        foreach (var tag in tags)
            await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO mkt.EntityTags (EntityType, EntityId, Tag)
SELECT 'LEAD', @leadId, @tag WHERE NOT EXISTS (SELECT 1 FROM mkt.EntityTags WITH (UPDLOCK, HOLDLOCK) WHERE EntityType='LEAD' AND EntityId=@leadId AND Tag=@tag)",
                new { leadId, tag }, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ webhook events
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:\-]{0,99}$")] private static partial Regex EventIdRegex();
    [GeneratedRegex(@"^[a-z0-9][a-z0-9._\-]{0,99}$")] private static partial Regex EventTypeRegex();

    private sealed class LeadLink { public long Id { get; set; } public long? CustomerId { get; set; } }
    private sealed class ExistingEvent { public long Id { get; set; } public string Status { get; set; } = ""; }

    public async Task<InboundResult> ReceiveWebhookAsync(IntegrationCaller caller, byte[] body, string? idempotencyKey, CancellationToken ct = default)
    {
        const string endpoint = "webhook/events";
        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException ex)
        {
            throw await RejectAsync(caller, endpoint, idempotencyKey, body, "Malformed JSON body.",
                new Dictionary<string, string[]> { ["body"] = new[] { $"JSON không hợp lệ / invalid JSON: {ex.Message}" } }, ct);
        }
        var errors = new Dictionary<string, string[]>();
        if (root is null) errors["body"] = new[] { "Body phải là JSON object / body must be a JSON object." };
        string? eventId = null, eventType = null;
        DateTime? occurredAt = null;
        JsonObject? data = null;
        if (root is not null)
        {
            eventId = Str(root, "eventId");
            eventType = Str(root, "eventType")?.ToLowerInvariant();
            if (eventId is null || !EventIdRegex().IsMatch(eventId)) errors["eventId"] = new[] { "eventId là bắt buộc, 1-100 ký tự [A-Za-z0-9._:-] / required." };
            if (eventType is null || !EventTypeRegex().IsMatch(eventType)) errors["eventType"] = new[] { "eventType là bắt buộc, ví dụ trial.activated / required." };
            var occ = Str(root, "occurredAt");
            if (occ is not null)
            {
                if (DateTimeOffset.TryParse(occ, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var o))
                    occurredAt = o.UtcDateTime;
                else errors["occurredAt"] = new[] { "occurredAt phải theo ISO-8601 / must be ISO-8601." };
            }
            if (root.TryGetPropertyValue("data", out var d) && d is not null)
            {
                data = d as JsonObject;
                if (data is null) errors["data"] = new[] { "data phải là JSON object / data must be an object." };
            }
        }
        if (idempotencyKey is not null && !IdempotencyKeys.IsValid(idempotencyKey))
            errors["Idempotency-Key"] = new[] { "1-100 ký tự [A-Za-z0-9._:-] / 1-100 chars [A-Za-z0-9._:-]." };
        if (errors.Count > 0) throw await RejectAsync(caller, endpoint, idempotencyKey, body, "One or more fields are invalid.", errors, ct);

        var key = idempotencyKey ?? "evt-" + RequestSigning.Sha256Hex(eventId!)[..40];
        var decision = await _requests.BeginAsync(caller, endpoint, key, body, ct);
        switch (decision)
        {
            case IdempotencyDecision.Replay r: return new InboundResult(200, Replay(r));
            case IdempotencyDecision.Conflict c: throw new ConflictException(c.Message);
        }
        var requestId = ((IdempotencyDecision.Proceed)decision).RequestId;

        try
        {
            var (status, duplicate, webhookId, leadId) = await StoreAndProcessEventAsync(caller, eventId!, eventType!, occurredAt, data, body, ct);
            var response = new JsonObject
            {
                ["requestId"] = requestId,
                ["eventId"] = eventId,
                ["status"] = status.ToLowerInvariant(),
                ["duplicate"] = duplicate,
            };
            await _requests.CompleteAsync(requestId, 200, response.ToJsonString(), "WEBHOOK_EVENT", webhookId, false, ct);
            response["idempotentReplay"] = false;
            _log.LogInformation("Integration {App}: webhook event {EventType} {EventId} → {Status} (duplicate={Duplicate}, lead={LeadId})",
                caller.Code, eventType, eventId, status, duplicate, leadId);
            return new InboundResult(200, response);
        }
        catch (Exception ex)
        {
            await _requests.FailAsync(requestId, IntegrationRequestStatuses.Failed, 500, $"{ex.GetType().Name}: {ex.Message}");
            _log.LogError(ex, "Integration {App}: webhook event {EventId} failed", caller.Code, eventId);
            throw;
        }
    }

    private static string? Str(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var n) && n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private async Task<(string Status, bool Duplicate, long WebhookId, long? LeadId)> StoreAndProcessEventAsync(IntegrationCaller caller,
        string eventId, string eventType, DateTime? occurredAt, JsonObject? data, byte[] body, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var existing = await conn.QuerySingleOrDefaultAsync<ExistingEvent>(new CommandDefinition(
            "SELECT Id, Status FROM intg.WebhookEvents WITH (UPDLOCK, HOLDLOCK) WHERE ApplicationId = @app AND EventId = @eventId",
            new { app = caller.ApplicationId, eventId }, tx, cancellationToken: ct));
        if (existing is not null)
        {
            await tx.CommitAsync(ct);
            return (existing.Status, true, existing.Id, null);
        }

        var now = _clock.UtcNow;
        var webhookId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.WebhookEvents (ApplicationId, EventId, EventType, OccurredAt, PayloadJson, Status)
OUTPUT INSERTED.Id VALUES (@app, @eventId, @eventType, @occurredAt, @payload, 'RECEIVED')",
            new { app = caller.ApplicationId, eventId, eventType, occurredAt, payload = PayloadSanitizer.Sanitize(Encoding.UTF8.GetString(body)) },
            tx, cancellationToken: ct));

        if (!KnownWebhookEvents.TryGetValue(eventType, out var label))
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE intg.WebhookEvents SET Status = 'IGNORED', ErrorMessage = @msg, ProcessedAt = @now WHERE Id = @webhookId",
                new { webhookId, now, msg = $"Unsupported event type '{eventType}'." }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return (WebhookEventStatuses.Ignored, false, webhookId, null);
        }

        var externalRef = data is null ? null : Str(data, "externalRef");
        var email = data is null ? null : ContactNormalizer.NormalizeEmail(Str(data, "email"));
        var phone = data is null ? null : ContactNormalizer.NormalizePhone(Str(data, "phone"));
        LeadLink? lead = null;
        if (externalRef is not null || email is not null || phone is not null)
            lead = await conn.QueryFirstOrDefaultAsync<LeadLink>(new CommandDefinition(@"
SELECT TOP 1 Id, CustomerId FROM crm.Leads
WHERE IsDeleted = 0 AND (
      (@externalRef IS NOT NULL AND ExternalRef = @externalRef AND SourceApplicationId = @app)
   OR (@email IS NOT NULL AND NormalizedEmail = @email)
   OR (@phone IS NOT NULL AND NormalizedPhone = @phone))
ORDER BY CASE WHEN @externalRef IS NOT NULL AND ExternalRef = @externalRef AND SourceApplicationId = @app THEN 0 ELSE 1 END,
         CASE WHEN SourceApplicationId = @app THEN 0 ELSE 1 END,
         CASE WHEN Status = 'DUPLICATE' THEN 1 ELSE 0 END,
         Id DESC",
                new { externalRef, email, phone, app = caller.ApplicationId }, tx, cancellationToken: ct));

        var activityAt = occurredAt ?? now;
        long? trialId = null;
        if (eventType == "trial.activated")
            trialId = await _sp.GetRequiredService<TrialService>().ActivateFromWebsiteAsync(conn, tx, caller, lead?.Id, externalRef, data, activityAt, ct);
        if (lead is not null)
        {
            var content = data is null ? null : PayloadSanitizer.Sanitize(data.ToJsonString(), 4000);
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt)
VALUES ('LEAD', @leadId, @customerId, 'SYSTEM', @subject, @content, @activityAt);
UPDATE crm.Leads SET LastActivityAt = CASE WHEN LastActivityAt IS NULL OR LastActivityAt < @activityAt THEN @activityAt ELSE LastActivityAt END
WHERE Id = @leadId;",
                new
                {
                    leadId = lead.Id, customerId = lead.CustomerId, activityAt, content,
                    subject = $"Website {caller.Code}: {label} ({eventType})"
                }, tx, cancellationToken: ct));
        }

        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.WebsiteEventReceived,
            lead is not null ? "LEAD" : "WEBHOOK_EVENT", lead?.Id ?? webhookId,
            new
            {
                applicationId = caller.ApplicationId, applicationCode = caller.Code, webhookEventId = webhookId, eventId, eventType,
                occurredAt = activityAt, leadId = lead?.Id, customerId = lead?.CustomerId, externalRef,
                data = data is null ? null : JsonNode.Parse(PayloadSanitizer.Sanitize(data.ToJsonString()))
            }, OriginApplicationId: caller.ApplicationId), ct);

        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.WebhookEvents SET Status = 'PROCESSED', LeadId = @leadId, ProcessedAt = @now, ErrorMessage = @msg WHERE Id = @webhookId",
            new { webhookId, leadId = lead?.Id, now, msg = lead is null ? "No matching lead found (externalRef/email/phone)." : null }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "WEBHOOK_EVENT_RECEIVED", "WEBHOOK_EVENT", webhookId, null,
            new { caller.Code, eventId, eventType, leadId = lead?.Id, trialId }, ct);
        await tx.CommitAsync(ct);
        return (WebhookEventStatuses.Processed, false, webhookId, lead?.Id);
    }
}
