using System.Data;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>
/// In-app notifications (core.Notifications). Writer used by other modules; queries are restricted to the owner.
/// Honours the recipient's per-type preferences (core.NotificationPreferences; no row = in-app on, e-mail off): in-app off → no
/// row is written (returns 0); e-mail on → a notification.email_requested outbox event is published in the same transaction and
/// the Workspace module's handler e-mails the user.
/// </summary>
public sealed class NotificationWriter : INotificationWriter
{
    public const string EmailRequestedEvent = "notification.email_requested";
    private readonly IServiceProvider? _sp;
    public NotificationWriter(IServiceProvider? sp = null) => _sp = sp;

    public async Task<long> NotifyAsync(IDbConnection conn, IDbTransaction? tx, long userId, string type, string title, string? body = null,
        string? link = null, string? entityType = null, long? entityId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(type)) throw new ArgumentException("Notification type is required", nameof(type));
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Notification title is required", nameof(title));
        var t = Cut(type.Trim(), 50);
        var pref = await conn.QuerySingleOrDefaultAsync<(bool InApp, bool Email)?>(new CommandDefinition(
            "SELECT InApp, Email FROM core.NotificationPreferences WHERE UserId=@userId AND Type=@t", new { userId, t }, tx, cancellationToken: ct));
        var inApp = pref?.InApp ?? true;
        var email = pref?.Email ?? false;
        long id = 0;
        if (inApp)
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO core.Notifications (UserId, Type, Title, Body, Link, EntityType, EntityId)
OUTPUT INSERTED.Id VALUES (@userId, @type, @title, @body, @link, @entityType, @entityId)",
                new
                {
                    userId, type = t, title = Cut(title.Trim(), 300), body = body is null ? null : Cut(body, 2000),
                    link = link is null ? null : Cut(link, 500), entityType = entityType is null ? null : Cut(entityType, 60), entityId
                }, tx, cancellationToken: ct));
        if (email && _sp?.GetService(typeof(IEventPublisher)) is IEventPublisher events)
            await events.PublishAsync(conn, tx, new DomainEventMessage(EmailRequestedEvent, "USER", userId, new
            {
                notificationId = id == 0 ? (long?)null : id, type = t, title = Cut(title.Trim(), 300), body = body is null ? null : Cut(body, 2000),
                link = link is null ? null : Cut(link, 500), entityType, entityId
            }), ct);
        return id;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

public sealed class NotificationService
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    public NotificationService(IDbConnectionFactory db, IClock clock) { _db = db; _clock = clock; }

    public async Task<PagedResult<NotificationDto>> ListAsync(long userId, bool unreadOnly, int page, int pageSize, CancellationToken ct = default)
    {
        var pr = new PageRequest(page, pageSize);
        await using var conn = await _db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition(@"
SELECT Id, Type, Title, Body, Link, EntityType, EntityId, IsRead, ReadAt, CreatedAt FROM core.Notifications
WHERE UserId=@userId AND (@unreadOnly = 0 OR IsRead = 0)
ORDER BY CreatedAt DESC, Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;
SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND (@unreadOnly = 0 OR IsRead = 0);",
            new { userId, unreadOnly, offset = pr.Offset, size = pr.SafePageSize }, cancellationToken: ct));
        var items = (await multi.ReadAsync<NotificationDto>()).ToList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<NotificationDto>(items, total, pr.SafePage, pr.SafePageSize);
    }

    public async Task<int> UnreadCountAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND IsRead=0", new { userId }, cancellationToken: ct));
    }

    public async Task MarkReadAsync(long userId, long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE core.Notifications SET IsRead=1, ReadAt=COALESCE(ReadAt, @now) WHERE Id=@id AND UserId=@userId",
            new { id, userId, now = _clock.UtcNow }, cancellationToken: ct));
        if (n == 0) throw new NotFoundException("Notification", id); // also for other users' notifications (no existence leak)
    }

    public async Task<int> MarkAllReadAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE core.Notifications SET IsRead=1, ReadAt=@now WHERE UserId=@userId AND IsRead=0", new { userId, now = _clock.UtcNow }, cancellationToken: ct));
    }
}

public sealed class AuditLogQueryService
{
    private readonly IDbConnectionFactory _db;
    public AuditLogQueryService(IDbConnectionFactory db) => _db = db;

    public async Task<PagedResult<AuditLogDto>> ListAsync(AuditLogQuery q, CancellationToken ct = default)
    {
        var pr = new PageRequest(q.Page, q.PageSize);
        if (q.From is not null && q.To is not null && q.From > q.To) throw ValidationException.For("from", "'from' phải trước 'to' / 'from' must be before 'to'.");
        var where = new List<string> { "1=1" };
        var p = new DynamicParameters();
        if (!string.IsNullOrWhiteSpace(q.EntityType)) { where.Add("EntityType=@entityType"); p.Add("entityType", q.EntityType.Trim().ToUpperInvariant()); }
        if (q.EntityId is not null) { where.Add("EntityId=@entityId"); p.Add("entityId", q.EntityId); }
        if (q.UserId is not null) { where.Add("UserId=@userId"); p.Add("userId", q.UserId); }
        if (!string.IsNullOrWhiteSpace(q.Action))
        {
            // "auth." matches every auth action; otherwise exact match
            var a = q.Action.Trim();
            if (a.EndsWith('.')) { where.Add("Action LIKE @action"); p.Add("action", UserService.EscapeLike(a) + "%"); }
            else { where.Add("Action=@action"); p.Add("action", a); }
        }
        if (q.From is not null) { where.Add("CreatedAt >= @from"); p.Add("from", q.From); }
        if (q.To is not null) { where.Add("CreatedAt <= @to"); p.Add("to", q.To); }
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            where.Add("(ActorName LIKE @search OR Action LIKE @search OR IpAddress LIKE @search)");
            p.Add("search", "%" + UserService.EscapeLike(q.Search.Trim()) + "%");
        }
        p.Add("offset", pr.Offset); p.Add("size", pr.SafePageSize);
        var filter = string.Join(" AND ", where);
        await using var conn = await _db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition($@"
SELECT Id, UserId, ActorType, ActorName, Action, EntityType, EntityId, OldValues, NewValues, IpAddress, CorrelationId, CreatedAt
FROM core.AuditLogs WHERE {filter} ORDER BY CreatedAt DESC, Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;
SELECT COUNT(*) FROM core.AuditLogs WHERE {filter};", p, cancellationToken: ct));
        var items = (await multi.ReadAsync<AuditLogDto>()).ToList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<AuditLogDto>(items, total, pr.SafePage, pr.SafePageSize);
    }
}
