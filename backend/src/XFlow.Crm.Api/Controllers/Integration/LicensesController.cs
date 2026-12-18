using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Modules;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Api.Controllers.Integration;

/// <summary>Licence activation keys of signed contracts. Read: contracts.view (data scope); changes: licenses.manage.</summary>
[ApiController]
[Route("api/v1/licenses")]
[HasPermission(Permissions.ContractsView)]
[Tags(IntegrationOpenApi.LicensesTag)]
public sealed class LicensesController : ControllerBase
{
    public const string Manage = "licenses.manage";
    private readonly LicenseActivationService _svc;
    public LicensesController(LicenseActivationService svc) => _svc = svc;

    [HttpGet]
    public Task<IReadOnlyList<LicenseActivationDto>> List([FromQuery] long? contractId, [FromQuery] long? customerId, CancellationToken ct) =>
        _svc.ListAsync(contractId, customerId, ct);

    [HttpGet("{id:long}")]
    public Task<LicenseActivationDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    /// <summary>Issues an activation key for a licence line of a signed contract. The key is returned in the response.</summary>
    [HttpPost]
    [HasPermission(Manage)]
    public async Task<IActionResult> Issue([FromBody] IssueLicenseRequest body, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _svc.IssueAsync(body, ct));
    }

    /// <summary>Shows the activation key again (audited).</summary>
    [HttpPost("{id:long}/reveal")]
    [HasPermission(Manage)]
    public async Task<IActionResult> Reveal(long id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _svc.RevealAsync(id, ct));
    }

    [HttpPost("{id:long}/suspend")]
    [HasPermission(Manage)]
    public Task<LicenseActivationDto> Suspend(long id, [FromBody] LicenseReasonRequest body, CancellationToken ct) => _svc.SuspendAsync(id, body.Reason, ct);

    [HttpPost("{id:long}/reinstate")]
    [HasPermission(Manage)]
    public Task<LicenseActivationDto> Reinstate(long id, CancellationToken ct) => _svc.ReinstateAsync(id, ct);

    [HttpPost("{id:long}/revoke")]
    [HasPermission(Manage)]
    public Task<LicenseActivationDto> Revoke(long id, [FromBody] LicenseReasonRequest body, CancellationToken ct) => _svc.RevokeAsync(id, body.Reason, ct);

    /// <summary>Releases the domain / instance binding so that the key can be activated elsewhere.</summary>
    [HttpPost("{id:long}/reset")]
    [HasPermission(Manage)]
    public Task<LicenseActivationDto> Reset(long id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] LicenseReasonRequest? body, CancellationToken ct) => _svc.ResetBindingAsync(id, body?.Reason, ct);
}
