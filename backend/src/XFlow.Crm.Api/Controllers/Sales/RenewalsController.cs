using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Renewals;

namespace XFlow.Crm.Api.Controllers.Sales;

/// <summary>Renewal management: renewal cases (pipeline), expiring services and the reminder cycle.</summary>
[ApiController]
[Route("api/v1/renewals")]
public sealed class RenewalsController : ControllerBase
{
    private readonly IRenewalService _svc;
    private readonly IRenewalSettingsService _settings;
    public RenewalsController(IRenewalService svc, IRenewalSettingsService settings) { _svc = svc; _settings = settings; }

    [HttpGet, HasPermission(RenewalPermissions.View)]
    public Task<PagedResult<RenewalCaseDto>> List([FromQuery] string? status, [FromQuery] string? caseType, [FromQuery] long? ownerUserId,
        [FromQuery] string? productLine, [FromQuery] int? windowDays, [FromQuery] long? customerId, [FromQuery] long? contractId,
        [FromQuery] bool activeOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null,
        [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = false, CancellationToken ct = default) =>
        _svc.ListAsync(new RenewalCaseQuery(status, caseType, ownerUserId, productLine, windowDays, customerId, contractId, activeOnly),
            new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    /// <summary>Active service terms of active contracts ending within the window (30/60/90… days), optionally including recently expired ones.</summary>
    [HttpGet("expiring"), HasPermission(RenewalPermissions.View)]
    public Task<PagedResult<ServiceTermDto>> Expiring([FromQuery] int windowDays = 90, [FromQuery] string? termType = null, [FromQuery] long? ownerUserId = null,
        [FromQuery] string? productLine = null, [FromQuery] string? caseStatus = null, [FromQuery] bool includeExpired = true, [FromQuery] long? customerId = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDesc = false, CancellationToken ct = default) =>
        _svc.ExpiringAsync(new ExpiringTermQuery(windowDays, termType, ownerUserId, productLine, caseStatus, includeExpired, customerId),
            new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("{id:long}"), HasPermission(RenewalPermissions.View)]
    public Task<RenewalCaseDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    /// <summary>Logs a contact attempt (kind CONTACT, channel required) or a customer response (kind RESPONSE, response required).</summary>
    [HttpPost("{id:long}/interactions"), HasPermission(RenewalPermissions.Manage)]
    public Task<RenewalCaseDto> Interaction(long id, [FromBody] RenewalInteractionRequest body, CancellationToken ct) => _svc.LogInteractionAsync(id, body, ct);

    /// <summary>Manual status change: CONTACTED, LOST (reason required) or OPEN (reopen a lost case). WON comes from the quotation / contract.</summary>
    [HttpPost("{id:long}/status"), HasPermission(RenewalPermissions.Manage)]
    public Task<RenewalCaseDto> Status(long id, [FromBody] RenewalStatusRequest body, CancellationToken ct) => _svc.ChangeStatusAsync(id, body, ct);

    [HttpPut("{id:long}/owner"), HasPermission(RenewalPermissions.Manage)]
    public Task<RenewalCaseDto> Owner(long id, [FromBody] RenewalOwnerRequest body, CancellationToken ct) => _svc.AssignOwnerAsync(id, body, ct);

    /// <summary>Creates a DRAFT renewal quotation for the case's term (QuotationService) and moves the case to QUOTED.</summary>
    [HttpPost("{id:long}/quotation"), HasPermission(RenewalPermissions.Manage), HasPermission(Permissions.QuotationsCreate)]
    public Task<RenewalCaseDto> Quotation(long id, [FromBody] RenewalQuotationCreateRequest body, CancellationToken ct) => _svc.CreateQuotationAsync(id, body, ct);

    [HttpGet("settings"), HasPermission(RenewalPermissions.View)]
    public Task<RenewalSettingsDto> GetSettings(CancellationToken ct) => _settings.GetAsync(ct);

    [HttpPut("settings"), HasPermission(Permissions.SettingsManage)]
    public Task<RenewalSettingsDto> PutSettings([FromBody] RenewalSettingsRequest body, CancellationToken ct) => _settings.UpdateAsync(body, ct);

    /// <summary>When new renewal cases extend the term: on acceptance or once the renewal contract is fully paid (migration 1131).</summary>
    [HttpGet("settings/extension"), HasPermission(RenewalPermissions.View)]
    public Task<RenewalExtensionDto> GetExtension(CancellationToken ct) => _settings.GetExtensionAsync(ct);

    [HttpPut("settings/extension"), HasPermission(Permissions.SettingsManage)]
    public Task<RenewalExtensionDto> PutExtension([FromBody] RenewalExtensionRequest body, CancellationToken ct) => _settings.UpdateExtensionAsync(body, ct);
}

/// <summary>Renewable service terms of contracts (licence maintenance, hosting, support, warranty).</summary>
[ApiController]
[Route("api/v1/service-terms")]
public sealed class ServiceTermsController : ControllerBase
{
    private readonly IServiceTermService _svc;
    private readonly IRenewalService _renewals;
    public ServiceTermsController(IServiceTermService svc, IRenewalService renewals) { _svc = svc; _renewals = renewals; }

    [HttpGet, HasPermission(Permissions.ContractsView)]
    public Task<IReadOnlyList<ServiceTermDto>> List([FromQuery] long contractId, CancellationToken ct) => _svc.ListForContractAsync(contractId, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.ContractsView)]
    public Task<ServiceTermDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(RenewalPermissions.TermsManage)]
    public async Task<ActionResult<ServiceTermDto>> Create([FromBody] ServiceTermRequest body, CancellationToken ct)
    {
        var dto = await _svc.CreateAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}"), HasPermission(RenewalPermissions.TermsManage)]
    public Task<ServiceTermDto> Update(long id, [FromBody] ServiceTermRequest body, CancellationToken ct) => _svc.UpdateAsync(id, body, ct);

    [HttpPost("{id:long}/cancel"), HasPermission(RenewalPermissions.TermsManage)]
    public Task<ServiceTermDto> Cancel(long id, [FromBody] CancelTermRequest body, CancellationToken ct) => _svc.CancelAsync(id, body, ct);

    /// <summary>Opens (or returns) the renewal case of the term's current end date without waiting for the reminder window.</summary>
    [HttpPost("{id:long}/renewal-case"), HasPermission(RenewalPermissions.Manage)]
    public Task<RenewalCaseDto> OpenCase(long id, CancellationToken ct) => _renewals.OpenForTermAsync(id, ct);
}
