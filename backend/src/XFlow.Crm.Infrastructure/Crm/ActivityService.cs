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
}

public sealed record ActivityQuery(string? EntityType, long? EntityId, long? CustomerId);

public sealed record ActivityInput(string EntityType, long EntityId, string ActivityType, string Subject, string? Content, string? Outcome,
    DateTime? ActivityAt, int? DurationMinutes);

/// <summary>Interaction log for leads, customers, contacts and opportunities. Access follows the parent record's data scope.</summary>
public sealed class ActivityService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;

    public ActivityService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock)
    { _db = db; _user = user; _audit = audit; _clock = clock; }

    internal const string Select = @"
SELECT a.Id, a.EntityType, a.EntityId, a.CustomerId, a.ActivityType, a.Subject, a.Content, a.Outcome, a.ActivityAt, a.DurationMinutes,
       a.UserId, u.FullName AS UserName, a.CreatedAt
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
        if (errors.Count > 0) throw new ValidationException("The activity is invalid.", errors);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var customerId = await ResolveParentAsync(conn, tx, entityType, input.EntityId, ct);
        var now = _clock.UtcNow;
        var at = input.ActivityAt ?? now;
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, Outcome, ActivityAt, DurationMinutes, UserId, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@entityType, @EntityId, @customerId, @type, @Subject, @Content, @Outcome, @at, @DurationMinutes, @me, @now, @me)",
            new
            {
                entityType, input.EntityId, customerId, type, Subject = CrmSql.Trim(input.Subject, 300), input.Content,
                Outcome = CrmSql.Trim(input.Outcome, 1000), at, input.DurationMinutes, me = _user.UserId, now
            }, tx, cancellationToken: ct));
        await TouchAsync(conn, tx, entityType, input.EntityId, at, ct);
        await _audit.WriteAsync(conn, tx, "activity.created", "ACTIVITY", id, null, new { entityType, input.EntityId, type, input.Subject }, ct);
        await tx.CommitAsync(ct);
        return await conn.QuerySingleAsync<ActivityDto>(new CommandDefinition($"{Select} WHERE a.Id=@id", new { id }, cancellationToken: ct));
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
