using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Hourly: expires trials and licence activations whose end date passed (Vietnam calendar). Workers:Enabled (default true).</summary>
public sealed class IntegrationExtrasWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _cfg;
    private readonly ILogger<IntegrationExtrasWorker> _log;

    public IntegrationExtrasWorker(IServiceScopeFactory scopes, IConfiguration cfg, ILogger<IntegrationExtrasWorker> log)
    {
        _scopes = scopes; _cfg = cfg; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_cfg.GetValue("Workers:Enabled", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<TrialService>().ExpireDueAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<LicenseActivationService>().ExpireDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Trial / licence expiry run failed"); }
            try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
