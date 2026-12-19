using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Reporting;

namespace XFlow.Crm.Api.Controllers.Reporting;

/// <summary>Module catalogue: every module of every product (products.view). Filters: productId, productLine, isActive, search.</summary>
[ApiController]
[Route("api/v1/product-modules")]
public sealed class ModuleCatalogController : ControllerBase
{
    private readonly MenuPagesService _svc;
    public ModuleCatalogController(MenuPagesService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ProductsView)]
    public Task<PagedResult<ProductModuleListItem>> List([FromQuery] long? productId, [FromQuery] string? productLine, [FromQuery] bool? isActive,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = false,
        CancellationToken ct = default) =>
        _svc.ListModulesAsync(new ModuleListQuery(productId, productLine, isActive), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);
}

/// <summary>Contract appendices of all contracts in the caller's data scope (contracts.view). Filters: status, contractId, customerId,
/// from / to (effective date, inclusive), search (appendix number, title, contract code, customer).</summary>
[ApiController]
[Route("api/v1/contract-appendices")]
public sealed class AppendixListController : ControllerBase
{
    private readonly MenuPagesService _svc;
    public AppendixListController(MenuPagesService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ContractsView)]
    public Task<PagedResult<AppendixListItem>> List([FromQuery] string? status, [FromQuery] long? contractId, [FromQuery] long? customerId,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null,
        [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _svc.ListAppendicesAsync(new AppendixListQuery(status, contractId, customerId, from, to), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);
}

/// <summary>Webhook management: outbound webhook subscriptions of every integration application with their delivery health (integration.manage).
/// Deliveries are listed by GET /api/v1/integration/sync-logs?subscriptionId=; subscriptions are edited on the application.</summary>
[ApiController]
[Route("api/v1/integration/webhook-subscriptions")]
public sealed class WebhookManagementController : ControllerBase
{
    private readonly MenuPagesService _svc;
    public WebhookManagementController(MenuPagesService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.IntegrationManage)]
    public Task<IReadOnlyList<WebhookSubscriptionListItem>> List([FromQuery] long? applicationId, [FromQuery] bool? isActive, [FromQuery] string? search, CancellationToken ct) =>
        _svc.ListWebhookSubscriptionsAsync(applicationId, isActive, search, ct);
}

/// <summary>Payment and automation configuration overviews (system settings pages).</summary>
[ApiController]
public sealed class SystemSettingsOverviewController : ControllerBase
{
    private readonly MenuPagesService _svc;
    public SystemSettingsOverviewController(MenuPagesService svc) => _svc = svc;

    /// <summary>Bank webhook / e-signature configuration status (never the secrets), payment queues and payment due reminders (settings.manage).</summary>
    [HttpGet("api/v1/settings/payments"), HasPermission(Permissions.SettingsManage)]
    public Task<PaymentSettingsOverview> Payments(CancellationToken ct) => _svc.GetPaymentSettingsAsync(ct);

    /// <summary>Automation engine limits, scheduler options, log retention and per-workflow run limits (automation.view).</summary>
    [HttpGet("api/v1/automation/settings"), HasPermission(Permissions.AutomationView)]
    public Task<AutomationSettingsOverview> Automation(CancellationToken ct) => _svc.GetAutomationSettingsAsync(ct);
}
