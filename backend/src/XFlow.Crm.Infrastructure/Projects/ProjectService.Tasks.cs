using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;

namespace XFlow.Crm.Infrastructure.Projects;

public sealed record ChecklistItem(string Text, bool Done);

public sealed record TaskHistoryEntry(long Id, string Action, string? Field, string? OldValue, string? NewValue, long? ChangedBy, string? ChangedByName, DateTime ChangedAt);

public sealed record TemplateItemDto(long Id, int SortOrder, string PhaseCode, string Title, string? SkillCode, int DurationDays, bool IsMilestone,
    bool RequiresCustomerApproval, string? ApprovalType, bool IsCustomerVisible);

public sealed record TemplateDetail(long Id, string Code, string Name, string ProductLine, bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt,
    IReadOnlyList<TemplateItemDto> Items, byte[]? RowVersion = null);

/// <summary>Full update of a checklist template; RowVersion (from GET) is required (409 when the template changed meanwhile).</summary>
public sealed record TemplateUpdateInput(string Name, string ProductLine, bool IsActive, IReadOnlyList<ProjectService.TemplateItemInput> Items,
    string? RowVersion = null);

/// <summary>Project task checklist (prj.ProjectTasks.ChecklistJson): <c>[{"text": "...", "done": false}]</c>.</summary>
public static class TaskChecklist
{
    public const int MaxItems = 100, MaxTextLength = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // stored readable (Vietnamese text); the value is data, never embedded in HTML
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Validates the shape and returns the normalized JSON (null when empty). Throws a validation error on <c>checklistJson</c>.</summary>
    public static string? Normalize(string? json) => Serialize(Parse(json));

    public static IReadOnlyList<ChecklistItem> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<ChecklistItem>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { throw Invalid("Checklist must be a JSON array of {text, done}."); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw Invalid("Checklist must be a JSON array of {text, done}.");
            if (doc.RootElement.GetArrayLength() > MaxItems) throw Invalid($"A checklist has at most {MaxItems} items.");
            var items = new List<ChecklistItem>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) throw Invalid("Each checklist item must be an object {text, done}.");
                string? text = null;
                var done = false;
                foreach (var p in e.EnumerateObject())
                {
                    if (p.NameEquals("text") || p.Name.Equals("text", StringComparison.OrdinalIgnoreCase))
                    {
                        if (p.Value.ValueKind != JsonValueKind.String) throw Invalid("Checklist item text must be a string.");
                        text = p.Value.GetString();
                    }
                    else if (p.Name.Equals("done", StringComparison.OrdinalIgnoreCase))
                    {
                        if (p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid("Checklist item 'done' must be true or false.");
                        done = p.Value.GetBoolean();
                    }
                    else throw Invalid($"Unknown checklist item property '{p.Name}'.");
                }
                text = text?.Trim();
                if (string.IsNullOrEmpty(text)) throw Invalid("Every checklist item needs a text.");
                if (text.Length > MaxTextLength) throw Invalid($"Checklist item text is at most {MaxTextLength} characters.");
                items.Add(new ChecklistItem(text, done));
            }
            return items;
        }
    }

    public static string? Serialize(IReadOnlyList<ChecklistItem> items) => items.Count == 0 ? null : JsonSerializer.Serialize(items, Json);

    /// <summary>Readable form for the history: "1/3: [x] A; [ ] B; [ ] C".</summary>
    public static string? Describe(string? json)
    {
        IReadOnlyList<ChecklistItem> items;
        try { items = Parse(json); } catch (ValidationException) { return json; }
        if (items.Count == 0) return null;
        return $"{items.Count(i => i.Done)}/{items.Count}: " + string.Join("; ", items.Select(i => (i.Done ? "[x] " : "[ ] ") + i.Text));
    }

    private static ValidationException Invalid(string message) => ValidationException.For("checklistJson", message);
}

/// <summary>Task people, checklist validation, change history and checklist-template administration.</summary>
public sealed partial class ProjectService
{
    public const int MaxCollaborators = 20;

    /// <summary>Normalizes the free-form fields of a task request (checklist JSON, collaborator ids) and validates their shape.</summary>
    private static UpsertTaskRequest NormalizeTask(UpsertTaskRequest r)
    {
        var collaborators = ParseCollaborators(r.CollaboratorIdsCsv);
        return r with
        {
            ChecklistJson = TaskChecklist.Normalize(r.ChecklistJson),
            CollaboratorIdsCsv = collaborators.Count == 0 ? null : string.Join(",", collaborators)
        };
    }

