using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

/// <summary>Skill catalog and the people x skills matrix (Skill Matrix). Catalog read: skills.view, users.view or projects.view; changes: skills.manage.</summary>
[ApiController]
[Route("api/v1/skills")]
public sealed class SkillMatrixController : ControllerBase
{
    private readonly SkillMatrixService _svc;
    public SkillMatrixController(SkillMatrixService svc) => _svc = svc;

    /// <summary>Skill catalog (active only unless includeInactive). The permission check (any of several) is done by the service.</summary>
    [HttpGet("catalog"), Authorize]
    public Task<IReadOnlyList<SkillCatalogDto>> Catalog([FromQuery] bool includeInactive = false, CancellationToken ct = default) =>
        _svc.ListCatalogAsync(includeInactive, ct);

    [HttpPost("catalog"), HasPermission(Permissions.SkillsManage)]
    public async Task<ActionResult<SkillCatalogDto>> Create([FromBody] SkillCatalogInput body, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await _svc.CreateSkillAsync(body, ct));

    [HttpPut("catalog/{code}"), HasPermission(Permissions.SkillsManage)]
    public Task<SkillCatalogDto> Update(string code, [FromBody] SkillCatalogInput body, CancellationToken ct) => _svc.UpdateSkillAsync(code, body, ct);

    [HttpGet("matrix"), HasPermission(Permissions.SkillsView)]
    public Task<SkillMatrixDto> Matrix([FromQuery] long? departmentId, [FromQuery] string? productLine, [FromQuery] string? skillCode,
        [FromQuery] string? skillGroup, [FromQuery] string? search, CancellationToken ct) =>
        _svc.MatrixAsync(new SkillMatrixQuery(departmentId, productLine, skillCode, skillGroup, search), ct);

    /// <summary>Sets one person's level of one skill (level 0 removes it).</summary>
    [HttpPut("matrix/{userId:long}/{skillCode}"), HasPermission(Permissions.SkillsManage)]
    public async Task<IActionResult> SetCell(long userId, string skillCode, [FromBody] SkillCellInput body, CancellationToken ct)
    {
        var cell = await _svc.SetCellAsync(userId, skillCode, body, ct);
        return cell is null ? NoContent() : Ok(cell);
    }
}
