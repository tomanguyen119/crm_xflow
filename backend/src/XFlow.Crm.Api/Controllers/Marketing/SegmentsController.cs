using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Api.Controllers.Marketing;

/// <summary>Saved rule-based audiences over leads, contacts and customers.</summary>
[ApiController]
[Route("api/v1/marketing/segments")]
public sealed class SegmentsController : ControllerBase
{
    private readonly SegmentService _svc;
    public SegmentsController(SegmentService svc) => _svc = svc;

    [HttpGet("meta"), HasPermission(MarketingPermissions.CampaignsView)]
    public object Meta() => _svc.Meta();

    [HttpGet, HasPermission(MarketingPermissions.CampaignsView)]
    public Task<PagedResult<SegmentItem>> List([FromQuery] PageRequest page, [FromQuery] string? entityType, CancellationToken ct) =>
        _svc.ListAsync(page, entityType, ct);

    [HttpGet("{id:long}"), HasPermission(MarketingPermissions.CampaignsView)]
    public Task<SegmentDetail> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(MarketingPermissions.SegmentsManage)]
    public async Task<ActionResult<SegmentDetail>> Create([FromBody] SegmentInput input, CancellationToken ct)
    {
        var id = await _svc.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id }, await _svc.GetAsync(id, ct));
    }

    [HttpPut("{id:long}"), HasPermission(MarketingPermissions.SegmentsManage)]
    public async Task<SegmentDetail> Update(long id, [FromBody] SegmentInput input, CancellationToken ct)
    {
        await _svc.UpdateAsync(id, input, ct);
        return await _svc.GetAsync(id, ct);
    }

    [HttpDelete("{id:long}"), HasPermission(MarketingPermissions.SegmentsManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Count + sample of an unsaved definition (and channel eligibility when channel is given).</summary>
    [HttpPost("preview"), HasPermission(MarketingPermissions.SegmentsManage)]
    public Task<SegmentPreview> Preview([FromBody] SegmentPreviewInput input, CancellationToken ct) => _svc.PreviewAsync(input, ct);

    [HttpPost("{id:long}/preview"), HasPermission(MarketingPermissions.CampaignsView)]
    public Task<SegmentPreview> PreviewSaved(long id, [FromQuery] string? channel, [FromQuery] int? sampleSize, CancellationToken ct) =>
        _svc.PreviewSavedAsync(id, channel, sampleSize, ct);
}

/// <summary>Marketing tags on leads, contacts and customers (filterable by segment rules).</summary>
[ApiController]
[Route("api/v1/marketing/tags")]
public sealed class MarketingTagsController : ControllerBase
{
    private readonly SegmentService _svc;
    public MarketingTagsController(SegmentService svc) => _svc = svc;

    [HttpGet, HasPermission(MarketingPermissions.CampaignsView)]
    public Task<IReadOnlyList<object>> List([FromQuery] string? entityType, [FromQuery] string? search, CancellationToken ct) =>
        _svc.ListTagsAsync(entityType, search, ct);

    [HttpGet("{entityType}/{entityId:long}"), HasPermission(MarketingPermissions.CampaignsView)]
    public Task<IReadOnlyList<string>> ForEntity(string entityType, long entityId, CancellationToken ct) => _svc.GetEntityTagsAsync(entityType, entityId, ct);

    [HttpPost, HasPermission(MarketingPermissions.SegmentsManage)]
    public async Task<object> Add([FromBody] TagInput input, CancellationToken ct) => new { added = await _svc.AddTagsAsync(input, ct) };

    [HttpPost("remove"), HasPermission(MarketingPermissions.SegmentsManage)]
    public async Task<object> Remove([FromBody] TagInput input, CancellationToken ct) => new { removed = await _svc.RemoveTagsAsync(input, ct) };
}
