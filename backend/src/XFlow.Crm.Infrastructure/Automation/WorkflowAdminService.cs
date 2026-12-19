using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Automation;

public sealed class WorkflowInput
{
    public string? Code { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? TriggerEvent { get; set; }
    public JsonElement? Definition { get; set; }
    public int? MaxRunsPerEntityPerDay { get; set; }
    public string? RowVersion { get; set; }
    /// <summary>Settings of scheduler triggers: customer.inactive {inactiveDays}; schedule.fired {frequency, time, dayOfWeek, dayOfMonth}.</summary>
    public JsonElement? TriggerConfig { get; set; }
}

public sealed record WorkflowListItem(long Id, string Code, string Name, string? Description, string TriggerEvent, int VersionNo, string Status,
    bool IsSystem, int MaxRunsPerEntityPerDay, DateTime? ApprovedAt, DateTime CreatedAt, DateTime? UpdatedAt, int RunsLast30Days,
    int FailedLast30Days, DateTime? LastRunAt);

public sealed record WorkflowDetail(long Id, string Code, string Name, string? Description, string TriggerEvent, int VersionNo, string Status,
    bool IsSystem, int MaxRunsPerEntityPerDay, long? ApprovedBy, DateTime? ApprovedAt, DateTime CreatedAt, DateTime? UpdatedAt,
    JsonElement Definition, string RowVersion, JsonElement? TriggerConfig = null, DateTime? NextRunAt = null);

public sealed record WorkflowVersionItem(long Id, int VersionNo, string TriggerEvent, JsonElement Definition, DateTime CreatedAt, long? CreatedBy,
    string? Name = null, int? MaxRunsPerEntityPerDay = null, JsonElement? TriggerConfig = null, DateTime? PublishedAt = null, long? PublishedBy = null,
    string? PublishedByName = null, string? CreatedByName = null, int? RolledBackFromVersionNo = null, bool IsCurrent = false);

public sealed record ExecutionListItem(long Id, long WorkflowId, string WorkflowCode, string WorkflowName, int VersionNo, long? DomainEventId,
    string EntityType, long EntityId, string Status, string? CurrentNodeId, DateTime? ResumeAt, int StepCount, bool IsTestRun, string? Error,
    DateTime StartedAt, DateTime? FinishedAt, long? RerunOfExecutionId, long? RerunBy, string? TriggerEvent);

public sealed record ExecutionLogItem(long Id, string NodeId, string NodeType, string Status, string? Message, DateTime CreatedAt);

public sealed record ExecutionMessageItem(long Id, string Channel, string Purpose, string Recipient, string? TemplateCode, string? Subject, string Status,
    string? BlockReason, string? Error, DateTime CreatedAt, DateTime? SentAt);

public sealed record ExecutionDetail(ExecutionListItem Execution, IReadOnlyList<ExecutionLogItem> Logs, IReadOnlyList<ExecutionMessageItem> Messages,
    JsonElement? Context, IReadOnlyList<ExecutionResultItem>? Results = null, IReadOnlyList<ExecutionListItem>? Reruns = null);

public sealed partial class WorkflowAdminService
{
    private static readonly Regex CodeRegex = new("^[A-Z][A-Z0-9_]{2,79}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions DefJson = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IServiceProvider _sp;

    public WorkflowAdminService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, IClock clock, IServiceProvider sp)
    { _db = db; _audit = audit; _user = user; _clock = clock; _sp = sp; }

