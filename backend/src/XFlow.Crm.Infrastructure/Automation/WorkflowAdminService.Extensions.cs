using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>Record created by an action node (wf.WorkflowActionResults).</summary>
public sealed record ExecutionResultItem(long Id, string NodeId, string NodeType, string ResultType, long ResultId, string? Summary, DateTime CreatedAt);

/// <summary>Filters of the execution log. <see cref="From"/> / <see cref="To"/> are Vietnamese calendar days (inclusive).</summary>
public sealed record ExecutionQuery(long? WorkflowId = null, string? Status = null, string? EntityType = null, long? EntityId = null, bool? IsTestRun = null,
    DateTime? From = null, DateTime? To = null, string? TriggerEvent = null, long? RerunOf = null, string? Origin = null);

public sealed class RerunRequest
{
    public string? Reason { get; set; }
}

public sealed class BulkRerunRequest
{
    public List<long>? ExecutionIds { get; set; }
    public string? Reason { get; set; }
}

public sealed record RerunResult(long ExecutionId, long? NewExecutionId, string? ErrorCode, string? Error);

public sealed class RollbackRequest
{
    public string? RowVersion { get; set; }
}

public sealed partial class WorkflowAdminService
{
    public const int MaxBulkRerun = 100;
    public static readonly string[] Origins = { "EVENT", "TEST", "RERUN" };

