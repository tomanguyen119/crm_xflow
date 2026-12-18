using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Integration;

public sealed record IntegrationApplicationDto(long Id, string Code, string Name, string? Website, string? ProductLine, string? ApiKeyPrefix,
    bool HasApiKey, bool HasHmacSecret, bool RequireSignature, string? IpAllowlist, int RateLimitPerMinute, string? CallbackUrl,
    bool HasCallbackSecret, bool SyncEnabled, IReadOnlyList<string> SyncEvents, long? DefaultOwnerUserId, bool IsActive,
    DateTime? KeyRotatedAt, DateTime? LastRequestAt, DateTime CreatedAt, DateTime? UpdatedAt, string RowVersion,
    IReadOnlyList<string> Scopes, string? Description);

public sealed record UpdateIntegrationApplicationRequest
{
    public string? Name { get; init; }
    public string? Website { get; init; }
    public string? ProductLine { get; init; }
    public bool RequireSignature { get; init; } = true;
    public string? IpAllowlist { get; init; }
    public int RateLimitPerMinute { get; init; } = 60;
    public string? CallbackUrl { get; init; }
    public bool SyncEnabled { get; init; }
    public IReadOnlyList<string>? SyncEvents { get; init; }
    public long? DefaultOwnerUserId { get; init; }
    public bool IsActive { get; init; } = true;
    public string? RowVersion { get; init; }
    /// <summary>Granted public API scopes; null keeps the current scopes.</summary>
    public IReadOnlyList<string>? Scopes { get; init; }
    public string? Description { get; init; }
}

public sealed record RotatedKeyDto(string ApiKey, string HmacSecret, string ApiKeyPrefix, DateTime KeyRotatedAt, DateTime? PreviousKeysValidUntil = null);
public sealed record RotatedCallbackSecretDto(string CallbackSecret);

public sealed record IntegrationRequestListQuery(long? ApplicationId = null, string? Status = null, DateTime? From = null, DateTime? To = null,
    int Page = 1, int PageSize = 20, string? Search = null, bool SortDesc = true);

