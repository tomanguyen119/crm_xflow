using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Workspace;

public sealed record RetentionTargetCount(string Category, string Table, int Days, DateTime Cutoff, int Rows);
public sealed record RetentionRunResult(bool DryRun, DateTime RanAt, IReadOnlyList<RetentionTargetCount> Targets)
{
    public int Total => Targets.Sum(t => t.Rows);
}

/// <summary>
/// Data-retention purge of operational logs. Only rows older than the configured period are removed, and only rows no longer used by
/// running processes: pending / failed (retried) sync deliveries, webhook events still RECEIVED and queued messages are kept; campaign
/// messages are kept because campaign cost reports read them. Business records (leads, contracts, payments...) are never purged here.
/// </summary>
public sealed class DataRetentionService
{
    private const int BatchSize = 5000;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<DataRetentionService> _log;

    public DataRetentionService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<DataRetentionService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    /// <summary>(category, table, date column, extra predicate) — fixed SQL fragments, never user input.</summary>
    private static readonly (string Category, string Table, string DateColumn, string Extra)[] Targets =
    {
        ("audit", "core.AuditLogs", "CreatedAt", ""),
        ("integration", "intg.IntegrationRequests", "ReceivedAt", ""),
        ("integration", "intg.WebhookEvents", "ReceivedAt", " AND Status <> 'RECEIVED'"),
        ("integration", "intg.IntegrationSyncLogs", "CreatedAt", " AND Status IN ('SENT','SKIPPED','DEAD')"),
        ("message", "mkt.MessageDeliveryLogs", "CreatedAt", " AND Status <> 'QUEUED' AND (EntityType IS NULL OR EntityType <> 'CAMPAIGN')"),
        ("notification", "core.Notifications", "CreatedAt", ""),
    };

    private static int? DaysFor(RetentionSettings s, string category) => category switch
    {
        "audit" => s.AuditLogDays, "integration" => s.IntegrationLogDays, "message" => s.MessageLogDays, "notification" => s.NotificationDays, _ => null
    };

    public async Task<SettingsEnvelope<RetentionSettings>> GetSettingsAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (v, at, by) = await WorkspaceSettingsStore.GetAsync(conn, null, RetentionSettings.Key, new RetentionSettings(), ct);
        return new(v, at, by);
    }

    public async Task<SettingsEnvelope<RetentionSettings>> SaveSettingsAsync(RetentionSettings input, CancellationToken ct)
    {
        if (input is null) throw ValidationException.For("settings", "Settings are required.");
        var errors = input.Validate();
        if (errors.Count > 0) throw new ValidationException("The retention settings are invalid.", errors);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (old, _, _) = await WorkspaceSettingsStore.GetAsync(conn, tx, RetentionSettings.Key, new RetentionSettings(), ct);
        await WorkspaceSettingsStore.SaveAsync(conn, tx, RetentionSettings.Key, input, _user.UserId, _clock.UtcNow, ct);
        await _audit.WriteAsync(conn, tx, "settings.retention_updated", "SETTINGS", null, old, input, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Retention settings updated by {UserId}: {@Settings}", _user.UserId, input);
        return new(input, _clock.UtcNow, _user.UserId);
    }

    /// <summary>Counts (dryRun) or deletes the rows past their retention period. A real run writes one retention.purged audit entry.</summary>
    public async Task<RetentionRunResult> RunAsync(bool dryRun, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        var (settings, _, _) = await WorkspaceSettingsStore.GetAsync(conn, null, RetentionSettings.Key, new RetentionSettings(), ct);
        if (settings.Validate().Count > 0) throw new BusinessRuleException("retention_settings_invalid", "The stored retention settings are invalid; save them again.");
        var results = new List<RetentionTargetCount>();
        foreach (var (category, table, column, extra) in Targets)
        {
            if (DaysFor(settings, category) is not { } days) continue;
            var cutoff = now.AddDays(-days);
            var where = $"{column} < @cutoff{extra}";
            int rows;
            if (dryRun)
                rows = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {table} WHERE {where}", new { cutoff }, cancellationToken: ct, commandTimeout: 300));
            else
            {
                rows = 0;
                while (true)
                {
                    var n = await conn.ExecuteAsync(new CommandDefinition($"DELETE TOP (@batch) FROM {table} WHERE {where}", new { cutoff, batch = BatchSize },
                        cancellationToken: ct, commandTimeout: 300));
                    rows += n;
                    if (n < BatchSize) break;
                }
            }
            results.Add(new RetentionTargetCount(category, table, days, cutoff, rows));
        }
        var result = new RetentionRunResult(dryRun, now, results);
        if (!dryRun && (result.Total > 0 || _user.UserId is not null)) // scheduled runs that removed nothing leave no trail
        {
            // written after the purge, so the entry itself is never part of what it reports
            await _audit.WriteAsync(conn, null, "retention.purged", "SETTINGS", null, null,
                new { total = result.Total, targets = results.Select(r => new { r.Category, r.Table, r.Days, r.Cutoff, r.Rows }) }, ct);
            _log.LogInformation("Data retention purge removed {Total} row(s): {@Targets}", result.Total, results);
        }
        return result;
    }
}

public sealed class WorkspaceOptions
{
    /// <summary>How often the reminder scan runs (activity reminders, payment-due reminders).</summary>
    public int ReminderScanIntervalMinutes { get; set; } = 1;
    /// <summary>How often the automatic retention purge is attempted (only when enabled in the retention settings).</summary>
    public int RetentionIntervalHours { get; set; } = 6;
}

/// <summary>Runs the automatic data-retention purge when it is enabled in the settings (actor: scheduler).</summary>
public sealed class DataRetentionWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly WorkspaceOptions _opt;
    private readonly ILogger<DataRetentionWorker> _log;

    public DataRetentionWorker(IServiceProvider root, WorkspaceOptions opt, ILogger<DataRetentionWorker> log) { _root = root; _opt = opt; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                var settings = await scope.ServiceProvider.GetRequiredService<WorkspaceSettingsStore>()
                    .GetAsync(RetentionSettings.Key, new RetentionSettings(), stoppingToken);
                if (settings.Value.AutoPurgeEnabled)
                    await scope.ServiceProvider.GetRequiredService<DataRetentionService>().RunAsync(false, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (SqlException ex) { _log.LogError(ex, "Data retention purge failed (database)"); }
            catch (Exception ex) { _log.LogError(ex, "Data retention purge failed"); }
            try { await Task.Delay(TimeSpan.FromHours(Math.Max(1, _opt.RetentionIntervalHours)), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
