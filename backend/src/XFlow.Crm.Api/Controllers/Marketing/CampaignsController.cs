using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Api.Controllers.Marketing;

/// <summary>Marketing campaigns: definition, audience snapshot, approval, scheduling, status flow, recipients and statistics.</summary>
[ApiController]
[Route("api/v1/marketing/campaigns")]
public sealed class CampaignsController : ControllerBase
{
    private readonly CampaignService _svc;
    public CampaignsController(CampaignService svc) => _svc = svc;

    [HttpGet, HasPermission(MarketingPermissions.CampaignsView)]
    public Task<PagedResult<CampaignListItem>> List([FromQuery] CampaignListQuery q, CancellationToken ct) => _svc.ListAsync(q, ct);

    [HttpGet("{id:long}"), HasPermission(MarketingPermissions.CampaignsView)]
    public Task<object> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<IActionResult> Create([FromBody] CampaignInput input, CancellationToken ct)
    {
        var id = await _svc.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id }, await _svc.GetAsync(id, ct));
    }

    [HttpPut("{id:long}"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<object> Update(long id, [FromBody] CampaignInput input, CancellationToken ct)
    { await _svc.UpdateAsync(id, input, ct); return await _svc.GetAsync(id, ct); }

    [HttpDelete("{id:long}"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Materialises the segment into the campaign audience (DRAFT only; replaces the previous snapshot).</summary>
    [HttpPost("{id:long}/audience"), HasPermission(MarketingPermissions.CampaignsManage)]
    public Task<AudienceBuildResult> BuildAudience(long id, CancellationToken ct) => _svc.BuildAudienceAsync(id, ct);

    [HttpGet("{id:long}/recipients"), HasPermission(MarketingPermissions.CampaignsView)]
    public Task<PagedResult<CampaignRecipientItem>> Recipients(long id, [FromQuery] PageRequest page, [FromQuery] string? status, [FromQuery] string? variant,
        CancellationToken ct) => _svc.RecipientsAsync(id, page, status, variant, ct);

    [HttpPost("{id:long}/approve"), HasPermission(MarketingPermissions.CampaignsApprove)]
    public async Task<object> Approve(long id, [FromBody] ApproveInput? input, CancellationToken ct)
    { await _svc.ApproveAsync(id, input ?? new ApproveInput(), ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/schedule"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<object> Schedule(long id, [FromBody] ScheduleInput? input, CancellationToken ct)
    { await _svc.ScheduleAsync(id, input ?? new ScheduleInput(), ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/unschedule"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<object> Unschedule(long id, CancellationToken ct) { await _svc.UnscheduleAsync(id, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/pause"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<object> Pause(long id, [FromBody] ReasonInput? input, CancellationToken ct)
    { await _svc.PauseAsync(id, input ?? new ReasonInput(), ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/resume"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<object> Resume(long id, CancellationToken ct) { await _svc.ResumeAsync(id, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/cancel"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<object> Cancel(long id, [FromBody] ReasonInput input, CancellationToken ct)
    { await _svc.CancelAsync(id, input, ct); return await _svc.GetAsync(id, ct); }

    [HttpPut("{id:long}/cost"), HasPermission(MarketingPermissions.CampaignsManage)]
    public async Task<IActionResult> Cost(long id, [FromBody] CostInput input, CancellationToken ct) { await _svc.UpdateCostAsync(id, input, ct); return NoContent(); }

    [HttpGet("{id:long}/stats"), HasPermission(MarketingPermissions.CampaignsView)]
    public Task<object> Stats(long id, CancellationToken ct) => _svc.StatsAsync(id, ct);
}

/// <summary>Public campaign tracking: open pixel and click redirect (HMAC-signed tokens, no authentication).</summary>
[ApiController]
[Route("api/public/m")]
[AllowAnonymous]
public sealed class CampaignTrackingController : ControllerBase
{
    // 1x1 transparent GIF
    private static readonly byte[] Pixel = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
    private readonly CampaignTrackingService _svc;
    public CampaignTrackingController(CampaignTrackingService svc) => _svc = svc;

    /// <summary>Redirects to the link stored with the campaign; unknown/forged tokens or links of another campaign → 404 (never an open redirect).</summary>
    [HttpGet("c/{token}")]
    public async Task<IActionResult> Click(string token, CancellationToken ct)
    {
        var target = await _svc.RecordClickAsync(token, Ip(), UserAgent(), ct);
        Response.Headers.CacheControl = "no-store";
        if (target is null) return NotFound();
        return Redirect(target);
    }

    [HttpGet("o/{token}")]
    public async Task<IActionResult> Open(string token, CancellationToken ct)
    {
        await _svc.RecordOpenAsync(token, Ip(), UserAgent(), ct);
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        return File(Pixel, "image/gif");
    }

    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();
    private string? UserAgent() => Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null;
}
