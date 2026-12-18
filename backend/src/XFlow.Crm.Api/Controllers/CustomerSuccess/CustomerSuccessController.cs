using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.CustomerSuccess;

namespace XFlow.Crm.Api.Controllers.CustomerSuccess;

/// <summary>Customer 360, installed base, health score / churn risk and upsell opportunities. Customers follow the caller's data scope.</summary>
[ApiController]
[Route("api/v1/customer-success")]
public sealed class CustomerSuccessController : ControllerBase
{
    private readonly Customer360Service _c360;
    private readonly CustomerHealthService _health;
    private readonly UpsellService _upsell;

    public CustomerSuccessController(Customer360Service c360, CustomerHealthService health, UpsellService upsell)
    { _c360 = c360; _health = health; _upsell = upsell; }

    /// <summary>Customer 360 in one call: purchases, debt, installed products, services, projects, tickets/SLA/CSAT, health.
    /// Sections the caller has no permission for are null.</summary>
    [HttpGet("customers/{customerId:long}/360"), HasPermission(Permissions.CustomersView)]
    public Task<Customer360Dto> Customer360(long customerId, CancellationToken ct) => _c360.GetAsync(customerId, ct);

    [HttpGet("customers/{customerId:long}/installed-products"), HasPermission(Permissions.CustomersView)]
    public Task<IReadOnlyList<InstalledProductDto>> InstalledProducts(long customerId, CancellationToken ct) => _c360.InstalledProductsAsync(customerId, ct);

    /// <summary>Records the active users of an installed product (licence usage → near-licence-limit upsell).</summary>
    [HttpPut("installed-products/{id:long}/usage"), HasPermission(CustomerSuccessPermissions.Manage)]
    public Task<InstalledProductDto> SetUsage(long id, [FromBody] ActiveUsersInput input, CancellationToken ct) => _c360.SetActiveUsersAsync(id, input, ct);

    [HttpGet("customers/{customerId:long}/health"), HasPermission(CustomerSuccessPermissions.View)]
    public Task<CustomerHealthDto> Health(long customerId, CancellationToken ct) => _health.GetAsync(customerId, ct);

    [HttpPost("customers/{customerId:long}/health/recompute"), HasPermission(CustomerSuccessPermissions.Manage)]
    public Task<CustomerHealthDto> Recompute(long customerId, CancellationToken ct) => _health.RecomputeAsync(customerId, ct);

    /// <summary>Recomputes every scored customer now (same as the scheduled scan).</summary>
    [HttpPost("health/recompute"), HasPermission(CustomerSuccessPermissions.Manage)]
    public Task<HealthScanResult> RecomputeAll(CancellationToken ct) => _health.ScanAllAsync(ct);

    /// <summary>Churn-risk list: AT_RISK and CRITICAL by default (riskOnly=false for every band), lowest score first.</summary>
    [HttpGet("health"), HasPermission(CustomerSuccessPermissions.View)]
    public Task<PagedResult<CustomerHealthDto>> HealthList([FromQuery] string? band, [FromQuery] long? ownerUserId, [FromQuery] bool? riskOnly,
        [FromQuery] PageRequest page, CancellationToken ct) => _health.ListAsync(new HealthListQuery(band, ownerUserId, riskOnly), page, ct);

    [HttpGet("health/summary"), HasPermission(CustomerSuccessPermissions.View)]
    public Task<IReadOnlyDictionary<string, int>> HealthSummary(CancellationToken ct) => _health.SummaryAsync(ct);

    [HttpGet("settings"), HasPermission(CustomerSuccessPermissions.View)]
    public Task<HealthSettings> Settings(CancellationToken ct) => _health.GetSettingsAsync(ct);

    [HttpPut("settings"), HasPermission(CustomerSuccessPermissions.Manage)]
    public Task<HealthSettings> SaveSettings([FromBody] HealthSettings input, CancellationToken ct) => _health.SaveSettingsAsync(input, ct);

    [HttpGet("upsell"), HasPermission(CustomerSuccessPermissions.View)]
    public Task<PagedResult<UpsellSuggestionDto>> Upsell([FromQuery] string? kind, [FromQuery] string? productLine, [FromQuery] long? customerId,
        [FromQuery] PageRequest page, CancellationToken ct) => _upsell.ListAsync(new UpsellQuery(kind, productLine, customerId), page, ct);

    /// <summary>Creates a real opportunity (stage NEW) for an upsell suggestion.</summary>
    [HttpPost("upsell/opportunities"), HasPermission(CustomerSuccessPermissions.View), HasPermission(Permissions.OpportunitiesCreate)]
    public async Task<IActionResult> CreateOpportunity([FromBody] UpsellOpportunityInput input, CancellationToken ct)
    {
        var o = await _upsell.CreateOpportunityAsync(input, ct);
        return Created($"/api/v1/opportunities/{o.Id}", o);
    }
}
