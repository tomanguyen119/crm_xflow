using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Automation;

public static class ExecutionStatuses
{
    public const string Running = "RUNNING", Waiting = "WAITING", Completed = "COMPLETED", Failed = "FAILED", Cancelled = "CANCELLED";
}

public interface IWorkflowEngine
{
    /// <summary>Starts one execution per ACTIVE workflow triggered by the event (idempotent per workflow+event).</summary>
    Task<IReadOnlyList<long>> StartForEventAsync(DomainEventEnvelope evt, CancellationToken ct = default);
    /// <summary>Resumes WAITING executions whose ResumeAt has passed and RUNNING executions whose lease expired.</summary>
    Task<int> ResumeDueAsync(DateTime now, int batchSize = 50, CancellationToken ct = default);
    /// <summary>Runs the workflow's current definition against an entity without side effects. Returns the execution id.</summary>
    Task<long> TestRunAsync(long workflowId, string entityType, long entityId, CancellationToken ct = default);
    Task CancelAsync(long executionId, CancellationToken ct = default);
    /// <summary>Claims one WAITING execution that is due (e.g. a queued manual re-run) and runs it now. Returns false when it is not due/claimable.</summary>
    Task<bool> RunQueuedAsync(long executionId, CancellationToken ct = default);
}

/// <summary>Persisted execution state (wf.WorkflowExecutions.ContextJson). Entity data is reloaded on every run.</summary>
public sealed class ExecutionState
{
    public DomainEventEnvelope? Event { get; set; }
    public Dictionary<string, object?> Vars { get; set; } = new();
    public Dictionary<string, int> Retries { get; set; } = new();
}

internal sealed record NodeOutcome(string LogStatus, string? Message, string? Next, DateTime? WaitUntil = null, bool Fail = false,
    bool Complete = false, bool StayOnNode = false, Func<SqlConnection, SqlTransaction, CancellationToken, Task<string?>>? Effect = null);

internal sealed record ExecRow(long Id, long WorkflowId, int VersionNo, long? DomainEventId, string EntityType, long EntityId, string Status,
    string? CurrentNodeId, int StepCount, bool IsTestRun, string? ContextJson);

public sealed class WorkflowEngine : IWorkflowEngine
{
    public const string WebhookHttpClient = "automation-webhook";
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = JsonDefaults.Options;

    private readonly IDbConnectionFactory _db;
    private readonly EntityContextLoader _loader;
    private readonly IMessageDispatcher _messages;
    private readonly IEventPublisher _events;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly IServiceProvider _sp;
    private readonly IProviderSettingsStore _settings;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<WorkflowEngine> _log;

    public WorkflowEngine(IDbConnectionFactory db, EntityContextLoader loader, IMessageDispatcher messages, IEventPublisher events, IAuditWriter audit,
        IClock clock, IServiceProvider sp, IProviderSettingsStore settings, IHttpClientFactory http, ILogger<WorkflowEngine> log)
    {
        _db = db; _loader = loader; _messages = messages; _events = events; _audit = audit; _clock = clock; _sp = sp; _settings = settings;
        _http = http; _log = log;
    }

