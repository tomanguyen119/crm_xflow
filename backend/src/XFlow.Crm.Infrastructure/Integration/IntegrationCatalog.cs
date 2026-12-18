using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>
/// Machine-readable description of the public integration API, generated from the scope / event catalogues in code
/// (IntegrationScopes, OutboundEvents, IntegrationInboundService.KnownWebhookEvents, SyncRetryPolicy). Feeds the in-app API docs page.
/// </summary>
public static class IntegrationCatalog
{
    public const string PublicBasePath = "/api/integration/v1";

    public static object Build() => new
    {
        basePath = PublicBasePath,
        maxBodyBytes = new IntegrationOptions().MaxBodyBytes,
        signing = new
        {
            clockSkewSeconds = RequestSigning.AllowedClockSkewSeconds,
            stringToSign = "timestamp + \"\\n\" + METHOD + \"\\n\" + path + \"\\n\" + hex(SHA-256(rawBody))",
            signature = "hex(HMAC-SHA256(secret, stringToSign))",
            requestHeaders = new[]
            {
                new { name = "X-Api-Key", required = true, description = "Full API key (xfk_…)" },
                new { name = "X-Timestamp", required = true, description = "Unix time in seconds (UTC)" },
                new { name = "X-Signature", required = true, description = "HMAC-SHA256 with the HMAC secret issued with the key" },
                new { name = "Idempotency-Key", required = false, description = "Required for lead-type POSTs; 1-100 chars [A-Za-z0-9._:-]" },
            },
            callbackHeaders = new[]
            {
                new { name = "X-XFlow-Event", required = true, description = "Event type" },
                new { name = "X-XFlow-Delivery", required = true, description = "Delivery id (deduplicate on it)" },
                new { name = "X-XFlow-Subscription", required = false, description = "Subscription id (subscription deliveries only)" },
                new { name = "X-XFlow-Origin", required = true, description = "Always 'crm'" },
                new { name = "X-Timestamp", required = true, description = "Unix seconds" },
                new { name = "X-Signature", required = true, description = "Signed with the subscription (or callback) secret, path = path of your URL" },
            },
        },
        scopes = IntegrationScopes.All.Select(s => new
        {
            s.Code, s.Label, s.Description,
            endpoints = IntegrationScopes.Endpoints.Where(e => e.Scope == s.Code).Select(e => new { e.Method, path = $"{PublicBasePath}/{e.Path}", e.Description }),
        }),
        endpoints = IntegrationScopes.Endpoints.Select(e => new { e.Method, path = $"{PublicBasePath}/{e.Path}", e.Scope, e.Description }),
        outboundEvents = OutboundEvents.All.Select(e => new
        {
            e.Code, e.Label, e.Description,
            statuses = e.Statuses.Select(st => new { code = st, label = LabelOf(st) }),
        }),
        inboundEvents = IntegrationInboundService.KnownWebhookEvents.Select(kv => new { code = kv.Key, label = kv.Value }),
        retry = new { maxAttempts = SyncRetryPolicy.MaxAttempts, backoffSeconds = SyncRetryPolicy.Backoff.Select(b => (int)b.TotalSeconds) },
        errors = new[]
        {
            new { status = 400, code = "validation_failed" }, new { status = 401, code = "invalid_api_key" }, new { status = 401, code = "api_key_expired" },
            new { status = 401, code = "api_key_revoked" }, new { status = 401, code = "application_inactive" }, new { status = 401, code = "invalid_signature" },
            new { status = 401, code = "timestamp_expired" }, new { status = 403, code = "ip_not_allowed" }, new { status = 403, code = "insufficient_scope" },
            new { status = 403, code = "https_required" }, new { status = 404, code = "not_found" }, new { status = 409, code = "conflict" },
            new { status = 413, code = "payload_too_large" }, new { status = 422, code = "license_already_activated" }, new { status = 422, code = "license_not_active" },
            new { status = 422, code = "license_expired" }, new { status = 429, code = "rate_limited" },
        },
    };

    private static string LabelOf(string status) =>
        SyncStatusMapper.Labels.TryGetValue(status, out var l) ? l
        : ProjectSyncStatus.Labels.TryGetValue(status, out l) ? l
        : TrialStatuses.SyncLabels.TryGetValue(status, out l) ? l
        : LicenseStatuses.SyncLabels.TryGetValue(status, out l) ? l : status;
}
