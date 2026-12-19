using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

/// <summary>
/// Contract acceptance record (biên bản nghiệm thu). Filled automatically when the customer approves the deployment project's ACCEPTANCE
/// request on the portal; staff with contracts.acceptance can record an acceptance signed offline (date + scanned minutes, required).
/// </summary>
[ApiController]
[Route("api/v1/contracts/{id:long}/acceptance")]
public sealed class ContractAcceptanceController : ControllerBase
{
    private readonly ContractAcceptanceService _svc;
    public ContractAcceptanceController(ContractAcceptanceService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ContractsView)]
    public Task<ContractAcceptanceDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(Permissions.ContractsAcceptance)]
    public Task<ContractAcceptanceDto> Record(long id, [FromBody] ManualAcceptanceRequest body, CancellationToken ct) => _svc.RecordManualAsync(id, body, ct);
}
