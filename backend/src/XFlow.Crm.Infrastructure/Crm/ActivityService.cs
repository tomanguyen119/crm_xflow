using System.Data;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

public sealed class ActivityDto
{
    public long Id { get; set; }
    public string EntityType { get; set; } = "";
    public long EntityId { get; set; }
    public long? CustomerId { get; set; }
    public string ActivityType { get; set; } = "";
    public string Subject { get; set; } = "";
    public string? Content { get; set; }
    public string? Outcome { get; set; }
    public DateTime ActivityAt { get; set; }
    public int? DurationMinutes { get; set; }
    public long? UserId { get; set; }
    public string? UserName { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>PLANNED (calendar item), DONE (interaction happened) or CANCELLED.</summary>
    public string Status { get; set; } = "DONE";
    public string? Location { get; set; }
    /// <summary>Planned activities only: remind the owner this many minutes before ActivityAt.</summary>
    public int? ReminderMinutes { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    /// <summary>Display name of the parent record (lead / customer / contact / opportunity / quotation / contract).</summary>
    public string? EntityName { get; set; }
    public byte[]? RowVersion { get; set; }
}

/// <summary>
/// From / To filter ActivityAt (UTC, half-open [From, To)); UserId = the activity owner ("mine" in the calendar);
/// Status / ActivityType filter exactly.
/// </summary>
public sealed record ActivityQuery(string? EntityType, long? EntityId, long? CustomerId, DateTime? From = null, DateTime? To = null,
    long? UserId = null, string? Status = null, string? ActivityType = null);

public sealed record ActivityInput(string EntityType, long EntityId, string ActivityType, string Subject, string? Content, string? Outcome,
    DateTime? ActivityAt, int? DurationMinutes, string? Status = null, string? Location = null, int? ReminderMinutes = null, string? RowVersion = null);

public sealed record ActivityCompleteInput(string? Outcome, string? RowVersion);

/// <summary>Interaction log for leads, customers, contacts and opportunities. Access follows the parent record's data scope.</summary>
public sealed class ActivityService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly IEventPublisher? _events;

    public ActivityService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, IEventPublisher? events = null)
    { _db = db; _user = user; _audit = audit; _clock = clock; _events = events; }

    internal const string Select = @"
SELECT a.Id, a.EntityType, a.EntityId, a.CustomerId, a.ActivityType, a.Subject, a.Content, a.Outcome, a.ActivityAt, a.DurationMinutes,
       a.UserId, u.FullName AS UserName, a.CreatedAt, a.Status, a.Location, a.ReminderMinutes, a.CompletedAt, a.UpdatedAt, a.RowVersion,
       CASE a.EntityType
         WHEN 'LEAD' THEN (SELECT COALESCE(NULLIF(x.CompanyName, N''), x.FullName, x.Code) FROM crm.Leads x WHERE x.Id = a.EntityId)
         WHEN 'CUSTOMER' THEN (SELECT x.Name FROM crm.Customers x WHERE x.Id = a.EntityId)
         WHEN 'CONTACT' THEN (SELECT x.FullName FROM crm.Contacts x WHERE x.Id = a.EntityId)
         WHEN 'OPPORTUNITY' THEN (SELECT x.Name FROM crm.Opportunities x WHERE x.Id = a.EntityId)
         WHEN 'QUOTATION' THEN (SELECT x.Code FROM sales.Quotations x WHERE x.Id = a.EntityId)
         WHEN 'CONTRACT' THEN (SELECT x.Code FROM sales.Contracts x WHERE x.Id = a.EntityId)
       END AS EntityName
FROM crm.Activities a LEFT JOIN sec.Users u ON u.Id = a.UserId";

