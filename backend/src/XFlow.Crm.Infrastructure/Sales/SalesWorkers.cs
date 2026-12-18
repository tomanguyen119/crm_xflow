using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Infrastructure.Sales;

/// <summary>
/// Used until a real eContract provider is registered: reports "not configured" and refuses to send documents.
/// There is deliberately no fake/simulated signing.
/// </summary>
public sealed class NotConfiguredESignProvider : IESignProvider
{
    public string? Code => null;
    public bool IsConfigured => false;

    public Task<ESignEnvelope> SendForSignatureAsync(ESignRequest request, CancellationToken ct = default) =>
        throw new BusinessRuleException("esign_not_configured", "No electronic signature (eContract) provider is configured.");

    public Task<ESignDocumentStatus> GetStatusAsync(string documentId, CancellationToken ct = default) =>
        throw new BusinessRuleException("esign_not_configured", "No electronic signature (eContract) provider is configured.");
}

/// <summary>Hourly job that expires quotations past their validity date. Disabled when Workers:Enabled=false (tests).</summary>
public sealed class QuotationExpiryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<QuotationExpiryWorker> _log;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public QuotationExpiryWorker(IServiceScopeFactory scopes, ILogger<QuotationExpiryWorker> log) { _scopes = scopes; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<QuotationExpiryJob>().RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Quotation expiry job failed"); }
            try { await Task.Delay(Interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
