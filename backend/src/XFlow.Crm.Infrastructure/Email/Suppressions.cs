using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Email;

public static class SuppressionReasons
{
    public const string HardBounce = "HARD_BOUNCE", Complaint = "COMPLAINT", SoftBounceLimit = "SOFT_BOUNCE_LIMIT", Manual = "MANUAL";
    public static readonly string[] All = { HardBounce, Complaint, SoftBounceLimit, Manual };
}

public sealed record SuppressionItem(long Id, string Email, string Reason, string? Detail, string Source, long? DeliveryLogId, DateTime CreatedAt,
    long? CreatedBy, string? CreatedByName);

public sealed record SoftBounceItem(string Email, int BounceCount, DateTime FirstBounceAt, DateTime LastBounceAt, string? LastDetail);

public sealed class SuppressionInput
{
    public string? Email { get; set; }
    public string? Detail { get; set; }
}

public sealed class SuppressionRemoveInput
{
    public string? Reason { get; set; }
}

public sealed record BouncePolicy(int SoftBounceLimit);

public sealed class BouncePolicyInput
{
    public int? SoftBounceLimit { get; set; }
}

/// <summary>Email suppression list (hard bounces, complaints, repeated soft bounces, manual entries) and the soft-bounce policy.</summary>
public sealed class SuppressionService
{
    public const string PolicyKey = "email.bounce_policy";
    public const int DefaultSoftBounceLimit = 3;

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<SuppressionService> _log;

