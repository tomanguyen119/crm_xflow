using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>Deployment projects (staff side): WBS, Gantt, members, approvals, data submissions.</summary>
[ApiController]
[Route("api/v1/projects")]
public sealed class ProjectsController : ControllerBase
{
    private readonly ProjectService _svc;
    public ProjectsController(ProjectService svc) => _svc = svc;

    [HttpGet, HasPermission(ProjectPermissions.View)]
    public Task<PagedResult<ProjectListItem>> List([FromQuery] ProjectListQuery q, CancellationToken ct) => _svc.ListAsync(q, ct);

    [HttpGet("{id:long}"), HasPermission(ProjectPermissions.View)]
    public Task<object> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> Create([FromBody] CreateProjectRequest body, CancellationToken ct)
    {
        var id = await _svc.CreateAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id }, await _svc.GetAsync(id, ct));
    }

    /// <summary>
    /// Creates (or returns) the deployment project of a contract. Idempotent. Same readiness rule as contract.deployment_ready:
    /// the contract is SIGNED/IN_PROGRESS and its deployment-trigger installment is paid, otherwise 422 deployment_not_ready.
    /// </summary>
    [HttpPost("from-contract/{contractId:long}"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> FromContract(long contractId, CancellationToken ct)
    {
        var id = await _svc.CreateFromContractAsync(contractId, ct, throwWhenNotReady: true);
        return Ok(await _svc.GetAsync(id!.Value, ct));
    }

    [HttpPut("{id:long}"), HasPermission(ProjectPermissions.Manage)]
    public async Task<object> Update(long id, [FromBody] UpdateProjectRequest body, CancellationToken ct)
    { await _svc.UpdateAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/status"), HasPermission(ProjectPermissions.Manage)]
    public async Task<object> Status(long id, [FromBody] ProjectStatusRequest body, CancellationToken ct)
    { await _svc.ChangeStatusAsync(id, body, ct); return await _svc.GetAsync(id, ct); }

    [HttpPost("{id:long}/baseline"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> Baseline(long id, CancellationToken ct) { await _svc.SetBaselineAsync(id, ct); return NoContent(); }

    [HttpPost("{id:long}/members"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> AddMember(long id, [FromBody] MemberRequest body, CancellationToken ct) { await _svc.AddMemberAsync(id, body, ct); return NoContent(); }

    [HttpDelete("{id:long}/members/{userId:long}"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> RemoveMember(long id, long userId, CancellationToken ct) { await _svc.RemoveMemberAsync(id, userId, ct); return NoContent(); }

    // ---- tasks
    [HttpGet("{id:long}/tasks"), HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<ProjectTaskDto>> Tasks(long id, CancellationToken ct) => _svc.ListTasksAsync(id, ct);

    [HttpPost("{id:long}/tasks"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> CreateTask(long id, [FromBody] UpsertTaskRequest body, CancellationToken ct)
    {
        var taskId = await _svc.CreateTaskAsync(id, body, ct);
        return Created($"/api/v1/projects/{id}/tasks/{taskId}", new { id = taskId });
    }

    [HttpPut("{id:long}/tasks/{taskId:long}"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> UpdateTask(long id, long taskId, [FromBody] UpsertTaskRequest body, CancellationToken ct)
    { await _svc.UpdateTaskAsync(id, taskId, body, ct); return NoContent(); }

    [HttpDelete("{id:long}/tasks/{taskId:long}"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> DeleteTask(long id, long taskId, CancellationToken ct) { await _svc.DeleteTaskAsync(id, taskId, ct); return NoContent(); }

    /// <summary>Assignees update status / progress / checklist (projects.tasks.update).</summary>
    [HttpPost("{id:long}/tasks/{taskId:long}/progress"), HasPermission(ProjectPermissions.TasksUpdate)]
    public async Task<IActionResult> Progress(long id, long taskId, [FromBody] TaskProgressRequest body, CancellationToken ct)
    { await _svc.UpdateTaskProgressAsync(id, taskId, body, ct); return NoContent(); }

    [HttpPost("{id:long}/dependencies"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> AddDependency(long id, [FromBody] DependencyRequest body, CancellationToken ct)
    { await _svc.AddDependencyAsync(id, body, ct); return NoContent(); }

    [HttpDelete("{id:long}/dependencies/{predecessorId:long}/{successorId:long}"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> RemoveDependency(long id, long predecessorId, long successorId, CancellationToken ct)
    { await _svc.RemoveDependencyAsync(id, predecessorId, successorId, ct); return NoContent(); }

    [HttpGet("{id:long}/gantt"), HasPermission(ProjectPermissions.View)]
    public Task<GanttData> Gantt(long id, CancellationToken ct) => _svc.GetGanttAsync(id, ct);

    // ---- collaboration
    [HttpGet("{id:long}/comments"), HasPermission(ProjectPermissions.View)]
    public Task<IEnumerable<dynamic>> Comments(long id, [FromQuery] long? taskId, CancellationToken ct) => _svc.ListCommentsAsync(id, taskId, ct);

    /// <summary>Project members (and PM) who can be @mentioned in the discussion.</summary>
    [HttpGet("{id:long}/mentionable"), HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<MentionableUser>> Mentionable(long id, CancellationToken ct) => _svc.ListMentionableAsync(id, ct);

    [HttpPost("{id:long}/comments"), HasPermission(ProjectPermissions.View)]
    public async Task<IActionResult> AddComment(long id, [FromBody] CommentRequest body, CancellationToken ct)
        => Ok(new { id = await _svc.AddCommentAsync(id, body, ct) });

    [HttpPost("{id:long}/approvals"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> RequestApproval(long id, [FromBody] ApprovalRequest body, CancellationToken ct)
        => Ok(new { id = await _svc.RequestApprovalAsync(id, body, ct) });

    [HttpPost("{id:long}/approvals/{approvalId:long}/cancel"), HasPermission(ProjectPermissions.Manage)]
    public async Task<IActionResult> CancelApproval(long id, long approvalId, CancellationToken ct)
    { await _svc.CancelApprovalAsync(id, approvalId, ct); return NoContent(); }

    [HttpGet("{id:long}/data-submissions"), HasPermission(ProjectPermissions.View)]
    public Task<IEnumerable<dynamic>> DataSubmissions(long id, CancellationToken ct) => _svc.ListDataSubmissionsAsync(id, ct);

    /// <summary>All versions and the action history (incl. internal notes) of the submission chain containing <paramref name="submissionId"/>.</summary>
    [HttpGet("{id:long}/data-submissions/{submissionId:long}/history"), HasPermission(ProjectPermissions.View)]
    public Task<object> DataSubmissionHistory(long id, long submissionId, CancellationToken ct) => _svc.GetDataSubmissionHistoryAsync(id, submissionId, ct);

    public sealed record SubmitDataBody(long FileId, string Category, string Title, string? Note);

    [HttpPost("{id:long}/data-submissions"), HasPermission(ProjectPermissions.TasksUpdate)]
    public async Task<IActionResult> SubmitData(long id, [FromBody] SubmitDataBody body, CancellationToken ct)
        => Ok(new { id = await _svc.SubmitDataAsync(id, body.FileId, body.Category, body.Title, body.Note, ct) });

    [HttpPost("{id:long}/data-submissions/{submissionId:long}/review"), HasPermission(ProjectPermissions.TasksUpdate)]
    public async Task<IActionResult> ReviewData(long id, long submissionId, [FromBody] DataReviewRequest body, CancellationToken ct)
    { await _svc.ReviewDataAsync(id, submissionId, body, ct); return NoContent(); }

    // ---- resourcing & templates
    /// <summary>Staff ranked for a skill; with projectId the project's product line is boosted (productLineOnly filters) and members are flagged.</summary>
    [HttpGet("staff-suggestions"), HasPermission(ProjectPermissions.Manage)]
    public Task<IReadOnlyList<StaffSuggestion>> SuggestStaff([FromQuery] string skillCode, [FromQuery] int minLevel = 1, [FromQuery] long? projectId = null,
        [FromQuery] bool productLineOnly = false, CancellationToken ct = default)
        => _svc.SuggestStaffAsync(skillCode, minLevel, projectId, productLineOnly, ct);

    [HttpGet("checklist-templates"), HasPermission(ProjectPermissions.View)]
    public Task<IEnumerable<dynamic>> Templates([FromQuery] bool activeOnly = false, CancellationToken ct = default) => _svc.ListTemplatesAsync(activeOnly, ct);

    /// <summary>Creates a checklist template (code unique: 422 checklist_template_code_exists). Edit with PUT, deactivate with DELETE.</summary>
    [HttpPost("checklist-templates"), HasPermission(ProjectPermissions.TemplatesManage)]
    public async Task<IActionResult> SaveTemplate([FromBody] ProjectService.TemplateInput body, CancellationToken ct)
        => Ok(new { id = await _svc.CreateTemplateAsync(body, ct) });
}
