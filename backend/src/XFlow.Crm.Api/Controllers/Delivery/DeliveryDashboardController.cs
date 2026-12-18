using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Infrastructure.Delivery;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>Project delivery and support KPIs (projects.view and/or tickets.view; figures follow the caller's data scope).</summary>
[ApiController]
[Authorize]
[Route("api/v1/dashboard")]
public sealed class DeliveryDashboardController : ControllerBase
{
    private readonly DeliveryDashboardService _svc;
    public DeliveryDashboardController(DeliveryDashboardService svc) => _svc = svc;

    /// <param name="section">projects | support (omit for both); a section the caller has no permission for is refused.</param>
    [HttpGet("delivery")]
    public Task<DeliveryDashboard> Delivery([FromQuery] string? section, CancellationToken ct) => _svc.GetAsync(section, ct);
}
