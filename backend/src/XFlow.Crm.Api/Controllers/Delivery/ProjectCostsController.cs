using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>
/// Planned budget vs actual cost entries of a project. Viewing needs projects.costs.view and project access (ALL scope, PM or member);
/// recording / changing / deleting entries needs projects.costs.manage and being the project manager (or ALL scope). Staff only.
/// </summary>
[ApiController]
[Route("api/v1/projects/{projectId:long}/costs")]
public sealed class ProjectCostsController : ControllerBase
{
    private readonly ProjectCostService _svc;
    public ProjectCostsController(ProjectCostService svc) => _svc = svc;

    [HttpGet, HasPermission(ProjectCostPermissions.View)]
    public Task<ProjectCostSummary> Get(long projectId, CancellationToken ct) => _svc.GetAsync(projectId, ct);

    [HttpPost, HasPermission(ProjectCostPermissions.Manage)]
    public async Task<IActionResult> Create(long projectId, [FromBody] UpsertProjectCostRequest body, CancellationToken ct)
    {
        await _svc.CreateAsync(projectId, body, ct);
        return StatusCode(StatusCodes.Status201Created, await _svc.GetAsync(projectId, ct));
    }

    [HttpPut("{costId:long}"), HasPermission(ProjectCostPermissions.Manage)]
    public async Task<ProjectCostSummary> Update(long projectId, long costId, [FromBody] UpsertProjectCostRequest body, CancellationToken ct)
    { await _svc.UpdateAsync(projectId, costId, body, ct); return await _svc.GetAsync(projectId, ct); }

    [HttpDelete("{costId:long}"), HasPermission(ProjectCostPermissions.Manage)]
    public async Task<IActionResult> Delete(long projectId, long costId, CancellationToken ct)
    { await _svc.DeleteAsync(projectId, costId, ct); return NoContent(); }
}
