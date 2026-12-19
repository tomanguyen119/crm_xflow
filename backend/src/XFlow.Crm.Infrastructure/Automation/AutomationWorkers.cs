using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>Every DispatchIntervalSeconds (2s): dispatch pending outbox events, resume due workflow executions, deliver due workflow reminders.</summary>
public sealed class AutomationDispatchWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly AutomationOptions _opt;
    private readonly IClock _clock;
    private readonly ILogger<AutomationDispatchWorker> _log;

    public AutomationDispatchWorker(IServiceProvider root, AutomationOptions opt, IClock clock, ILogger<AutomationDispatchWorker> log)
    { _root = root; _opt = opt; _clock = clock; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _opt.DispatchIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var ok = false;
            try
            {
                int processed;
                do
                {
                    await using var scope = ActorScope.Create(_root, ActorScope.Automation);
                    processed = await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync(100, stoppingToken);
                } while (processed == 100 && !stoppingToken.IsCancellationRequested);

                await using (var scope = ActorScope.Create(_root, ActorScope.Automation))
                    await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().ResumeDueAsync(_clock.UtcNow, 50, stoppingToken);
                await using (var scope = ActorScope.Create(_root, ActorScope.Automation))
                    await scope.ServiceProvider.GetRequiredService<WorkflowReminderDispatcher>().DispatchDueAsync(_clock.UtcNow, 100, stoppingToken);
                if (CrmTelemetry.OutboxBacklog.Enabled) // only while an OpenTelemetry meter listener is attached (Telemetry:* configured)
                    await using (var scope = ActorScope.Create(_root, ActorScope.Automation))
                    {
                        await using var conn = await scope.ServiceProvider.GetRequiredService<Data.IDbConnectionFactory>().OpenAsync(stoppingToken);
                        CrmTelemetry.SetOutboxBacklog(await Dapper.SqlMapper.ExecuteScalarAsync<long>(conn, new Dapper.CommandDefinition(
                            "SELECT COUNT_BIG(*) FROM wf.DomainEvents WHERE Status IN ('PENDING','PROCESSING')", cancellationToken: stoppingToken)));
                    }
                ok = true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Automation dispatch loop failed"); }
            CrmTelemetry.RecordWorkerRun("automation.dispatch", started, ok);
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>Every ScanIntervalMinutes (5 min): run the scheduled scanner (stale / overdue / expiring reminders).</summary>
public sealed class AutomationSchedulerWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly AutomationOptions _opt;
    private readonly IClock _clock;
    private readonly ILogger<AutomationSchedulerWorker> _log;

    public AutomationSchedulerWorker(IServiceProvider root, AutomationOptions opt, IClock clock, ILogger<AutomationSchedulerWorker> log)
    { _root = root; _opt = opt; _clock = clock; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromMinutes(Math.Max(1, _opt.ScanIntervalMinutes));
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var ok = false;
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                await scope.ServiceProvider.GetRequiredService<IScheduledScanner>().RunAsync(_clock.UtcNow, stoppingToken);
                ok = true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Automation scheduler scan failed"); }
            CrmTelemetry.RecordWorkerRun("automation.scheduler", started, ok);
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
