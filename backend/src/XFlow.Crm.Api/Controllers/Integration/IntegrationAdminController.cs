using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Modules;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Api.Controllers.Integration;

/// <summary>Administration of website integrations: applications, keys, request / webhook / sync logs.</summary>
[ApiController]
[Route("api/v1/integration")]
[HasPermission(Permissions.IntegrationManage)]
[Tags(IntegrationOpenApi.AdminTag)]
public sealed class IntegrationAdminController : ControllerBase
{
    private readonly IntegrationAdminService _svc;
    public IntegrationAdminController(IntegrationAdminService svc) => _svc = svc;

    [HttpGet("applications")]
    public Task<IReadOnlyList<IntegrationApplicationDto>> Applications(CancellationToken ct) => _svc.ListApplicationsAsync(ct);

    [HttpGet("applications/{id:long}")]
    public Task<IntegrationApplicationDto> Application(long id, CancellationToken ct) => _svc.GetApplicationAsync(id, ct);

    [HttpPut("applications/{id:long}")]
    public Task<IntegrationApplicationDto> Update(long id, [FromBody] UpdateIntegrationApplicationRequest body, CancellationToken ct) =>
        _svc.UpdateApplicationAsync(id, body, ct);

    /// <summary>Generates a new API key + HMAC secret. Both are returned ONCE; the previous key stops working immediately.</summary>
    [HttpPost("applications/{id:long}/rotate-key")]
    public async Task<IActionResult> RotateKey(long id, [FromQuery] int overlapHours = 0, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _svc.RotateKeyAsync(id, overlapHours, ct));
    }

    /// <summary>Registers a client application (website / partner). The first API key + HMAC secret are returned ONCE.</summary>
    [HttpPost("applications")]
    public async Task<IActionResult> Create([FromBody] CreateIntegrationApplicationRequest body, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var created = await _svc.CreateApplicationAsync(body, ct);
        return Created($"/api/v1/integration/applications/{created.Application.Id}", created);
    }

    [HttpGet("applications/{id:long}/keys")]
    public Task<IReadOnlyList<IntegrationApiKeyDto>> Keys(long id, CancellationToken ct) => _svc.ListKeysAsync(id, ct);

    [HttpPost("applications/{id:long}/keys/{keyId:long}/revoke")]
    public async Task<IActionResult> RevokeKey(long id, long keyId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RevokeKeyRequest? body, CancellationToken ct)
    {
        await _svc.RevokeKeyAsync(id, keyId, body?.Reason, ct);
        return NoContent();
    }

    [HttpGet("applications/{id:long}/subscriptions")]
    public Task<IReadOnlyList<WebhookSubscriptionDto>> Subscriptions(long id, CancellationToken ct) => _svc.ListSubscriptionsAsync(id, ct);

    /// <summary>Creates an outbound webhook subscription; its signing secret is returned ONCE.</summary>
    [HttpPost("applications/{id:long}/subscriptions")]
    public async Task<IActionResult> CreateSubscription(long id, [FromBody] WebhookSubscriptionRequest body, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _svc.CreateSubscriptionAsync(id, body, ct));
    }

    [HttpPut("applications/{id:long}/subscriptions/{subId:long}")]
    public Task<WebhookSubscriptionDto> UpdateSubscription(long id, long subId, [FromBody] WebhookSubscriptionRequest body, CancellationToken ct) =>
        _svc.UpdateSubscriptionAsync(id, subId, body, ct);

    [HttpPost("applications/{id:long}/subscriptions/{subId:long}/rotate-secret")]
    public async Task<IActionResult> RotateSubscriptionSecret(long id, long subId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _svc.RotateSubscriptionSecretAsync(id, subId, ct));
    }

    /// <summary>Sends a signed integration.ping delivery to the subscription URL now and returns the delivery row.</summary>
    [HttpPost("applications/{id:long}/subscriptions/{subId:long}/test")]
    public Task<SyncLogDto> TestSubscription(long id, long subId, CancellationToken ct) => _svc.TestSubscriptionAsync(id, subId, ct);

    /// <summary>Re-delivers a delivery now (a SENT delivery is copied into a new one).</summary>
    [HttpPost("sync-logs/{id:long}/redeliver")]
    public Task<SyncLogDto> Redeliver(long id, CancellationToken ct) => _svc.RedeliverSyncAsync(id, ct);

    /// <summary>Scopes, endpoints, events, signing rules and error codes of the public API (in-app integrator documentation).</summary>
    [HttpGet("catalog")]
    public object Catalog() => IntegrationCatalog.Build();

    /// <summary>Generates a new secret used to sign CRM → website callbacks. Returned ONCE.</summary>
    [HttpPost("applications/{id:long}/rotate-callback-secret")]
    public async Task<IActionResult> RotateCallbackSecret(long id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _svc.RotateCallbackSecretAsync(id, ct));
    }

    [HttpGet("requests")]
    public Task<PagedResult<IntegrationRequestDto>> Requests([FromQuery] long? applicationId, [FromQuery] string? status,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _svc.ListRequestsAsync(new IntegrationRequestListQuery(applicationId, status, from, to, page, pageSize, search, sortDesc), ct);

    [HttpGet("requests/{id:long}")]
    public Task<IntegrationRequestDetailDto> GetRequest(long id, CancellationToken ct) => _svc.GetRequestAsync(id, ct);

    [HttpGet("sync-logs")]
    public Task<PagedResult<SyncLogDto>> SyncLogs([FromQuery] long? applicationId, [FromQuery] string? status, [FromQuery] string? eventType,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] long? subscriptionId = null, CancellationToken ct = default) =>
        _svc.ListSyncLogsAsync(new SyncLogListQuery(applicationId, status, eventType, page, pageSize, subscriptionId), ct);

    [HttpPost("sync-logs/{id:long}/retry")]
    public Task<SyncLogDto> RetrySync(long id, CancellationToken ct) => _svc.RetrySyncAsync(id, ct);

    [HttpGet("webhook-events")]
    public Task<PagedResult<WebhookEventDto>> WebhookEvents([FromQuery] long? applicationId, [FromQuery] string? status, [FromQuery] string? eventType,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _svc.ListWebhookEventsAsync(new WebhookEventListQuery(applicationId, status, eventType, page, pageSize), ct);
}
