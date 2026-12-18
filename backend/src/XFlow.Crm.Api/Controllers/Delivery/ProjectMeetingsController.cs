using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>
/// Project meetings and training sessions (staff side). Viewing follows project access (ALL scope, PM or member); creating,
/// changing, completing and cancelling need projects.manage or being the project manager (checked by the service).
/// Minutes files are uploaded through POST /api/v1/files with entityType PROJECT_MEETING.
/// </summary>
[ApiController]
[Route("api/v1/projects/{projectId:long}/meetings")]
public sealed class ProjectMeetingsController : ControllerBase
{
    private readonly ProjectMeetingService _svc;
    public ProjectMeetingsController(ProjectMeetingService svc) => _svc = svc;

    /// <summary>Lists meetings; filters: type (MEETING|TRAINING), status, from/to (Vietnam calendar days of the start time, inclusive).</summary>
    [HttpGet, HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<ProjectMeetingDto>> List(long projectId, [FromQuery] string? type, [FromQuery] string? status, [FromQuery] DateTime? from,
        [FromQuery] DateTime? to, CancellationToken ct) => _svc.ListAsync(projectId, new MeetingListQuery(type, status, from, to), ct);

    [HttpGet("{meetingId:long}"), HasPermission(ProjectPermissions.View)]
    public Task<ProjectMeetingDto> Get(long projectId, long meetingId, CancellationToken ct) => _svc.GetAsync(projectId, meetingId, ct);

    /// <summary>Schedules a meeting / training. Staff attendees are notified; publishes project.meeting_scheduled.</summary>
    [HttpPost, HasPermission(ProjectPermissions.View)]
    public async Task<IActionResult> Create(long projectId, [FromBody] UpsertMeetingRequest body, CancellationToken ct)
    {
        var id = await _svc.CreateAsync(projectId, body, ct);
        return CreatedAtAction(nameof(Get), new { projectId, meetingId = id }, await _svc.GetAsync(projectId, id, ct));
    }

    /// <summary>Changes a scheduled meeting (rowVersion required, 409 when stale). Attendees are told about a new time or place.</summary>
    [HttpPut("{meetingId:long}"), HasPermission(ProjectPermissions.View)]
    public async Task<ProjectMeetingDto> Update(long projectId, long meetingId, [FromBody] UpsertMeetingRequest body, CancellationToken ct)
    { await _svc.UpdateAsync(projectId, meetingId, body, ct); return await _svc.GetAsync(projectId, meetingId, ct); }

    /// <summary>Marks the meeting DONE with its minutes (training: content and attendance). Publishes project.meeting_completed.</summary>
    [HttpPost("{meetingId:long}/complete"), HasPermission(ProjectPermissions.View)]
    public async Task<ProjectMeetingDto> Complete(long projectId, long meetingId, [FromBody] CompleteMeetingRequest body, CancellationToken ct)
    { await _svc.CompleteAsync(projectId, meetingId, body, ct); return await _svc.GetAsync(projectId, meetingId, ct); }

    [HttpPost("{meetingId:long}/cancel"), HasPermission(ProjectPermissions.View)]
    public async Task<ProjectMeetingDto> Cancel(long projectId, long meetingId, [FromBody] CancelMeetingRequest body, CancellationToken ct)
    { await _svc.CancelAsync(projectId, meetingId, body, ct); return await _svc.GetAsync(projectId, meetingId, ct); }
}

/// <summary>Customer portal: meeting and training schedule and minutes of the portal user's own projects (customer-visible only).</summary>
[ApiController]
[Route("api/v1/portal")]
public sealed class PortalMeetingsController : ControllerBase
{
    private readonly ProjectMeetingService _svc;
    public PortalMeetingsController(ProjectMeetingService svc) => _svc = svc;

    [HttpGet("projects/{projectId:long}/meetings"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IReadOnlyList<PortalMeetingDto>> List(long projectId, CancellationToken ct) => _svc.ListForPortalAsync(projectId, ct);

    /// <summary>Upcoming scheduled meetings and trainings across the company's projects (portal home page).</summary>
    [HttpGet("meetings/upcoming"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IReadOnlyList<PortalMeetingDto>> Upcoming([FromQuery] int take = 10, CancellationToken ct = default) => _svc.UpcomingForPortalAsync(take, ct);
}

/// <summary>Customer Success: training history of a customer (completed training sessions across its projects).</summary>
[ApiController]
[Route("api/v1/customers")]
public sealed class CustomerTrainingsController : ControllerBase
{
    private readonly ProjectMeetingService _svc;
    public CustomerTrainingsController(ProjectMeetingService svc) => _svc = svc;

    [HttpGet("{customerId:long}/trainings"), HasPermission(Permissions.CustomersView)]
    public Task<IReadOnlyList<CustomerTrainingDto>> Trainings(long customerId, CancellationToken ct) => _svc.TrainingHistoryAsync(customerId, ct);
}
