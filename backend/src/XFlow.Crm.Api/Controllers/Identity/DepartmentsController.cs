using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

[ApiController]
[Route("api/v1/departments")]
public sealed class DepartmentsController : ControllerBase
{
    private readonly DepartmentService _departments;
    public DepartmentsController(DepartmentService departments) => _departments = departments;

    [HttpGet]
    [HasPermission(Permissions.UsersView)]
    public Task<IReadOnlyList<DepartmentDto>> List([FromQuery] string? search, CancellationToken ct) => _departments.ListAsync(search, ct);

    [HttpGet("{id:long}")]
    [HasPermission(Permissions.UsersView)]
    public Task<DepartmentDto> Get(long id, CancellationToken ct) => _departments.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(Permissions.UsersManage)]
    public async Task<ActionResult<DepartmentDto>> Create([FromBody] DepartmentRequest req, CancellationToken ct)
    {
        var dto = await _departments.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}")]
    [HasPermission(Permissions.UsersManage)]
    public Task<DepartmentDto> Update(long id, [FromBody] DepartmentRequest req, CancellationToken ct) => _departments.UpdateAsync(id, req, ct);

    [HttpDelete("{id:long}")]
    [HasPermission(Permissions.UsersManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _departments.DeleteAsync(id, ct);
        return NoContent();
    }
}
