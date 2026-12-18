using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Api.Controllers.Integration;

/// <summary>Administration of website integrations: applications, keys, request / webhook / sync logs.</summary>
[ApiController]
[Route("api/v1/integration")]
[HasPermission(Permissions.IntegrationManage)]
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
    public async Task<IActionResult> RotateKey(long id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _svc.RotateKeyAsync(id, ct));
    }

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
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _svc.ListSyncLogsAsync(new SyncLogListQuery(applicationId, status, eventType, page, pageSize), ct);

    [HttpPost("sync-logs/{id:long}/retry")]
    public Task<SyncLogDto> RetrySync(long id, CancellationToken ct) => _svc.RetrySyncAsync(id, ct);

    [HttpGet("webhook-events")]
    public Task<PagedResult<WebhookEventDto>> WebhookEvents([FromQuery] long? applicationId, [FromQuery] string? status, [FromQuery] string? eventType,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _svc.ListWebhookEventsAsync(new WebhookEventListQuery(applicationId, status, eventType, page, pageSize), ct);
}
