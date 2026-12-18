using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;

namespace XFlow.Crm.Api.Controllers.Automation;

public sealed class TestRunRequest
{
    public string? EntityType { get; set; }
    public long? EntityId { get; set; }
}

[ApiController]
[Route("api/v1/workflows")]
public sealed class WorkflowsController : ControllerBase
{
    private readonly WorkflowAdminService _svc;
    private readonly IWorkflowEngine _engine;
    public WorkflowsController(WorkflowAdminService svc, IWorkflowEngine engine) { _svc = svc; _engine = engine; }

    [HttpGet, HasPermission(Permissions.AutomationView)]
    public Task<PagedResult<WorkflowListItem>> List([FromQuery] PageRequest page, [FromQuery] string? status, [FromQuery] string? triggerEvent, CancellationToken ct) =>
        _svc.ListAsync(page, status, triggerEvent, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.AutomationView)]
    public Task<WorkflowDetail> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpGet("{id:long}/versions"), HasPermission(Permissions.AutomationView)]
    public Task<IReadOnlyList<WorkflowVersionItem>> Versions(long id, CancellationToken ct) => _svc.VersionsAsync(id, ct);

    [HttpPost, HasPermission(Permissions.AutomationManage)]
    public async Task<ActionResult<WorkflowDetail>> Create([FromBody] WorkflowInput input, CancellationToken ct)
    {
        var w = await _svc.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id = w.Id }, w);
    }

    /// <summary>Saves a new version. Editing an ACTIVE workflow without automation.approve sends it back to DRAFT.</summary>
    [HttpPut("{id:long}"), HasPermission(Permissions.AutomationManage)]
    public Task<WorkflowDetail> Update(long id, [FromBody] WorkflowInput input, CancellationToken ct) => _svc.UpdateAsync(id, input, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.AutomationManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _svc.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:long}/activate"), HasPermission(Permissions.AutomationApprove)]
    public Task<WorkflowDetail> Activate(long id, CancellationToken ct) => _svc.SetStatusAsync(id, "ACTIVE", ct);

    [HttpPost("{id:long}/pause"), HasPermission(Permissions.AutomationManage)]
    public Task<WorkflowDetail> Pause(long id, CancellationToken ct) => _svc.SetStatusAsync(id, "PAUSED", ct);

    /// <summary>Runs the current definition against a real entity in test mode: no messages sent, no tasks/updates, delays skipped.</summary>
    [HttpPost("{id:long}/test-run"), HasPermission(Permissions.AutomationManage)]
    public async Task<ExecutionDetail> TestRun(long id, [FromBody] TestRunRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.EntityType) || req.EntityId is null)
            throw new ValidationException("entityType and entityId are required");
        var execId = await _engine.TestRunAsync(id, req.EntityType.Trim().ToUpperInvariant(), req.EntityId.Value, ct);
        return await _svc.GetExecutionAsync(execId, ct);
    }
}

[ApiController]
[Route("api/v1/workflow-executions")]
public sealed class WorkflowExecutionsController : ControllerBase
{
    private readonly WorkflowAdminService _svc;
    private readonly IWorkflowEngine _engine;
    public WorkflowExecutionsController(WorkflowAdminService svc, IWorkflowEngine engine) { _svc = svc; _engine = engine; }

    [HttpGet, HasPermission(Permissions.AutomationView)]
    public Task<PagedResult<ExecutionListItem>> List([FromQuery] PageRequest page, [FromQuery] long? workflowId, [FromQuery] string? status,
        [FromQuery] string? entityType, [FromQuery] long? entityId, [FromQuery] bool? isTestRun, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? triggerEvent, [FromQuery] long? rerunOf, [FromQuery] string? origin, CancellationToken ct) =>
        _svc.ListExecutionsAsync(page, new ExecutionQuery(workflowId, status, entityType, entityId, isTestRun, from, to, triggerEvent, rerunOf, origin), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.AutomationView)]
    public Task<ExecutionDetail> Get(long id, CancellationToken ct) => _svc.GetExecutionAsync(id, ct);

    [HttpPost("{id:long}/cancel"), HasPermission(Permissions.AutomationManage)]
    public async Task<ExecutionDetail> Cancel(long id, CancellationToken ct)
    {
        await _engine.CancelAsync(id, ct);
        return await _svc.GetExecutionAsync(id, ct);
    }
}

[ApiController]
[Route("api/v1/automation")]
public sealed class AutomationMetaController : ControllerBase
{
    /// <summary>Metadata for the visual workflow builder.</summary>
    [HttpGet("meta"), HasPermission(Permissions.AutomationView)]
    public object Meta() => new
    {
        triggerEvents = AutomationCatalog.TriggerEvents,
        nodeTypes = AutomationCatalog.NodeTypes,
        conditionOps = ConditionEvaluator.Ops,
        updateFieldWhitelist = AutomationCatalog.UpdateFieldWhitelist,
        channels = Channels.Sendable,
        purposes = MessagePurposes.All,
        entityTypes = EntityTypes.All,
        limits = new
        {
            maxNodes = WorkflowValidator.MaxNodes, maxSteps = AutomationCatalog.MaxStepsPerExecution,
            maxCausationDepth = AutomationCatalog.MaxCausationDepth, maxDelayDays = AutomationCatalog.MaxDelayDays
        }
    };
}
