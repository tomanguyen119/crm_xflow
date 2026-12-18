using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Infrastructure.Automation;

namespace XFlow.Crm.Infrastructure.CustomerSuccess;

/// <summary>Configuration section <c>CustomerSuccess</c>.</summary>
public sealed class CustomerSuccessOptions
{
    /// <summary>Minutes between two full health scans (default 6 hours). The scan also refreshes installed-product statuses.</summary>
    public int HealthScanIntervalMinutes { get; set; } = 360;
}

/// <summary>Periodically recomputes every customer's health snapshot (same pattern as the SLA scan worker; runs as the SYSTEM scheduler).</summary>
public sealed class CustomerHealthWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly CustomerSuccessOptions _opt;
    private readonly ILogger<CustomerHealthWorker> _log;
    public CustomerHealthWorker(IServiceProvider root, CustomerSuccessOptions opt, ILogger<CustomerHealthWorker> log) { _root = root; _opt = opt; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromMinutes(Math.Max(5, _opt.HealthScanIntervalMinutes));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                await scope.ServiceProvider.GetRequiredService<CustomerHealthService>().ScanAllAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Customer health scan failed"); }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
