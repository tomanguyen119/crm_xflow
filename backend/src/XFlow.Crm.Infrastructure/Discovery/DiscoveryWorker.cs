using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Discovery;

/// <summary>
/// Runs RUNNING campaigns whose schedule is due (INTERVAL / CRON) and purges raw provider payloads older than
/// Discovery:RawRetentionDays. Registered only when Workers:Enabled is true — enable it on ONE instance; the per-campaign
/// lock (discovery.Campaigns.LockedUntil) additionally prevents concurrent runs of the same campaign.
/// </summary>
public sealed class DiscoveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly DiscoveryOptions _opt;
    private readonly ILogger<DiscoveryWorker> _log;
    private DateTime _lastPurge = DateTime.MinValue;

    public DiscoveryWorker(IServiceScopeFactory scopes, IOptions<DiscoveryOptions> opt, ILogger<DiscoveryWorker> log)
    {
        _scopes = scopes; _opt = opt.Value; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("Discovery worker started (interval {Seconds}s)", _opt.WorkerIntervalSeconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(10, _opt.WorkerIntervalSeconds)));
        do
        {
            try { await TickAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Discovery worker tick failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One scheduling pass (public so it can be driven explicitly).</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var now = clock.UtcNow;
        List<long> due;
        await using (var conn = await db.OpenAsync(ct))
        {
            due = (await conn.QueryAsync<long>(new CommandDefinition(@"
SELECT TOP 20 Id FROM discovery.Campaigns
WHERE IsDeleted = 0 AND Status = 'RUNNING' AND ScheduleType <> 'MANUAL'
  AND (NextRunAt IS NULL OR NextRunAt <= @now) AND (LockedUntil IS NULL OR LockedUntil < @now)
ORDER BY NextRunAt", new { now }, cancellationToken: ct))).ToList();

            if (now - _lastPurge > TimeSpan.FromHours(1))
            {
                var purged = await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE discovery.Results SET RawJson = NULL, WebsiteText = NULL WHERE (RawJson IS NOT NULL OR WebsiteText IS NOT NULL) AND CollectedAt < @cutoff",
                    new { cutoff = now.AddDays(-Math.Max(1, _opt.RawRetentionDays)) }, cancellationToken: ct));
                if (purged > 0) _log.LogInformation("Purged raw provider payload of {Count} discovery results", purged);
                var logs = await conn.ExecuteAsync(new CommandDefinition("DELETE TOP (5000) FROM discovery.SourceRequestLogs WHERE CreatedAt < @cutoff",
                    new { cutoff = now.AddDays(-Math.Max(7, _opt.RequestLogRetentionDays)) }, cancellationToken: ct));
                if (logs > 0) _log.LogInformation("Purged {Count} discovery source request log rows", logs);
                _lastPurge = now;
            }
        }

        foreach (var id in due)
        {
            using var runScope = _scopes.CreateScope();
            var runner = runScope.ServiceProvider.GetRequiredService<IDiscoveryRunner>();
            try
            {
                var run = await runner.RunCampaignAsync(id, "SCHEDULE", ct);
                _log.LogInformation("Scheduled discovery run {RunId} of campaign {Id}: {Status} {Reason}", run.Id, id, run.Status, run.StopReason);
            }
            catch (AppException ex) { _log.LogWarning("Scheduled discovery run of campaign {Id} skipped: {Message}", id, ex.Message); }
        }
    }
}