    public SuppressionService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, ILogger<SuppressionService> log)
    { _db = db; _audit = audit; _user = user; _log = log; }

    public async Task<PagedResult<SuppressionItem>> ListAsync(PageRequest page, string? reason, CancellationToken ct)
    {
        const string where = "(@reason IS NULL OR s.Reason=@reason) AND (@search IS NULL OR s.Email LIKE @like)";
        var p = new { reason, search = page.Search, like = $"%{page.Search?.Trim().ToLowerInvariant()}%", page.Offset, size = page.SafePageSize };
        await using var c = await _db.OpenAsync(ct);
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.EmailSuppressions s WHERE {where}", p, cancellationToken: ct));
        var items = await c.QueryAsync<SuppressionItem>(new CommandDefinition($@"SELECT s.Id, s.Email, s.Reason, s.Detail, s.Source, s.DeliveryLogId, s.CreatedAt,
    s.CreatedBy, u.FullName AS CreatedByName
FROM mkt.EmailSuppressions s LEFT JOIN sec.Users u ON u.Id = s.CreatedBy
WHERE {where} ORDER BY s.Id DESC OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<SuppressionItem>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    public async Task<IReadOnlyList<SoftBounceItem>> SoftBouncesAsync(string? search, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        return (await c.QueryAsync<SoftBounceItem>(new CommandDefinition(@"SELECT TOP 200 Email, BounceCount, FirstBounceAt, LastBounceAt, LastDetail
FROM mkt.EmailSoftBounces WHERE @search IS NULL OR Email LIKE @like ORDER BY LastBounceAt DESC",
            new { search, like = $"%{search?.Trim().ToLowerInvariant()}%" }, cancellationToken: ct))).ToList();
    }

    public async Task<SuppressionItem> AddAsync(SuppressionInput input, CancellationToken ct)
    {
        var email = RecipientNormalizer.NormalizeEmail(input.Email ?? "") ?? throw ValidationException.For("email", "Invalid email address");
        var detail = string.IsNullOrWhiteSpace(input.Detail) ? null : input.Detail.Trim();
        if (detail is { Length: > 1000 }) throw ValidationException.For("detail", "Detail is too long (max 1000)");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var id = await SuppressAsync(c, tx, _audit, email, SuppressionReasons.Manual, detail, "ADMIN", null, _user.UserId, ct);
        if (id is null) throw new ConflictException($"{email} is already suppressed.");
        await tx.CommitAsync(ct);
        _log.LogInformation("Email {Email} suppressed manually by user {UserId}", email, _user.UserId);
        return await GetAsync(c, id.Value, ct);
    }

    private static async Task<SuppressionItem> GetAsync(SqlConnection c, long id, CancellationToken ct) =>
        await c.QueryFirstOrDefaultAsync<SuppressionItem>(new CommandDefinition(@"SELECT s.Id, s.Email, s.Reason, s.Detail, s.Source, s.DeliveryLogId, s.CreatedAt,
    s.CreatedBy, u.FullName AS CreatedByName FROM mkt.EmailSuppressions s LEFT JOIN sec.Users u ON u.Id = s.CreatedBy WHERE s.Id=@id", new { id }, cancellationToken: ct))
        ?? throw new NotFoundException("EmailSuppression", id);

    /// <summary>Removes an address from the list (the reason is mandatory and audited) and resets its soft-bounce counter.</summary>
    public async Task RemoveAsync(long id, SuppressionRemoveInput input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw ValidationException.For("reason", "Enter why the address may receive email again");
        if (reason.Length > 500) throw ValidationException.For("reason", "Reason is too long (max 500)");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var old = await c.QueryFirstOrDefaultAsync<SuppressionItem>(new CommandDefinition(@"SELECT Id, Email, Reason, Detail, Source, DeliveryLogId, CreatedAt, CreatedBy,
    CAST(NULL AS NVARCHAR(200)) AS CreatedByName FROM mkt.EmailSuppressions WITH (UPDLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("EmailSuppression", id);
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EmailSuppressions WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EmailSoftBounces WHERE Email=@Email", new { old.Email }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "email_suppression.removed", "EMAIL_SUPPRESSION", id, new { old.Email, old.Reason, old.Source }, new { removalReason = reason }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Email {Email} removed from the suppression list by user {UserId}: {Reason}", old.Email, _user.UserId, reason);
    }

    /// <summary>Adds the address unless already present. Returns the new id, or null when it was already suppressed.</summary>
    public static async Task<long?> SuppressAsync(SqlConnection c, SqlTransaction tx, IAuditWriter audit, string email, string reason, string? detail,
        string source, long? deliveryLogId, long? userId, CancellationToken ct)
    {
        var exists = await c.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT Id FROM mkt.EmailSuppressions WITH (UPDLOCK, HOLDLOCK) WHERE Email=@email",
            new { email }, tx, cancellationToken: ct));
        if (exists is not null) return null;
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.EmailSuppressions (Email, Reason, Detail, Source, DeliveryLogId, CreatedBy)
OUTPUT INSERTED.Id VALUES (@email, @reason, @detail, @source, @deliveryLogId, @userId)",
            new { email, reason, detail = SendingDomainService.Clip(detail, 1000), source, deliveryLogId, userId }, tx, cancellationToken: ct));
        await audit.WriteAsync(c, tx, "email_suppression.added", "EMAIL_SUPPRESSION", id, null, new { email, reason, source, deliveryLogId }, ct);
        return id;
    }

    public static async Task<bool> IsSuppressedAsync(SqlConnection c, SqlTransaction? tx, string email, CancellationToken ct) =>
        await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.EmailSuppressions WHERE Email=@email", new { email }, tx, cancellationToken: ct)) > 0;

    // ------------------------------------------------------------------ policy
    public async Task<BouncePolicy> GetPolicyAsync(CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await SettingsConcurrency.TrackAsync(c, null, PolicyKey, ct);
        return await GetPolicyAsync(c, null, ct);
    }

    public static async Task<BouncePolicy> GetPolicyAsync(SqlConnection c, SqlTransaction? tx, CancellationToken ct)
    {
        var json = await c.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT ValueJson FROM core.Settings WHERE [Key]=@k", new { k = PolicyKey }, tx, cancellationToken: ct));
        if (string.IsNullOrWhiteSpace(json)) return new BouncePolicy(DefaultSoftBounceLimit);
        try
        {
            using var doc = JsonDocument.Parse(json);
            return new BouncePolicy(doc.RootElement.TryGetProperty("softBounceLimit", out var v) && v.TryGetInt32(out var n) && n is >= 1 and <= 20 ? n : DefaultSoftBounceLimit);
        }
        catch (JsonException) { return new BouncePolicy(DefaultSoftBounceLimit); }
    }

    public async Task<BouncePolicy> SavePolicyAsync(BouncePolicyInput input, CancellationToken ct)
    {
        if (input.SoftBounceLimit is not (>= 1 and <= 20)) throw ValidationException.For("softBounceLimit", "Soft bounce limit must be 1..20");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await SettingsConcurrency.CheckAsync(c, tx, PolicyKey, ct);
        var old = await GetPolicyAsync(c, tx, ct);
        var json = JsonSerializer.Serialize(new { softBounceLimit = input.SoftBounceLimit });
        await c.ExecuteAsync(new CommandDefinition(@"
MERGE core.Settings AS t USING (SELECT @k AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET ValueJson=@json, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHEN NOT MATCHED THEN INSERT ([Key], ValueJson, IsSecret, UpdatedBy) VALUES (@k, @json, 0, @uid);",
            new { k = PolicyKey, json, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "SETTINGS_UPDATED", "SETTINGS", null, new { key = PolicyKey, old.SoftBounceLimit }, new { key = PolicyKey, input.SoftBounceLimit }, ct);
        await SettingsConcurrency.TrackAsync(c, tx, PolicyKey, ct);
        await tx.CommitAsync(ct);
        return new BouncePolicy(input.SoftBounceLimit.Value);
    }
}
