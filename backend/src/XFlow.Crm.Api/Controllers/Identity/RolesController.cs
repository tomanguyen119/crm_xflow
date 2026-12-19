using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

[ApiController]
[Route("api/v1/roles")]
public sealed class RolesController : ControllerBase
{
    private readonly RoleService _roles;
    public RolesController(RoleService roles) => _roles = roles;

    [HttpGet]
    [HasPermission(Permissions.UsersView)]
    public Task<IReadOnlyList<RoleDto>> List(CancellationToken ct) => _roles.ListAsync(ct);

    [HttpGet("{id:long}")]
    [HasPermission(Permissions.UsersView)]
    public Task<RoleDto> Get(long id, CancellationToken ct) => _roles.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(Permissions.RolesManage)]
    public async Task<ActionResult<RoleDto>> Create([FromBody] CreateRoleRequest req, CancellationToken ct)
    {
        var dto = await _roles.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}")]
    [HasPermission(Permissions.RolesManage)]
    public Task<RoleDto> Update(long id, [FromBody] UpdateRoleRequest req, CancellationToken ct) => _roles.UpdateAsync(id, req, ct);

    [HttpDelete("{id:long}")]
    [HasPermission(Permissions.RolesManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _roles.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPut("{id:long}/permissions")]
    [HasPermission(Permissions.RolesManage)]
    public Task<RoleDto> SetPermissions(long id, [FromBody] RolePermissionsRequest req, CancellationToken ct) =>
        _roles.SetPermissionsAsync(id, req.PermissionCodes, req.RowVersion, ct);

    [HttpGet("/api/v1/permissions")]
    [HasPermission(Permissions.UsersView)]
    public Task<IReadOnlyList<PermissionDto>> ListPermissions(CancellationToken ct) => _roles.ListPermissionsAsync(ct);
}