    /// <summary>
    /// Data-scope predicate on activities: the activity's parent record (lead / opportunity / customer, or the activity's customer)
    /// must be owned within the user's scope, or the user wrote the activity.
    /// </summary>
    private (string Sql, DynamicParameters P) Scope()
    {
        var (lead, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        if (_user.DataScope == DataScope.All) return ("1=1", p);
        var opp = lead.Replace("l.OwnerUserId", "o.OwnerUserId");
        var cust = lead.Replace("l.OwnerUserId", "c.OwnerUserId");
        p.Add("__me", _user.UserId ?? -1);
        return ($@"(a.UserId = @__me
 OR (a.EntityType = 'LEAD' AND EXISTS (SELECT 1 FROM crm.Leads l WHERE l.Id = a.EntityId AND {lead}))
 OR (a.EntityType = 'OPPORTUNITY' AND EXISTS (SELECT 1 FROM crm.Opportunities o WHERE o.Id = a.EntityId AND {opp}))
 OR (a.CustomerId IS NOT NULL AND EXISTS (SELECT 1 FROM crm.Customers c WHERE c.Id = a.CustomerId AND {cust})))", p);
    }

    public async Task<PagedResult<ActivityDto>> ListAsync(ActivityQuery q, PageRequest page, CancellationToken ct)
    {
        var (scope, p) = Scope();
        var where = new List<string> { "a.IsDeleted = 0", scope };
        if (CrmSql.Upper(q.EntityType) is { } et) { where.Add("a.EntityType = @entityType"); p.Add("entityType", et); }
        if (q.EntityId is not null) { where.Add("a.EntityId = @entityId"); p.Add("entityId", q.EntityId); }
        if (q.CustomerId is not null) { where.Add("(a.CustomerId = @customerId OR (a.EntityType='CUSTOMER' AND a.EntityId=@customerId))"); p.Add("customerId", q.CustomerId); }
        if (CrmSql.LikePattern(page.Search) is { } like) { where.Add("(a.Subject LIKE @like ESCAPE '\\' OR a.Content LIKE @like ESCAPE '\\')"); p.Add("like", like); }
        if (q.From is not null && q.To is not null && q.From >= q.To) throw ValidationException.For("from", "'from' must be before 'to'.");
        if (q.From is not null && q.To is not null && (q.To.Value - q.From.Value).TotalDays > 120) throw ValidationException.For("to", "The date range cannot exceed 120 days.");
        if (q.From is not null) { where.Add("a.ActivityAt >= @from"); p.Add("from", q.From); }
        if (q.To is not null) { where.Add("a.ActivityAt < @to"); p.Add("to", q.To); }
        if (q.UserId is not null) { where.Add("a.UserId = @ownerId"); p.Add("ownerId", q.UserId); }
        if (CrmSql.Upper(q.Status) is { } st)
        {
            if (!CrmCodes.In(st, CrmCodes.ActivityStatuses)) throw ValidationException.For("status", "Invalid activity status.");
            where.Add("a.Status = @status"); p.Add("status", st);
        }
        if (CrmSql.Upper(q.ActivityType) is { } at) { where.Add("a.ActivityType = @activityType"); p.Add("activityType", at); }
        var w = string.Join(" AND ", where);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        var dir = page.SortDesc ? "DESC" : "ASC";
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Activities a WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<ActivityDto>(new CommandDefinition($"{Select} WHERE {w} ORDER BY a.ActivityAt {dir}, a.Id {dir} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<ActivityDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<ActivityDto> CreateAsync(ActivityInput input, CancellationToken ct)
    {
        var entityType = CrmSql.Upper(input.EntityType) ?? "";
        var type = CrmSql.Upper(input.ActivityType) ?? "";
        var errors = new Dictionary<string, string[]>();
        if (!CrmCodes.In(entityType, CrmCodes.ActivityEntityTypes)) errors["entityType"] = new[] { "Invalid entity type." };
        if (!CrmCodes.In(type, CrmCodes.ActivityTypes) || type == "SYSTEM") errors["activityType"] = new[] { "Invalid activity type." };
        if (CrmSql.Trim(input.Subject, 300) is null) errors["subject"] = new[] { "Subject is required." };
        if (input.DurationMinutes is < 0) errors["durationMinutes"] = new[] { "Duration cannot be negative." };
        var status = ValidateSchedule(input, errors);
        if (errors.Count > 0) throw new ValidationException("The activity is invalid.", errors);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var customerId = await ResolveParentAsync(conn, tx, entityType, input.EntityId, ct);
        var now = _clock.UtcNow;
        var at = input.ActivityAt ?? now;
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, Outcome, ActivityAt, DurationMinutes, UserId, CreatedAt, CreatedBy,
  Status, Location, ReminderMinutes, CompletedAt)
OUTPUT INSERTED.Id
VALUES (@entityType, @EntityId, @customerId, @type, @Subject, @Content, @Outcome, @at, @DurationMinutes, @me, @now, @me,
  @status, @Location, @ReminderMinutes, @completedAt)",
            new
            {
                entityType, input.EntityId, customerId, type, Subject = CrmSql.Trim(input.Subject, 300), input.Content,
                Outcome = CrmSql.Trim(input.Outcome, 1000), at, input.DurationMinutes, me = _user.UserId, now, status,
                Location = CrmSql.Trim(input.Location, 300), ReminderMinutes = status == "PLANNED" ? input.ReminderMinutes : null,
                completedAt = status == "DONE" ? (DateTime?)(at < now ? at : now) : null
            }, tx, cancellationToken: ct));
        // only an interaction that happened moves the parent's "last activity" (a planned call must not hide a stale opportunity)
        if (status == "DONE") await TouchAsync(conn, tx, entityType, input.EntityId, at < now ? at : now, ct);
        await _audit.WriteAsync(conn, tx, "activity.created", "ACTIVITY", id, null,
            new { entityType, input.EntityId, type, input.Subject, status, at, input.ReminderMinutes }, ct);
        // a logged interaction changes the lead's engagement: the lead engine re-scores it (LeadEngagementRescoreHandler)
        if (status == "DONE" && entityType == "LEAD" && LeadEngagement.InteractionTypes.Contains(type) && _events is not null)
            await _events.PublishAsync(conn, tx, new DomainEventMessage(EngagementEvents.ActivityLogged, entityType, input.EntityId, new { activityId = id, activityType = type }), ct);
        await tx.CommitAsync(ct);
        return await conn.QuerySingleAsync<ActivityDto>(new CommandDefinition($"{Select} WHERE a.Id=@id", new { id }, cancellationToken: ct));
    }

    /// <summary>Validates status / reminder / location; returns the effective status (DONE when not given, as before calendars existed).</summary>
    private static string ValidateSchedule(ActivityInput input, Dictionary<string, string[]> errors)
    {
        var status = CrmSql.Upper(input.Status) ?? "DONE";
        if (!CrmCodes.In(status, CrmCodes.ActivityStatuses)) errors["status"] = new[] { "Invalid activity status." };
        if (input.ReminderMinutes is < 0 or > 10080) errors["reminderMinutes"] = new[] { "Reminder must be between 0 and 10080 minutes (7 days)." };
        if (input.ReminderMinutes is not null && status != "PLANNED") errors["reminderMinutes"] = new[] { "Only planned activities can have a reminder." };
        if (status == "PLANNED" && input.ActivityAt is null) errors["activityAt"] = new[] { "A planned activity needs a date and time." };
        if (input.DurationMinutes is > 1440) errors["durationMinutes"] = new[] { "Duration cannot exceed 24 hours." };
        if (input.Location is { Length: > 300 }) errors["location"] = new[] { "Location is too long (max 300)." };
        return status;
    }

    public async Task<ActivityDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadScopedAsync(conn, null, id, ct);
    }

