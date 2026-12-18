using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

/// <summary>ITaskWriter implementation: inserts crm.Tasks, idempotent on SourceKey (returns the existing task id).</summary>
public sealed class TaskWriter : ITaskWriter
{
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    public TaskWriter(ICurrentUser user, IAuditWriter audit) { _user = user; _audit = audit; }

    public async Task<long> CreateAsync(IDbConnection conn, IDbTransaction? tx, CreateTaskCommand cmd, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cmd.Title)) throw ValidationException.For("title", "Task title is required.");
        var priority = CrmSql.Upper(cmd.Priority) ?? "MEDIUM";
        if (!CrmCodes.In(priority, CrmCodes.Priorities)) throw ValidationException.For("priority", $"Invalid priority '{cmd.Priority}'.");
        var sourceKey = CrmSql.Trim(cmd.SourceKey, 200);
        if (sourceKey is not null)
        {
            // UPDLOCK+HOLDLOCK takes a key-range lock so two concurrent writers with the same key cannot both insert.
            var existing = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT Id FROM crm.Tasks WITH (UPDLOCK, HOLDLOCK) WHERE SourceKey = @sourceKey", new { sourceKey }, tx, cancellationToken: ct));
            if (existing is not null) return existing.Value;
        }
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Tasks (Title, Description, TaskType, EntityType, EntityId, AssigneeUserId, DueAt, Priority, SourceKey, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@Title, @Description, @TaskType, @EntityType, @EntityId, @AssigneeUserId, @DueAt, @Priority, @SourceKey, @CreatedBy)",
            new
            {
                Title = CrmSql.Trim(cmd.Title, 300), Description = CrmSql.Trim(cmd.Description, 4000),
                TaskType = CrmSql.Trim(CrmSql.Upper(cmd.TaskType), 30) ?? "GENERAL", EntityType = CrmSql.Trim(CrmSql.Upper(cmd.EntityType), 30),
                cmd.EntityId, cmd.AssigneeUserId, cmd.DueAt, Priority = priority, SourceKey = sourceKey, CreatedBy = _user.UserId
            }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "task.created", "TASK", id, null, new { cmd.Title, cmd.TaskType, cmd.EntityType, cmd.EntityId, cmd.AssigneeUserId, cmd.DueAt, priority, sourceKey }, ct);
        return id;
    }
}

public sealed class TaskDto
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string TaskType { get; set; } = "";
    public string? EntityType { get; set; }
    public long? EntityId { get; set; }
    public long? AssigneeUserId { get; set; }
    public string? AssigneeName { get; set; }
    public DateTime? DueAt { get; set; }
    public string Priority { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime? CompletedAt { get; set; }
    public string? SourceKey { get; set; }
    public bool IsOverdue { get; set; }
    public DateTime CreatedAt { get; set; }
    public long? CreatedBy { get; set; }
    public byte[]? RowVersion { get; set; }
}

public sealed record TaskQuery(string? Assignee, string? Status, string? EntityType, long? EntityId, bool? Overdue, DateTime? DueFrom = null, DateTime? DueTo = null);

public sealed record TaskInput(string Title, string? Description, string? TaskType, string? EntityType, long? EntityId,
    long? AssigneeUserId, DateTime? DueAt, string? Priority, string? RowVersion);

public sealed class TaskService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly ITaskWriter _writer;
    private readonly IClock _clock;
    private readonly ILogger<TaskService> _log;

    public TaskService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, ITaskWriter writer, IClock clock, ILogger<TaskService> log)
    { _db = db; _user = user; _audit = audit; _writer = writer; _clock = clock; _log = log; }

    private const string Select = @"
SELECT t.Id, t.Title, t.Description, t.TaskType, t.EntityType, t.EntityId, t.AssigneeUserId, u.FullName AS AssigneeName, t.DueAt,
       t.Priority, t.Status, t.CompletedAt, t.SourceKey,
       CAST(CASE WHEN t.Status IN ('OPEN','IN_PROGRESS') AND t.DueAt < @now THEN 1 ELSE 0 END AS BIT) AS IsOverdue,
       t.CreatedAt, t.CreatedBy, t.RowVersion
