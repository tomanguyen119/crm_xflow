using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Infrastructure.Workspace;

/// <summary>Notification types written by the modules (grouped for the preferences screen). Types seen in a user's history are added too.</summary>
public static class NotificationTypeCatalog
{
    public const string ActivityReminder = "ACTIVITY_REMINDER", PaymentDueSoon = "PAYMENT_DUE_SOON";

    public static readonly IReadOnlyList<(string Type, string Group)> Known = new[]
    {
        ("LEAD_ASSIGNED", "CRM"), ("LEAD_DUPLICATE", "CRM"), (ActivityReminder, "CRM"),
        (PaymentDueSoon, "SALES"), ("CONTRACT_DEPLOYMENT_CONDITION_LOST", "SALES"),
        ("PROJECT_CREATED", "PROJECTS"), ("PROJECT_ASSIGNED", "PROJECTS"), ("PROJECT_MEMBER", "PROJECTS"), ("PROJECT_TASK_ASSIGNED", "PROJECTS"),
        ("PROJECT_TASK_OVERDUE", "PROJECTS"), ("PROJECT_MENTION", "PROJECTS"), ("PROJECT_CUSTOMER_MESSAGE", "PROJECTS"),
        ("PROJECT_DATA_SUBMITTED", "PROJECTS"), ("PROJECT_DATA_RESUBMITTED", "PROJECTS"), ("PROJECT_APPROVAL_RESPONDED", "PROJECTS"),
        ("PROJECT_SCHEDULE_HOLIDAY", "PROJECTS"),
        ("TICKET_ASSIGNED", "SUPPORT"), ("TICKET_CUSTOMER_REPLY", "SUPPORT"), ("TICKET_MENTION", "SUPPORT"), ("TICKET_REOPENED", "SUPPORT"),
        ("TICKET_SLA_BREACHED", "SUPPORT"),
        ("PORTAL_APPROVAL_REQUESTED", "PORTAL"), ("PORTAL_DATA_REVIEWED", "PORTAL"), ("PORTAL_TICKET_REPLY", "PORTAL"), ("PORTAL_TICKET_STATUS", "PORTAL"),
        ("AI_DAILY_DIGEST", "AI"), ("AUTOMATION", "AUTOMATION"), ("MESSAGING_ALERT", "AUTOMATION"),
    };

    private static readonly Regex TypePattern = new("^[A-Z0-9_]{1,50}$", RegexOptions.Compiled);
    public static bool IsValidType(string? t) => t is not null && TypePattern.IsMatch(t);
    public static string GroupOf(string type) => Known.FirstOrDefault(k => k.Type == type).Group ?? "OTHER";
}

/// <summary>
/// type: exact type; read: true / false / null (all); from / to: Vietnamese calendar days (inclusive); search in title / body.
/// </summary>
public sealed record NotificationFilter(string? Type = null, bool? Read = null, DateTime? From = null, DateTime? To = null, string? Search = null,
    int Page = 1, int PageSize = 20);

public sealed record NotificationPreferenceDto(string Type, string Group, bool InApp, bool Email, bool IsCustomized);
public sealed record NotificationPreferenceInput(string Type, bool InApp, bool Email);
public sealed record NotificationTypeCount(string Type, int Total, int Unread);

