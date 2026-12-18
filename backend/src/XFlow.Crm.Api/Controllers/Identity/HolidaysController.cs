using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

/// <summary>
/// Public holidays used by the SLA business-hours clock and the project working-day calendar. Any signed-in user may read the
/// list (planning screens shade the days); only settings.manage may change it.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/settings/holidays")]
public sealed class HolidaysController : ControllerBase
{
    private readonly HolidayService _holidays;
    public HolidaysController(HolidayService holidays) => _holidays = holidays;

    [HttpGet]
    public Task<IReadOnlyList<HolidayDto>> List([FromQuery] int? year, CancellationToken ct) => _holidays.ListAsync(year, ct);

    [HttpGet("{id:long}")]
    public Task<HolidayDto> Get(long id, CancellationToken ct) => _holidays.GetAsync(id, ct);

    [HttpPost, HasPermission(Permissions.SettingsManage)]
    public async Task<ActionResult<HolidayDto>> Create([FromBody] HolidayRequest req, CancellationToken ct)
    {
        var dto = await _holidays.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.SettingsManage)]
    public Task<HolidayDto> Update(long id, [FromBody] HolidayRequest req, CancellationToken ct) => _holidays.UpdateAsync(id, req, ct);

    /// <summary>200 with the deleted holiday and ticketsRecalculated (open SLA deadlines pulled back).</summary>
    [HttpDelete("{id:long}"), HasPermission(Permissions.SettingsManage)]
    public Task<HolidayDto> Delete(long id, CancellationToken ct) => _holidays.DeleteAsync(id, ct);
}
