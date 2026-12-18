using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

[ApiController]
[Route("api/v1/users")]
public sealed class UsersController : ControllerBase
{
    private readonly UserService _users;
    public UsersController(UserService users) => _users = users;

    [HttpGet]
    [HasPermission(Permissions.UsersView)]
    public Task<PagedResult<UserDto>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null,
        [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = false, [FromQuery] string? roleCode = null, [FromQuery] long? departmentId = null,
        [FromQuery] bool? isActive = null, [FromQuery] string? userType = null, CancellationToken ct = default) =>
        _users.ListAsync(new UserListQuery(page, pageSize, search, sortBy, sortDesc, roleCode, departmentId, isActive, userType), ct);

    [HttpGet("{id:long}")]
    [HasPermission(Permissions.UsersView)]
    public Task<UserDto> Get(long id, CancellationToken ct) => _users.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(Permissions.UsersManage)]
    public async Task<ActionResult<UserDto>> Create([FromBody] CreateUserRequest req, CancellationToken ct)
    {
        var dto = await _users.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}")]
    [HasPermission(Permissions.UsersManage)]
    public Task<UserDto> Update(long id, [FromBody] UpdateUserRequest req, CancellationToken ct) => _users.UpdateAsync(id, req, ct);

    [HttpDelete("{id:long}")]
    [HasPermission(Permissions.UsersManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _users.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPut("{id:long}/roles")]
    [HasPermission(Permissions.UsersManage)]
    public Task<UserDto> SetRoles(long id, [FromBody] UserRolesRequest req, CancellationToken ct) => _users.SetRolesAsync(id, req.RoleCodes, ct);

    [HttpPut("{id:long}/active")]
    [HasPermission(Permissions.UsersManage)]
    public Task<UserDto> SetActive(long id, [FromBody] UserActiveRequest req, CancellationToken ct) => _users.SetActiveAsync(id, req.IsActive, ct);

    [HttpPost("{id:long}/reset-password")]
    [HasPermission(Permissions.UsersManage)]
    public async Task<IActionResult> ResetPassword(long id, [FromBody] ResetPasswordRequest req, CancellationToken ct)
    {
        await _users.ResetPasswordAsync(id, req.NewPassword, ct);
        return NoContent();
    }

    /// <summary>Clears a user's 2FA (lost device). The user must set it up again.</summary>
    [HttpPost("{id:long}/reset-2fa")]
    [HasPermission(Permissions.UsersManage)]
    public async Task<IActionResult> ResetTwoFactor(long id, CancellationToken ct)
    {
        await _users.ResetTwoFactorAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:long}/skills")]
    [HasPermission(Permissions.UsersView)]
    public Task<IReadOnlyList<SkillDto>> GetSkills(long id, CancellationToken ct) => _users.GetSkillsAsync(id, ct);

    [HttpPut("{id:long}/skills")]
    [HasPermission(Permissions.UsersManage)]
    public Task<IReadOnlyList<SkillDto>> SetSkills(long id, [FromBody] List<SkillInput> skills, CancellationToken ct) => _users.SetSkillsAsync(id, skills, ct);

    [HttpGet("/api/v1/skills/search")]
    [HasPermission(Permissions.UsersView)]
    public Task<IReadOnlyList<SkillSearchRow>> SearchSkills([FromQuery] string? skillCode, [FromQuery] int? minLevel, CancellationToken ct) =>
        _users.SearchSkillsAsync(skillCode, minLevel, ct);
}
