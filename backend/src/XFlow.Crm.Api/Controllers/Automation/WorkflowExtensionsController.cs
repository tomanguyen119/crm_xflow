using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Automation;

namespace XFlow.Crm.Api.Controllers.Automation;

/// <summary>Workflow version history / rollback and manual re-run of failed executions.</summary>
[ApiController]
public sealed class WorkflowExtensionsController : ControllerBase
{
    private readonly WorkflowAdminService _svc;
    public WorkflowExtensionsController(WorkflowAdminService svc) => _svc = svc;

    [HttpGet("api/v1/workflows/{id:long}/versions/{versionNo:int}"), HasPermission(Permissions.AutomationView)]
    public Task<WorkflowVersionItem> Version(long id, int versionNo, CancellationToken ct) => _svc.GetVersionAsync(id, versionNo, ct);

    /// <summary>Publishes a copy of an old version as a new version (status ACTIVE). Needs automation.approve.</summary>
    [HttpPost("api/v1/workflows/{id:long}/versions/{versionNo:int}/rollback"), HasPermission(Permissions.AutomationApprove)]
    public Task<WorkflowDetail> Rollback(long id, int versionNo, [FromBody] RollbackRequest? req, CancellationToken ct) =>
        _svc.RollbackAsync(id, versionNo, req?.RowVersion, ct);

    /// <summary>Re-runs a FAILED execution as a new execution linked to it and runs it now.</summary>
    [HttpPost("api/v1/workflow-executions/{id:long}/rerun"), HasPermission(Permissions.AutomationManage)]
    public Task<ExecutionDetail> Rerun(long id, [FromBody] RerunRequest? req, CancellationToken ct) => _svc.RerunAsync(id, req?.Reason, ct);

    /// <summary>Queues re-runs of up to 100 FAILED executions; returns one result per execution (new id or refusal code).</summary>
    [HttpPost("api/v1/workflow-executions/rerun"), HasPermission(Permissions.AutomationManage)]
    public Task<IReadOnlyList<RerunResult>> BulkRerun([FromBody] BulkRerunRequest req, CancellationToken ct) => _svc.BulkRerunAsync(req, ct);
}
