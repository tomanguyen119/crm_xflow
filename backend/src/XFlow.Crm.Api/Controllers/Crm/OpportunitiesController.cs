using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Crm;

namespace XFlow.Crm.Api.Controllers.Crm;

[ApiController]
[Route("api/v1/opportunities")]
public sealed class OpportunitiesController : ControllerBase
{
    private readonly OpportunityService _opps;
    public OpportunitiesController(OpportunityService opps) => _opps = opps;

    [HttpGet, HasPermission(Permissions.OpportunitiesView)]
    public Task<PagedResult<OpportunityDto>> List([FromQuery] string? stage, [FromQuery] long? ownerUserId, [FromQuery] long? customerId,
        [FromQuery] long? productId, [FromQuery] PageRequest page, CancellationToken ct) =>
        _opps.ListAsync(new OpportunityQuery(stage, ownerUserId, customerId, productId), page, ct);

    /// <summary>Kanban pipeline: the 12 stages in order with count, total and weighted value (items capped by itemsPerStage, default 50).</summary>
    [HttpGet("pipeline"), HasPermission(Permissions.OpportunitiesView)]
    public Task<IReadOnlyList<PipelineStageDto>> Pipeline([FromQuery] long? ownerUserId, [FromQuery] long? customerId, [FromQuery] long? productId,
        [FromQuery] string? search, [FromQuery] int itemsPerStage = 50, CancellationToken ct = default) =>
        _opps.PipelineAsync(new OpportunityQuery(null, ownerUserId, customerId, productId), search, itemsPerStage, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.OpportunitiesView)]
    public Task<OpportunityDetailDto> Get(long id, CancellationToken ct) => _opps.GetAsync(id, ct);

    [HttpPost, HasPermission(Permissions.OpportunitiesCreate)]
    public async Task<IActionResult> Create([FromBody] OpportunityInput input, CancellationToken ct)
    {
        var o = await _opps.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id = o.Id }, o);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.OpportunitiesUpdate)]
    public Task<OpportunityDto> Update(long id, [FromBody] OpportunityInput input, CancellationToken ct) => _opps.UpdateAsync(id, input, ct);

    [HttpPost("{id:long}/stage"), HasPermission(Permissions.OpportunitiesUpdate)]
    public Task<OpportunityDetailDto> Stage(long id, [FromBody] StageChangeInput input, CancellationToken ct) => _opps.ChangeStageAsync(id, input, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.OpportunitiesDelete)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _opps.DeleteAsync(id, ct); return NoContent(); }
}
