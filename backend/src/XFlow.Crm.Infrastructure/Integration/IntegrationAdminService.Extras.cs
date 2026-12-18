using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

public sealed record CreateIntegrationApplicationRequest
{
    public string? Code { get; init; }
    public string? Name { get; init; }
    public string? Website { get; init; }
    public string? ProductLine { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string>? Scopes { get; init; }
    public string? IpAllowlist { get; init; }
    public int RateLimitPerMinute { get; init; } = 60;
    public bool RequireSignature { get; init; } = true;
    public long? DefaultOwnerUserId { get; init; }
}

public sealed record CreatedApplicationDto(IntegrationApplicationDto Application, RotatedKeyDto Credentials);

public sealed class IntegrationApiKeyDto
{
    public long Id { get; set; }
    public string KeyPrefix { get; set; } = "";
    /// <summary>ACTIVE, EXPIRING (valid until ExpiresAt), EXPIRED or REVOKED.</summary>
    public string Status { get; set; } = "";
    public DateTime? ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public string? LastUsedIp { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevokeReason { get; set; }
}

public sealed class WebhookSubscriptionDto
{
    public long Id { get; set; }
    public long ApplicationId { get; set; }
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string EventTypesCsv { get; set; } = "";
    public IReadOnlyList<string> EventTypes => IntegrationScopes.Parse(EventTypesCsv);
    public bool IsActive { get; set; }
    public DateTime? LastDeliveryAt { get; set; }
    public int PendingCount { get; set; }
    public int FailedCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public byte[] RowVersionBytes { get; set; } = Array.Empty<byte>();
    public string RowVersion => Convert.ToBase64String(RowVersionBytes);
}

public sealed record WebhookSubscriptionRequest
{
    public string? Name { get; init; }
    public string? Url { get; init; }
    public IReadOnlyList<string>? EventTypes { get; init; }
    public bool IsActive { get; init; } = true;
    public string? RowVersion { get; init; }
}

public sealed record CreatedSubscriptionDto(WebhookSubscriptionDto Subscription, string Secret);
public sealed record RevokeKeyRequest(string? Reason);

internal sealed class KeyState { public string Status { get; set; } = ""; public string KeyPrefix { get; set; } = ""; }

/// <summary>Application registration, API keys (rotation with overlap, revoke) and outbound webhook subscriptions.</summary>
public sealed partial class IntegrationAdminService
{
    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{1,49}$")] private static partial Regex AppCodeRegex();

