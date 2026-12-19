using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Renewals;

public interface IRenewalSettingsService
{
    Task<RenewalSettingsDto> GetAsync(CancellationToken ct = default);
    Task<RenewalSettingsDto> UpdateAsync(RenewalSettingsRequest r, CancellationToken ct = default);
    Task<RenewalExtensionDto> GetExtensionAsync(CancellationToken ct = default);
    Task<RenewalExtensionDto> UpdateExtensionAsync(RenewalExtensionRequest r, CancellationToken ct = default);
}

/// <summary>
/// The renewal reminder cycle, stored as core.Settings key <c>renewals.reminders</c> ({"daysBefore":[...],"daysAfter":[...]}),
/// and when new renewal cases extend the term, key <c>renewals.extension</c> ({"extendOn":"PAYMENT"|"ACCEPTANCE"}). Each key is its own
/// endpoint so each carries its own ETag / If-Match (SettingsConcurrency).
/// </summary>
public sealed class RenewalSettingsService : IRenewalSettingsService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Stored(List<int>? DaysBefore, List<int>? DaysAfter);
    private sealed class SettingRow { public string ValueJson { get; set; } = ""; public DateTime UpdatedAt { get; set; } public long? UpdatedBy { get; set; } }

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<RenewalSettingsService> _log;

    public RenewalSettingsService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, ILogger<RenewalSettingsService> log)
    { _db = db; _audit = audit; _user = user; _log = log; }

    /// <summary>The configured policy; falls back to the default cycle when the setting is missing or unreadable.</summary>
    public static async Task<RenewalReminderPolicy> LoadPolicyAsync(IDbConnection conn, IDbTransaction? tx, CancellationToken ct, ILogger? log = null)
    {
        var json = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ValueJson FROM core.Settings WHERE [Key]=@k", new { k = RenewalReminderPolicy.SettingsKey }, tx, cancellationToken: ct));
        return Parse(json, log);
    }

    internal static RenewalReminderPolicy Parse(string? json, ILogger? log = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return RenewalReminderPolicy.Default;
        try
        {
            var s = JsonSerializer.Deserialize<Stored>(json, Json);
            return RenewalReminderPolicy.Normalize(s?.DaysBefore, s?.DaysAfter);
        }
        catch (Exception ex) when (ex is JsonException or ValidationException)
        {
            log?.LogWarning(ex, "Invalid {Key} setting; using the default reminder cycle", RenewalReminderPolicy.SettingsKey);
            return RenewalReminderPolicy.Default;
        }
    }

    public async Task<RenewalSettingsDto> GetAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await SettingsConcurrency.TrackAsync(conn, null, RenewalReminderPolicy.SettingsKey, ct);
        return await LoadDtoAsync(conn, null, ct);
    }

    private async Task<RenewalSettingsDto> LoadDtoAsync(IDbConnection conn, IDbTransaction? tx, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<SettingRow>(new CommandDefinition(
            "SELECT ValueJson, UpdatedAt, UpdatedBy FROM core.Settings WHERE [Key]=@k", new { k = RenewalReminderPolicy.SettingsKey }, tx, cancellationToken: ct));
        var policy = Parse(row?.ValueJson, _log);
        return new RenewalSettingsDto(policy.DaysBefore, policy.DaysAfter, policy.WindowDays, policy.LookbackDays, row?.UpdatedAt, row?.UpdatedBy);
    }

    public async Task<RenewalSettingsDto> UpdateAsync(RenewalSettingsRequest r, CancellationToken ct = default)
    {
        var policy = RenewalReminderPolicy.Normalize(r.DaysBefore, r.DaysAfter);
        var json = JsonSerializer.Serialize(new Stored(policy.DaysBefore.ToList(), policy.DaysAfter.ToList()), Json);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SettingsConcurrency.CheckAsync(conn, tx, RenewalReminderPolicy.SettingsKey, ct);
        var before = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ValueJson FROM core.Settings WITH (UPDLOCK, HOLDLOCK) WHERE [Key]=@k", new { k = RenewalReminderPolicy.SettingsKey }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(@"
MERGE core.Settings AS t USING (SELECT @k AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET ValueJson=@json, IsSecret=0, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHEN NOT MATCHED THEN INSERT ([Key], ValueJson, IsSecret, UpdatedBy) VALUES (@k, @json, 0, @uid);",
            new { k = RenewalReminderPolicy.SettingsKey, json, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "SETTINGS_UPDATED", "SETTINGS", null, new { key = RenewalReminderPolicy.SettingsKey, value = before },
            new { key = RenewalReminderPolicy.SettingsKey, value = json }, ct);
        var dto = await LoadDtoAsync(conn, tx, ct);
        await SettingsConcurrency.TrackAsync(conn, tx, RenewalReminderPolicy.SettingsKey, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Renewal reminder cycle changed by {UserId}: before {Before}, after {After}", _user.UserId,
            string.Join(",", policy.DaysBefore), string.Join(",", policy.DaysAfter));
        return dto;
    }

    // ------------------------------ extension trigger ------------------------------
    private async Task<RenewalExtensionDto> LoadExtensionAsync(IDbConnection conn, IDbTransaction? tx, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<SettingRow>(new CommandDefinition(
            "SELECT ValueJson, UpdatedAt, UpdatedBy FROM core.Settings WHERE [Key]=@k", new { k = RenewalExtendOn.SettingsKey }, tx, cancellationToken: ct));
        return new RenewalExtensionDto(RenewalEngine.ParseExtendOn(row?.ValueJson, _log), row?.UpdatedAt, row?.UpdatedBy);
    }

    public async Task<RenewalExtensionDto> GetExtensionAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await SettingsConcurrency.TrackAsync(conn, null, RenewalExtendOn.SettingsKey, ct);
        return await LoadExtensionAsync(conn, null, ct);
    }

    /// <summary>Stores the extension trigger of new renewal cases (existing cases keep theirs). Audited when it changes; If-Match checked.</summary>
    public async Task<RenewalExtensionDto> UpdateExtensionAsync(RenewalExtensionRequest r, CancellationToken ct = default)
    {
        var extendOn = r.ExtendOn?.Trim().ToUpperInvariant();
        new Validator().OneOf("extendOn", extendOn, RenewalExtendOn.All).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SettingsConcurrency.CheckAsync(conn, tx, RenewalExtendOn.SettingsKey, ct);
        var before = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ValueJson FROM core.Settings WITH (UPDLOCK, HOLDLOCK) WHERE [Key]=@k", new { k = RenewalExtendOn.SettingsKey }, tx, cancellationToken: ct));
        var previous = RenewalEngine.ParseExtendOn(before, _log);
        if (before is null || previous != extendOn)
        {
            var json = JsonSerializer.Serialize(new { extendOn }, Json);
            await conn.ExecuteAsync(new CommandDefinition(@"
MERGE core.Settings AS t USING (SELECT @k AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET ValueJson=@json, IsSecret=0, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHEN NOT MATCHED THEN INSERT ([Key], ValueJson, IsSecret, UpdatedBy) VALUES (@k, @json, 0, @uid);",
                new { k = RenewalExtendOn.SettingsKey, json, uid = _user.UserId }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "SETTINGS_UPDATED", "SETTINGS", null, new { key = RenewalExtendOn.SettingsKey, value = before },
                new { key = RenewalExtendOn.SettingsKey, value = json }, ct);
        }
        var dto = await LoadExtensionAsync(conn, tx, ct);
        await SettingsConcurrency.TrackAsync(conn, tx, RenewalExtendOn.SettingsKey, ct);
        await tx.CommitAsync(ct);
        if (previous != extendOn)
            _log.LogInformation("Renewal extension trigger changed by {UserId}: {Before} -> {After}", _user.UserId, previous, extendOn);
        return dto;
    }
}
