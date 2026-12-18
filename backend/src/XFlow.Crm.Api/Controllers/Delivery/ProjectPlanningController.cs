using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>Project task change history and checklist-template administration (staff side).</summary>
[ApiController]
[Route("api/v1/projects")]
public sealed class ProjectPlanningController : ControllerBase
{
    private readonly ProjectService _svc;
    public ProjectPlanningController(ProjectService svc) => _svc = svc;

    /// <summary>Field-level change history of a task, newest first (same project access rules as the project; never on the portal).</summary>
    [HttpGet("{id:long}/tasks/{taskId:long}/history"), HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<TaskHistoryEntry>> TaskHistory(long id, long taskId, CancellationToken ct) => _svc.GetTaskHistoryAsync(id, taskId, ct);

    [HttpGet("checklist-templates/{templateId:long}"), HasPermission(ProjectPermissions.View)]
    public Task<TemplateDetail> Template(long templateId, CancellationToken ct) => _svc.GetTemplateAsync(templateId, ct);

    [HttpPut("checklist-templates/{templateId:long}"), HasPermission(ProjectPermissions.TemplatesManage)]
    public async Task<TemplateDetail> UpdateTemplate(long templateId, [FromBody] TemplateUpdateInput body, CancellationToken ct)
    { await _svc.UpdateTemplateAsync(templateId, body, ct); return await _svc.GetTemplateAsync(templateId, ct); }

    /// <summary>Deactivates the template (no longer offered for new projects). Reactivate with PUT isActive=true.</summary>
    [HttpDelete("checklist-templates/{templateId:long}"), HasPermission(ProjectPermissions.TemplatesManage)]
    public async Task<IActionResult> DeactivateTemplate(long templateId, CancellationToken ct) { await _svc.DeactivateTemplateAsync(templateId, ct); return NoContent(); }
}