    public static IReadOnlyList<long> ParseCollaborators(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return Array.Empty<long>();
        var ids = new List<long>();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!long.TryParse(part, out var id) || id <= 0) throw ValidationException.For("collaboratorIdsCsv", "Collaborators must be a comma-separated list of user ids.");
            if (!ids.Contains(id)) ids.Add(id);
        }
        if (ids.Count > MaxCollaborators) throw ValidationException.For("collaboratorIdsCsv", $"At most {MaxCollaborators} collaborators.");
        return ids;
    }

    /// <summary>
    /// Approver and collaborators must be active staff who belong to the project (a member other than CUSTOMER / OBSERVER, or its manager).
    /// Only people newly put on the task are checked, so a member who later left the project does not block unrelated edits.
    /// </summary>
    private static async Task EnsureTaskPeopleAsync(SqlConnection c, IDbTransaction? tx, long projectId, long? pmId, long? approverId, IEnumerable<long> newCollaborators,
        long? previousApproverId)
    {
        async Task<bool> IsTeamMember(long uid) => await c.ExecuteScalarAsync<int>(@"
SELECT COUNT(*) FROM sec.Users u WHERE u.Id=@uid AND u.UserType='STAFF' AND u.IsActive=1 AND u.IsDeleted=0
  AND (@uid = @pmId OR EXISTS (SELECT 1 FROM prj.ProjectMembers m WHERE m.ProjectId=@projectId AND m.UserId=u.Id AND m.ProjectRole NOT IN ('CUSTOMER','OBSERVER')))",
            new { uid, pmId = pmId ?? -1, projectId }, tx) > 0;
        if (approverId is { } a && a != previousApproverId && !await IsTeamMember(a))
            throw ValidationException.For("approverUserId", "The approver must be an active staff member of this project.");
        foreach (var uid in newCollaborators)
            if (!await IsTeamMember(uid))
                throw ValidationException.For("collaboratorIdsCsv", $"Collaborator #{uid} must be an active staff member of this project.");
    }

    /// <summary>Tells newly added collaborators (not the actor, not the assignee who already got the assignment notice) about the task.</summary>
    private async Task NotifyCollaboratorsAsync(SqlConnection c, IDbTransaction tx, long projectId, long taskId, string title, IEnumerable<long> added, long? assigneeNotified, CancellationToken ct)
    {
        if (Notifier is not { } n) return;
        foreach (var uid in added.Where(u => u != _user.UserId && u != assigneeNotified).Distinct())
            await n.NotifyAsync(c, tx, uid, "PROJECT_TASK_ASSIGNED", $"Bạn được mời phối hợp công việc: {title}", null,
                $"/projects/{projectId}?task={taskId}", "PROJECT_TASK", taskId, ct);
    }

    // ------------------------------------------------------------------ history
    private sealed class TaskSnapRow
    {
        public long ProjectId { get; set; }
        public long? AssigneeUserId { get; set; }
        public long? ApproverUserId { get; set; }
        public string? CollaboratorIdsCsv { get; set; }
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public string? Phase { get; set; }
        public string? ParentTask { get; set; }
        public string? SkillCode { get; set; }
        public string? Assignee { get; set; }
        public string? Reviewer { get; set; }
        public string? Approver { get; set; }
        public string? Collaborators { get; set; }
        public string? StartDate { get; set; }
        public string? DueDate { get; set; }
        public string Priority { get; set; } = "";
        public string Status { get; set; } = "";
        public int ProgressPercent { get; set; }
        public bool IsMilestone { get; set; }
        public bool IsCustomerVisible { get; set; }
        public bool RequiresCustomerApproval { get; set; }
        public string? ApprovalType { get; set; }
        public string? ChecklistJson { get; set; }
        public string? InternalNote { get; set; }
    }

    private sealed record TaskSnapshot(TaskSnapRow Row, IReadOnlyList<(string Field, string? Value)> Values);

    private static async Task<TaskSnapshot?> TaskSnapshotAsync(SqlConnection c, IDbTransaction tx, long projectId, long taskId)
    {
        var r = await c.QuerySingleOrDefaultAsync<TaskSnapRow>(@"
SELECT t.ProjectId, t.AssigneeUserId, t.ApproverUserId, t.CollaboratorIdsCsv, t.Title, t.Description, ph.Name AS Phase, pt.Title AS ParentTask, t.SkillCode,
       a.FullName AS Assignee, rv.FullName AS Reviewer, ap.FullName AS Approver,
       STUFF((SELECT ', ' + u.FullName FROM sec.Users u
         WHERE ',' + REPLACE(ISNULL(t.CollaboratorIdsCsv, ''), ' ', '') + ',' LIKE '%,' + CAST(u.Id AS VARCHAR(20)) + ',%'
         ORDER BY u.FullName FOR XML PATH(''), TYPE).value('.', 'NVARCHAR(MAX)'), 1, 2, '') AS Collaborators,
       CONVERT(VARCHAR(10), t.StartDate, 23) AS StartDate, CONVERT(VARCHAR(10), t.DueDate, 23) AS DueDate, t.Priority, t.Status, t.ProgressPercent,
       t.IsMilestone, t.IsCustomerVisible, t.RequiresCustomerApproval, t.ApprovalType, t.ChecklistJson, t.InternalNote
FROM prj.ProjectTasks t
LEFT JOIN prj.ProjectPhases ph ON ph.Id=t.PhaseId LEFT JOIN prj.ProjectTasks pt ON pt.Id=t.ParentTaskId
LEFT JOIN sec.Users a ON a.Id=t.AssigneeUserId LEFT JOIN sec.Users rv ON rv.Id=t.ReviewerUserId LEFT JOIN sec.Users ap ON ap.Id=t.ApproverUserId
WHERE t.Id=@taskId AND t.ProjectId=@projectId AND t.IsDeleted=0", new { taskId, projectId }, tx);
        if (r is null) return null;
        static string? Cut(string? s, int n = 1000) => string.IsNullOrEmpty(s) ? null : s.Length <= n ? s : s[..(n - 1)] + "…";
        static string B(bool b) => b ? "true" : "false";
        return new TaskSnapshot(r, new (string, string?)[]
        {
            ("title", r.Title), ("description", Cut(r.Description)), ("phase", r.Phase), ("parentTask", r.ParentTask), ("skill", r.SkillCode),
            ("assignee", r.Assignee), ("reviewer", r.Reviewer), ("approver", r.Approver), ("collaborators", Cut(r.Collaborators)),
            ("startDate", r.StartDate), ("dueDate", r.DueDate), ("priority", r.Priority), ("status", r.Status), ("progress", r.ProgressPercent.ToString()),
            ("milestone", B(r.IsMilestone)), ("customerVisible", B(r.IsCustomerVisible)), ("requiresApproval", B(r.RequiresCustomerApproval)),
            ("approvalType", r.ApprovalType), ("checklist", Cut(TaskChecklist.Describe(r.ChecklistJson))), ("internalNote", Cut(r.InternalNote)),
        });
    }

    private static List<(string Field, string? Old, string? New)> Diff(TaskSnapshot before, TaskSnapshot after) =>
        before.Values.Zip(after.Values, (o, n) => (o.Field, Old: o.Value, New: n.Value)).Where(x => x.Old != x.New).ToList();

    /// <summary>Writes history rows (one per changed field, or one row for CREATE / DELETE) and the matching audit entry.</summary>
    private async Task WriteTaskHistoryAsync(SqlConnection c, IDbTransaction tx, long projectId, long taskId, string action,
        IReadOnlyList<(string Field, string? Old, string? New)> changes, string? summary, CancellationToken ct)
    {
        const string sql = @"INSERT INTO prj.ProjectTaskHistory (ProjectId, TaskId, Action, Field, OldValue, NewValue, ChangedBy)
VALUES (@projectId, @taskId, @action, @field, @old, @new, @uid)";
        if (changes.Count == 0)
            await c.ExecuteAsync(sql, new { projectId, taskId, action, field = (string?)null, old = (string?)null, @new = summary, uid = _user.UserId }, tx);
        foreach (var x in changes)
            await c.ExecuteAsync(sql, new { projectId, taskId, action, field = x.Field, old = x.Old, @new = x.New, uid = _user.UserId }, tx);
    }

    /// <summary>Change history of a task (newest first). Staff with access to the project only (customers never see it).</summary>
    public async Task<IReadOnlyList<TaskHistoryEntry>> GetTaskHistoryAsync(long projectId, long taskId, CancellationToken ct = default)
    {
        if (IsCustomer) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        var exists = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectTasks WHERE Id=@taskId AND ProjectId=@projectId", new { taskId, projectId });
        if (exists == 0) throw new NotFoundException("Task", taskId);
        return (await c.QueryAsync<TaskHistoryEntry>(new CommandDefinition(@"
SELECT h.Id, h.Action, h.Field, h.OldValue, h.NewValue, h.ChangedBy, u.FullName AS ChangedByName, h.ChangedAt
FROM prj.ProjectTaskHistory h LEFT JOIN sec.Users u ON u.Id=h.ChangedBy
WHERE h.TaskId=@taskId AND h.ProjectId=@projectId ORDER BY h.ChangedAt DESC, h.Id DESC", new { taskId, projectId }, cancellationToken: ct))).ToList();
    }

    // ------------------------------------------------------------------ checklist templates
    private void RequireTemplatesManage()
    {
        if (IsCustomer || !_user.Has(ProjectPermissions.TemplatesManage)) throw new ForbiddenException();
    }

    private static void ValidateTemplate(string? name, string? productLine, IReadOnlyList<TemplateItemInput>? items)
    {
        Validate(!string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 200, "name", "Name is required (max 200).");
        Validate(productLine is not null && ProductLines.All.Contains(productLine), "productLine", "Unknown product line.");
        Validate(items is { Count: > 0 and <= 300 }, "items", "Template needs 1..300 items.");
        foreach (var (i, idx) in items!.Select((x, k) => (x, k)))
        {
            Validate(StandardPhases.All.Any(p => p.Code == i.PhaseCode), $"items[{idx}].phaseCode", "Unknown phase.");
            Validate(!string.IsNullOrWhiteSpace(i.Title) && i.Title.Trim().Length <= 300, $"items[{idx}].title", "Title is required (max 300).");
            Validate(i.DurationDays is >= 1 and <= 365, $"items[{idx}].durationDays", "Duration must be 1..365 working days.");
            Validate(i.SkillCode is null || i.SkillCode.Length <= 50, $"items[{idx}].skillCode", "Skill code is at most 50 characters.");
            Validate(!i.RequiresCustomerApproval || (i.ApprovalType is not null && ApprovalTypeCodes.Contains(i.ApprovalType)), $"items[{idx}].approvalType",
                "An approval type is required when the customer must approve.");
            Validate(!i.RequiresCustomerApproval || i.IsCustomerVisible, $"items[{idx}].isCustomerVisible", "Items requiring customer approval must be visible to the customer.");
        }
    }

    private static readonly string[] ApprovalTypeCodes = { "SURVEY", "BUSINESS_DOCUMENT", "CONFIGURATION", "TEST_RESULT", "TRAINING", "UAT", "ACCEPTANCE", "HANDOVER", "OTHER" };

    private static async Task ReplaceTemplateItemsAsync(SqlConnection c, IDbTransaction tx, long id, IReadOnlyList<TemplateItemInput> items)
    {
        await c.ExecuteAsync("DELETE FROM prj.ChecklistTemplateItems WHERE TemplateId=@id", new { id }, tx);
        var order = 0;
        foreach (var i in items)
            await c.ExecuteAsync(@"INSERT INTO prj.ChecklistTemplateItems (TemplateId, SortOrder, PhaseCode, Title, SkillCode, DurationDays, IsMilestone, RequiresCustomerApproval, ApprovalType, IsCustomerVisible)
VALUES (@id, @ord, @PhaseCode, @title, @skill, @DurationDays, @IsMilestone, @RequiresCustomerApproval, @approvalType, @IsCustomerVisible)",
                new
                {
                    id, ord = ++order, i.PhaseCode, title = i.Title.Trim(), skill = string.IsNullOrWhiteSpace(i.SkillCode) ? null : i.SkillCode.Trim().ToUpperInvariant(),
                    i.DurationDays, i.IsMilestone, i.RequiresCustomerApproval, approvalType = i.RequiresCustomerApproval ? i.ApprovalType : null, i.IsCustomerVisible
                }, tx);
    }

    public async Task<TemplateDetail> GetTemplateAsync(long id, CancellationToken ct = default)
    {
        if (IsCustomer || !_user.Has(ProjectPermissions.View)) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        var t = await c.QuerySingleOrDefaultAsync<(long Id, string Code, string Name, string ProductLine, bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt, byte[] RowVersion)>(
            "SELECT Id, Code, Name, ProductLine, IsActive, CreatedAt, UpdatedAt, RowVersion FROM prj.ChecklistTemplates WHERE Id=@id", new { id });
        if (t.Id == 0) throw new NotFoundException("Checklist template", id);
        var items = (await c.QueryAsync<TemplateItemDto>(@"SELECT Id, SortOrder, PhaseCode, Title, SkillCode, DurationDays, IsMilestone, RequiresCustomerApproval, ApprovalType, IsCustomerVisible
FROM prj.ChecklistTemplateItems WHERE TemplateId=@id ORDER BY SortOrder", new { id })).ToList();
        return new TemplateDetail(t.Id, t.Code, t.Name, t.ProductLine, t.IsActive, t.CreatedAt, t.UpdatedAt, items, t.RowVersion);
    }

    /// <summary>Creates a checklist template. The code is permanent and unique (422 checklist_template_code_exists).</summary>
    public async Task<long> CreateTemplateAsync(TemplateInput t, CancellationToken ct = default)
    {
        RequireTemplatesManage();
        var code = t.Code?.Trim().ToUpperInvariant() ?? "";
        Validate(code.Length is > 0 and <= 50 && code.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'), "code", "Code is required (max 50; letters, digits, _ or -).");
        ValidateTemplate(t.Name, t.ProductLine, t.Items);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ChecklistTemplates WITH (UPDLOCK, HOLDLOCK) WHERE Code=@code", new { code }, tx) > 0)
            throw new BusinessRuleException("checklist_template_code_exists", $"A checklist template with code {code} already exists.");
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.ChecklistTemplates (Code, Name, ProductLine, IsActive, CreatedBy) OUTPUT INSERTED.Id
VALUES (@code, @name, @ProductLine, @IsActive, @uid)", new { code, name = t.Name.Trim(), t.ProductLine, t.IsActive, uid = _user.UserId }, tx);
        await ReplaceTemplateItemsAsync(c, tx, id, t.Items);
        await _audit.WriteAsync(c, tx, "CREATE", "CHECKLIST_TEMPLATE", id, null, new { code, t.Name, t.ProductLine, t.IsActive, items = t.Items.Count }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Checklist template {Code} created with {Items} items", code, t.Items.Count);
        return id;
    }

    /// <summary>Updates name, product line, active flag and the items (fully replaced). Projects already planned are not affected.</summary>
    public async Task UpdateTemplateAsync(long id, TemplateUpdateInput t, CancellationToken ct = default)
    {
        RequireTemplatesManage();
        ValidateTemplate(t.Name, t.ProductLine, t.Items);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await Data.Concurrency.CheckAsync(c, tx, "prj.ChecklistTemplates", id, t.RowVersion, "checklist template", ct);
        var old = await c.QuerySingleOrDefaultAsync<(long Id, string Name, string ProductLine, bool IsActive, int Items)>(@"
SELECT Id, Name, ProductLine, IsActive, (SELECT COUNT(*) FROM prj.ChecklistTemplateItems i WHERE i.TemplateId=t.Id) FROM prj.ChecklistTemplates t WITH (UPDLOCK) WHERE Id=@id", new { id }, tx);
        if (old.Id == 0) throw new NotFoundException("Checklist template", id);
        await c.ExecuteAsync("UPDATE prj.ChecklistTemplates SET Name=@name, ProductLine=@ProductLine, IsActive=@IsActive, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, name = t.Name.Trim(), t.ProductLine, t.IsActive, uid = _user.UserId }, tx);
        await ReplaceTemplateItemsAsync(c, tx, id, t.Items);
        await _audit.WriteAsync(c, tx, "UPDATE", "CHECKLIST_TEMPLATE", id, new { old.Name, old.ProductLine, old.IsActive, items = old.Items },
            new { t.Name, t.ProductLine, t.IsActive, items = t.Items.Count }, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Deactivates a template: it is no longer offered for new projects (existing plans keep their tasks). Reactivate with PUT.</summary>
    public async Task DeactivateTemplateAsync(long id, CancellationToken ct = default)
    {
        RequireTemplatesManage();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var active = await c.ExecuteScalarAsync<bool?>("SELECT IsActive FROM prj.ChecklistTemplates WITH (UPDLOCK) WHERE Id=@id", new { id }, tx);
        if (active is null) throw new NotFoundException("Checklist template", id);
        if (active == true)
        {
            await c.ExecuteAsync("UPDATE prj.ChecklistTemplates SET IsActive=0, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id", new { id, uid = _user.UserId }, tx);
            await _audit.WriteAsync(c, tx, "DEACTIVATE", "CHECKLIST_TEMPLATE", id, new { IsActive = true }, new { IsActive = false }, ct);
        }
        await tx.CommitAsync(ct);
    }
}