FROM crm.Tasks t LEFT JOIN sec.Users u ON u.Id = t.AssigneeUserId";

    /// <summary>Tasks are visible to their assignee/creator and, by data scope, to managers of the assignee.</summary>
    private (string Sql, DynamicParameters P) Scope()
    {
        var (sql, p) = DataScopeFilter.For(_user, "t.AssigneeUserId");
        p.Add("__me", _user.UserId ?? -1);
        return ($"({sql} OR t.CreatedBy = @__me)", p);
    }

    public async Task<PagedResult<TaskDto>> ListAsync(TaskQuery q, PageRequest page, CancellationToken ct)
    {
        var (scope, p) = Scope();
        var where = new List<string> { "t.IsDeleted = 0", scope };
        p.Add("now", _clock.UtcNow);
        if (!string.IsNullOrWhiteSpace(q.Assignee))
        {
            if (q.Assignee.Equals("me", StringComparison.OrdinalIgnoreCase)) { where.Add("t.AssigneeUserId = @assignee"); p.Add("assignee", _user.UserId ?? -1); }
            else if (long.TryParse(q.Assignee, out var a)) { where.Add("t.AssigneeUserId = @assignee"); p.Add("assignee", a); }
            else throw ValidationException.For("assignee", "assignee must be 'me' or a user id.");
        }
        if (!string.IsNullOrWhiteSpace(q.Status)) { where.Add("t.Status = @status"); p.Add("status", q.Status.Trim().ToUpperInvariant()); }
        if (!string.IsNullOrWhiteSpace(q.EntityType)) { where.Add("t.EntityType = @entityType"); p.Add("entityType", q.EntityType.Trim().ToUpperInvariant()); }
        if (q.EntityId is not null) { where.Add("t.EntityId = @entityId"); p.Add("entityId", q.EntityId); }
        if (q.Overdue == true) where.Add("t.Status IN ('OPEN','IN_PROGRESS') AND t.DueAt < @now");
        if (q.DueFrom is not null && q.DueTo is not null && q.DueFrom >= q.DueTo) throw ValidationException.For("dueFrom", "'dueFrom' must be before 'dueTo'.");
        if (q.DueFrom is not null) { where.Add("t.DueAt >= @dueFrom"); p.Add("dueFrom", q.DueFrom); }
        if (q.DueTo is not null) { where.Add("t.DueAt < @dueTo"); p.Add("dueTo", q.DueTo); }
        if (CrmSql.LikePattern(page.Search) is { } like) { where.Add("(t.Title LIKE @like ESCAPE '\\' OR t.Description LIKE @like ESCAPE '\\')"); p.Add("like", like); }
        var order = CrmSql.OrderBy(page.SortBy, page.SortDesc, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["dueAt"] = "t.DueAt", ["createdAt"] = "t.CreatedAt", ["priority"] = "CASE t.Priority WHEN 'HIGH' THEN 3 WHEN 'MEDIUM' THEN 2 ELSE 1 END", ["title"] = "t.Title", ["status"] = "t.Status"
        }, "t.CreatedAt");
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        var w = string.Join(" AND ", where);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Tasks t WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<TaskDto>(new CommandDefinition($"{Select} WHERE {w} ORDER BY {order}, t.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<TaskDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<TaskDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    private async Task<TaskDto> GetAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = Scope();
        p.Add("id", id); p.Add("now", _clock.UtcNow);
        return await conn.QuerySingleOrDefaultAsync<TaskDto>(new CommandDefinition($"{Select} WHERE t.Id = @id AND t.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct))
               ?? throw new NotFoundException("Task", id);
    }

    public async Task<TaskDto> CreateAsync(TaskInput input, CancellationToken ct)
    {
        Validate(input);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var assignee = input.AssigneeUserId ?? _user.UserId;
        if (assignee is not null) await EnsureActiveUserAsync(conn, tx, assignee.Value, ct);
        var id = await _writer.CreateAsync(conn, tx, new CreateTaskCommand(input.Title, input.Description, input.TaskType ?? "GENERAL",
            input.EntityType, input.EntityId, assignee, input.DueAt, input.Priority ?? "MEDIUM"), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Task {TaskId} created by {UserId}", id, _user.UserId);
        return await GetAsync(id, ct);
    }

    public async Task<TaskDto> UpdateAsync(long id, TaskInput input, CancellationToken ct)
    {
        Validate(input);
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        if (input.AssigneeUserId is not null) await EnsureActiveUserAsync(conn, tx, input.AssigneeUserId.Value, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Tasks SET Title=@Title, Description=@Description, TaskType=@TaskType, EntityType=@EntityType, EntityId=@EntityId,
  AssigneeUserId=@AssigneeUserId, DueAt=@DueAt, Priority=@Priority, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new
            {
                id, rv, now = _clock.UtcNow, me = _user.UserId, Title = CrmSql.Trim(input.Title, 300), Description = CrmSql.Trim(input.Description, 4000),
                TaskType = CrmSql.Trim(CrmSql.Upper(input.TaskType), 30) ?? old.TaskType, EntityType = CrmSql.Upper(input.EntityType), input.EntityId,
                AssigneeUserId = input.AssigneeUserId ?? old.AssigneeUserId, input.DueAt, Priority = CrmSql.Upper(input.Priority) ?? old.Priority
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The task was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "task.updated", "TASK", id, old, input with { RowVersion = null }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    public Task<TaskDto> CompleteAsync(long id, CancellationToken ct) => SetStatusAsync(id, "DONE", ct);

    public async Task<TaskDto> SetStatusAsync(long id, string status, CancellationToken ct)
    {
        status = CrmSql.Upper(status) ?? "";
        if (!CrmCodes.In(status, CrmCodes.TaskStatuses)) throw ValidationException.For("status", $"Invalid task status '{status}'.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        if (old.Status == status) { await tx.CommitAsync(ct); return old; }
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Tasks SET Status=@status, CompletedAt = CASE WHEN @status='DONE' THEN @now ELSE NULL END, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, status, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "task.status_changed", "TASK", id, new { old.Status }, new { Status = status }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Tasks SET IsDeleted=1, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "task.deleted", "TASK", id, old, null, ct);
        await tx.CommitAsync(ct);
    }

    private static void Validate(TaskInput i)
    {
        if (string.IsNullOrWhiteSpace(i.Title)) throw ValidationException.For("title", "Title is required.");
        if (i.Priority is not null && !CrmCodes.In(CrmSql.Upper(i.Priority), CrmCodes.Priorities)) throw ValidationException.For("priority", "Invalid priority.");
        if ((i.EntityType is null) != (i.EntityId is null)) throw ValidationException.For("entityType", "entityType and entityId must be provided together.");
    }

    internal static async Task EnsureActiveUserAsync(IDbConnection conn, IDbTransaction? tx, long userId, CancellationToken ct)
    {
        var ok = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sec.Users WHERE Id=@userId AND IsActive=1 AND IsDeleted=0 AND UserType='STAFF'", new { userId }, tx, cancellationToken: ct));
        if (ok == 0) throw ValidationException.For("userId", $"User {userId} is not an active staff user.");
    }
}
