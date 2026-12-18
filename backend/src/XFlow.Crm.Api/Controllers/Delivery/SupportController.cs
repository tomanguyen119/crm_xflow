using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Api.Controllers.Delivery;

[ApiController]
[Route("api/v1/tickets")]
public sealed class TicketsController : ControllerBase
{
    private readonly SupportService _svc;
    public TicketsController(SupportService svc) => _svc = svc;

    [HttpGet, HasPermission(SupportPermissions.TicketsView)]
    public Task<PagedResult<dynamic>> List([FromQuery] TicketListQuery q, CancellationToken ct) => _svc.ListAsync(q, ct);

    [HttpGet("{id:long}"), HasPermission(SupportPermissions.TicketsView)]
    public Task<object> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(SupportPermissions.TicketsManage)]
    public async Task<IActionResult> Create([FromBody] CreateTicketRequest body, CancellationToken ct)
    {
        var id = await _svc.CreateAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id }, await _svc.GetAsync(id, ct));
    }

    [HttpPut("{id:long}"), HasPermission(SupportPermissions.TicketsManage)]
    public async Task<object> Update(long id, [FromBody] UpdateTicketRequest body, CancellationToken ct)
    { await _svc.UpdateAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    public sealed record AssignBody(long AssigneeUserId);

    [HttpPost("{id:long}/assign"), HasPermission(SupportPermissions.TicketsAssign)]
    public async Task<object> Assign(long id, [FromBody] AssignBody body, CancellationToken ct)
    { await _svc.AssignAsync(id, body.AssigneeUserId, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/status"), HasPermission(SupportPermissions.TicketsManage)]
    public async Task<object> Status(long id, [FromBody] TicketStatusRequest body, CancellationToken ct)
    { await _svc.ChangeStatusAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    /// <summary>Support staff who can be @mentioned on the ticket.</summary>
    [HttpGet("{id:long}/mentionable"), HasPermission(SupportPermissions.TicketsView)]
    public Task<IReadOnlyList<MentionableUser>> Mentionable(long id, CancellationToken ct) => _svc.ListMentionableAsync(id, ct);

    [HttpPost("{id:long}/comments"), HasPermission(SupportPermissions.TicketsView)]
    public async Task<IActionResult> Comment(long id, [FromBody] TicketCommentRequest body, CancellationToken ct)
        => Ok(new { id = await _svc.AddCommentAsync(id, body, ct) });

    [HttpPost("{id:long}/scope"), HasPermission(SupportPermissions.TicketsManage)]
    public async Task<object> Scope(long id, [FromBody] ScopeDecisionRequest body, CancellationToken ct)
    { await _svc.SetScopeAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/change-request"), HasPermission(SupportPermissions.ChangeRequestsManage)]
    public async Task<IActionResult> ToChangeRequest(long id, [FromBody] ConvertToChangeRequest body, CancellationToken ct)
        => Ok(new { id = await _svc.ConvertToChangeRequestAsync(id, body, ct) });

    [HttpPost("{id:long}/project-task"), HasPermission(SupportPermissions.TicketsManage)]
    public async Task<IActionResult> ToProjectTask(long id, [FromBody] ConvertToProjectTaskRequest body, CancellationToken ct)
        => Ok(new { id = await _svc.ConvertToProjectTaskAsync(id, body, ct) });
}

[ApiController]
[Route("api/v1/change-requests")]
public sealed class ChangeRequestsController : ControllerBase
{
    private readonly SupportService _svc;
    public ChangeRequestsController(SupportService svc) => _svc = svc;

    [HttpGet, HasPermission(SupportPermissions.TicketsView)]
    public Task<IEnumerable<dynamic>> List([FromQuery] string? status, [FromQuery] long? customerId, CancellationToken ct) => _svc.ListChangeRequestsAsync(status, customerId, ct);

    [HttpPut("{id:long}"), HasPermission(SupportPermissions.ChangeRequestsManage)]
    public async Task<IActionResult> Update(long id, [FromBody] ChangeRequestUpdate body, CancellationToken ct)
    { await _svc.UpdateChangeRequestAsync(id, body, ct); return NoContent(); }
}

[ApiController]
[Route("api/v1/sla-policies")]
public sealed class SlaPoliciesController : ControllerBase
{
    private readonly SupportService _svc;
    public SlaPoliciesController(SupportService svc) => _svc = svc;

    [HttpGet, HasPermission(SupportPermissions.TicketsView)]
    public Task<IEnumerable<dynamic>> List(CancellationToken ct) => _svc.ListPoliciesAsync(ct);

    [HttpPost, HasPermission(SupportPermissions.SlaManage)]
    public async Task<IActionResult> Create([FromBody] SlaPolicyRequest body, CancellationToken ct) => Ok(new { id = await _svc.SavePolicyAsync(null, body, ct) });

    [HttpPut("{id:long}"), HasPermission(SupportPermissions.SlaManage)]
    public async Task<IActionResult> Update(long id, [FromBody] SlaPolicyRequest body, CancellationToken ct) => Ok(new { id = await _svc.SavePolicyAsync(id, body, ct) });

    /// <summary>Runs the SLA scan now (the background worker does this every few minutes).</summary>
    [HttpPost("scan"), HasPermission(SupportPermissions.SlaManage)]
    public async Task<IActionResult> Scan(CancellationToken ct) => Ok(new { events = await _svc.ScanSlaAsync(ct) });
}

[ApiController]
[Route("api/v1/kb")]
public sealed class KnowledgeBaseController : ControllerBase
{
    private readonly SupportService _svc;
    public KnowledgeBaseController(SupportService svc) => _svc = svc;

    [HttpGet, HasPermission(SupportPermissions.TicketsView)]
    public Task<IEnumerable<dynamic>> Search([FromQuery] string? q, [FromQuery] string? productLine, CancellationToken ct) => _svc.SearchArticlesAsync(q, productLine, ct);

    [HttpGet("{id:long}"), HasPermission(SupportPermissions.TicketsView)]
    public Task<dynamic> Get(long id, CancellationToken ct) => _svc.GetArticleAsync(id, ct);

    [HttpPost, HasPermission(SupportPermissions.KbManage)]
    public async Task<IActionResult> Create([FromBody] KnowledgeArticleRequest body, CancellationToken ct) => Ok(new { id = await _svc.SaveArticleAsync(null, body, ct) });

    [HttpPut("{id:long}"), HasPermission(SupportPermissions.KbManage)]
    public async Task<IActionResult> Update(long id, [FromBody] KnowledgeArticleRequest body, CancellationToken ct) => Ok(new { id = await _svc.SaveArticleAsync(id, body, ct) });

    [HttpDelete("{id:long}"), HasPermission(SupportPermissions.KbManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteArticleAsync(id, ct); return NoContent(); }
}
