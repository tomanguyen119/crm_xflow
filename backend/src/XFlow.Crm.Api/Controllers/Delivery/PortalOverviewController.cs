using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Delivery;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>Customer portal home page: per-project progress (current phase, task counts) and upcoming acceptance milestones of the caller's own company.</summary>
[ApiController]
[Route("api/v1/portal/dashboard")]
public sealed class PortalOverviewController : ControllerBase
{
    private readonly PortalProjectOverviewService _svc;
    public PortalOverviewController(PortalProjectOverviewService svc) => _svc = svc;

    [HttpGet("projects"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<PortalProjectOverview> Projects(CancellationToken ct) => _svc.GetAsync(ct);
}