    public async Task<CreatedApplicationDto> CreateApplicationAsync(CreateIntegrationApplicationRequest r, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var errors = new Dictionary<string, string[]>();
        var code = Clean(r.Code)?.ToLowerInvariant();
        if (code is null || !AppCodeRegex().IsMatch(code))
            errors["code"] = new[] { "Mã 2-50 ký tự a-z 0-9 _ - / code: 2-50 chars [a-z0-9_-]." };
        else if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM intg.IntegrationApplications WHERE Code = @code",
                     new { code }, cancellationToken: ct)) > 0)
            errors["code"] = new[] { "Mã ứng dụng đã tồn tại / code already exists." };
        if (r.Scopes is null || r.Scopes.Count == 0) errors["scopes"] = new[] { "Chọn ít nhất một scope / at least one scope is required." };
        var asUpdate = new UpdateIntegrationApplicationRequest
        {
            Name = r.Name, Website = r.Website, ProductLine = r.ProductLine, RequireSignature = r.RequireSignature, IpAllowlist = r.IpAllowlist,
            RateLimitPerMinute = r.RateLimitPerMinute, DefaultOwnerUserId = r.DefaultOwnerUserId, Scopes = r.Scopes, Description = r.Description,
        };
        await ValidateAsync(conn, asUpdate, ct, requireRowVersion: false, errors: errors);

        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var now = _clock.UtcNow;
        long id;
        try
        {
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.IntegrationApplications (Code, Name, Website, ProductLine, Description, ScopesCsv, IpAllowlist, RateLimitPerMinute, RequireSignature,
    DefaultOwnerUserId, IsActive, SyncEnabled, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@code, @Name, @Website, @ProductLine, @Description, @ScopesCsv, @IpAllowlist, @RateLimitPerMinute, @RequireSignature, @DefaultOwnerUserId,
    1, 0, @now, @userId)",
                new
                {
                    code, Name = r.Name!.Trim(), Website = Clean(r.Website), ProductLine = Clean(r.ProductLine)?.ToUpperInvariant(), Description = Clean(r.Description),
                    ScopesCsv = string.Join(",", r.Scopes!.Distinct()), IpAllowlist = Clean(r.IpAllowlist), r.RateLimitPerMinute, r.RequireSignature,
                    r.DefaultOwnerUserId, now, userId = _user.UserId
                }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw ValidationException.For("code", "Mã ứng dụng đã tồn tại / code already exists.");
        }
        var (key, prefix, secret) = await IssueKeyAsync(conn, tx, id, now, ct);
        var app = await LockAsync(conn, tx, id, ct);
        await _audit.WriteAsync(conn, tx, "CREATE", "INTEGRATION_APPLICATION", id, null, AuditView(app), ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("integration.application_created", "INTEGRATION_APPLICATION", id,
            new { code, scopes = app.ScopesCsv }), ct);
        await tx.CommitAsync(ct);
        return new CreatedApplicationDto(ToDto(app), new RotatedKeyDto(key, secret, prefix, now));
    }

    // ------------------------------------------------------------------ keys
    public async Task<IReadOnlyList<IntegrationApiKeyDto>> ListKeysAsync(long appId, CancellationToken ct = default)
    {
        await GetApplicationAsync(appId, ct);
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<IntegrationApiKeyDto>(new CommandDefinition(@"
SELECT Id, KeyPrefix, CASE WHEN Status = 'REVOKED' THEN 'REVOKED' WHEN ExpiresAt IS NULL THEN 'ACTIVE' WHEN ExpiresAt > @now THEN 'EXPIRING' ELSE 'EXPIRED' END AS Status,
       ExpiresAt, LastUsedAt, LastUsedIp, CreatedAt, RevokedAt, RevokeReason
FROM intg.IntegrationApiKeys WHERE ApplicationId = @appId ORDER BY Id DESC", new { appId, now = _clock.UtcNow }, cancellationToken: ct))).ToList();
    }

    public async Task RevokeKeyAsync(long appId, long keyId, string? reason, CancellationToken ct = default)
    {
        if (Clean(reason) is { Length: > 500 }) throw ValidationException.For("reason", "Tối đa 500 ký tự / max 500 characters.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var key = await conn.QuerySingleOrDefaultAsync<KeyState>(new CommandDefinition(
            "SELECT Status, KeyPrefix FROM intg.IntegrationApiKeys WITH (UPDLOCK, ROWLOCK) WHERE Id = @keyId AND ApplicationId = @appId",
            new { keyId, appId }, tx, cancellationToken: ct)) ?? throw new NotFoundException("IntegrationApiKey", keyId);
        if (key.Status == IntegrationApiKeyStatuses.Revoked) throw new ConflictException("This API key is already revoked.");
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationApiKeys SET Status = 'REVOKED', RevokedAt = @now, RevokedBy = @userId, RevokeReason = @reason WHERE Id = @keyId",
            new { keyId, now = _clock.UtcNow, userId = _user.UserId, reason = Clean(reason) }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "REVOKE_API_KEY", "INTEGRATION_APPLICATION", appId, new { key.KeyPrefix, key.Status },
            new { key.KeyPrefix, Status = "REVOKED", reason = Clean(reason) }, ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------ subscriptions
    private const string SubscriptionSelect = @"
SELECT s.Id, s.ApplicationId, s.Name, s.Url, s.EventTypesCsv, s.IsActive, s.LastDeliveryAt, s.CreatedAt, s.UpdatedAt, s.RowVersion AS RowVersionBytes,
       (SELECT COUNT(*) FROM intg.IntegrationSyncLogs x WHERE x.SubscriptionId = s.Id AND x.Status = 'PENDING') AS PendingCount,
       (SELECT COUNT(*) FROM intg.IntegrationSyncLogs x WHERE x.SubscriptionId = s.Id AND x.Status IN ('FAILED','DEAD')) AS FailedCount
FROM intg.WebhookSubscriptions s";

    public async Task<IReadOnlyList<WebhookSubscriptionDto>> ListSubscriptionsAsync(long appId, CancellationToken ct = default)
    {
        await GetApplicationAsync(appId, ct);
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<WebhookSubscriptionDto>(new CommandDefinition(
            SubscriptionSelect + " WHERE s.ApplicationId = @appId ORDER BY s.Id", new { appId }, cancellationToken: ct))).ToList();
    }

    private static async Task<WebhookSubscriptionDto> LoadSubscriptionAsync(SqlConnection conn, SqlTransaction? tx, long appId, long id, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<WebhookSubscriptionDto>(new CommandDefinition(
            SubscriptionSelect + " WHERE s.Id = @id AND s.ApplicationId = @appId", new { id, appId }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("WebhookSubscription", id);

    private static void ValidateSubscription(WebhookSubscriptionRequest r, bool requireRowVersion)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 200) errors["name"] = new[] { "Tên bắt buộc, tối đa 200 ký tự / name is required (max 200)." };
        var url = Clean(r.Url);
        if (url is null || url.Length > 500 || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(u.UserInfo))
            errors["url"] = new[] { "URL phải là https:// hợp lệ / url must be an absolute https URL." };
        if (r.EventTypes is not { Count: > 0 }) errors["eventTypes"] = new[] { "Chọn ít nhất một sự kiện / at least one event type is required." };
        else if (r.EventTypes.Where(e => !OutboundEvents.IsSubscribable(e)).ToList() is { Count: > 0 } bad)
            errors["eventTypes"] = new[] { $"Sự kiện không hỗ trợ / unsupported: {string.Join(", ", bad)}." };
        if (requireRowVersion && string.IsNullOrWhiteSpace(r.RowVersion)) errors["rowVersion"] = new[] { "rowVersion là bắt buộc / rowVersion is required." };
        if (errors.Count > 0) throw new ValidationException("One or more fields are invalid.", errors);
    }

    public async Task<CreatedSubscriptionDto> CreateSubscriptionAsync(long appId, WebhookSubscriptionRequest r, CancellationToken ct = default)
    {
        ValidateSubscription(r, requireRowVersion: false);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var app = await LockAsync(conn, tx, appId, ct);
        var secret = "xws_" + RequestSigning.RandomToken(32);
        var csv = string.Join(",", r.EventTypes!.Distinct());
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.WebhookSubscriptions (ApplicationId, Name, Url, SecretEnc, EventTypesCsv, IsActive, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@appId, @name, @url, @enc, @csv, @active, @now, @userId)",
            new { appId, name = r.Name!.Trim(), url = r.Url!.Trim(), enc = _protector.Protect(secret), csv, active = r.IsActive, now = _clock.UtcNow, userId = _user.UserId },
            tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "CREATE_WEBHOOK_SUBSCRIPTION", "INTEGRATION_APPLICATION", appId, null,
            new { subscriptionId = id, name = r.Name.Trim(), url = r.Url.Trim(), eventTypes = csv, r.IsActive, app.Code }, ct);
        var dto = await LoadSubscriptionAsync(conn, tx, appId, id, ct);
        await tx.CommitAsync(ct);
        return new CreatedSubscriptionDto(dto, secret);
    }

    public async Task<WebhookSubscriptionDto> UpdateSubscriptionAsync(long appId, long id, WebhookSubscriptionRequest r, CancellationToken ct = default)
    {
        ValidateSubscription(r, requireRowVersion: true);
        byte[] rowVersion;
        try { rowVersion = Convert.FromBase64String(r.RowVersion!); }
        catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion không hợp lệ / invalid rowVersion."); }
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM intg.WebhookSubscriptions WITH (UPDLOCK, ROWLOCK) WHERE Id = @id", new { id }, tx, cancellationToken: ct));
        var old = await LoadSubscriptionAsync(conn, tx, appId, id, ct);
        if (!old.RowVersionBytes.SequenceEqual(rowVersion)) throw new ConflictException("The subscription was modified by someone else; reload and try again.");
        var csv = string.Join(",", r.EventTypes!.Distinct());
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.WebhookSubscriptions SET Name = @name, Url = @url, EventTypesCsv = @csv, IsActive = @active, UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @id",
            new { id, name = r.Name!.Trim(), url = r.Url!.Trim(), csv, active = r.IsActive, now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "UPDATE_WEBHOOK_SUBSCRIPTION", "INTEGRATION_APPLICATION", appId,
            new { subscriptionId = id, old.Name, old.Url, eventTypes = old.EventTypesCsv, old.IsActive },
            new { subscriptionId = id, name = r.Name.Trim(), url = r.Url.Trim(), eventTypes = csv, r.IsActive }, ct);
        var dto = await LoadSubscriptionAsync(conn, tx, appId, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<RotatedCallbackSecretDto> RotateSubscriptionSecretAsync(long appId, long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var sub = await LoadSubscriptionAsync(conn, tx, appId, id, ct);
        var secret = "xws_" + RequestSigning.RandomToken(32);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE intg.WebhookSubscriptions SET SecretEnc = @enc, UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @id",
            new { id, enc = _protector.Protect(secret), now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "ROTATE_WEBHOOK_SECRET", "INTEGRATION_APPLICATION", appId, null, new { subscriptionId = id, sub.Name }, ct);
        await tx.CommitAsync(ct);
        return new RotatedCallbackSecretDto(secret);
    }

    /// <summary>Queues and immediately attempts a signed "integration.ping" delivery to the subscription URL.</summary>
    public async Task<SyncLogDto> TestSubscriptionAsync(long appId, long id, CancellationToken ct = default)
    {
        long logId;
        await using (var conn = await _db.OpenAsync(ct))
        {
            var sub = await LoadSubscriptionAsync(conn, null, appId, id, ct);
            if (!sub.IsActive) throw new BusinessRuleException("subscription_inactive", "Enable the subscription before sending a test delivery.");
            var code = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM intg.IntegrationApplications WHERE Id = @appId",
                new { appId }, cancellationToken: ct));
            var now = _clock.UtcNow;
            var json = JsonSerializer.Serialize(new
            {
                eventId = $"crm-ping-{Guid.NewGuid():N}", @event = OutboundEvents.Ping, occurredAt = DateTime.SpecifyKind(now, DateTimeKind.Utc),
                application = code, status = "ping", statusLabel = "Kiểm tra kết nối"
            }, JsonDefaults.Options);
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            logId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.IntegrationSyncLogs (ApplicationId, SubscriptionId, EventType, EntityType, EntityId, PayloadJson, PayloadHash, Status, NextAttemptAt)
OUTPUT INSERTED.Id VALUES (@appId, @id, @evt, 'WEBHOOK_SUBSCRIPTION', @id, @json, @hash, 'PENDING', @now)",
                new { appId, id, evt = OutboundEvents.Ping, json, hash = RequestSigning.Sha256Hex(json), now }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "TEST_WEBHOOK_SUBSCRIPTION", "INTEGRATION_APPLICATION", appId, null, new { subscriptionId = id, syncLogId = logId }, ct);
            await tx.CommitAsync(ct);
        }
        await _delivery.DeliverNowAsync(logId, ct);
        await using var c2 = await _db.OpenAsync(ct);
        return await GetSyncLogAsync(c2, logId, ct);
    }

    /// <summary>
    /// Re-delivers a delivery: a SENT one is copied into a new PENDING row (RedeliveryOfId) so the history stays intact;
    /// FAILED / DEAD / SKIPPED / PENDING ones are re-queued as by <see cref="RetrySyncAsync"/>. The attempt is made immediately.
    /// </summary>
    public async Task<SyncLogDto> RedeliverSyncAsync(long id, CancellationToken ct = default)
    {
        long targetId;
        await using (var conn = await _db.OpenAsync(ct))
        {
            var status = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Status FROM intg.IntegrationSyncLogs WHERE Id = @id",
                new { id }, cancellationToken: ct)) ?? throw new NotFoundException("IntegrationSyncLog", id);
            if (status != SyncStatuses.Sent)
            {
                await RetrySyncAsync(id, ct);
                targetId = id;
            }
            else
            {
                await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
                targetId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.IntegrationSyncLogs (ApplicationId, SubscriptionId, EventType, EntityType, EntityId, ExternalRef, PayloadJson, PayloadHash,
    OriginApplicationId, DomainEventId, Status, NextAttemptAt, RedeliveryOfId)
OUTPUT INSERTED.Id
SELECT ApplicationId, SubscriptionId, EventType, EntityType, EntityId, ExternalRef, PayloadJson, PayloadHash, OriginApplicationId, DomainEventId,
    'PENDING', @now, Id FROM intg.IntegrationSyncLogs WHERE Id = @id", new { id, now = _clock.UtcNow }, tx, cancellationToken: ct));
                await _audit.WriteAsync(conn, tx, "REDELIVER_SYNC", "INTEGRATION_SYNC_LOG", id, new { Status = status }, new { redeliveryId = targetId }, ct);
                await tx.CommitAsync(ct);
            }
        }
        await _delivery.DeliverNowAsync(targetId, ct);
        await using var c2 = await _db.OpenAsync(ct);
        return await GetSyncLogAsync(c2, targetId, ct);
    }
}
