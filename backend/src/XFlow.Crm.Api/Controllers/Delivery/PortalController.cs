using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>
/// Customer portal API. Every call is limited to the portal user's own company (enforced in the services), internal comments,
/// internal notes and hidden tasks are never returned. Staff accounts are refused (they use the regular endpoints).
/// File upload for project data / ticket evidence / comment attachments goes through POST /api/v1/files (entityType PROJECT, TICKET,
/// PROJECT_COMMENT or TICKET_COMMENT) and is virus-scanned.
/// </summary>
[ApiController]
[Route("api/v1/portal")]
public sealed class PortalController : ControllerBase
{
    private readonly PortalService _portal;
    private readonly ProjectService _projects;
    private readonly SupportService _support;
    public PortalController(PortalService portal, ProjectService projects, SupportService support) { _portal = portal; _projects = projects; _support = support; }

    [HttpGet("dashboard"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<PortalDashboard> Dashboard(CancellationToken ct) => _portal.GetDashboardAsync(ct);

    // ---- projects
    [HttpGet("projects"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<Core.Common.PagedResult<ProjectListItem>> Projects([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    { _portal.RequireCustomer(); return _projects.ListAsync(new ProjectListQuery(page, pageSize), ct); }

    [HttpGet("projects/{id:long}"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<object> Project(long id, CancellationToken ct) { _portal.RequireCustomer(); return _projects.GetAsync(id, ct); }

    [HttpGet("projects/{id:long}/gantt"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<GanttData> Gantt(long id, CancellationToken ct) { _portal.RequireCustomer(); return _projects.GetGanttAsync(id, ct); }

    [HttpGet("projects/{id:long}/comments"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IEnumerable<dynamic>> Comments(long id, [FromQuery] long? taskId, CancellationToken ct)
    { _portal.RequireCustomer(); return _projects.ListCommentsAsync(id, taskId, ct); }

    public sealed record PortalCommentBody(string Body, long? TaskId, long? ParentId, long[]? MentionUserIds = null);

    /// <summary>People the customer can @mention: the project team shown on the portal.</summary>
    [HttpGet("projects/{id:long}/mentionable"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IReadOnlyList<MentionableUser>> Mentionable(long id, CancellationToken ct) { _portal.RequireCustomer(); return _projects.ListMentionableAsync(id, ct); }

    [HttpPost("projects/{id:long}/comments"), HasPermission(ProjectPermissions.PortalAccess)]
    public async Task<IActionResult> AddComment(long id, [FromBody] PortalCommentBody body, CancellationToken ct)
    {
        _portal.RequireCustomer();
        return Ok(new { id = await _projects.AddCommentAsync(id, new CommentRequest(body.Body, body.TaskId, body.ParentId, false, body.MentionUserIds), ct) });
    }

    [HttpGet("projects/{id:long}/data-submissions"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IEnumerable<dynamic>> DataSubmissions(long id, CancellationToken ct) { _portal.RequireCustomer(); return _projects.ListDataSubmissionsAsync(id, ct); }

    [HttpPost("projects/{id:long}/data-submissions"), HasPermission(ProjectPermissions.PortalAccess)]
    public async Task<IActionResult> SubmitData(long id, [FromBody] ProjectsController.SubmitDataBody body, CancellationToken ct)
    {
        _portal.RequireCustomer();
        return Ok(new { id = await _projects.SubmitDataAsync(id, body.FileId, body.Category, body.Title, body.Note, ct) });
    }

    /// <summary>Versions and action history of a submission (internal notes are never returned).</summary>
    [HttpGet("projects/{id:long}/data-submissions/{submissionId:long}/history"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<object> DataSubmissionHistory(long id, long submissionId, CancellationToken ct)
    { _portal.RequireCustomer(); return _projects.GetDataSubmissionHistoryAsync(id, submissionId, ct); }

    /// <summary>Sends a corrected file as a new version of a submission that needs correction.</summary>
    [HttpPost("projects/{id:long}/data-submissions/{submissionId:long}/resubmit"), HasPermission(ProjectPermissions.PortalAccess)]
    public async Task<IActionResult> ResubmitData(long id, long submissionId, [FromBody] DataResubmitRequest body, CancellationToken ct)
    {
        _portal.RequireCustomer();
        return Ok(new { id = await _projects.ResubmitDataAsync(id, submissionId, body, ct) });
    }

    /// <summary>Approve / reject a pending approval (requires portal.approve). IP, time and content hash are recorded.</summary>
    [HttpPost("projects/{id:long}/approvals/{approvalId:long}/respond"), HasPermission(ProjectPermissions.PortalApprove)]
    public async Task<IActionResult> RespondApproval(long id, long approvalId, [FromBody] ApprovalResponse body, CancellationToken ct)
    { _portal.RequireCustomer(); await _projects.RespondApprovalAsync(id, approvalId, body, ct); return NoContent(); }

    // ---- tickets
    [HttpGet("tickets"), HasPermission(ProjectPermissions.PortalTickets)]
    public Task<Core.Common.PagedResult<dynamic>> Tickets([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? status = null,
        [FromQuery] bool? openOnly = null, CancellationToken ct = default)
    { _portal.RequireCustomer(); return _support.ListAsync(new TicketListQuery(page, pageSize, null, status, OpenOnly: openOnly), ct); }

    [HttpGet("tickets/{id:long}"), HasPermission(ProjectPermissions.PortalTickets)]
    public Task<object> Ticket(long id, CancellationToken ct) { _portal.RequireCustomer(); return _support.GetAsync(id, ct); }

    public sealed record PortalTicketBody(long? ContractId, long? ProjectId, long? ProductId, string? SoftwareVersion, string TicketType, string Title,
        string Description, string? Impact);

    [HttpPost("tickets"), HasPermission(ProjectPermissions.PortalTickets)]
    public async Task<IActionResult> CreateTicket([FromBody] PortalTicketBody body, CancellationToken ct)
    {
        _portal.RequireCustomer();
        var id = await _support.CreateAsync(new CreateTicketRequest(null, body.ContractId, body.ProjectId, body.ProductId, body.SoftwareVersion,
            body.TicketType, body.Title, body.Description, body.Impact, null, null), ct);
        return CreatedAtAction(nameof(Ticket), new { id }, await _support.GetAsync(id, ct));
    }

    public sealed record PortalTicketCommentBody(string Body, long[]? MentionUserIds = null);

    /// <summary>Support staff the customer can @mention on the ticket (assignee and staff who replied publicly).</summary>
    [HttpGet("tickets/{id:long}/mentionable"), HasPermission(ProjectPermissions.PortalTickets)]
    public Task<IReadOnlyList<MentionableUser>> TicketMentionable(long id, CancellationToken ct) { _portal.RequireCustomer(); return _support.ListMentionableAsync(id, ct); }

    [HttpPost("tickets/{id:long}/comments"), HasPermission(ProjectPermissions.PortalTickets)]
    public async Task<IActionResult> TicketComment(long id, [FromBody] PortalTicketCommentBody body, CancellationToken ct)
    { _portal.RequireCustomer(); return Ok(new { id = await _support.AddCommentAsync(id, new TicketCommentRequest(body.Body, false, body.MentionUserIds), ct) }); }

    public sealed record ConfirmBody(bool Resolved, string? Note);

    /// <summary>Customer confirms the fix (closes) or says it is not fixed (reopens).</summary>
    [HttpPost("tickets/{id:long}/confirm"), HasPermission(ProjectPermissions.PortalTickets)]
    public async Task<IActionResult> Confirm(long id, [FromBody] ConfirmBody body, CancellationToken ct)
    { _portal.RequireCustomer(); await _support.CustomerConfirmAsync(id, body.Resolved, body.Note, ct); return NoContent(); }

    [HttpPost("tickets/{id:long}/rating"), HasPermission(ProjectPermissions.PortalTickets)]
    public async Task<IActionResult> Rate(long id, [FromBody] SatisfactionRequest body, CancellationToken ct)
    { _portal.RequireCustomer(); await _support.RateAsync(id, body, ct); return NoContent(); }

    // ---- knowledge base (public + published articles only)
    [HttpGet("kb"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IEnumerable<dynamic>> Kb([FromQuery] string? q, [FromQuery] string? productLine, CancellationToken ct)
    { _portal.RequireCustomer(); return _support.SearchArticlesAsync(q, productLine, ct); }

    [HttpGet("kb/{id:long}"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<dynamic> KbArticle(long id, CancellationToken ct) { _portal.RequireCustomer(); return _support.GetArticleAsync(id, ct); }
}