/// <summary>The signed-in user's notification history and per-type preferences (always restricted to the owner).</summary>
public sealed class NotificationCenterService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<NotificationCenterService> _log;

    public NotificationCenterService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<NotificationCenterService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    private long Me => _user.UserId ?? throw new ForbiddenException();

    private (string Where, DynamicParameters P) Filter(NotificationFilter f)
    {
        var p = new DynamicParameters();
        p.Add("userId", Me);
        var where = new List<string> { "UserId=@userId" };
        if (!string.IsNullOrWhiteSpace(f.Type))
        {
            var t = f.Type.Trim().ToUpperInvariant();
            if (!NotificationTypeCatalog.IsValidType(t)) throw ValidationException.For("type", "Invalid notification type.");
            where.Add("Type=@type"); p.Add("type", t);
        }
        if (f.Read is not null) { where.Add("IsRead=@read"); p.Add("read", f.Read.Value); }
        if (f.From is not null && f.To is not null && f.From.Value.Date > f.To.Value.Date) throw ValidationException.For("from", "'from' must not be after 'to'.");
        if (f.From is not null) { where.Add("CreatedAt >= @from"); p.Add("from", VietnamTime.StartOfDayUtc(f.From.Value.Date)); }
        if (f.To is not null) { where.Add("CreatedAt < @to"); p.Add("to", VietnamTime.StartOfDayUtc(f.To.Value.Date.AddDays(1))); }
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            where.Add("(Title LIKE @s OR Body LIKE @s)");
            p.Add("s", "%" + UserService.EscapeLike(f.Search.Trim()) + "%");
        }
        return (string.Join(" AND ", where), p);
    }

    public async Task<PagedResult<NotificationDto>> ListAsync(NotificationFilter f, CancellationToken ct)
    {
        var pr = new PageRequest(f.Page, f.PageSize);
        var (w, p) = Filter(f);
        p.Add("offset", pr.Offset); p.Add("size", pr.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition($@"
SELECT Id, Type, Title, Body, Link, EntityType, EntityId, IsRead, ReadAt, CreatedAt FROM core.Notifications
WHERE {w} ORDER BY CreatedAt DESC, Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;
SELECT COUNT(*) FROM core.Notifications WHERE {w};", p, cancellationToken: ct));
        var items = (await multi.ReadAsync<NotificationDto>()).ToList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<NotificationDto>(items, total, pr.SafePage, pr.SafePageSize);
    }

    /// <summary>Counts per type in the user's history (type filter options).</summary>
    public async Task<IReadOnlyList<NotificationTypeCount>> TypeCountsAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<NotificationTypeCount>(new CommandDefinition(@"
SELECT Type, COUNT(*) AS Total, SUM(CASE WHEN IsRead=0 THEN 1 ELSE 0 END) AS Unread FROM core.Notifications WHERE UserId=@me GROUP BY Type ORDER BY Type",
            new { me = Me }, cancellationToken: ct))).ToList();
    }

    /// <summary>Marks one of the caller's notifications read or unread (404 for other users' notifications, no existence leak).</summary>
    public async Task SetReadAsync(long id, bool read, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(read
                ? "UPDATE core.Notifications SET IsRead=1, ReadAt=COALESCE(ReadAt, @now) WHERE Id=@id AND UserId=@me"
                : "UPDATE core.Notifications SET IsRead=0, ReadAt=NULL WHERE Id=@id AND UserId=@me",
            new { id, me = Me, now = _clock.UtcNow }, cancellationToken: ct));
        if (n == 0) throw new NotFoundException("Notification", id);
    }

    /// <summary>Marks every unread notification matching the filter (type / dates / search; the read filter is ignored) as read.</summary>
    public async Task<int> MarkAllReadAsync(NotificationFilter f, CancellationToken ct)
    {
        var (w, p) = Filter(f with { Read = null });
        p.Add("now", _clock.UtcNow);
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition($"UPDATE core.Notifications SET IsRead=1, ReadAt=@now WHERE {w} AND IsRead=0", p, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<NotificationPreferenceDto>> PreferencesAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var saved = (await conn.QueryAsync<(string Type, bool InApp, bool Email)>(new CommandDefinition(
            "SELECT Type, InApp, Email FROM core.NotificationPreferences WHERE UserId=@me", new { me = Me }, cancellationToken: ct)))
            .ToDictionary(r => r.Type);
        var seen = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT DISTINCT Type FROM core.Notifications WHERE UserId=@me", new { me = Me }, cancellationToken: ct));
        var types = NotificationTypeCatalog.Known.Select(k => k.Type).Concat(seen).Concat(saved.Keys).Distinct().ToList();
        return types.Select(t => saved.TryGetValue(t, out var s)
                ? new NotificationPreferenceDto(t, NotificationTypeCatalog.GroupOf(t), s.InApp, s.Email, true)
                : new NotificationPreferenceDto(t, NotificationTypeCatalog.GroupOf(t), true, false, false))
            .OrderBy(x => x.Group == "OTHER" ? 1 : 0).ThenBy(x => x.Group).ThenBy(x => x.Type).ToList();
    }

    /// <summary>Saves the given types' preferences (others unchanged). Defaults (in-app on, e-mail off) remove the stored row.</summary>
    public async Task<IReadOnlyList<NotificationPreferenceDto>> SavePreferencesAsync(IReadOnlyList<NotificationPreferenceInput> items, CancellationToken ct)
    {
        if (items is null || items.Count == 0) throw ValidationException.For("items", "At least one preference is required.");
        if (items.Count > 200) throw ValidationException.For("items", "Too many preferences.");
        var bad = items.Where(i => !NotificationTypeCatalog.IsValidType(i.Type?.Trim().ToUpperInvariant())).Select(i => i.Type).ToList();
        if (bad.Count > 0) throw ValidationException.For("items", $"Invalid notification type(s): {string.Join(", ", bad)}.");
        var normalized = items.GroupBy(i => i.Type.Trim().ToUpperInvariant()).Select(g => g.Last() with { Type = g.Key }).ToList();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var i in normalized)
        {
            if (i.InApp && !i.Email)
                await conn.ExecuteAsync(new CommandDefinition("DELETE FROM core.NotificationPreferences WHERE UserId=@me AND Type=@Type",
                    new { me = Me, i.Type }, tx, cancellationToken: ct));
            else
                await conn.ExecuteAsync(new CommandDefinition(@"
MERGE core.NotificationPreferences WITH (HOLDLOCK) AS t USING (SELECT @me AS UserId, @Type AS Type) AS s ON t.UserId=s.UserId AND t.Type=s.Type
WHEN MATCHED THEN UPDATE SET InApp=@InApp, Email=@Email, UpdatedAt=@now
WHEN NOT MATCHED THEN INSERT (UserId, Type, InApp, Email, UpdatedAt) VALUES (@me, @Type, @InApp, @Email, @now);",
                    new { me = Me, i.Type, i.InApp, i.Email, now = _clock.UtcNow }, tx, cancellationToken: ct));
        }
        await _audit.WriteAsync(conn, tx, "notification.preferences_updated", "USER", Me, null, normalized, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("User {UserId} updated {Count} notification preference(s)", Me, normalized.Count);
        return await PreferencesAsync(ct);
    }
}

