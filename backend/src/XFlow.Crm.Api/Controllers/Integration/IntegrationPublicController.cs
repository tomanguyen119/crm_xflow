using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Modules;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Api.Controllers.Integration;

/// <summary>
/// Public website API (xflow.vn, hronline.vn, conbase.vn, landcore.vn). Authentication is done by
/// <see cref="IntegrationAuthMiddleware"/> (X-Api-Key + HMAC signature); see docs/INTEGRATION_GUIDE.md.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/integration/v1")]
[Produces("application/json")]
[Tags(IntegrationOpenApi.PublicTag)]
public sealed class IntegrationPublicController : ControllerBase
{
    private readonly IntegrationInboundService _inbound;
    private readonly IClock _clock;
    public IntegrationPublicController(IntegrationInboundService inbound, IClock clock) { _inbound = inbound; _clock = clock; }

    private IntegrationCaller Caller => HttpContext.Items[IntegrationPipeline.CallerItem] as IntegrationCaller
        ?? throw new UnauthorizedAccessException();
    private byte[] Body => HttpContext.Items[IntegrationPipeline.BodyItem] as byte[] ?? Array.Empty<byte>();
    private string? IdempotencyKey => Request.Headers["Idempotency-Key"].ToString() is { Length: > 0 } k ? k.Trim() : null;

    private ObjectResult ToResult(InboundResult r) => StatusCode(r.StatusCode, r.Body);

    /// <summary>Connectivity / credential check.</summary>
    [HttpGet("ping")]
    public IActionResult Ping() => Ok(new { status = "ok", application = Caller.Code, serverTime = DateTime.SpecifyKind(_clock.UtcNow, DateTimeKind.Utc) });

    /// <summary>Lead-type requests: leads, demo-requests, contact-requests, pricing-requests, trial-requests, support-requests.</summary>
    [HttpPost("{kind:regex(^(leads|demo-requests|contact-requests|pricing-requests|trial-requests|support-requests)$)}")]
    [Consumes("application/json")]
    public async Task<IActionResult> Submit(string kind, CancellationToken ct) =>
        ToResult(await _inbound.SubmitLeadAsync(Caller, kind, Body, IdempotencyKey, ct));

    /// <summary>Website events (trial.activated, account.created, customer.updated, ...). Idempotent on eventId.</summary>
    [HttpPost("webhook/events")]
    [Consumes("application/json")]
    public async Task<IActionResult> WebhookEvent(CancellationToken ct) =>
        ToResult(await _inbound.ReceiveWebhookAsync(Caller, Body, IdempotencyKey, ct));

    /// <summary>Sync-safe status of this application's registrations (scope customer.read).</summary>
    [HttpGet("customers/status")]
    public async Task<IActionResult> CustomerStatus([FromQuery] string? externalRef, [FromQuery] string? email, CancellationToken ct) =>
        ToResult(await _inbound.CustomerStatusAsync(Caller, externalRef, email, ct));

    /// <summary>Activates a licence key on { instanceId, domain } (scope license.activate). Idempotent for the same instance.</summary>
    [HttpPost("licenses/activate")]
    [Consumes("application/json")]
    public async Task<IActionResult> ActivateLicense(CancellationToken ct) => ToResult(await _inbound.ActivateLicenseAsync(Caller, Body, ct));

    /// <summary>Verifies a licence key for { instanceId } (scope license.read).</summary>
    [HttpPost("licenses/verify")]
    [Consumes("application/json")]
    public async Task<IActionResult> VerifyLicense(CancellationToken ct) => ToResult(await _inbound.VerifyLicenseAsync(Caller, Body, ct));

    /// <summary>Active users per installed product of a customer (scope usage.write); feeds customer health and upsell.</summary>
    [HttpPost("usage")]
    [Consumes("application/json")]
    public async Task<IActionResult> ReportUsage(CancellationToken ct) => ToResult(await _inbound.ReportUsageAsync(Caller, Body, ct));
}
