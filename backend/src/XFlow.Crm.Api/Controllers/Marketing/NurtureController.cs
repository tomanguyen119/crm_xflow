using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Api.Controllers.Marketing;

/// <summary>Nurture (drip) sequences: definition, lifecycle, statistics and enrollments.</summary>
[ApiController]
[Route("api/v1/marketing/nurture-sequences")]
public sealed class NurtureSequencesController : ControllerBase
{
    private readonly NurtureService _svc;
    public NurtureSequencesController(NurtureService svc) => _svc = svc;

    [HttpGet, HasPermission(LeadNurturePermissions.NurtureView)]
    public Task<PagedResult<NurtureSequenceListItem>> List([FromQuery] PageRequest page, [FromQuery] string? status, CancellationToken ct) =>
        _svc.ListAsync(page, status, ct);

    [HttpGet("{id:long}"), HasPermission(LeadNurturePermissions.NurtureView)]
    public Task<NurtureSequenceDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(LeadNurturePermissions.NurtureManage)]
    public async Task<IActionResult> Create([FromBody] NurtureSequenceInput input, CancellationToken ct)
    {
        var id = await _svc.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id }, await _svc.GetAsync(id, ct));
    }

    [HttpPut("{id:long}"), HasPermission(LeadNurturePermissions.NurtureManage)]
    public async Task<NurtureSequenceDto> Update(long id, [FromBody] NurtureSequenceInput input, CancellationToken ct)
    { await _svc.UpdateAsync(id, input, ct); return await _svc.GetAsync(id, ct); }

    [HttpDelete("{id:long}"), HasPermission(LeadNurturePermissions.NurtureManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:long}/activate"), HasPermission(LeadNurturePermissions.NurtureManage)]
    public async Task<NurtureSequenceDto> Activate(long id, CancellationToken ct) { await _svc.ActivateAsync(id, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/pause"), HasPermission(LeadNurturePermissions.NurtureManage)]
    public async Task<NurtureSequenceDto> Pause(long id, CancellationToken ct) { await _svc.PauseAsync(id, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/archive"), HasPermission(LeadNurturePermissions.NurtureManage)]
    public async Task<NurtureSequenceDto> Archive(long id, [FromBody] NurtureNoteInput? input, CancellationToken ct)
    { await _svc.ArchiveAsync(id, input?.Note, ct); return await _svc.GetAsync(id, ct); }

    [HttpGet("{id:long}/stats"), HasPermission(LeadNurturePermissions.NurtureView)]
    public Task<NurtureStats> Stats(long id, CancellationToken ct) => _svc.StatsAsync(id, ct);

    [HttpGet("{id:long}/enrollments"), HasPermission(LeadNurturePermissions.NurtureView)]
    public Task<PagedResult<NurtureEnrollmentDto>> Enrollments(long id, [FromQuery] PageRequest page, [FromQuery] string? status, CancellationToken ct) =>
        _svc.EnrollmentsAsync(id, page, status, ct);

    /// <summary>Enrolls selected leads (each in the caller's data scope) or a LEAD segment (needs nurture.manage).</summary>
    [HttpPost("{id:long}/enroll"), HasPermission(LeadNurturePermissions.NurtureEnroll)]
    public Task<NurtureEnrollResult> Enroll(long id, [FromBody] NurtureEnrollInput input, CancellationToken ct) => _svc.EnrollAsync(id, input, ct);
}

/// <summary>One enrollment: timeline, manual exit, reply.</summary>
[ApiController]
[Route("api/v1/marketing/nurture-enrollments")]
public sealed class NurtureEnrollmentsController : ControllerBase
{
    private readonly NurtureService _svc;
    public NurtureEnrollmentsController(NurtureService svc) => _svc = svc;

    [HttpGet("{id:long}"), HasPermission(LeadNurturePermissions.NurtureView)]
    public Task<NurtureTimelineDto> Timeline(long id, CancellationToken ct) => _svc.TimelineAsync(id, ct);

    [HttpPost("{id:long}/exit"), HasPermission(LeadNurturePermissions.NurtureEnroll)]
    public Task<NurtureEnrollmentDto> Exit(long id, [FromBody] NurtureNoteInput? input, CancellationToken ct) => _svc.ExitAsync(id, input?.Note, ct);

    [HttpPost("{id:long}/replied"), HasPermission(LeadNurturePermissions.NurtureEnroll)]
    public Task<NurtureEnrollmentDto> Replied(long id, [FromBody] NurtureNoteInput? input, CancellationToken ct) => _svc.MarkRepliedAsync(id, input?.Note, ct);
}

/// <summary>Nurture enrollments of one lead (lead detail panel).</summary>
[ApiController]
[Route("api/v1/leads/{leadId:long}/nurture")]
public sealed class LeadNurtureController : ControllerBase
{
    private readonly NurtureService _svc;
    public LeadNurtureController(NurtureService svc) => _svc = svc;

    [HttpGet, HasPermission(LeadNurturePermissions.NurtureView)]
    public Task<IReadOnlyList<NurtureEnrollmentDto>> List(long leadId, CancellationToken ct) => _svc.LeadEnrollmentsAsync(leadId, ct);
}

/// <summary>Public nurture e-mail tracking: open pixel and click redirect (HMAC-signed tokens, no authentication).</summary>
[ApiController]
[Route("api/public/nurture")]
[AllowAnonymous]
public sealed class NurtureTrackingController : ControllerBase
{
    private static readonly byte[] Pixel = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
    private readonly NurtureTrackingService _svc;
    public NurtureTrackingController(NurtureTrackingService svc) => _svc = svc;

    [HttpGet("c/{token}")]
    public async Task<IActionResult> Click(string token, CancellationToken ct)
    {
        var target = await _svc.RecordClickAsync(token, ct);
        Response.Headers.CacheControl = "no-store";
        return target is null ? NotFound() : Redirect(target);
    }

    [HttpGet("o/{token}")]
    public async Task<IActionResult> Open(string token, CancellationToken ct)
    {
        await _svc.RecordOpenAsync(token, ct);
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        return File(Pixel, "image/gif");
    }
}
