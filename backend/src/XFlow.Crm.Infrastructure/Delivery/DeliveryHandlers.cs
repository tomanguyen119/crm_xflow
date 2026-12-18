using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Delivery;

/// <summary>
/// contract.deployment_ready (raised by Sales once the contract is signed AND the required payment is confirmed)
/// → creates the deployment project from the product's checklist template. Idempotent: one project per contract.
/// </summary>
public sealed class DeploymentReadyHandler : IDomainEventHandler
{
    private readonly ProjectService _projects;
    private readonly ILogger<DeploymentReadyHandler> _log;
    public DeploymentReadyHandler(ProjectService projects, ILogger<DeploymentReadyHandler> log) { _projects = projects; _log = log; }

    public string Name => "delivery.create_project";
    public bool CanHandle(string eventType) => eventType == EventTypes.ContractDeploymentReady;

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        var projectId = await _projects.CreateFromContractAsync(evt.EntityId, ct);
        _log.LogInformation("Deployment project {ProjectId} ensured for contract {ContractId}", projectId, evt.EntityId);
    }
}

/// <summary>
/// contract.deployment_condition_lost (a refund left the deployment-trigger installment unpaid) → notify the PMs of the projects
/// created from the contract; the project is not stopped automatically. contract.deployment_condition_restored → notify them again
/// and make sure the deployment project exists (idempotent: if the refund happened before the project was created, it is created
/// now; never a second project).
/// </summary>
public sealed class DeploymentConditionHandler : IDomainEventHandler
{
    private readonly ProjectService _projects;
    private readonly ILogger<DeploymentConditionHandler> _log;
    public DeploymentConditionHandler(ProjectService projects, ILogger<DeploymentConditionHandler> log) { _projects = projects; _log = log; }

    public string Name => "delivery.deployment_condition";
    public bool CanHandle(string eventType) =>
        eventType is XFlow.Crm.Core.Sales.SalesEvents.ContractDeploymentConditionLost or XFlow.Crm.Core.Sales.SalesEvents.ContractDeploymentConditionRestored;

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        var lost = evt.EventType == XFlow.Crm.Core.Sales.SalesEvents.ContractDeploymentConditionLost;
        if (!lost)
        {
            var projectId = await _projects.CreateFromContractAsync(evt.EntityId, ct);
            _log.LogInformation("Deployment condition restored for contract {ContractId}; project {ProjectId}", evt.EntityId, projectId);
        }
        var notified = await _projects.NotifyDeploymentConditionAsync(evt.EntityId, lost, ct);
        _log.LogInformation("Deployment condition {State} for contract {ContractId}: {Count} project manager(s) notified",
            lost ? "lost" : "restored", evt.EntityId, notified);
    }
}

public sealed class DeliveryOptions
{
    public int SlaScanIntervalMinutes { get; set; } = 5;
    /// <summary>Assign the least-loaded PROJECT_MANAGER (product-line skill first) to projects created from contracts.</summary>
    public bool AutoAssignProjectManager { get; set; } = true;
    /// <summary>Max open tickets re-timed inside a holiday add/edit/delete request; above it the work is queued (sla.recalculation_requested).</summary>
    public int SlaRecalcInlineLimit { get; set; } = 200;
    /// <summary>Tickets per transaction when a queued holiday SLA recalculation runs.</summary>
    public int SlaRecalcBatchSize { get; set; } = 100;
}

/// <summary>Periodically raises SLA warning / breach events for open tickets (each at most once per ticket and kind).</summary>
public sealed class SlaScanWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly DeliveryOptions _opt;
    private readonly ILogger<SlaScanWorker> _log;
    public SlaScanWorker(IServiceProvider root, DeliveryOptions opt, ILogger<SlaScanWorker> log) { _root = root; _opt = opt; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromMinutes(Math.Max(1, _opt.SlaScanIntervalMinutes));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                var n = await scope.ServiceProvider.GetRequiredService<SupportService>().ScanSlaAsync(stoppingToken);
                if (n > 0) _log.LogInformation("SLA scan raised {Count} warning/breach events", n);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "SLA scan failed"); }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