    private async Task<ActivityDto> LoadScopedAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = Scope();
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<ActivityDto>(new CommandDefinition($"{Select} WHERE a.Id=@id AND a.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
               ?? throw new NotFoundException("Activity", id);
    }

    /// <summary>The author, or a user with ALL data scope, may change an activity; SYSTEM activities are immutable.</summary>
    private void EnsureCanChange(ActivityDto a)
    {
        if (a.ActivityType == "SYSTEM") throw new BusinessRuleException("system_activity", "System activities cannot be changed.");
        if (a.UserId != _user.UserId && _user.DataScope != DataScope.All)
            throw new ForbiddenException("Only the author or a manager can change this activity.");
    }

    /// <summary>Edits an activity (reschedule from the calendar, change subject / reminder / parent record). Optimistic concurrency via RowVersion.</summary>
    public async Task<ActivityDto> UpdateAsync(long id, ActivityInput input, CancellationToken ct)
    {
        var entityType = CrmSql.Upper(input.EntityType) ?? "";
        var type = CrmSql.Upper(input.ActivityType) ?? "";
        var errors = new Dictionary<string, string[]>();
        if (!CrmCodes.In(entityType, CrmCodes.ActivityEntityTypes)) errors["entityType"] = new[] { "Invalid entity type." };
        if (!CrmCodes.In(type, CrmCodes.ActivityTypes) || type == "SYSTEM") errors["activityType"] = new[] { "Invalid activity type." };
        if (CrmSql.Trim(input.Subject, 300) is null) errors["subject"] = new[] { "Subject is required." };
        if (input.DurationMinutes is < 0) errors["durationMinutes"] = new[] { "Duration cannot be negative." };
        if (input.ActivityAt is null) errors["activityAt"] = new[] { "Date and time are required." };
        var status = ValidateSchedule(input, errors);
        if (errors.Count > 0) throw new ValidationException("The activity is invalid.", errors);
        var rv = CrmSql.ParseRowVersion(input.RowVersion);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await LoadScopedAsync(conn, tx, id, ct);
        EnsureCanChange(old);
        var customerId = old.EntityType == entityType && old.EntityId == input.EntityId
            ? old.CustomerId
            : await ResolveParentAsync(conn, tx, entityType, input.EntityId, ct);
        var now = _clock.UtcNow;
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Activities SET EntityType=@entityType, EntityId=@EntityId, CustomerId=@customerId, ActivityType=@type, Subject=@Subject, Content=@Content,
  Outcome=@Outcome, ActivityAt=@ActivityAt, DurationMinutes=@DurationMinutes, Status=@status, Location=@Location, ReminderMinutes=@ReminderMinutes,
  CompletedAt = CASE WHEN @status='DONE' THEN COALESCE(CompletedAt, @now) ELSE NULL END, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new
            {
                id, rv, entityType, input.EntityId, customerId, type, Subject = CrmSql.Trim(input.Subject, 300), input.Content,
                Outcome = CrmSql.Trim(input.Outcome, 1000), input.ActivityAt, input.DurationMinutes, status, Location = CrmSql.Trim(input.Location, 300),
                ReminderMinutes = status == "PLANNED" ? input.ReminderMinutes : null, now, me = _user.UserId
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The activity was modified by someone else. Reload and try again.");
        if (status == "DONE" && old.Status != "DONE") await TouchAsync(conn, tx, entityType, input.EntityId, input.ActivityAt!.Value < now ? input.ActivityAt.Value : now, ct);
        await _audit.WriteAsync(conn, tx, "activity.updated", "ACTIVITY", id,
            new { old.EntityType, old.EntityId, old.ActivityType, old.Subject, old.ActivityAt, old.Status, old.ReminderMinutes, old.Location },
            new { entityType, input.EntityId, type, input.Subject, input.ActivityAt, status, input.ReminderMinutes, input.Location }, ct);
        await tx.CommitAsync(ct);
        return await LoadScopedAsync(conn, null, id, ct);
    }

    /// <summary>Marks a planned activity as done (optionally with its outcome) and updates the parent's last-activity time.</summary>
    public async Task<ActivityDto> CompleteAsync(long id, ActivityCompleteInput input, CancellationToken ct)
    {
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await LoadScopedAsync(conn, tx, id, ct);
        EnsureCanChange(old);
        if (old.Status != "PLANNED") throw new BusinessRuleException("activity_not_planned", "Only a planned activity can be completed or cancelled.");
        var now = _clock.UtcNow;
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Activities SET Status='DONE', CompletedAt=@now, Outcome=COALESCE(@outcome, Outcome), UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND Status='PLANNED' AND IsDeleted=0",
            new { id, rv, now, me = _user.UserId, outcome = CrmSql.Trim(input.Outcome, 1000) }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The activity was modified by someone else. Reload and try again.");
        await TouchAsync(conn, tx, old.EntityType, old.EntityId, old.ActivityAt < now ? old.ActivityAt : now, ct);
        await _audit.WriteAsync(conn, tx, "activity.completed", "ACTIVITY", id, new { old.Status }, new { Status = "DONE", input.Outcome }, ct);
        await tx.CommitAsync(ct);
        return await LoadScopedAsync(conn, null, id, ct);
    }

    /// <summary>Cancels a planned activity (kept for history; its reminder is no longer sent).</summary>
    public async Task<ActivityDto> CancelAsync(long id, ActivityCompleteInput input, CancellationToken ct)
    {
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await LoadScopedAsync(conn, tx, id, ct);
        EnsureCanChange(old);
        if (old.Status != "PLANNED") throw new BusinessRuleException("activity_not_planned", "Only a planned activity can be completed or cancelled.");
        var now = _clock.UtcNow;
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Activities SET Status='CANCELLED', Outcome=COALESCE(@outcome, Outcome), UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND Status='PLANNED' AND IsDeleted=0",
            new { id, rv, now, me = _user.UserId, outcome = CrmSql.Trim(input.Outcome, 1000) }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The activity was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "activity.cancelled", "ACTIVITY", id, new { old.Status }, new { Status = "CANCELLED", input.Outcome }, ct);
        await tx.CommitAsync(ct);
        return await LoadScopedAsync(conn, null, id, ct);
    }

    /// <summary>Updates LastActivityAt of the parent lead / opportunity (never moves it backwards).</summary>
    internal static Task TouchAsync(IDbConnection conn, IDbTransaction tx, string entityType, long entityId, DateTime at, CancellationToken ct) => entityType switch
    {
        "LEAD" => conn.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.Leads SET LastActivityAt=@at WHERE Id=@entityId AND (LastActivityAt IS NULL OR LastActivityAt < @at)", new { entityId, at }, tx, cancellationToken: ct)),
        "OPPORTUNITY" => conn.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.Opportunities SET LastActivityAt=@at WHERE Id=@entityId AND (LastActivityAt IS NULL OR LastActivityAt < @at)", new { entityId, at }, tx, cancellationToken: ct)),
        _ => Task.CompletedTask
    };

    /// <summary>Checks the parent record exists and is within the user's data scope; returns its customer id.</summary>
    private async Task<long?> ResolveParentAsync(IDbConnection conn, IDbTransaction tx, string entityType, long entityId, CancellationToken ct)
    {
        var (from, owner, customerCol) = entityType switch
        {
            "LEAD" => ("crm.Leads x", "x.OwnerUserId", "x.CustomerId"),
            "OPPORTUNITY" => ("crm.Opportunities x", "x.OwnerUserId", "x.CustomerId"),
            "CUSTOMER" => ("crm.Customers x", "x.OwnerUserId", "x.Id"),
            "CONTACT" => ("crm.Contacts x JOIN crm.Customers cu ON cu.Id = x.CustomerId AND cu.IsDeleted = 0", "cu.OwnerUserId", "x.CustomerId"),
            "QUOTATION" => ("sales.Quotations x", "x.OwnerUserId", "x.CustomerId"),
            _ => ("sales.Contracts x", "x.OwnerUserId", "x.CustomerId"),
        };
        var (scope, p) = DataScopeFilter.For(_user, owner);
        p.Add("id", entityId);
        var row = await conn.QuerySingleOrDefaultAsync<ParentRow>(new CommandDefinition(
            $"SELECT x.Id, {customerCol} AS CustomerId FROM {from} WHERE x.Id = @id AND x.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct));
        if (row is null) throw new NotFoundException(entityType.ToLowerInvariant(), entityId);
        return row.CustomerId;
    }

    private sealed class ParentRow { public long Id { get; set; } public long? CustomerId { get; set; } }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (scope, p) = Scope();
        p.Add("id", id);
        var old = await conn.QuerySingleOrDefaultAsync<ActivityDto>(new CommandDefinition($"{Select} WHERE a.Id=@id AND a.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
                  ?? throw new NotFoundException("Activity", id);
        if (old.ActivityType == "SYSTEM") throw new BusinessRuleException("system_activity", "System activities cannot be deleted.");
        if (old.UserId != _user.UserId && _user.DataScope != DataScope.All)
            throw new ForbiddenException("Only the author or a manager can delete this activity.");
        await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Activities SET IsDeleted=1 WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "activity.deleted", "ACTIVITY", id, old, null, ct);
        await tx.CommitAsync(ct);
    }
}