    // =============================================================================================
    // Start / resume / test / cancel
    // =============================================================================================
    public async Task<IReadOnlyList<long>> StartForEventAsync(DomainEventEnvelope evt, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var workflows = (await conn.QueryAsync<(long Id, int VersionNo, int MaxRunsPerEntityPerDay, string? TriggerConfigJson)>(new CommandDefinition(
            "SELECT Id, VersionNo, MaxRunsPerEntityPerDay, TriggerConfigJson FROM wf.Workflows WHERE TriggerEvent=@t AND Status='ACTIVE' AND IsDeleted=0 ORDER BY Id",
            new { t = evt.EventType }, cancellationToken: ct)))
            // scheduler triggers address one workflow (schedule.fired) or one setting (customer.inactive: inactiveDays)
            .Where(w => TriggerConfig.Matches(evt.EventType, w.TriggerConfigJson, w.Id, evt)).ToList();
        var started = new List<long>();
        // campaign events are limited per recipient (lead / contact), every other event per entity
        var limitKey = WorkflowRunLimitKey.For(evt.EntityType, evt.EntityId, evt.PayloadJson);
        foreach (var wf in workflows)
        {
            var now = _clock.UtcNow;
            string status = ExecutionStatuses.Running;
            string? error = null;
            long execId;
            await using (var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct))
            {
                await conn.ExecuteAsync(new CommandDefinition("EXEC sp_getapplock @Resource=@r, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000",
                    new { r = $"wfrun:{wf.Id}:{limitKey}" }, tx, cancellationToken: ct));
                var exists = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT Id FROM wf.WorkflowExecutions WHERE WorkflowId=@wf AND DomainEventId=@ev", new { wf = wf.Id, ev = evt.Id }, tx, cancellationToken: ct));
                if (exists is not null) { await tx.RollbackAsync(ct); continue; }

                if (evt.CausationDepth >= AutomationCatalog.MaxCausationDepth)
                {
                    status = ExecutionStatuses.Cancelled;
                    error = $"Skipped: causation depth {evt.CausationDepth} reached the limit of {AutomationCatalog.MaxCausationDepth} (infinite loop protection)";
                }
                else
                {
                    var runs = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"SELECT COUNT(*) FROM wf.WorkflowExecutions
WHERE WorkflowId=@wf AND RateLimitKey=@limitKey AND IsTestRun=0 AND Status<>'CANCELLED' AND StartedAt >= @since",
                        new { wf = wf.Id, limitKey, since = now.AddDays(-1) }, tx, cancellationToken: ct));
                    if (runs >= wf.MaxRunsPerEntityPerDay)
                    {
                        status = ExecutionStatuses.Cancelled;
                        error = limitKey == $"{evt.EntityType}:{evt.EntityId}"
                            ? $"Skipped: MaxRunsPerEntityPerDay ({wf.MaxRunsPerEntityPerDay}) reached for {evt.EntityType} {evt.EntityId}"
                            : $"Skipped: MaxRunsPerEntityPerDay ({wf.MaxRunsPerEntityPerDay}) reached for {limitKey} ({evt.EntityType} {evt.EntityId})";
                    }
                }
                var state = new ExecutionState { Event = evt };
                execId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO wf.WorkflowExecutions (WorkflowId, VersionNo, DomainEventId, EntityType, EntityId, RateLimitKey, Status, LockedUntil, ContextJson, Error, StartedAt, FinishedAt)
OUTPUT INSERTED.Id
VALUES (@wf, @ver, @ev, @et, @eid, @limitKey, @status, @locked, @ctx, @error, @now, @finished)",
                    new
                    {
                        wf = wf.Id, ver = wf.VersionNo, ev = evt.Id, et = evt.EntityType, eid = evt.EntityId, limitKey, status,
                        locked = status == ExecutionStatuses.Running ? now.Add(Lease) : (DateTime?)null,
                        ctx = JsonSerializer.Serialize(state, Json), error, now, finished = status == ExecutionStatuses.Cancelled ? now : (DateTime?)null
                    }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
            }
            if (status == ExecutionStatuses.Cancelled) { _log.LogWarning("Workflow {WorkflowId} not run for event {EventId}: {Reason}", wf.Id, evt.Id, error); continue; }
            started.Add(execId);
            await RunAsync(conn, execId, ct);
        }
        return started;
    }

    public async Task<int> ResumeDueAsync(DateTime now, int batchSize = 50, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var ids = (await conn.QueryAsync<long>(new CommandDefinition(@"
SET TRANSACTION ISOLATION LEVEL READ COMMITTED; -- pooled connections keep the last isolation level; READPAST needs READ COMMITTED
WITH due AS (
    SELECT TOP (@batchSize) * FROM wf.WorkflowExecutions WITH (READPAST, UPDLOCK, ROWLOCK)
    WHERE (Status='WAITING' AND ResumeAt <= @now) OR (Status='RUNNING' AND LockedUntil < @now)
    ORDER BY ResumeAt, Id)
UPDATE due SET Status='RUNNING', LockedUntil=@lease, ResumeAt=NULL
OUTPUT INSERTED.Id", new { batchSize, now, lease = now.Add(Lease) }, cancellationToken: ct))).ToList();
        foreach (var id in ids)
        {
            try { await RunAsync(conn, id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Resuming workflow execution {ExecutionId} failed", id);
            }
        }
        return ids.Count;
    }

    public async Task<long> TestRunAsync(long workflowId, string entityType, long entityId, CancellationToken ct = default)
    {
        if (!EntityTypes.All.Contains(entityType)) throw ValidationException.For("entityType", $"Unknown entity type '{entityType}'");
        await using var conn = await _db.OpenAsync(ct);
        var wf = await conn.QueryFirstOrDefaultAsync<(long Id, int VersionNo, string TriggerEvent, string DefinitionJson)>(new CommandDefinition(
            "SELECT Id, VersionNo, TriggerEvent, DefinitionJson FROM wf.Workflows WHERE Id=@workflowId AND IsDeleted=0", new { workflowId }, cancellationToken: ct));
        if (wf.Id == 0) throw new NotFoundException("Workflow", workflowId);
        await _loader.LoadAsync(conn, entityType, entityId, null, ct); // 404 when the entity does not exist
        var evt = new DomainEventEnvelope(0, wf.TriggerEvent, entityType, entityId, null, null, null, $"test-run:{workflowId}", 0, _clock.UtcNow);
        var execId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO wf.WorkflowExecutions (WorkflowId, VersionNo, DomainEventId, EntityType, EntityId, RateLimitKey, Status, LockedUntil, IsTestRun, ContextJson)
OUTPUT INSERTED.Id VALUES (@wf, @ver, NULL, @entityType, @entityId, @limitKey, 'RUNNING', @locked, 1, @ctx)",
            new { wf = wf.Id, ver = wf.VersionNo, entityType, entityId, limitKey = WorkflowRunLimitKey.For(entityType, entityId, null), locked = _clock.UtcNow.Add(Lease), ctx = JsonSerializer.Serialize(new ExecutionState { Event = evt }, Json) },
            cancellationToken: ct));
        await RunAsync(conn, execId, ct, definitionOverride: wf.DefinitionJson);
        return execId;
    }

    public async Task<bool> RunQueuedAsync(long executionId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var now = _clock.UtcNow;
        var claimed = await conn.ExecuteAsync(new CommandDefinition(@"UPDATE wf.WorkflowExecutions SET Status='RUNNING', LockedUntil=@lease, ResumeAt=NULL
WHERE Id=@executionId AND Status='WAITING' AND ResumeAt <= @now", new { executionId, now, lease = now.Add(Lease) }, cancellationToken: ct));
        if (claimed == 0) return false;
        await RunAsync(conn, executionId, ct);
        return true;
    }

    public async Task CancelAsync(long executionId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var current = await conn.QueryFirstOrDefaultAsync<(long Id, string Status, string? CurrentNodeId)>(new CommandDefinition(
            "SELECT Id, Status, CurrentNodeId FROM wf.WorkflowExecutions WITH (UPDLOCK) WHERE Id=@executionId", new { executionId }, tx, cancellationToken: ct));
        if (current.Id == 0) throw new NotFoundException("WorkflowExecution", executionId);
        if (current.Status is not (ExecutionStatuses.Running or ExecutionStatuses.Waiting))
            throw new BusinessRuleException("execution_not_active", $"Execution is {current.Status} and cannot be cancelled.");
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE wf.WorkflowExecutions SET Status='CANCELLED', FinishedAt=@now, LockedUntil=NULL, ResumeAt=NULL,
    Error=N'Cancelled by user' WHERE Id=@executionId;
UPDATE wf.WorkflowReminders SET Status='CANCELLED' WHERE ExecutionId=@executionId AND Status='PENDING';
UPDATE wf.ReplyWaits SET Status='CANCELLED', ResolvedAt=@now WHERE ExecutionId=@executionId AND Status='WAITING';", new { executionId, now = _clock.UtcNow }, tx, cancellationToken: ct));
        await InsertLogAsync(conn, tx, executionId, current.CurrentNodeId ?? "-", "cancel", "CANCELLED", "Cancelled by user", ct);
        await _audit.WriteAsync(conn, tx, "CANCEL", "WORKFLOW_EXECUTION", executionId, new { current.Status }, new { Status = "CANCELLED" }, ct);
        await tx.CommitAsync(ct);
    }

    // =============================================================================================
    // Execution loop
    // =============================================================================================
    private async Task RunAsync(SqlConnection conn, long execId, CancellationToken ct, string? definitionOverride = null)
    {
        var exec = await conn.QueryFirstAsync<ExecRow>(new CommandDefinition(@"SELECT Id, WorkflowId, VersionNo, DomainEventId, EntityType, EntityId, Status,
    CurrentNodeId, StepCount, IsTestRun, ContextJson FROM wf.WorkflowExecutions WHERE Id=@execId", new { execId }, cancellationToken: ct));
        if (exec.Status != ExecutionStatuses.Running) return;
        var state = string.IsNullOrWhiteSpace(exec.ContextJson) ? new ExecutionState()
            : JsonSerializer.Deserialize<ExecutionState>(exec.ContextJson, Json) ?? new ExecutionState();

        WorkflowDefinition def;
        Dictionary<string, object?> ctx;
        try
        {
            var json = definitionOverride ?? await conn.ExecuteScalarAsync<string?>(new CommandDefinition(@"
SELECT COALESCE((SELECT DefinitionJson FROM wf.WorkflowVersions WHERE WorkflowId=@WorkflowId AND VersionNo=@VersionNo),
                (SELECT DefinitionJson FROM wf.Workflows WHERE Id=@WorkflowId))", new { exec.WorkflowId, exec.VersionNo }, cancellationToken: ct));
            def = WorkflowDefinition.Parse(json ?? throw new InvalidOperationException("Workflow definition not found"));
            ctx = await _loader.LoadAsync(conn, exec.EntityType, exec.EntityId, state.Event, ct);
            ctx["vars"] = state.Vars;
            ctx["execution"] = new Dictionary<string, object?> { ["id"] = exec.Id, ["workflowId"] = exec.WorkflowId, ["isTestRun"] = exec.IsTestRun };
        }
        catch (Exception ex) when (ex is NotFoundException or JsonException or FormatException or InvalidOperationException)
        {
            await FinishAsync(conn, exec.Id, ExecutionStatuses.Failed, exec.CurrentNodeId, ex.Message, ct);
            return;
        }

        var current = exec.CurrentNodeId ?? def.Start;
        var steps = exec.StepCount;
        while (true)
        {
            if (steps >= AutomationCatalog.MaxStepsPerExecution)
            {
                await FinishAsync(conn, exec.Id, ExecutionStatuses.Failed, current, $"Step limit of {AutomationCatalog.MaxStepsPerExecution} reached", ct);
                return;
            }
            var node = def.Find(current);
            if (node is null) { await FinishAsync(conn, exec.Id, ExecutionStatuses.Failed, current, $"Node '{current}' not found", ct); return; }

            NodeOutcome outcome;
            try { outcome = await ExecuteNodeAsync(node, exec, state, ctx, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Workflow execution {ExecutionId} node {NodeId} failed", exec.Id, node.Id);
                outcome = new NodeOutcome("FAILED", ex.Message, null, Fail: true);
            }

            // persist the step (side effect + log + state) atomically; stops if the execution was cancelled meanwhile
            var now = _clock.UtcNow;
            string nextStatus = outcome.Fail ? ExecutionStatuses.Failed
                : outcome.WaitUntil is not null ? ExecutionStatuses.Waiting
                : outcome.Complete || outcome.Next is null ? ExecutionStatuses.Completed : ExecutionStatuses.Running;
            var nextNode = outcome.StayOnNode ? node.Id : outcome.Next ?? node.Id;
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            var message = outcome.Message;
            try
            {
                if (outcome.Effect is not null && !outcome.Fail)
                    message = await outcome.Effect(conn, tx, ct) ?? message;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await tx.RollbackAsync(ct);
                _log.LogWarning(ex, "Workflow execution {ExecutionId} node {NodeId} effect failed", exec.Id, node.Id);
                await FinishAsync(conn, exec.Id, ExecutionStatuses.Failed, node.Id, $"{node.Type} failed: {WorkflowActionRunner.Describe(ex)}", ct, logNode: node);
                return;
            }
            var finished = nextStatus is ExecutionStatuses.Completed or ExecutionStatuses.Failed;
            var updated = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE wf.WorkflowExecutions SET Status=@nextStatus, CurrentNodeId=@nextNode, StepCount=StepCount+1, ContextJson=@ctxJson,
    ResumeAt=@resumeAt, LockedUntil=@locked, Error=@error, FinishedAt=@finishedAt
WHERE Id=@id AND Status='RUNNING'",
                new
                {
                    id = exec.Id, nextStatus, nextNode, ctxJson = JsonSerializer.Serialize(state, Json), resumeAt = outcome.WaitUntil,
                    locked = nextStatus == ExecutionStatuses.Running ? now.Add(Lease) : (DateTime?)null,
                    error = outcome.Fail ? Truncate(message, 2000) : null, finishedAt = finished ? now : (DateTime?)null
                }, tx, cancellationToken: ct));
            if (updated == 0) { await tx.RollbackAsync(ct); return; } // cancelled
            await InsertLogAsync(conn, tx, exec.Id, node.Id, node.Type, outcome.LogStatus, message, ct);
            await tx.CommitAsync(ct);
            steps++;

            if (nextStatus != ExecutionStatuses.Running) return;
            current = nextNode;
        }
    }

    private async Task FinishAsync(SqlConnection conn, long id, string status, string? node, string error, CancellationToken ct, WorkflowNode? logNode = null)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE wf.WorkflowExecutions SET Status=@status, Error=@error, CurrentNodeId=@node,
    FinishedAt=@now, LockedUntil=NULL, ResumeAt=NULL WHERE Id=@id AND Status='RUNNING'",
            new { id, status, error = Truncate(error, 2000), node, now = _clock.UtcNow }, tx, cancellationToken: ct));
        await InsertLogAsync(conn, tx, id, logNode?.Id ?? node ?? "-", logNode?.Type ?? "engine", "FAILED", error, ct);
        await tx.CommitAsync(ct);
    }

    private static Task InsertLogAsync(IDbConnection conn, IDbTransaction tx, long execId, string nodeId, string nodeType, string status, string? message,
        CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"INSERT INTO wf.WorkflowExecutionLogs (ExecutionId, NodeId, NodeType, Status, Message)
VALUES (@execId, @nodeId, @nodeType, @status, @message)",
            new { execId, nodeId = Truncate(nodeId, 50), nodeType = Truncate(nodeType, 40), status, message = Truncate(message, 2000) }, tx, cancellationToken: ct));

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    // =============================================================================================
    // Nodes
    // =============================================================================================
    private async Task<NodeOutcome> ExecuteNodeAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var test = exec.IsTestRun;
        switch (n.Type)
        {
            case NodeTypes.End:
                return new NodeOutcome("OK", "Completed", null, Complete: true);

            case NodeTypes.Condition:
            {
                var field = n.Str("field")!;
                JsonElement? value = n.Config.TryGetValue("value", out var v) ? v : null;
                var actual = TemplateRenderer.Resolve(ctx, field);
                var ok = ConditionEvaluator.Evaluate(actual, n.Str("op")!, value);
                var target = ok ? n.Next : n.Else;
                var msg = $"{field} = '{TemplateRenderer.Format(actual)}' {n.Str("op")} {(value?.GetRawText() ?? "")} → {(ok ? "true" : "false")}";
                return target is null ? new NodeOutcome("OK", msg + " (no else branch: finished)", null, Complete: true) : new NodeOutcome("OK", msg, target);
            }

            case NodeTypes.Delay:
            {
                var span = TimeSpan.FromMinutes(n.Int("minutes") ?? 0) + TimeSpan.FromHours(n.Int("hours") ?? 0) + TimeSpan.FromDays(n.Int("days") ?? 0);
                if (test) return new NodeOutcome("SKIPPED", $"Test run: would wait {span}", n.Next);
                var until = _clock.UtcNow.Add(span);
                return new NodeOutcome("WAITING", $"Waiting until {until:yyyy-MM-dd HH:mm:ss} UTC", n.Next, WaitUntil: until);
            }

            case NodeTypes.SendEmail or NodeTypes.SendSms or NodeTypes.SendZalo:
            {
                var channel = n.Type switch { NodeTypes.SendEmail => Channels.Email, NodeTypes.SendSms => Channels.Sms, _ => Channels.Zalo };
                var toPath = n.Str("to")!;
                var resolved = TemplateRenderer.Resolve(ctx, toPath);
                var recipient = resolved is null && (toPath.Contains('@') || toPath.StartsWith('+') || char.IsDigit(toPath[0]))
                    ? toPath : TemplateRenderer.Format(resolved);
                // language: vi / en, or a {{path}} placeholder (e.g. the reminder language chosen in the settings); anything else → vi
                var language = Render(n.Str("language"), ctx)?.Trim().ToLowerInvariant() is "en" ? "en" : "vi";
                var result = await _messages.SendAsync(new OutboundMessage(channel, n.Str("purpose") ?? MessagePurposes.Transactional, recipient,
                    n.Str("template")!, language, ctx, exec.EntityType, exec.EntityId, exec.Id, $"wf:{exec.Id}:{n.Id}"),
                    new SendOptions(DryRun: test), ct);
                state.Vars[$"{n.Id}_status"] = result.Status;
                var msg = $"{channel} → {recipient}: {result.Status}{(result.BlockReason is null ? "" : " " + result.BlockReason)}{(result.Error is null ? "" : " – " + result.Error)} (log #{result.DeliveryLogId})";
                var logStatus = result.Status switch { DeliveryStatuses.Sent or DeliveryStatuses.Delivered => "OK", DeliveryStatuses.Blocked => "BLOCKED", DeliveryStatuses.Queued => "OK", _ => "FAILED" };
                var stop = logStatus != "OK" && result.BlockReason != BlockReasons.TestRun && string.Equals(n.Str("stopOnFailure"), "true", StringComparison.OrdinalIgnoreCase);
                return new NodeOutcome(logStatus, msg, n.Next, Fail: stop);
            }

            case NodeTypes.CreateTask:
            {
                var title = Render(n.Str("title"), ctx)!;
                var description = Render(n.Str("description"), ctx);
                var assignee = ToLong(n.Str("assignee") is { } ap ? TemplateRenderer.Resolve(ctx, ap) : null) ?? ToLong(n.Str("assigneeUserId"));
                var due = _clock.UtcNow.AddHours(n.Int("dueInHours") ?? 24);
                var priority = n.Str("priorityFrom") is { } pf && TemplateRenderer.Format(TemplateRenderer.Resolve(ctx, pf)).ToUpperInvariant() is var pv
                               && AutomationCatalog.Priorities.Contains(pv) ? pv
                    : n.Str("priority") ?? "MEDIUM";
                var cmd = new CreateTaskCommand(Truncate(title, 300)!, description, n.Str("taskType") ?? "FOLLOWUP", exec.EntityType, exec.EntityId, assignee, due,
                    priority, $"wf:{exec.Id}:{n.Id}");
                if (test) return new NodeOutcome("SKIPPED", $"Test run: would create task '{cmd.Title}' for user {assignee?.ToString() ?? "(unassigned)"}, due {due:yyyy-MM-dd HH:mm}, {priority}", n.Next);
                var writer = _sp.GetService<ITaskWriter>()
                    ?? throw new InvalidOperationException("No ITaskWriter is registered (CRM tasks module unavailable)");
                return new NodeOutcome("OK", null, n.Next, Effect: async (c, tx, t) =>
                {
                    var taskId = await writer.CreateAsync(c, tx, cmd, t);
                    state.Vars[$"{n.Id}_taskId"] = taskId.ToString();
                    return $"Task #{taskId} '{cmd.Title}' → user {assignee?.ToString() ?? "(unassigned)"}";
                });
            }

            case NodeTypes.Notify:
            {
                var title = Render(n.Str("title"), ctx)!;
                var body = Render(n.Str("body"), ctx);
                var link = Render(n.Str("link"), ctx);
                var userId = ToLong(n.Str("user") is { } up ? TemplateRenderer.Resolve(ctx, up) : null) ?? ToLong(n.Str("userId"));
                var role = n.Str("role");
                if (userId is null && role is null) return new NodeOutcome("SKIPPED", "No recipient resolved", n.Next);
                if (test) return new NodeOutcome("SKIPPED", $"Test run: would notify {(userId?.ToString() ?? "role " + role)}: {title}", n.Next);
                var writer = _sp.GetService<INotificationWriter>();
                if (writer is null) return new NodeOutcome("SKIPPED", "INotificationWriter not registered; notification skipped", n.Next);
                return new NodeOutcome("OK", null, n.Next, Effect: async (c, tx, t) =>
                {
                    var users = new List<long>();
                    if (userId is not null) users.Add(userId.Value);
                    if (role is not null)
                        users.AddRange(await c.QueryAsync<long>(new CommandDefinition(@"SELECT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id
JOIN sec.Roles r ON r.Id=ur.RoleId WHERE r.Code=@role AND u.IsActive=1 AND u.IsDeleted=0", new { role }, tx, cancellationToken: t)));
                    foreach (var u in users.Distinct())
                        await writer.NotifyAsync(c, tx, u, "AUTOMATION", Truncate(title, 300)!, body, link, exec.EntityType, exec.EntityId, t);
                    return $"Notified {users.Distinct().Count()} user(s): {title}";
                });
            }

            case NodeTypes.AssignOwner: return AssignOwner(n, exec, state, ctx, test);
            case NodeTypes.UpdateField: return UpdateField(n, exec, state, ctx, test);
            case NodeTypes.Webhook: return await WebhookAsync(n, exec, state, ctx, test, ct);

            case NodeTypes.AiGenerate:
            {
                var key = n.Str("outputKey")!;
                if (test) return new NodeOutcome("SKIPPED", $"Test run: AI generation skipped (vars.{key} left empty)", n.Next);
                var gen = _sp.GetService<IAiTextGenerator>() ?? throw new InvalidOperationException("No IAiTextGenerator registered");
                var ledger = _sp.GetService<Ai.AiUsageLedger>();
                if (ledger is not null && await ledger.OrgBudgetBlockReasonAsync(ct) is { } blocked)
                    return new NodeOutcome("FAILED", blocked, null, Fail: true);
                try
                {
                    var r = await gen.GenerateAsync(new AiTextRequest(Render(n.Str("prompt"), ctx)!, Render(n.Str("system"), ctx), n.Int("maxTokens") ?? 1024), ct);
                    if (ledger is not null)
                        await ledger.RecordAsync(Ai.AiUsageLedger.SourceWorkflow, r.Model, r.InputTokens, r.OutputTokens, "WORKFLOW_EXECUTION", exec.Id, ct);
                    state.Vars[key] = r.Text;
                    return new NodeOutcome("OK", $"Generated {r.Text.Length} chars with {r.Model} into vars.{key}", n.Next);
                }
                catch (AiNotConfiguredException ex)
                {
                    return new NodeOutcome("FAILED", ex.Message, null, Fail: true);
                }
            }
            case var t when ExtNodeTypes.All.Contains(t):
                return await _sp.GetRequiredService<WorkflowActionRunner>().ExecuteAsync(n, exec, state, ctx, ct);
            case var t when CampaignNodeTypes.All.Contains(t):
                return await _sp.GetRequiredService<CampaignNodeRunner>().ExecuteAsync(n, exec, state, ctx, ct);
            default:
                return new NodeOutcome("FAILED", $"Unsupported node type '{n.Type}'", null, Fail: true);
        }
    }

    private static string? Render(string? template, IReadOnlyDictionary<string, object?> ctx) =>
        template is null ? null : TemplateRenderer.Render(template, ctx);

    private static long? ToLong(object? v) => ConditionEvaluator.Normalize(v) switch
    {
        decimal d when d > 0 && d == Math.Floor(d) => (long)d,
        string s when long.TryParse(s, out var l) && l > 0 => l,
        _ => null
    };

    private DomainEventMessage Caused(ExecutionState state, ExecRow exec, string type, string entityType, long entityId, object payload) =>
        new(type, entityType, entityId, payload, null, null, state.Event?.CorrelationId ?? $"wf:{exec.Id}", (state.Event?.CausationDepth ?? 0) + 1);

    private NodeOutcome AssignOwner(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, bool test)
    {
        var target = n.Str("target") ?? (exec.EntityType == EntityTypes.Opportunity ? "opportunity" : "lead");
        if (ctx.GetValueOrDefault(target) is not Dictionary<string, object?> entity)
            return new NodeOutcome("FAILED", $"assign_owner: no {target} in the execution context", null, Fail: true);
        var entityId = (long)entity["id"]!;
        var currentOwner = entity.GetValueOrDefault("ownerUserId") as long?;
        var onlyIfUnassigned = !string.Equals(n.Str("onlyIfUnassigned"), "false", StringComparison.OrdinalIgnoreCase);
        if (onlyIfUnassigned && currentOwner is not null) return new NodeOutcome("SKIPPED", $"{target} already owned by user {currentOwner}", n.Next);
        var role = n.Str("role");
        var skill = n.Str("skill");
        var minLevel = n.Int("minLevel") ?? 1;
        var scope = $"{target}|{role}|{skill}|{minLevel}";
        const string candidatesSql = @"SELECT u.Id FROM sec.Users u WHERE u.IsDeleted=0 AND u.IsActive=1 AND u.UserType='STAFF'
 AND (@role IS NULL OR EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=u.Id AND r.Code=@role))
 AND (@skill IS NULL OR EXISTS (SELECT 1 FROM sec.EmployeeSkills s WHERE s.UserId=u.Id AND s.SkillCode=@skill AND s.Level >= @minLevel))
ORDER BY u.Id";
        return new NodeOutcome("OK", null, n.Next, Effect: async (c, tx, t) =>
        {
            var candidates = (await c.QueryAsync<long>(new CommandDefinition(candidatesSql, new { role, skill, minLevel }, tx, cancellationToken: t))).ToList();
            if (candidates.Count == 0) return $"No active user with role '{role}' / skill '{skill}'; owner unchanged";
            var last = await c.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT LastUserId FROM wf.AssignmentCursors WITH (UPDLOCK, HOLDLOCK) WHERE Scope=@scope", new { scope }, tx, cancellationToken: t));
            var next = candidates.FirstOrDefault(id => last is null || id > last);
            if (next == 0) next = candidates[0];
            if (test) return $"Test run: would assign {target} {entityId} to user {next}";
            await c.ExecuteAsync(new CommandDefinition(@"MERGE wf.AssignmentCursors AS t USING (SELECT @scope AS Scope) s ON t.Scope=s.Scope
WHEN MATCHED THEN UPDATE SET LastUserId=@next, UpdatedAt=SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT (Scope, LastUserId) VALUES (@scope, @next);", new { scope, next }, tx, cancellationToken: t));
            var table = target == "lead" ? "crm.Leads" : "crm.Opportunities";
            var assignedAt = target == "lead" ? ", AssignedAt=SYSUTCDATETIME()" : "";
            await c.ExecuteAsync(new CommandDefinition($"UPDATE {table} SET OwnerUserId=@next{assignedAt}, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=NULL WHERE Id=@entityId AND IsDeleted=0",
                new { next, entityId }, tx, cancellationToken: t));
            var entityType = target == "lead" ? EntityTypes.Lead : EntityTypes.Opportunity;
            await _audit.WriteAsync(c, tx, "ASSIGN", entityType, entityId, new { OwnerUserId = currentOwner }, new { OwnerUserId = next, WorkflowExecutionId = exec.Id }, t);
            if (target == "lead")
                await _events.PublishAsync(c, tx, Caused(state, exec, EventTypes.LeadAssigned, EntityTypes.Lead, entityId,
                    new { ownerUserId = next, previousOwnerUserId = currentOwner, source = "automation", workflowExecutionId = exec.Id }), t);
            entity["ownerUserId"] = next;
            return $"Assigned {target} {entityId} to user {next} (round-robin among {candidates.Count})";
        });
    }

    private NodeOutcome UpdateField(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, bool test)
    {
        var field = n.Str("field")!;
        var value = n.Str("value")!;
        if (!AutomationCatalog.UpdateFieldWhitelist.TryGetValue(field, out var allowed) || !allowed.Contains(value))
            return new NodeOutcome("FAILED", $"update_field: '{field}' = '{value}' is not allowed", null, Fail: true);
        var root = field.Split('.')[0];
        var column = field.Split('.')[1];
        if (ctx.GetValueOrDefault(root) is not Dictionary<string, object?> entity)
            return new NodeOutcome("FAILED", $"update_field: no {root} in the execution context", null, Fail: true);
        var id = (long)entity["id"]!;
        var old = entity.GetValueOrDefault(column) as string;
        if (string.Equals(old, value, StringComparison.Ordinal)) return new NodeOutcome("SKIPPED", $"{field} already '{value}'", n.Next);
        if (test) return new NodeOutcome("SKIPPED", $"Test run: would set {field} from '{old}' to '{value}'", n.Next);
        var (table, entityType, guard) = root switch
        {
            "lead" => ("crm.Leads", EntityTypes.Lead, " AND Status NOT IN ('CONVERTED','DUPLICATE')"),
            _ => ("crm.Customers", EntityTypes.Customer, "")
        };
        var col = column == "status" ? "Status" : "Priority";
        return new NodeOutcome("OK", null, n.Next, Effect: async (c, tx, t) =>
        {
            var rows = await c.ExecuteAsync(new CommandDefinition(
                $"UPDATE {table} SET {col}=@value, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=NULL WHERE Id=@id AND IsDeleted=0{guard}", new { value, id }, tx, cancellationToken: t));
            if (rows == 0) return $"{field} not updated ({entityType} {id} is locked or missing)";
            await _audit.WriteAsync(c, tx, "UPDATE", entityType, id, new Dictionary<string, object?> { [col] = old },
                new Dictionary<string, object?> { [col] = value, ["WorkflowExecutionId"] = exec.Id }, t);
            if (field == "lead.status")
                await _events.PublishAsync(c, tx, Caused(state, exec, EventTypes.LeadStatusChanged, EntityTypes.Lead, id,
                    new { from = old, to = value, source = "automation", workflowExecutionId = exec.Id }), t);
            entity[column] = value;
            return $"{field}: '{old}' → '{value}'";
        });
    }

    private async Task<NodeOutcome> WebhookAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, bool test, CancellationToken ct)
    {
        if (!Uri.TryCreate(n.Str("url"), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            return new NodeOutcome("FAILED", "webhook requires an https url", null, Fail: true);
        var method = n.Str("method") ?? "POST";
        if (test) return new NodeOutcome("SKIPPED", $"Test run: would {method} {url.GetLeftPart(UriPartial.Path)}", n.Next);
        var settings = await _settings.GetAsync(ProviderSchemas.Webhook, ct);
        if (string.IsNullOrWhiteSpace(settings["secret"]))
            return new NodeOutcome("FAILED", "Webhook signing secret is not configured (settings 'automation.webhook')", null, Fail: true);

        var entityRoot = exec.EntityType switch
        {
            EntityTypes.PaymentSchedule => "receivable", EntityTypes.WebsiteEvent => "event", EntityTypes.ChangeRequest => "changeRequest", _ => exec.EntityType.ToLowerInvariant()
        };
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            executionId = exec.Id, workflowId = exec.WorkflowId, nodeId = n.Id,
            eventType = state.Event?.EventType, eventId = state.Event?.Id, entityType = exec.EntityType, entityId = exec.EntityId,
            data = ctx.GetValueOrDefault(entityRoot), vars = state.Vars
        }, Json);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        using var req = new HttpRequestMessage(new HttpMethod(method), url) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        req.Headers.Add("X-XFlow-Timestamp", ts);
        req.Headers.Add("X-XFlow-Signature", RequestSigning.Sign(settings["secret"]!, ts, method, url.AbsolutePath, body));
        req.Headers.Add("X-XFlow-Event", state.Event?.EventType ?? "workflow");
        req.Headers.Add("Idempotency-Key", $"wf:{exec.Id}:{n.Id}");

        var attempt = state.Retries.GetValueOrDefault(n.Id) + 1;
        var maxAttempts = n.Int("maxAttempts") ?? 3;
        string error;
        bool retryable;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(n.Int("timeoutSeconds") ?? 15));
            using var res = await _http.CreateClient(WebhookHttpClient).SendAsync(req, cts.Token);
            if (res.IsSuccessStatusCode)
            {
                state.Retries.Remove(n.Id);
                return new NodeOutcome("OK", $"{method} {url.Host}{url.AbsolutePath} → {(int)res.StatusCode} (attempt {attempt})", n.Next);
            }
            error = $"HTTP {(int)res.StatusCode}";
            retryable = (int)res.StatusCode >= 500 || res.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            error = ex is TaskCanceledException ? "timeout" : ex.Message;
            retryable = true;
        }
        if (retryable && attempt < maxAttempts)
        {
            state.Retries[n.Id] = attempt;
            var until = _clock.UtcNow.AddMinutes(Math.Pow(2, attempt)); // 2, 4, 8 ... minutes
            return new NodeOutcome("RETRY", $"Attempt {attempt}/{maxAttempts} failed ({error}); retry at {until:HH:mm:ss} UTC", null, WaitUntil: until, StayOnNode: true);
        }
        return new NodeOutcome("FAILED", $"Webhook failed after {attempt} attempt(s): {error}", null, Fail: true);
    }
}
