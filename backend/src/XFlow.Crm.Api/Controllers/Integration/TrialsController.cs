using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Modules;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Api.Controllers.Integration;

/// <summary>Product trials. Read: customers.view / leads.view within data scope (checked in the service); changes: trials.manage.</summary>
[ApiController]
[Authorize]
[Route("api/v1/trials")]
[Tags(IntegrationOpenApi.TrialsTag)]
public sealed class TrialsController : ControllerBase
{
    public const string Manage = "trials.manage";
    private readonly TrialService _svc;
    public TrialsController(TrialService svc) => _svc = svc;

    [HttpGet]
    public Task<PagedResult<TrialDto>> List([FromQuery] long? customerId, [FromQuery] long? leadId, [FromQuery] string? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        _svc.ListAsync(new TrialListQuery(customerId, leadId, status, page, pageSize), ct);

    [HttpGet("{id:long}")]
    public Task<TrialDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(Manage)]
    public Task<TrialDto> Create([FromBody] CreateTrialRequest body, CancellationToken ct) => _svc.CreateAsync(body, ct);

    [HttpPost("{id:long}/activate")]
    [HasPermission(Manage)]
    public Task<TrialDto> Activate(long id, [FromBody] ActivateTrialRequest body, CancellationToken ct) => _svc.ActivateAsync(id, body, ct);

    [HttpPost("{id:long}/extend")]
    [HasPermission(Manage)]
    public Task<TrialDto> Extend(long id, [FromBody] ExtendTrialRequest body, CancellationToken ct) => _svc.ExtendAsync(id, body, ct);

    [HttpPost("{id:long}/convert")]
    [HasPermission(Manage)]
    public Task<TrialDto> Convert(long id, [FromBody] ConvertTrialRequest body, CancellationToken ct) => _svc.ConvertAsync(id, body, ct);

    [HttpPost("{id:long}/cancel")]
    [HasPermission(Manage)]
    public Task<TrialDto> Cancel(long id, [FromBody] CancelTrialRequest body, CancellationToken ct) => _svc.CancelAsync(id, body, ct);
}
