using System.Data;
using System.Text.Json;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Workspace;

/// <summary>
/// Reminder settings (core.Settings key <c>workspace.reminders</c>).
/// PaymentDueDays: installments are reminded to the contract owner and the accountants this many Vietnamese calendar days before
/// their due date (each value once per installment); empty = off.
/// </summary>
public sealed record ReminderSettings
{
    public const string Key = "workspace.reminders";
    public IReadOnlyList<int> PaymentDueDays { get; init; } = new[] { 7, 3, 1 };
    /// <summary>Also remind users with the ACCOUNTANT role (besides the contract owner).</summary>
    public bool NotifyAccountants { get; init; } = true;
    /// <summary>Default reminder offered for new appointments in the calendar (minutes before; null = none).</summary>
    public int? DefaultActivityReminderMinutes { get; init; } = 15;

    public Dictionary<string, string[]> Validate()
    {
        var e = new Dictionary<string, string[]>();
        if (PaymentDueDays is null) e["paymentDueDays"] = new[] { "Required (may be empty)." };
        else if (PaymentDueDays.Count > 10) e["paymentDueDays"] = new[] { "At most 10 values." };
        else if (PaymentDueDays.Any(d => d is < 0 or > 90)) e["paymentDueDays"] = new[] { "Each value must be between 0 and 90 days." };
        if (DefaultActivityReminderMinutes is < 0 or > 10080) e["defaultActivityReminderMinutes"] = new[] { "Must be between 0 and 10080 minutes." };
        return e;
    }

    public ReminderSettings Normalized() => this with { PaymentDueDays = (PaymentDueDays ?? Array.Empty<int>()).Distinct().OrderByDescending(d => d).ToArray() };
}

/// <summary>
/// Data-retention periods in days (core.Settings key <c>workspace.retention</c>); null = keep forever. Each category has a floor so a
/// typo cannot wipe recent operational data (audit trail ≥ 365 days, others ≥ 30 days).
/// </summary>
public sealed record RetentionSettings
{
    public const string Key = "workspace.retention";
    public int? AuditLogDays { get; init; }
    public int? IntegrationLogDays { get; init; }
    public int? MessageLogDays { get; init; }
    public int? NotificationDays { get; init; }
    /// <summary>When true the daily job purges automatically; otherwise only the manual "purge now" action does.</summary>
    public bool AutoPurgeEnabled { get; init; }

    public static readonly IReadOnlyDictionary<string, int> MinimumDays = new Dictionary<string, int>
    {
        ["auditLogDays"] = 365, ["integrationLogDays"] = 30, ["messageLogDays"] = 30, ["notificationDays"] = 30,
    };
    public const int MaximumDays = 3650;

    public Dictionary<string, string[]> Validate()
    {
        var e = new Dictionary<string, string[]>();
        void Check(string field, int? v)
        {
            if (v is null) return;
            if (v < MinimumDays[field] || v > MaximumDays) e[field] = new[] { $"Must be between {MinimumDays[field]} and {MaximumDays} days (or empty to keep forever)." };
        }
        Check("auditLogDays", AuditLogDays); Check("integrationLogDays", IntegrationLogDays);
        Check("messageLogDays", MessageLogDays); Check("notificationDays", NotificationDays);
        return e;
    }
}

/// <summary>JSON settings rows of core.Settings (non-secret). Missing / unreadable rows fall back to the caller's defaults.</summary>
public sealed class WorkspaceSettingsStore
{
    private readonly IDbConnectionFactory _db;
    public WorkspaceSettingsStore(IDbConnectionFactory db) => _db = db;

    public async Task<(T Value, DateTime? UpdatedAt, long? UpdatedBy)> GetAsync<T>(string key, T defaults, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetAsync(conn, null, key, defaults, ct);
    }

    public static async Task<(T Value, DateTime? UpdatedAt, long? UpdatedBy)> GetAsync<T>(IDbConnection conn, IDbTransaction? tx, string key, T defaults,
        CancellationToken ct = default)
    {
        var row = await conn.QuerySingleOrDefaultAsync<(string ValueJson, DateTime UpdatedAt, long? UpdatedBy)?>(new CommandDefinition(
            "SELECT ValueJson, UpdatedAt, UpdatedBy FROM core.Settings WHERE [Key]=@key", new { key }, tx, cancellationToken: ct));
        if (tx is null) await SettingsConcurrency.TrackAsync(conn, null, key, ct); // admin reads: ETag for optimistic concurrency
        if (row is null) return (defaults, null, null);
        try { return (JsonSerializer.Deserialize<T>(row.Value.ValueJson, JsonDefaults.Options) ?? defaults, row.Value.UpdatedAt, row.Value.UpdatedBy); }
        catch (JsonException) { return (defaults, row.Value.UpdatedAt, row.Value.UpdatedBy); }
    }

    /// <summary>Upserts the row (inside the caller's transaction, so the audit entry is written atomically).</summary>
    public static async Task SaveAsync(IDbConnection conn, IDbTransaction tx, string key, object value, long? userId, DateTime now, CancellationToken ct = default)
    {
        await SettingsConcurrency.CheckAsync(conn, tx, key, ct); // If-Match → 409 when the row changed since it was loaded
        await conn.ExecuteAsync(new CommandDefinition(@"
MERGE core.Settings WITH (HOLDLOCK) AS t USING (SELECT @key AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET ValueJson=@json, UpdatedAt=@now, UpdatedBy=@userId
WHEN NOT MATCHED THEN INSERT ([Key], ValueJson, IsSecret, UpdatedAt, UpdatedBy) VALUES (@key, @json, 0, @now, @userId);",
            new { key, json = JsonDefaults.Serialize(value), now, userId }, tx, cancellationToken: ct));
        await SettingsConcurrency.TrackAsync(conn, tx, key, ct);
    }
}

/// <summary>Settings DTO returned by the admin endpoints.</summary>
public sealed record SettingsEnvelope<T>(T Value, DateTime? UpdatedAt, long? UpdatedBy);

/// <summary>Administers the reminder settings (settings.manage).</summary>
public sealed class ReminderSettingsService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly Core.Contracts.IAuditWriter _audit;
    private readonly IClock _clock;
    public ReminderSettingsService(IDbConnectionFactory db, ICurrentUser user, Core.Contracts.IAuditWriter audit, IClock clock)
    { _db = db; _user = user; _audit = audit; _clock = clock; }

    public async Task<SettingsEnvelope<ReminderSettings>> GetAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (v, at, by) = await WorkspaceSettingsStore.GetAsync(conn, null, ReminderSettings.Key, new ReminderSettings(), ct);
        return new(v, at, by);
    }

    public async Task<SettingsEnvelope<ReminderSettings>> SaveAsync(ReminderSettings input, CancellationToken ct)
    {
        var errors = input.Validate();
        if (errors.Count > 0) throw new ValidationException("The reminder settings are invalid.", errors);
        var value = input.Normalized();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (old, _, _) = await WorkspaceSettingsStore.GetAsync(conn, tx, ReminderSettings.Key, new ReminderSettings(), ct);
        await WorkspaceSettingsStore.SaveAsync(conn, tx, ReminderSettings.Key, value, _user.UserId, _clock.UtcNow, ct);
        await _audit.WriteAsync(conn, tx, "settings.reminders_updated", "SETTINGS", null, old, value, ct);
        await tx.CommitAsync(ct);
        return new(value, _clock.UtcNow, _user.UserId);
    }
}
