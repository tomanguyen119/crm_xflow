using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Crm;

namespace XFlow.Crm.Api.Controllers.Crm;

[ApiController]
[Route("api/v1/activities")]
public sealed class ActivitiesController : ControllerBase
{
    private readonly ActivityService _activities;
    private readonly ICurrentUser _user;
    public ActivitiesController(ActivityService activities, ICurrentUser user) { _activities = activities; _user = user; }

    /// <summary>from/to (UTC, [from, to), max 120 days) filter ActivityAt; mine=true keeps the caller's own activities (calendar).</summary>
    [HttpGet, HasPermission(Permissions.ActivitiesManage)]
    public Task<PagedResult<ActivityDto>> List([FromQuery] string? entityType, [FromQuery] long? entityId, [FromQuery] long? customerId,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] bool? mine, [FromQuery] string? status, [FromQuery] string? activityType,
        [FromQuery] PageRequest page, CancellationToken ct) =>
        _activities.ListAsync(new ActivityQuery(entityType, entityId, customerId, from, to, mine == true ? _user.UserId ?? -1 : null, status, activityType), page, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.ActivitiesManage)]
    public Task<ActivityDto> Get(long id, CancellationToken ct) => _activities.GetAsync(id, ct);

    [HttpPut("{id:long}"), HasPermission(Permissions.ActivitiesManage)]
    public Task<ActivityDto> Update(long id, [FromBody] ActivityInput input, CancellationToken ct) => _activities.UpdateAsync(id, input, ct);

    [HttpPost("{id:long}/complete"), HasPermission(Permissions.ActivitiesManage)]
    public Task<ActivityDto> Complete(long id, [FromBody] ActivityCompleteInput input, CancellationToken ct) => _activities.CompleteAsync(id, input, ct);

    [HttpPost("{id:long}/cancel"), HasPermission(Permissions.ActivitiesManage)]
    public Task<ActivityDto> Cancel(long id, [FromBody] ActivityCompleteInput input, CancellationToken ct) => _activities.CancelAsync(id, input, ct);

    [HttpPost, HasPermission(Permissions.ActivitiesManage)]
    public async Task<IActionResult> Create([FromBody] ActivityInput input, CancellationToken ct) =>
        StatusCode(201, await _activities.CreateAsync(input, ct));

    [HttpDelete("{id:long}"), HasPermission(Permissions.ActivitiesManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _activities.DeleteAsync(id, ct); return NoContent(); }
}

public sealed record TaskStatusRequest(string Status);

[ApiController]
[Route("api/v1/tasks")]
public sealed class TasksController : ControllerBase
{
    private readonly TaskService _tasks;
    public TasksController(TaskService tasks) => _tasks = tasks;

    /// <summary>assignee=me|{userId}; overdue=true returns open tasks past their due time; dueFrom/dueTo (UTC, [from, to)) filter DueAt.</summary>
    [HttpGet, HasPermission(Permissions.TasksView)]
    public Task<PagedResult<TaskDto>> List([FromQuery] string? assignee, [FromQuery] string? status, [FromQuery] string? entityType,
        [FromQuery] long? entityId, [FromQuery] bool? overdue, [FromQuery] DateTime? dueFrom, [FromQuery] DateTime? dueTo, [FromQuery] PageRequest page,
        CancellationToken ct) =>
        _tasks.ListAsync(new TaskQuery(assignee, status, entityType, entityId, overdue, dueFrom, dueTo), page, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.TasksView)]
    public Task<TaskDto> Get(long id, CancellationToken ct) => _tasks.GetAsync(id, ct);

    [HttpPost, HasPermission(Permissions.TasksManage)]
    public async Task<IActionResult> Create([FromBody] TaskInput input, CancellationToken ct)
    {
        var t = await _tasks.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id = t.Id }, t);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.TasksManage)]
    public Task<TaskDto> Update(long id, [FromBody] TaskInput input, CancellationToken ct) => _tasks.UpdateAsync(id, input, ct);

    [HttpPost("{id:long}/complete"), HasPermission(Permissions.TasksManage)]
    public Task<TaskDto> Complete(long id, CancellationToken ct) => _tasks.CompleteAsync(id, ct);

    [HttpPost("{id:long}/status"), HasPermission(Permissions.TasksManage)]
    public Task<TaskDto> Status(long id, [FromBody] TaskStatusRequest r, CancellationToken ct) => _tasks.SetStatusAsync(id, r.Status, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.TasksManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _tasks.DeleteAsync(id, ct); return NoContent(); }
}
