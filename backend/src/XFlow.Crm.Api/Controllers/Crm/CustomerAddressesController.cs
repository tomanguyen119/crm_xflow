using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Crm;

namespace XFlow.Crm.Api.Controllers.Crm;

/// <summary>Customer addresses by type (head office, billing, shipping, branch, other) with one default per type; customer data scope applies.</summary>
[ApiController]
[Route("api/v1/customers/{customerId:long}/addresses")]
public sealed class CustomerAddressesController : ControllerBase
{
    private readonly CustomerAddressService _svc;
    public CustomerAddressesController(CustomerAddressService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.CustomersView)]
    public Task<IReadOnlyList<CustomerAddressDto>> List(long customerId, CancellationToken ct) => _svc.ListAsync(customerId, ct);

    [HttpPost, HasPermission(Permissions.CustomersUpdate)]
    public async Task<ActionResult<CustomerAddressDto>> Create(long customerId, [FromBody] CustomerAddressInput body, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await _svc.CreateAsync(customerId, body, ct));

    [HttpPut("{id:long}"), HasPermission(Permissions.CustomersUpdate)]
    public Task<CustomerAddressDto> Update(long customerId, long id, [FromBody] CustomerAddressInput body, CancellationToken ct) => _svc.UpdateAsync(customerId, id, body, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.CustomersUpdate)]
    public async Task<IActionResult> Delete(long customerId, long id, CancellationToken ct)
    { await _svc.DeleteAsync(customerId, id, ct); return NoContent(); }
}