    // ------------------------------------------------------------------ queries
    public async Task<PagedResult<WorkflowListItem>> ListAsync(PageRequest page, string? status, string? triggerEvent, CancellationToken ct)
    {
        var sort = page.SortBy?.ToLowerInvariant() switch
        {
            "name" => "w.Name", "code" => "w.Code", "status" => "w.Status", "triggerevent" => "w.TriggerEvent", "createdat" => "w.CreatedAt",
            _ => "COALESCE(w.UpdatedAt, w.CreatedAt)"
        } + (page.SortDesc ? " DESC" : " ASC");
        var where = "w.IsDeleted=0 AND (@status IS NULL OR w.Status=@status) AND (@triggerEvent IS NULL OR w.TriggerEvent=@triggerEvent)" +
                    " AND (@search IS NULL OR w.Name LIKE @like OR w.Code LIKE @like)";
        var p = new { status, triggerEvent, search = page.Search, like = $"%{page.Search}%", since = _clock.UtcNow.AddDays(-30), page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM wf.Workflows w WHERE {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<WorkflowListItem>(new CommandDefinition($@"
SELECT w.Id, w.Code, w.Name, w.Description, w.TriggerEvent, w.VersionNo, w.Status, w.IsSystem, w.MaxRunsPerEntityPerDay, w.ApprovedAt, w.CreatedAt, w.UpdatedAt,
    (SELECT COUNT(*) FROM wf.WorkflowExecutions e WHERE e.WorkflowId=w.Id AND e.IsTestRun=0 AND e.StartedAt >= @since) AS RunsLast30Days,
    (SELECT COUNT(*) FROM wf.WorkflowExecutions e WHERE e.WorkflowId=w.Id AND e.IsTestRun=0 AND e.Status='FAILED' AND e.StartedAt >= @since) AS FailedLast30Days,
    (SELECT MAX(e.StartedAt) FROM wf.WorkflowExecutions e WHERE e.WorkflowId=w.Id AND e.IsTestRun=0) AS LastRunAt
FROM wf.Workflows w WHERE {where} ORDER BY {sort} OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<WorkflowListItem>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    public async Task<WorkflowDetail> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    private static async Task<WorkflowDetail> GetAsync(SqlConnection conn, SqlTransaction? tx, long id, CancellationToken ct)
    {
        var r = await conn.QueryFirstOrDefaultAsync(new CommandDefinition(@"
SELECT Id, Code, Name, Description, TriggerEvent, VersionNo, Status, IsSystem, MaxRunsPerEntityPerDay, ApprovedBy, ApprovedAt, CreatedAt, UpdatedAt,
    DefinitionJson, RowVersion, TriggerConfigJson FROM wf.Workflows WHERE Id=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct));
        if (r is null) throw new NotFoundException("Workflow", id);
        var triggerJson = (string?)r.TriggerConfigJson;
        var settings = TriggerConfig.Parse(triggerJson);
        return new WorkflowDetail((long)r.Id, (string)r.Code, (string)r.Name, (string?)r.Description, (string)r.TriggerEvent, (int)r.VersionNo,
            (string)r.Status, (bool)r.IsSystem, (int)r.MaxRunsPerEntityPerDay, (long?)r.ApprovedBy, (DateTime?)r.ApprovedAt, (DateTime)r.CreatedAt,
            (DateTime?)r.UpdatedAt, ParseJson((string)r.DefinitionJson), Convert.ToBase64String((byte[])r.RowVersion),
            triggerJson is null ? null : ParseJson(triggerJson),
            (string)r.TriggerEvent == ExtTriggers.Schedule && (string)r.Status == "ACTIVE" && settings is not null ? ScheduleCalculator.NextOccurrenceUtc(settings, DateTime.UtcNow) : null);
    }

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    // ------------------------------------------------------------------ commands
    public async Task<WorkflowDetail> CreateAsync(WorkflowInput input, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (code, name, trigger, defJson, maxRuns, triggerJson) = await ValidateAsync(conn, input, requireCode: true, ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM wf.Workflows WHERE Code=@code AND IsDeleted=0", new { code }, tx, cancellationToken: ct)) > 0)
            throw new ConflictException($"Workflow code '{code}' already exists.");
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, TriggerConfigJson, DefinitionJson, VersionNo, Status, MaxRunsPerEntityPerDay, CreatedBy)
OUTPUT INSERTED.Id VALUES (@code, @name, @desc, @trigger, @triggerJson, @defJson, 1, 'DRAFT', @maxRuns, @uid)",
            new { code, name, desc = input.Description, trigger, triggerJson, defJson, maxRuns, uid = _user.UserId }, tx, cancellationToken: ct));
        await InsertVersionAsync(conn, tx, id, 1, name, trigger, triggerJson, defJson, maxRuns, published: false, rolledBackFrom: null, ct);
        await _audit.WriteAsync(conn, tx, "CREATE", "WORKFLOW", id, null, new { code, name, trigger, versionNo = 1 }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    public async Task<WorkflowDetail> UpdateAsync(long id, WorkflowInput input, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (code, name, trigger, defJson, maxRuns, triggerJson) = await ValidateAsync(conn, input, requireCode: false, ct);
        if (string.IsNullOrWhiteSpace(input.RowVersion)) throw ValidationException.For("rowVersion", "rowVersion is required");
        byte[] rv;
        try { rv = Convert.FromBase64String(input.RowVersion); } catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion is invalid"); }

        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var cur = await conn.QueryFirstOrDefaultAsync<(long Id, string Code, string Status, int VersionNo, bool IsSystem, byte[] RowVersion, string Name, string TriggerEvent)>(
            new CommandDefinition("SELECT Id, Code, Status, VersionNo, IsSystem, RowVersion, Name, TriggerEvent FROM wf.Workflows WITH (UPDLOCK) WHERE Id=@id AND IsDeleted=0",
                new { id }, tx, cancellationToken: ct));
        if (cur.Id == 0) throw new NotFoundException("Workflow", id);
        if (!cur.RowVersion.SequenceEqual(rv)) throw new ConflictException("The workflow was modified by someone else. Reload and try again.");
        if (code is not null && code != cur.Code)
        {
            if (cur.IsSystem) throw new BusinessRuleException("system_workflow", "The code of a system workflow cannot be changed.");
            if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM wf.Workflows WHERE Code=@code AND IsDeleted=0 AND Id<>@id", new { code, id }, tx, cancellationToken: ct)) > 0)
                throw new ConflictException($"Workflow code '{code}' already exists.");
        }
        var version = cur.VersionNo + 1;
        var canApprove = _user.Has(Permissions.AutomationApprove);
        var status = cur.Status == "ACTIVE" && !canApprove ? "DRAFT" : cur.Status;
        // publishing straight to ACTIVE: Zalo ZNS templates that must be mapped are checked like on activation
        if (status == "ACTIVE" && await Messaging.ZaloSms.ZaloNoticeWorkflowService.MappingErrorsAsync(conn, tx, WorkflowDefinition.Parse(defJson), ct) is { Count: > 0 } zaloErrors)
            throw new ValidationException("Workflow definition is invalid", new Dictionary<string, string[]> { ["definition"] = zaloErrors.ToArray() });
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE wf.Workflows SET Code=@code, Name=@name, Description=@desc, TriggerEvent=@trigger, TriggerConfigJson=@triggerJson, DefinitionJson=@defJson, VersionNo=@version, Status=@status,
    MaxRunsPerEntityPerDay=@maxRuns, ApprovedBy=CASE WHEN @status='ACTIVE' THEN @uid ELSE NULL END,
    ApprovedAt=CASE WHEN @status='ACTIVE' THEN SYSUTCDATETIME() ELSE NULL END, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id", new { id, code = code ?? cur.Code, name, desc = input.Description, trigger, triggerJson, defJson, version, status, maxRuns, uid = _user.UserId }, tx, cancellationToken: ct));
        // saving an ACTIVE workflow with automation.approve publishes the new version right away
        await InsertVersionAsync(conn, tx, id, version, name, trigger, triggerJson, defJson, maxRuns, published: status == "ACTIVE", rolledBackFrom: null, ct);
        await _audit.WriteAsync(conn, tx, "UPDATE", "WORKFLOW", id, new { cur.Name, cur.TriggerEvent, cur.Status, cur.VersionNo },
            new { name, trigger, status, versionNo = version }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var cur = await GetAsync(conn, tx, id, ct);
        if (cur.IsSystem) throw new BusinessRuleException("system_workflow", "System workflows cannot be deleted; pause them instead.");
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE wf.Workflows SET IsDeleted=1, Status='ARCHIVED', UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id;
UPDATE wf.WorkflowExecutions SET Status='CANCELLED', FinishedAt=SYSUTCDATETIME(), ResumeAt=NULL, Error=N'Workflow deleted' WHERE WorkflowId=@id AND Status='WAITING';",
            new { id, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "DELETE", "WORKFLOW", id, new { cur.Code, cur.Status }, null, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<WorkflowDetail> SetStatusAsync(long id, string target, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var cur = await GetAsync(conn, tx, id, ct);
        if (target == "ACTIVE")
        {
            var def = WorkflowDefinition.Parse(cur.Definition.GetRawText());
            var errors = WorkflowConfigValidator.Validate(def, cur.TriggerEvent).Concat(await TemplateErrorsAsync(conn, tx, def, ct))
                .Concat(TriggerConfig.Validate(cur.TriggerEvent, TriggerConfig.Parse(cur.TriggerConfig)))
                .Concat(await Messaging.ZaloSms.ZaloNoticeWorkflowService.MappingErrorsAsync(conn, tx, def, ct)).ToList();
            if (errors.Count > 0) throw new ValidationException("Workflow definition is invalid", new Dictionary<string, string[]> { ["definition"] = errors.ToArray() });
        }
        if (cur.Status == target) { await tx.RollbackAsync(ct); return cur; }
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE wf.Workflows SET Status=@target, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid,
    ApprovedBy=CASE WHEN @target='ACTIVE' THEN @uid ELSE ApprovedBy END, ApprovedAt=CASE WHEN @target='ACTIVE' THEN SYSUTCDATETIME() ELSE ApprovedAt END
WHERE Id=@id", new { id, target, uid = _user.UserId }, tx, cancellationToken: ct));
        if (target == "ACTIVE") await MarkPublishedAsync(conn, tx, id, cur.VersionNo, ct);
        await _audit.WriteAsync(conn, tx, target == "ACTIVE" ? "ACTIVATE" : "PAUSE", "WORKFLOW", id, new { cur.Status }, new { Status = target, cur.VersionNo }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    private async Task<(string? Code, string Name, string Trigger, string DefJson, int MaxRuns, string? TriggerJson)> ValidateAsync(SqlConnection conn, WorkflowInput input,
        bool requireCode, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var code = input.Code?.Trim().ToUpperInvariant();
        if (requireCode || code is not null)
            if (code is null || !CodeRegex.IsMatch(code)) errors["code"] = new[] { "Code must be 3-80 characters: A-Z, 0-9, underscore, starting with a letter" };
        var name = input.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) errors["name"] = new[] { "Name is required (max 200 characters)" };
        if (input.Description is { Length: > 2000 }) errors["description"] = new[] { "Description is too long (max 2000)" };
        var trigger = input.TriggerEvent?.Trim() ?? "";
        if (!ExtTriggers.IsKnown(trigger)) errors["triggerEvent"] = new[] { $"Unknown trigger event '{trigger}'" };
        var triggerSettings = TriggerConfig.Parse(input.TriggerConfig);
        if (TriggerConfig.Validate(trigger, triggerSettings) is { Count: > 0 } triggerErrors) errors["triggerConfig"] = triggerErrors.ToArray();
        var maxRuns = input.MaxRunsPerEntityPerDay ?? 5;
        if (maxRuns is < 1 or > 1000) errors["maxRunsPerEntityPerDay"] = new[] { "Must be between 1 and 1000" };
        string defJson = "";
        if (input.Definition is not { ValueKind: JsonValueKind.Object } d) errors["definition"] = new[] { "definition (object with start and nodes) is required" };
        else
        {
            try
            {
                var def = WorkflowDefinition.Parse(d.GetRawText());
                var defErrors = WorkflowConfigValidator.Validate(def, ExtTriggers.IsKnown(trigger) ? trigger : null).ToList();
                defErrors.AddRange(await TemplateErrorsAsync(conn, null, def, ct));
                if (defErrors.Count > 0) errors["definition"] = defErrors.ToArray();
                defJson = JsonSerializer.Serialize(def, DefJson);
            }
            catch (JsonException ex) { errors["definition"] = new[] { "Invalid definition JSON: " + ex.Message }; }
        }
        if (errors.Count > 0) throw new ValidationException("Workflow is invalid", errors);
        return (code, name!, trigger, defJson, maxRuns, TriggerConfig.Serialize(trigger, triggerSettings));
    }

    private static async Task<IEnumerable<string>> TemplateErrorsAsync(SqlConnection conn, SqlTransaction? tx, WorkflowDefinition def, CancellationToken ct)
    {
        var refs = def.Nodes.Where(n => n.Type is NodeTypes.SendEmail or NodeTypes.SendSms or NodeTypes.SendZalo && n.Str("template") is not null)
            .Select(n => (n.Id, Template: n.Str("template")!, Channel: n.Type switch { NodeTypes.SendEmail => Channels.Email, NodeTypes.SendSms => Channels.Sms, _ => Channels.Zalo }))
            .ToList();
        var errors = new List<string>();
        foreach (var r in refs)
        {
            var exists = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.MessageTemplates WHERE Code=@Template AND Channel=@Channel AND IsDeleted=0", new { r.Template, r.Channel }, tx, cancellationToken: ct));
            if (exists == 0) errors.Add($"Node '{r.Id}': template '{r.Template}' does not exist for channel {r.Channel}");
        }
        return errors;
    }

    // ------------------------------------------------------------------ executions
    private const string ExecSelect = @"SELECT e.Id, e.WorkflowId, w.Code AS WorkflowCode, w.Name AS WorkflowName, e.VersionNo, e.DomainEventId, e.EntityType, e.EntityId,
    e.Status, e.CurrentNodeId, e.ResumeAt, e.StepCount, e.IsTestRun, e.Error, e.StartedAt, e.FinishedAt, e.RerunOfExecutionId, e.RerunBy, w.TriggerEvent
FROM wf.WorkflowExecutions e JOIN wf.Workflows w ON w.Id = e.WorkflowId";

    public async Task<ExecutionDetail> GetExecutionAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var exec = await conn.QueryFirstOrDefaultAsync<ExecutionListItem>(new CommandDefinition($"{ExecSelect} WHERE e.Id=@id", new { id }, cancellationToken: ct))
                   ?? throw new NotFoundException("WorkflowExecution", id);
        var logs = await conn.QueryAsync<ExecutionLogItem>(new CommandDefinition(
            "SELECT Id, NodeId, NodeType, Status, Message, CreatedAt FROM wf.WorkflowExecutionLogs WHERE ExecutionId=@id ORDER BY Id", new { id }, cancellationToken: ct));
        var msgs = await conn.QueryAsync<ExecutionMessageItem>(new CommandDefinition(@"SELECT Id, Channel, Purpose, Recipient, TemplateCode, Subject, Status, BlockReason,
    Error, CreatedAt, SentAt FROM mkt.MessageDeliveryLogs WHERE WorkflowExecutionId=@id ORDER BY Id", new { id }, cancellationToken: ct));
        var ctxJson = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT ContextJson FROM wf.WorkflowExecutions WHERE Id=@id", new { id }, cancellationToken: ct));
        var results = await conn.QueryAsync<ExecutionResultItem>(new CommandDefinition(
            "SELECT Id, NodeId, NodeType, ResultType, ResultId, Summary, CreatedAt FROM wf.WorkflowActionResults WHERE ExecutionId=@id ORDER BY Id", new { id }, cancellationToken: ct));
        var reruns = await conn.QueryAsync<ExecutionListItem>(new CommandDefinition($"{ExecSelect} WHERE e.RerunOfExecutionId=@id ORDER BY e.Id", new { id }, cancellationToken: ct));
        return new ExecutionDetail(exec, logs.ToList(), msgs.ToList(), ctxJson is null ? null : ParseJson(ctxJson), results.ToList(), reruns.ToList());
    }
}