/// <summary>
/// notification.email_requested (published by NotificationWriter when the recipient turned e-mail on for the type) → e-mails the
/// notification with template NOTIFICATION_EMAIL in the user's language. Idempotent through the message DedupeKey (one e-mail per event).
/// </summary>
public sealed class NotificationEmailHandler : IDomainEventHandler
{
    private readonly IDbConnectionFactory _db;
    private readonly IMessageService _messages;
    private readonly PublicUrlResolver? _urls;
    private readonly ILogger<NotificationEmailHandler> _log;

    public NotificationEmailHandler(IDbConnectionFactory db, IMessageService messages, ILogger<NotificationEmailHandler> log, PublicUrlResolver? urls = null)
    { _db = db; _messages = messages; _log = log; _urls = urls; }

    public string Name => "workspace.notification_email";
    public bool CanHandle(string eventType) => eventType == NotificationWriter.EmailRequestedEvent;

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var user = await conn.QuerySingleOrDefaultAsync<(string Email, string FullName, string PreferredLanguage, bool IsActive)?>(new CommandDefinition(
            "SELECT Email, FullName, PreferredLanguage, IsActive FROM sec.Users WHERE Id=@id AND IsDeleted=0", new { id = evt.EntityId }, cancellationToken: ct));
        if (user is null || !user.Value.IsActive) { _log.LogInformation("Notification e-mail skipped: user {UserId} inactive or deleted", evt.EntityId); return; }
        using var doc = JsonDocument.Parse(evt.PayloadJson ?? "{}");
        string? Str(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var link = Str("link");
        var baseUrl = _urls is null ? null : await _urls.GetAsync(ct);
        var url = link is null ? baseUrl ?? "" : link.StartsWith('/') && baseUrl is not null ? baseUrl + link : link;
        var result = await _messages.SendAsync(new OutboundMessage(Channels.Email, MessagePurposes.Transactional, user.Value.Email, "NOTIFICATION_EMAIL",
            user.Value.PreferredLanguage, new Dictionary<string, object?>
            {
                ["fullName"] = user.Value.FullName, ["title"] = Str("title"), ["body"] = Str("body") ?? "", ["url"] = url, ["type"] = Str("type"),
            }, "USER", evt.EntityId, DedupeKey: $"notification-email:{evt.Id}"), ct);
        _log.LogInformation("Notification e-mail for user {UserId} (event {EventId}): {Status} {Reason}", evt.EntityId, evt.Id, result.Status, result.BlockReason ?? result.Error);
    }
}
