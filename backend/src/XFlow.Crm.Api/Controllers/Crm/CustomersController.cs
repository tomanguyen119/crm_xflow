using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Crm;

namespace XFlow.Crm.Api.Controllers.Crm;

[ApiController]
[Route("api/v1/customers")]
public sealed class CustomersController : ControllerBase
{
    private readonly CustomerService _customers;
    public CustomersController(CustomerService customers) => _customers = customers;

    [HttpGet, HasPermission(Permissions.CustomersView)]
    public Task<PagedResult<CustomerDto>> List([FromQuery] string? status, [FromQuery] long? ownerUserId, [FromQuery] string? industry,
        [FromQuery] string? province, [FromQuery] PageRequest page, CancellationToken ct) =>
        _customers.ListAsync(new CustomerQuery(status, ownerUserId, industry, province), page, ct);

    /// <summary>Customer 360°: contacts, opportunities, contracts, leads and recent activities.</summary>
    [HttpGet("{id:long}"), HasPermission(Permissions.CustomersView)]
    public Task<CustomerDetailDto> Get(long id, CancellationToken ct) => _customers.GetAsync(id, ct);

    /// <summary>Creates a customer; 409 with existingCustomerId when the same tax code / name+province / website domain exists.</summary>
    [HttpPost, HasPermission(Permissions.CustomersCreate)]
    public async Task<IActionResult> Create([FromBody] CustomerInput input, CancellationToken ct)
    {
        var r = await _customers.CreateAsync(input, ct);
        if (r.Customer is null)
        {
            var problem = new ProblemDetails
            {
                Status = 409, Title = $"The customer already exists (same {r.DuplicateReason}).", Instance = HttpContext.Request.Path
            };
            problem.Extensions["code"] = "duplicate_customer";
            problem.Extensions["existingCustomerId"] = r.ExistingCustomerId;
            problem.Extensions["matchedOn"] = r.DuplicateReason;
            return Conflict(problem);
        }
        return CreatedAtAction(nameof(Get), new { id = r.Customer.Id }, r.Customer);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.CustomersUpdate)]
    public Task<CustomerDto> Update(long id, [FromBody] CustomerInput input, CancellationToken ct) => _customers.UpdateAsync(id, input, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.CustomersDelete)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _customers.DeleteAsync(id, ct); return NoContent(); }
}

[ApiController]
[Route("api/v1/contacts")]
public sealed class ContactsController : ControllerBase
{
    private readonly ContactService _contacts;
    public ContactsController(ContactService contacts) => _contacts = contacts;

    [HttpGet, HasPermission(Permissions.CustomersView)]
    public Task<PagedResult<ContactDto>> List([FromQuery] long? customerId, [FromQuery] PageRequest page, CancellationToken ct) =>
        _contacts.ListAsync(customerId, page, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.CustomersView)]
    public Task<ContactDto> Get(long id, CancellationToken ct) => _contacts.GetAsync(id, ct);

    [HttpPost, HasPermission(Permissions.CustomersUpdate)]
    public async Task<IActionResult> Create([FromBody] ContactInput input, CancellationToken ct)
    {
        var c = await _contacts.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id = c.Id }, c);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.CustomersUpdate)]
    public Task<ContactDto> Update(long id, [FromBody] ContactInput input, CancellationToken ct) => _contacts.UpdateAsync(id, input, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.CustomersUpdate)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _contacts.DeleteAsync(id, ct); return NoContent(); }
}