public sealed class IntegrationRequestDto
{
    public long Id { get; set; }
    public long ApplicationId { get; set; }
    public string ApplicationCode { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string? ClientIdempotencyKey { get; set; }
    public string Status { get; set; } = "";
    public int? HttpStatus { get; set; }
    public string? ResultEntityType { get; set; }
    public long? ResultEntityId { get; set; }
    public bool IsDuplicateLead { get; set; }
    public string? ErrorMessage { get; set; }
    public string? IpAddress { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
}

public sealed class IntegrationRequestDetailDto
{
    public long Id { get; set; }
    public long ApplicationId { get; set; }
    public string ApplicationCode { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string? ClientIdempotencyKey { get; set; }
    public string RequestHash { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public string Status { get; set; } = "";
    public int? HttpStatus { get; set; }
    public string? ResultEntityType { get; set; }
    public long? ResultEntityId { get; set; }
    public string? ResultJson { get; set; }
    public bool IsDuplicateLead { get; set; }
    public string? ErrorMessage { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
}

public sealed record SyncLogListQuery(long? ApplicationId = null, string? Status = null, string? EventType = null, int Page = 1, int PageSize = 20,
    long? SubscriptionId = null);

public sealed class SyncLogDto
{
    public long Id { get; set; }
    public long ApplicationId { get; set; }
    public string ApplicationCode { get; set; } = "";
    public string EventType { get; set; } = "";
    public string EntityType { get; set; } = "";
    public long EntityId { get; set; }
    public string? ExternalRef { get; set; }
    public string PayloadJson { get; set; } = "";
    public long? OriginApplicationId { get; set; }
    public long? DomainEventId { get; set; }
    public string Status { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public int? ResponseStatus { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public long? SubscriptionId { get; set; }
    public string? SubscriptionName { get; set; }
    public long? RedeliveryOfId { get; set; }
}

public sealed record WebhookEventListQuery(long? ApplicationId = null, string? Status = null, string? EventType = null, int Page = 1, int PageSize = 20);

public sealed class WebhookEventDto
{
    public long Id { get; set; }
    public long ApplicationId { get; set; }
    public string ApplicationCode { get; set; } = "";
    public string EventId { get; set; } = "";
    public string EventType { get; set; } = "";
    public DateTime? OccurredAt { get; set; }
    public string PayloadJson { get; set; } = "";
    public string Status { get; set; } = "";
    public long? LeadId { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
}

/// <summary>Administration of integration applications and the request / webhook / sync logs (permission integration.manage).</summary>
public sealed partial class IntegrationAdminService
{
    private readonly IDbConnectionFactory _db;
    private readonly ISecretProtector _protector;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly SyncDeliveryService _delivery;

    public IntegrationAdminService(IDbConnectionFactory db, ISecretProtector protector, IAuditWriter audit, IEventPublisher events,
        ICurrentUser user, IClock clock, SyncDeliveryService delivery)
    {
        _db = db; _protector = protector; _audit = audit; _events = events; _user = user; _clock = clock; _delivery = delivery;
    }

    private static IntegrationApplicationDto ToDto(IntegrationApplication a) => new(a.Id, a.Code, a.Name, a.Website, a.ProductLine, a.ApiKeyPrefix,
        a.ApiKeyHash is not null, a.HmacSecretEnc is not null, a.RequireSignature, a.IpAllowlist, a.RateLimitPerMinute, a.CallbackUrl,
        a.CallbackSecretEnc is not null, a.SyncEnabled, SyncStatusMapper.ParseEventsCsv(a.SyncEventsCsv), a.DefaultOwnerUserId, a.IsActive,
        a.KeyRotatedAt, a.LastRequestAt, a.CreatedAt, a.UpdatedAt, Convert.ToBase64String(a.RowVersion),
        IntegrationScopes.Parse(a.ScopesCsv), a.Description);

    /// <summary>Non-secret snapshot for audit rows.</summary>
    private static object AuditView(IntegrationApplication a) => new
    {
        a.Name, a.Website, a.ProductLine, a.ApiKeyPrefix, a.RequireSignature, a.IpAllowlist, a.RateLimitPerMinute, a.CallbackUrl,
        a.SyncEnabled, a.SyncEventsCsv, a.DefaultOwnerUserId, a.IsActive, a.ScopesCsv, a.Description
    };

    public async Task<IReadOnlyList<IntegrationApplicationDto>> ListApplicationsAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<IntegrationApplication>(new CommandDefinition(
            "SELECT * FROM intg.IntegrationApplications ORDER BY Code", cancellationToken: ct));
        return rows.Select(ToDto).ToList();
    }

    public async Task<IntegrationApplicationDto> GetApplicationAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var a = await conn.QuerySingleOrDefaultAsync<IntegrationApplication>(new CommandDefinition(
            "SELECT * FROM intg.IntegrationApplications WHERE Id = @id", new { id }, cancellationToken: ct));
        return a is null ? throw new NotFoundException("IntegrationApplication", id) : ToDto(a);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private async Task ValidateAsync(SqlConnection conn, UpdateIntegrationApplicationRequest r, CancellationToken ct,
        bool requireRowVersion = true, Dictionary<string, string[]>? errors = null)
    {
        errors ??= new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 200) errors["name"] = new[] { "Tên bắt buộc, tối đa 200 ký tự / name is required (max 200)." };
        if (Clean(r.Website) is { } w && (w.Length > 300 || !Uri.TryCreate(w, UriKind.Absolute, out var wu) || (wu.Scheme != "https" && wu.Scheme != "http")))
            errors["website"] = new[] { "Website phải là URL hợp lệ / website must be an absolute URL." };
        if (Clean(r.ProductLine) is { } pl && !ProductLines.All.Contains(pl.ToUpperInvariant()))
            errors["productLine"] = new[] { $"Giá trị hợp lệ / allowed: {string.Join(", ", ProductLines.All)}." };
        if (Clean(r.IpAllowlist) is { } ips)
        {
            IpAllowlist.Parse(ips, out var invalid);
            if (invalid.Count > 0) errors["ipAllowlist"] = new[] { $"IP/CIDR không hợp lệ / invalid entries: {string.Join(", ", invalid)}" };
            else if (ips.Length > 1000) errors["ipAllowlist"] = new[] { "Tối đa 1000 ký tự / max 1000 characters." };
        }
        if (r.RateLimitPerMinute is < 1 or > 6000) errors["rateLimitPerMinute"] = new[] { "Giá trị 1..6000 / must be between 1 and 6000." };
        if (Clean(r.CallbackUrl) is { } cb)
        {
            if (cb.Length > 500 || !Uri.TryCreate(cb, UriKind.Absolute, out var cu) || cu.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(cu.UserInfo))
                errors["callbackUrl"] = new[] { "Callback URL phải là https:// hợp lệ / callbackUrl must be an absolute https URL." };
        }
        else if (r.SyncEnabled) errors["callbackUrl"] = new[] { "Cần callback URL khi bật đồng bộ / callbackUrl is required when syncEnabled." };
        if (r.SyncEvents is { Count: > 0 } evs)
        {
            var bad = evs.Where(e => !SyncStatusMapper.DefaultSyncEvents.Contains(e)).ToList();
            if (bad.Count > 0) errors["syncEvents"] = new[] { $"Sự kiện không hỗ trợ / unsupported: {string.Join(", ", bad)}. Allowed: {string.Join(", ", SyncStatusMapper.DefaultSyncEvents)}" };
        }
        if (r.DefaultOwnerUserId is { } owner &&
            await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Users WHERE Id = @owner AND IsActive = 1", new { owner }, cancellationToken: ct)) == 0)
            errors["defaultOwnerUserId"] = new[] { "Người dùng không tồn tại hoặc đã khóa / user not found or inactive." };
        if (r.Scopes is { } scopes && scopes.Where(x => !IntegrationScopes.IsValid(x)).ToList() is { Count: > 0 } badScopes)
            errors["scopes"] = new[] { $"Scope không hợp lệ / unknown scopes: {string.Join(", ", badScopes)}." };
        if (Clean(r.Description) is { Length: > 1000 }) errors["description"] = new[] { "Tối đa 1000 ký tự / max 1000 characters." };
        if (requireRowVersion && string.IsNullOrWhiteSpace(r.RowVersion)) errors["rowVersion"] = new[] { "rowVersion là bắt buộc / rowVersion is required." };
        if (errors.Count > 0) throw new ValidationException("One or more fields are invalid.", errors);
    }

    private static async Task<IntegrationApplication> LockAsync(SqlConnection conn, SqlTransaction tx, long id, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<IntegrationApplication>(new CommandDefinition(
            "SELECT * FROM intg.IntegrationApplications WITH (UPDLOCK, ROWLOCK) WHERE Id = @id", new { id }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("IntegrationApplication", id);

    public async Task<IntegrationApplicationDto> UpdateApplicationAsync(long id, UpdateIntegrationApplicationRequest r, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await ValidateAsync(conn, r, ct);
        byte[] rowVersion;
        try { rowVersion = Convert.FromBase64String(r.RowVersion!); }
        catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion không hợp lệ / invalid rowVersion."); }

        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var old = await LockAsync(conn, tx, id, ct);
        if (!old.RowVersion.SequenceEqual(rowVersion)) throw new ConflictException("The application was modified by someone else; reload and try again.");

        var syncCsv = r.SyncEvents is { Count: > 0 } evs ? string.Join(",", evs.Distinct()) : null;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationApplications SET Name = @Name, Website = @Website, ProductLine = @ProductLine, RequireSignature = @RequireSignature,
    IpAllowlist = @IpAllowlist, RateLimitPerMinute = @RateLimitPerMinute, CallbackUrl = @CallbackUrl, SyncEnabled = @SyncEnabled,
    SyncEventsCsv = @SyncEventsCsv, DefaultOwnerUserId = @DefaultOwnerUserId, IsActive = @IsActive, UpdatedAt = @now, UpdatedBy = @userId,
    ScopesCsv = COALESCE(@ScopesCsv, ScopesCsv), Description = @Description
WHERE Id = @id",
            new
            {
                id, Name = r.Name!.Trim(), Website = Clean(r.Website), ProductLine = Clean(r.ProductLine)?.ToUpperInvariant(), r.RequireSignature,
                IpAllowlist = Clean(r.IpAllowlist), r.RateLimitPerMinute, CallbackUrl = Clean(r.CallbackUrl), r.SyncEnabled, SyncEventsCsv = syncCsv,
                r.DefaultOwnerUserId, r.IsActive, now = _clock.UtcNow, userId = _user.UserId,
                ScopesCsv = r.Scopes is null ? null : string.Join(",", r.Scopes.Distinct()), Description = Clean(r.Description)
            }, tx, cancellationToken: ct));
        var updated = await LockAsync(conn, tx, id, ct);
        await _audit.WriteAsync(conn, tx, "UPDATE", "INTEGRATION_APPLICATION", id, AuditView(old), AuditView(updated), ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("integration.application_updated", "INTEGRATION_APPLICATION", id,
            new { code = updated.Code, updated.IsActive, updated.SyncEnabled }), ct);
        await tx.CommitAsync(ct);
        return ToDto(updated);
    }

    public const int MaxOverlapHours = 168;

    /// <summary>
    /// Issues a new API key + HMAC secret (returned ONCE). With <paramref name="overlapHours"/> = 0 the previous keys stop working
    /// immediately; otherwise they stay valid until now + overlap (max 7 days) so that the website can switch without downtime.
    /// </summary>
    public async Task<RotatedKeyDto> RotateKeyAsync(long id, int overlapHours = 0, CancellationToken ct = default)
    {
        if (overlapHours is < 0 or > MaxOverlapHours)
            throw ValidationException.For("overlapHours", $"Giá trị 0..{MaxOverlapHours} giờ / must be between 0 and {MaxOverlapHours} hours.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var app = await LockAsync(conn, tx, id, ct);
        var now = _clock.UtcNow;
        var (key, prefix, hmacSecret) = await IssueKeyAsync(conn, tx, id, now, ct);
        DateTime? validUntil = overlapHours > 0 ? now.AddHours(overlapHours) : null;
        if (validUntil is null)
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationApiKeys SET Status = 'REVOKED', RevokedAt = @now, RevokedBy = @userId, RevokeReason = N'Rotated'
WHERE ApplicationId = @id AND Status = 'ACTIVE' AND KeyPrefix <> @prefix",
                new { id, now, prefix, userId = _user.UserId }, tx, cancellationToken: ct));
        else
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationApiKeys SET ExpiresAt = @validUntil
WHERE ApplicationId = @id AND Status = 'ACTIVE' AND KeyPrefix <> @prefix AND (ExpiresAt IS NULL OR ExpiresAt > @validUntil)",
                new { id, prefix, validUntil }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "ROTATE_API_KEY", "INTEGRATION_APPLICATION", id,
            new { app.ApiKeyPrefix }, new { ApiKeyPrefix = prefix, overlapHours, previousKeysValidUntil = validUntil }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("integration.key_rotated", "INTEGRATION_APPLICATION", id,
            new { code = app.Code, apiKeyPrefix = prefix, overlapHours }), ct);
        await tx.CommitAsync(ct);
        return new RotatedKeyDto(key, hmacSecret, prefix, now, validUntil);
    }

    /// <summary>Creates a key row (unique prefix) and mirrors the newest key on the application row.</summary>
    internal async Task<(string Key, string Prefix, string HmacSecret)> IssueKeyAsync(SqlConnection conn, SqlTransaction tx, long appId, DateTime now,
        CancellationToken ct)
    {
        var hmacSecret = "xfs_" + RequestSigning.RandomToken(32);
        var enc = _protector.Protect(hmacSecret);
        for (var attempt = 0; ; attempt++)
        {
            var (key, prefix, hash) = RequestSigning.NewApiKey();
            var taken = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT (SELECT COUNT(*) FROM intg.IntegrationApiKeys WHERE KeyPrefix = @prefix)
     + (SELECT COUNT(*) FROM intg.IntegrationApplications WHERE ApiKeyPrefix = @prefix AND Id <> @appId)", new { prefix, appId }, tx, cancellationToken: ct));
            if (taken > 0 && attempt < 5) continue;
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO intg.IntegrationApiKeys (ApplicationId, KeyPrefix, KeyHash, HmacSecretEnc, CreatedAt, CreatedBy)
VALUES (@appId, @prefix, @hash, @enc, @now, @userId);
UPDATE intg.IntegrationApplications SET ApiKeyPrefix = @prefix, ApiKeyHash = @hash, HmacSecretEnc = @enc, KeyRotatedAt = @now,
    UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @appId",
                new { appId, prefix, hash, enc, now, userId = _user.UserId }, tx, cancellationToken: ct));
            return (key, prefix, hmacSecret);
        }
    }

    public async Task<RotatedCallbackSecretDto> RotateCallbackSecretAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var app = await LockAsync(conn, tx, id, ct);
        var secret = "xcs_" + RequestSigning.RandomToken(32);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationApplications SET CallbackSecretEnc = @enc, UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @id",
            new { id, enc = _protector.Protect(secret), now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "ROTATE_CALLBACK_SECRET", "INTEGRATION_APPLICATION", id, null, new { app.Code }, ct);
        await tx.CommitAsync(ct);
        return new RotatedCallbackSecretDto(secret);
    }

    // ------------------------------------------------------------------ logs
    private static (int Page, int Size, int Offset) Paging(int page, int pageSize)
    {
        var p = new PageRequest(page, pageSize);
        return (p.SafePage, p.SafePageSize, p.Offset);
    }

    public async Task<PagedResult<IntegrationRequestDto>> ListRequestsAsync(IntegrationRequestListQuery q, CancellationToken ct = default)
    {
        var (page, size, offset) = Paging(q.Page, q.PageSize);
        const string where = @"WHERE (@ApplicationId IS NULL OR r.ApplicationId = @ApplicationId) AND (@Status IS NULL OR r.Status = @Status)
  AND (@From IS NULL OR r.ReceivedAt >= @From) AND (@To IS NULL OR r.ReceivedAt < @To)
  AND (@Search IS NULL OR r.ClientIdempotencyKey LIKE @Search OR r.Endpoint LIKE @Search OR r.ErrorMessage LIKE @Search)";
        var args = new
        {
            q.ApplicationId, Status = Clean(q.Status)?.ToUpperInvariant(), q.From, q.To,
            Search = Clean(q.Search) is { } s ? "%" + s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%" : null, offset, size
        };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM intg.IntegrationRequests r {where}", args, cancellationToken: ct));
        var items = await conn.QueryAsync<IntegrationRequestDto>(new CommandDefinition($@"
SELECT r.Id, r.ApplicationId, a.Code AS ApplicationCode, r.Endpoint, r.ClientIdempotencyKey, r.Status, r.HttpStatus, r.ResultEntityType,
       r.ResultEntityId, r.IsDuplicateLead, r.ErrorMessage, r.IpAddress, r.ReceivedAt, r.ProcessedAt
FROM intg.IntegrationRequests r JOIN intg.IntegrationApplications a ON a.Id = r.ApplicationId
{where} ORDER BY r.Id {(q.SortDesc ? "DESC" : "ASC")} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", args, cancellationToken: ct));
        return new PagedResult<IntegrationRequestDto>(items.ToList(), total, page, size);
    }

    public async Task<IntegrationRequestDetailDto> GetRequestAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<IntegrationRequestDetailDto>(new CommandDefinition(@"
SELECT r.Id, r.ApplicationId, a.Code AS ApplicationCode, r.Endpoint, r.ClientIdempotencyKey, r.RequestHash, r.PayloadJson, r.Status, r.HttpStatus,
       r.ResultEntityType, r.ResultEntityId, r.ResultJson, r.IsDuplicateLead, r.ErrorMessage, r.IpAddress, r.UserAgent, r.ReceivedAt, r.ProcessedAt
FROM intg.IntegrationRequests r JOIN intg.IntegrationApplications a ON a.Id = r.ApplicationId WHERE r.Id = @id", new { id }, cancellationToken: ct))
            ?? throw new NotFoundException("IntegrationRequest", id);
    }

    public async Task<PagedResult<SyncLogDto>> ListSyncLogsAsync(SyncLogListQuery q, CancellationToken ct = default)
    {
        var (page, size, offset) = Paging(q.Page, q.PageSize);
        const string where = @"WHERE (@ApplicationId IS NULL OR s.ApplicationId = @ApplicationId) AND (@Status IS NULL OR s.Status = @Status)
  AND (@EventType IS NULL OR s.EventType = @EventType) AND (@SubscriptionId IS NULL OR s.SubscriptionId = @SubscriptionId)";
        var args = new { q.ApplicationId, Status = Clean(q.Status)?.ToUpperInvariant(), EventType = Clean(q.EventType), q.SubscriptionId, offset, size };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM intg.IntegrationSyncLogs s {where}", args, cancellationToken: ct));
        var items = await conn.QueryAsync<SyncLogDto>(new CommandDefinition($@"
SELECT s.Id, s.ApplicationId, a.Code AS ApplicationCode, s.EventType, s.EntityType, s.EntityId, s.ExternalRef, s.PayloadJson,
       s.OriginApplicationId, s.DomainEventId, s.Status, s.Attempts, s.NextAttemptAt, s.ResponseStatus, s.LastError, s.CreatedAt, s.SentAt,
       s.SubscriptionId, ws.Name AS SubscriptionName, s.RedeliveryOfId
FROM intg.IntegrationSyncLogs s JOIN intg.IntegrationApplications a ON a.Id = s.ApplicationId
LEFT JOIN intg.WebhookSubscriptions ws ON ws.Id = s.SubscriptionId
{where} ORDER BY s.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", args, cancellationToken: ct));
        return new PagedResult<SyncLogDto>(items.ToList(), total, page, size);
    }

    private sealed class SyncState { public string Status { get; set; } = ""; public int Attempts { get; set; } }

    /// <summary>Re-queues a FAILED / DEAD / SKIPPED delivery for immediate delivery (DEAD gets a fresh attempt budget).</summary>
    public async Task<SyncLogDto> RetrySyncAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var current = await conn.QuerySingleOrDefaultAsync<SyncState>(new CommandDefinition(
            "SELECT Status, Attempts FROM intg.IntegrationSyncLogs WITH (UPDLOCK, ROWLOCK) WHERE Id = @id", new { id }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("IntegrationSyncLog", id);
        if (current.Status == SyncStatuses.Sent) throw new ConflictException("This delivery was already sent successfully.");
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationSyncLogs SET Status = 'PENDING', NextAttemptAt = @now, LockedUntil = NULL,
    Attempts = CASE WHEN Status IN ('DEAD','SKIPPED') THEN 0 ELSE Attempts END WHERE Id = @id",
            new { id, now = _clock.UtcNow }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "RETRY_SYNC", "INTEGRATION_SYNC_LOG", id, new { current.Status, current.Attempts }, new { Status = "PENDING" }, ct);
        await tx.CommitAsync(ct);
        return await GetSyncLogAsync(conn, id, ct);
    }

    internal static async Task<SyncLogDto> GetSyncLogAsync(SqlConnection conn, long id, CancellationToken ct) =>
        await conn.QuerySingleAsync<SyncLogDto>(new CommandDefinition(@"
SELECT s.Id, s.ApplicationId, a.Code AS ApplicationCode, s.EventType, s.EntityType, s.EntityId, s.ExternalRef, s.PayloadJson,
       s.OriginApplicationId, s.DomainEventId, s.Status, s.Attempts, s.NextAttemptAt, s.ResponseStatus, s.LastError, s.CreatedAt, s.SentAt,
       s.SubscriptionId, ws.Name AS SubscriptionName, s.RedeliveryOfId
FROM intg.IntegrationSyncLogs s JOIN intg.IntegrationApplications a ON a.Id = s.ApplicationId
LEFT JOIN intg.WebhookSubscriptions ws ON ws.Id = s.SubscriptionId WHERE s.Id = @id", new { id }, cancellationToken: ct));

    public async Task<PagedResult<WebhookEventDto>> ListWebhookEventsAsync(WebhookEventListQuery q, CancellationToken ct = default)
    {
        var (page, size, offset) = Paging(q.Page, q.PageSize);
        const string where = @"WHERE (@ApplicationId IS NULL OR w.ApplicationId = @ApplicationId) AND (@Status IS NULL OR w.Status = @Status)
  AND (@EventType IS NULL OR w.EventType = @EventType)";
        var args = new { q.ApplicationId, Status = Clean(q.Status)?.ToUpperInvariant(), EventType = Clean(q.EventType)?.ToLowerInvariant(), offset, size };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM intg.WebhookEvents w {where}", args, cancellationToken: ct));
        var items = await conn.QueryAsync<WebhookEventDto>(new CommandDefinition($@"
SELECT w.Id, w.ApplicationId, a.Code AS ApplicationCode, w.EventId, w.EventType, w.OccurredAt, w.PayloadJson, w.Status, w.LeadId,
       w.ErrorMessage, w.ReceivedAt, w.ProcessedAt
FROM intg.WebhookEvents w JOIN intg.IntegrationApplications a ON a.Id = w.ApplicationId
{where} ORDER BY w.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", args, cancellationToken: ct));
        return new PagedResult<WebhookEventDto>(items.ToList(), total, page, size);
    }
}
