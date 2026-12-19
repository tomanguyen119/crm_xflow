using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>Development bugs (migration 1130): list / detail / workflow, ticket → bug conversion and ticket links. Internal only.</summary>
[ApiController]
public sealed class BugsController : ControllerBase
{
    private readonly BugService _svc;
    public BugsController(BugService svc) => _svc = svc;

    [HttpGet("api/v1/bugs"), HasPermission(BugPermissions.View)]
    public Task<PagedResult<BugListItemDto>> List([FromQuery] BugListQuery q, CancellationToken ct) => _svc.ListAsync(q, ct);

    [HttpGet("api/v1/bugs/{id:long}"), HasPermission(BugPermissions.View)]
    public Task<BugDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost("api/v1/bugs"), HasPermission(BugPermissions.Manage)]
    public async Task<IActionResult> Create([FromBody] BugRequest body, CancellationToken ct)
    {
        var id = await _svc.CreateAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id }, await _svc.GetAsync(id, ct));
    }

    [HttpPut("api/v1/bugs/{id:long}"), HasPermission(BugPermissions.Manage)]
    public async Task<BugDto> Update(long id, [FromBody] BugRequest body, CancellationToken ct) { await _svc.UpdateAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("api/v1/bugs/{id:long}/status"), HasPermission(BugPermissions.Manage)]
    public async Task<BugDto> Status(long id, [FromBody] BugStatusRequest body, CancellationToken ct) { await _svc.ChangeStatusAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("api/v1/bugs/{id:long}/assign"), HasPermission(BugPermissions.Manage)]
    public async Task<BugDto> Assign(long id, [FromBody] BugAssignRequest body, CancellationToken ct) { await _svc.AssignAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("api/v1/bugs/{id:long}/tickets"), HasPermission(BugPermissions.Manage)]
    public async Task<BugDto> LinkTicket(long id, [FromBody] BugLinkTicketRequest body, CancellationToken ct) { await _svc.LinkTicketAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    [HttpDelete("api/v1/bugs/{id:long}/tickets/{ticketId:long}"), HasPermission(BugPermissions.Manage)]
    public async Task<IActionResult> UnlinkTicket(long id, long ticketId, CancellationToken ct) { await _svc.UnlinkTicketAsync(id, ticketId, ct); return NoContent(); }

    /// <summary>Bugs linked to a ticket, with their status (staff with tickets.view).</summary>
    [HttpGet("api/v1/tickets/{id:long}/bugs"), HasPermission(SupportPermissions.TicketsView)]
    public Task<IReadOnlyList<BugTicketDto>> TicketBugs(long id, CancellationToken ct) => _svc.ListForTicketAsync(id, ct);

    /// <summary>Converts a defect ticket into a development bug (bugs.manage + tickets.manage).</summary>
    [HttpPost("api/v1/tickets/{id:long}/bug"), HasPermission(BugPermissions.Manage)]
    public async Task<IActionResult> ConvertTicket(long id, [FromBody] ConvertTicketToBugRequest body, CancellationToken ct)
    {
        var bugId = await _svc.ConvertTicketAsync(id, body, ct);
        return CreatedAtAction(nameof(Get), new { id = bugId }, new { id = bugId });
    }
}