    // ------------------------------------------------------------------ versions
    private Task InsertVersionAsync(SqlConnection conn, SqlTransaction tx, long id, int version, string name, string trigger, string? triggerJson, string defJson,
        int maxRuns, bool published, int? rolledBackFrom, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, TriggerConfigJson, DefinitionJson, Name, MaxRunsPerEntityPerDay, CreatedBy,
    PublishedAt, PublishedBy, RolledBackFromVersionNo)
VALUES (@id, @version, @trigger, @triggerJson, @defJson, @name, @maxRuns, @uid, CASE WHEN @published=1 THEN SYSUTCDATETIME() END,
    CASE WHEN @published=1 THEN @uid END, @rolledBackFrom)",
            new { id, version, trigger, triggerJson, defJson, name, maxRuns, uid = _user.UserId, published, rolledBackFrom }, tx, cancellationToken: ct));

    /// <summary>Marks the version as published (first activation of that version); later activations keep the first publish time.</summary>
    private Task MarkPublishedAsync(SqlConnection conn, SqlTransaction tx, long id, int versionNo, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"UPDATE wf.WorkflowVersions SET PublishedAt=SYSUTCDATETIME(), PublishedBy=@uid
WHERE WorkflowId=@id AND VersionNo=@versionNo AND PublishedAt IS NULL", new { id, versionNo, uid = _user.UserId }, tx, cancellationToken: ct));

    private sealed record VersionRow(long Id, int VersionNo, string TriggerEvent, string DefinitionJson, DateTime CreatedAt, long? CreatedBy, string? Name,
        int? MaxRunsPerEntityPerDay, string? TriggerConfigJson, DateTime? PublishedAt, long? PublishedBy, string? PublishedByName, string? CreatedByName,
        int? RolledBackFromVersionNo, int CurrentVersionNo);

    private const string VersionSelect = @"SELECT v.Id, v.VersionNo, v.TriggerEvent, v.DefinitionJson, v.CreatedAt, v.CreatedBy, v.Name, v.MaxRunsPerEntityPerDay,
    v.TriggerConfigJson, v.PublishedAt, v.PublishedBy, pu.FullName AS PublishedByName, cu.FullName AS CreatedByName, v.RolledBackFromVersionNo, w.VersionNo AS CurrentVersionNo
FROM wf.WorkflowVersions v JOIN wf.Workflows w ON w.Id = v.WorkflowId
LEFT JOIN sec.Users pu ON pu.Id = v.PublishedBy LEFT JOIN sec.Users cu ON cu.Id = v.CreatedBy";

    private static WorkflowVersionItem Map(VersionRow r) => new(r.Id, r.VersionNo, r.TriggerEvent, ParseJson(r.DefinitionJson), r.CreatedAt, r.CreatedBy,
        r.Name, r.MaxRunsPerEntityPerDay, r.TriggerConfigJson is null ? null : ParseJson(r.TriggerConfigJson), r.PublishedAt, r.PublishedBy, r.PublishedByName,
        r.CreatedByName, r.RolledBackFromVersionNo, r.VersionNo == r.CurrentVersionNo);

    /// <summary>Version history, newest first. Versions are immutable (database trigger); only the publish time is filled in later.</summary>
    public async Task<IReadOnlyList<WorkflowVersionItem>> VersionsAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await GetAsync(conn, null, id, ct);
        var rows = await conn.QueryAsync<VersionRow>(new CommandDefinition($"{VersionSelect} WHERE v.WorkflowId=@id ORDER BY v.VersionNo DESC",
            new { id }, cancellationToken: ct));
        return rows.Select(Map).ToList();
    }

    public async Task<WorkflowVersionItem> GetVersionAsync(long id, int versionNo, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await GetAsync(conn, null, id, ct);
        var row = await conn.QueryFirstOrDefaultAsync<VersionRow>(new CommandDefinition($"{VersionSelect} WHERE v.WorkflowId=@id AND v.VersionNo=@versionNo",
            new { id, versionNo }, cancellationToken: ct)) ?? throw new NotFoundException("WorkflowVersion", $"{id}/v{versionNo}");
        return Map(row);
    }

    /// <summary>
    /// Rollback = publish a copy of an old version as a NEW version (history is never rewritten): definition, trigger, trigger settings,
    /// name and run limit of version <paramref name="versionNo"/> become version N+1, which is validated against today's rules and
    /// published (status ACTIVE, approved by the caller). Requires automation.approve (checked by the endpoint).
    /// </summary>
    public async Task<WorkflowDetail> RollbackAsync(long id, int versionNo, string? rowVersion, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var cur = await conn.QueryFirstOrDefaultAsync<(long Id, int VersionNo, string Status, string Name, int MaxRunsPerEntityPerDay, byte[] RowVersion)>(new CommandDefinition(
            "SELECT Id, VersionNo, Status, Name, MaxRunsPerEntityPerDay, RowVersion FROM wf.Workflows WITH (UPDLOCK) WHERE Id=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct));
        if (cur.Id == 0) throw new NotFoundException("Workflow", id);
        if (!string.IsNullOrWhiteSpace(rowVersion))
        {
            byte[] rv;
            try { rv = Convert.FromBase64String(rowVersion); } catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion is invalid"); }
            if (!cur.RowVersion.SequenceEqual(rv)) throw new ConflictException("The workflow was modified by someone else. Reload and try again.");
        }
        var src = await conn.QueryFirstOrDefaultAsync<VersionRow>(new CommandDefinition($"{VersionSelect} WHERE v.WorkflowId=@id AND v.VersionNo=@versionNo",
            new { id, versionNo }, tx, cancellationToken: ct)) ?? throw new NotFoundException("WorkflowVersion", $"{id}/v{versionNo}");
        if (versionNo == cur.VersionNo)
            throw new BusinessRuleException("workflow_rollback_current", $"Version {versionNo} is already the current version.");

        var def = WorkflowDefinition.Parse(src.DefinitionJson);
        var errors = (ExtTriggers.IsKnown(src.TriggerEvent) ? Array.Empty<string>() : new[] { $"Unknown trigger event '{src.TriggerEvent}'" })
            .Concat(WorkflowConfigValidator.Validate(def, ExtTriggers.IsKnown(src.TriggerEvent) ? src.TriggerEvent : null))
            .Concat(await TemplateErrorsAsync(conn, tx, def, ct))
            .Concat(TriggerConfig.Validate(src.TriggerEvent, TriggerConfig.Parse(src.TriggerConfigJson)))
            .Concat(await Messaging.ZaloSms.ZaloNoticeWorkflowService.MappingErrorsAsync(conn, tx, def, ct)).Distinct().ToArray();
        if (errors.Length > 0)
            throw new ValidationException($"Version {versionNo} no longer passes validation and cannot be published",
                new Dictionary<string, string[]> { ["definition"] = errors });

        var version = cur.VersionNo + 1;
        var name = src.Name ?? cur.Name;
        var maxRuns = src.MaxRunsPerEntityPerDay ?? cur.MaxRunsPerEntityPerDay;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE wf.Workflows SET Name=@name, TriggerEvent=@TriggerEvent, TriggerConfigJson=@TriggerConfigJson, DefinitionJson=@DefinitionJson, VersionNo=@version,
    MaxRunsPerEntityPerDay=@maxRuns, Status='ACTIVE', ApprovedBy=@uid, ApprovedAt=SYSUTCDATETIME(), UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id", new { id, name, src.TriggerEvent, src.TriggerConfigJson, src.DefinitionJson, version, maxRuns, uid = _user.UserId }, tx, cancellationToken: ct));
        await InsertVersionAsync(conn, tx, id, version, name, src.TriggerEvent, src.TriggerConfigJson, src.DefinitionJson, maxRuns, published: true,
            rolledBackFrom: versionNo, ct);
        await _audit.WriteAsync(conn, tx, "ROLLBACK", "WORKFLOW", id, new { cur.VersionNo, cur.Status },
            new { VersionNo = version, RolledBackFromVersionNo = versionNo, Status = "ACTIVE" }, ct);
        await tx.CommitAsync(ct);
        _sp.GetService<ILogger<WorkflowAdminService>>()?.LogInformation("Workflow {WorkflowId} rolled back to version {From} as version {Version} by {UserId}",
            id, versionNo, version, _user.UserId);
        return await GetAsync(conn, null, id, ct);
    }

    // ------------------------------------------------------------------ execution log
    public async Task<PagedResult<ExecutionListItem>> ListExecutionsAsync(PageRequest page, ExecutionQuery q, CancellationToken ct)
    {
        var origin = q.Origin?.Trim().ToUpperInvariant();
        if (origin is not null && !Origins.Contains(origin)) throw ValidationException.For("origin", "origin must be EVENT, TEST or RERUN");
        if (q.From is not null && q.To is not null && q.To < q.From) throw ValidationException.For("to", "to must be on or after from");
        var where = @"(@workflowId IS NULL OR e.WorkflowId=@workflowId) AND (@status IS NULL OR e.Status=@status)
 AND (@entityType IS NULL OR e.EntityType=@entityType) AND (@entityId IS NULL OR e.EntityId=@entityId) AND (@isTestRun IS NULL OR e.IsTestRun=@isTestRun)
 AND (@fromUtc IS NULL OR e.StartedAt >= @fromUtc) AND (@toUtc IS NULL OR e.StartedAt < @toUtc) AND (@triggerEvent IS NULL OR w.TriggerEvent=@triggerEvent)
 AND (@rerunOf IS NULL OR e.RerunOfExecutionId=@rerunOf)
 AND (@origin IS NULL OR (@origin='TEST' AND e.IsTestRun=1) OR (@origin='RERUN' AND e.RerunOfExecutionId IS NOT NULL)
      OR (@origin='EVENT' AND e.IsTestRun=0 AND e.RerunOfExecutionId IS NULL))
 AND (@search IS NULL OR w.Name LIKE @like OR w.Code LIKE @like OR e.Error LIKE @like)";
        var p = new
        {
            workflowId = q.WorkflowId, status = q.Status, entityType = q.EntityType, entityId = q.EntityId, isTestRun = q.IsTestRun,
            fromUtc = q.From is { } f ? VietnamTime.StartOfDayUtc(f) : (DateTime?)null, toUtc = q.To is { } t ? VietnamTime.StartOfDayUtc(t.AddDays(1)) : (DateTime?)null,
            triggerEvent = q.TriggerEvent, rerunOf = q.RerunOf, origin, search = page.Search, like = $"%{page.Search}%", page.Offset, size = page.SafePageSize
        };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM wf.WorkflowExecutions e JOIN wf.Workflows w ON w.Id=e.WorkflowId WHERE {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<ExecutionListItem>(new CommandDefinition(
            $"{ExecSelect} WHERE {where} ORDER BY e.Id {(page.SortDesc ? "DESC" : "ASC")} OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<ExecutionListItem>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    // ------------------------------------------------------------------ manual re-run
    /// <summary>
    /// Re-runs a FAILED execution as a NEW execution linked to it (RerunOfExecutionId): same event and entity, the workflow's CURRENT
    /// version (so a fixed definition applies), fresh variables, no run-limit check (a person decided). The original stays FAILED.
    /// Refused for test runs, deleted workflows, while another re-run of it is RUNNING/WAITING, or after a re-run COMPLETED.
    /// The new execution is queued (WAITING, due now) inside the caller's transaction and audited.
    /// </summary>
    private async Task<long> QueueRerunAsync(SqlConnection conn, long executionId, string? reason, CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var orig = await conn.QueryFirstOrDefaultAsync<(long Id, long WorkflowId, long? DomainEventId, string EntityType, long EntityId, string? RateLimitKey, string Status,
            bool IsTestRun, string? ContextJson)>(new CommandDefinition(@"SELECT Id, WorkflowId, DomainEventId, EntityType, EntityId, RateLimitKey, Status, IsTestRun, ContextJson
FROM wf.WorkflowExecutions WITH (UPDLOCK) WHERE Id=@executionId", new { executionId }, tx, cancellationToken: ct));
        if (orig.Id == 0) throw new NotFoundException("WorkflowExecution", executionId);
        if (orig.IsTestRun) throw new BusinessRuleException("execution_rerun_test_run", "Test runs cannot be re-run; start a new test run instead.");
        if (orig.Status != ExecutionStatuses.Failed)
            throw new BusinessRuleException("execution_rerun_not_failed", $"Only FAILED executions can be re-run (execution {executionId} is {orig.Status}).");
        var wf = await conn.QueryFirstOrDefaultAsync<(long Id, int VersionNo, bool IsDeleted)>(new CommandDefinition(
            "SELECT Id, VersionNo, IsDeleted FROM wf.Workflows WHERE Id=@WorkflowId", new { orig.WorkflowId }, tx, cancellationToken: ct));
        if (wf.Id == 0 || wf.IsDeleted) throw new BusinessRuleException("execution_rerun_workflow_deleted", "The workflow of this execution was deleted.");
        var previous = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT Status FROM wf.WorkflowExecutions WITH (UPDLOCK, HOLDLOCK) WHERE RerunOfExecutionId=@executionId", new { executionId }, tx, cancellationToken: ct))).ToList();
        if (previous.Any(s => s is ExecutionStatuses.Running or ExecutionStatuses.Waiting))
            throw new BusinessRuleException("execution_rerun_in_progress", "A re-run of this execution is still in progress.");
        if (previous.Contains(ExecutionStatuses.Completed))
            throw new BusinessRuleException("execution_rerun_already_succeeded", "This execution was already re-run successfully.");

        var original = string.IsNullOrWhiteSpace(orig.ContextJson) ? null : JsonSerializer.Deserialize<ExecutionState>(orig.ContextJson, JsonDefaults.Options);
        var state = new ExecutionState { Event = original?.Event };
        var now = _clock.UtcNow;
        var newId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO wf.WorkflowExecutions (WorkflowId, VersionNo, DomainEventId, EntityType, EntityId, RateLimitKey, Status, ResumeAt, ContextJson, StartedAt,
    RerunOfExecutionId, RerunBy)
OUTPUT INSERTED.Id VALUES (@WorkflowId, @version, @DomainEventId, @EntityType, @EntityId, @RateLimitKey, 'WAITING', @now, @ctx, @now, @executionId, @uid)",
            new
            {
                orig.WorkflowId, version = wf.VersionNo, orig.DomainEventId, orig.EntityType, orig.EntityId, orig.RateLimitKey, now,
                ctx = JsonSerializer.Serialize(state, JsonDefaults.Options), executionId, uid = _user.UserId
            }, tx, cancellationToken: ct));
        var who = _user.DisplayName ?? _user.UserId?.ToString() ?? _user.ActorType;
        await conn.ExecuteAsync(new CommandDefinition(@"INSERT INTO wf.WorkflowExecutionLogs (ExecutionId, NodeId, NodeType, Status, Message)
VALUES (@executionId, '-', 'rerun', 'RERUN', @message), (@newId, '-', 'rerun', 'QUEUED', @queued)",
            new
            {
                executionId, newId,
                message = $"Re-run as execution #{newId} by {who}{(string.IsNullOrWhiteSpace(reason) ? "" : ": " + reason.Trim())}",
                queued = $"Manual re-run of execution #{executionId} by {who} (version {wf.VersionNo})"
            }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "RERUN", "WORKFLOW_EXECUTION", executionId, new { orig.Status },
            new { NewExecutionId = newId, VersionNo = wf.VersionNo, Reason = reason?.Trim() }, ct);
        await tx.CommitAsync(ct);
        return newId;
    }

    /// <summary>Re-runs one failed execution and runs it right away (as the AUTOMATION actor, like event-triggered runs).</summary>
    public async Task<ExecutionDetail> RerunAsync(long executionId, string? reason, CancellationToken ct)
    {
        if (reason is { Length: > 500 }) throw ValidationException.For("reason", "reason must be at most 500 characters");
        long newId;
        await using (var conn = await _db.OpenAsync(ct)) newId = await QueueRerunAsync(conn, executionId, reason, ct);
        _sp.GetService<ILogger<WorkflowAdminService>>()?.LogInformation("Execution {ExecutionId} re-run as {NewExecutionId} by {UserId}", executionId, newId, _user.UserId);
        await using (var scope = ActorScope.Create(_sp, ActorScope.Automation))
            await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().RunQueuedAsync(newId, ct);
        return await GetExecutionAsync(newId, ct);
    }

    /// <summary>Queues re-runs of up to <see cref="MaxBulkRerun"/> failed executions; the dispatch worker starts them within seconds.
    /// Each execution is checked and audited on its own; refusals are reported per execution.</summary>
    public async Task<IReadOnlyList<RerunResult>> BulkRerunAsync(BulkRerunRequest r, CancellationToken ct)
    {
        var ids = (r.ExecutionIds ?? new List<long>()).Where(i => i > 0).Distinct().ToList();
        if (ids.Count == 0) throw ValidationException.For("executionIds", "Select at least one execution");
        if (ids.Count > MaxBulkRerun) throw ValidationException.For("executionIds", $"At most {MaxBulkRerun} executions can be re-run at once");
        if (r.Reason is { Length: > 500 }) throw ValidationException.For("reason", "reason must be at most 500 characters");
        var results = new List<RerunResult>();
        await using var conn = await _db.OpenAsync(ct);
        foreach (var id in ids)
        {
            try { results.Add(new RerunResult(id, await QueueRerunAsync(conn, id, r.Reason, ct), null, null)); }
            catch (AppException ex) when (ex is BusinessRuleException or NotFoundException) { results.Add(new RerunResult(id, null, ex.Code, ex.Message)); }
        }
        _sp.GetService<ILogger<WorkflowAdminService>>()?.LogInformation("Bulk re-run by {UserId}: {Queued} queued, {Refused} refused",
            _user.UserId, results.Count(x => x.NewExecutionId is not null), results.Count(x => x.NewExecutionId is null));
        return results;
    }
}
