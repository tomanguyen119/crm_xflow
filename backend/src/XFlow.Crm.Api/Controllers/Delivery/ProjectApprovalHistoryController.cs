using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>Customer approval requests (staff): history, reminders to the customer and re-sending a rejected / cancelled request.</summary>
[ApiController]
[Route("api/v1/projects/{projectId:long}/approvals/{approvalId:long}")]
public sealed class ProjectApprovalHistoryController : ControllerBase
{
    private readonly ProjectService _svc;
    public ProjectApprovalHistoryController(ProjectService svc) => _svc = svc;

    [HttpGet("history"), HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<ApprovalHistoryEntry>> History(long projectId, long approvalId, CancellationToken ct) =>
        _svc.ApprovalHistoryAsync(projectId, approvalId, ct);

    [HttpPost("remind"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> Remind(long projectId, long approvalId, [FromBody] ApprovalRemindRequest? body, CancellationToken ct)
    { await _svc.RemindApprovalAsync(projectId, approvalId, body ?? new ApprovalRemindRequest(null), ct); return NoContent(); }

    [HttpPost("re-request"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> ReRequest(long projectId, long approvalId, [FromBody] ReRequestApprovalRequest body, CancellationToken ct) =>
        Ok(new { id = await _svc.ReRequestApprovalAsync(projectId, approvalId, body, ct) });
}

/// <summary>Customer portal: history of an approval request of the customer's own project.</summary>
[ApiController]
[Route("api/v1/portal/projects/{projectId:long}/approvals/{approvalId:long}/history")]
public sealed class PortalApprovalHistoryController : ControllerBase
{
    private readonly ProjectService _svc;
    private readonly PortalService _portal;
    public PortalApprovalHistoryController(ProjectService svc, PortalService portal) { _svc = svc; _portal = portal; }

    [HttpGet, HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IReadOnlyList<ApprovalHistoryEntry>> History(long projectId, long approvalId, CancellationToken ct)
    { _portal.RequireCustomer(); return _svc.ApprovalHistoryAsync(projectId, approvalId, ct); }
}
