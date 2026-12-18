using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>
/// Support / SLA improvements (migration 0950): contract support package, agreed ticket deadline (staff proposal, customer answer on the
/// portal or recorded by staff), ticket → upgrade opportunity conversion and the links between tickets and what they became.
/// </summary>
[ApiController]
public sealed class SupportSlaController : ControllerBase
{
    private readonly SupportSlaService _svc;
    private readonly PortalService _portal;
    public SupportSlaController(SupportSlaService svc, PortalService portal) { _svc = svc; _portal = portal; }

    // ---- support package on the contract
    [HttpGet("api/v1/contracts/{id:long}/support-package"), HasPermission(Permissions.ContractsView)]
    public Task<ContractSupportPackageDto> GetPackage(long id, CancellationToken ct) => _svc.GetContractPackageAsync(id, ct);

    [HttpPut("api/v1/contracts/{id:long}/support-package"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractSupportPackageDto> SetPackage(long id, [FromBody] SupportPackageRequest body, CancellationToken ct) => _svc.SetContractPackageAsync(id, body, ct);

    // ---- agreed deadline (staff)
    [HttpGet("api/v1/tickets/{id:long}/due-date-proposals"), HasPermission(SupportPermissions.TicketsView)]
    public Task<IReadOnlyList<DueDateProposalDto>> Proposals(long id, CancellationToken ct) => _svc.ListProposalsAsync(id, ct);

    [HttpPost("api/v1/tickets/{id:long}/due-date-proposals"), HasPermission(SupportPermissions.TicketsManage)]
    public async Task<IActionResult> Propose(long id, [FromBody] DueDateProposalRequest body, CancellationToken ct) => Ok(new { id = await _svc.ProposeAsync(id, body, ct) });

    /// <summary>Records the customer's answer given outside the portal (who answered is mandatory).</summary>
    [HttpPost("api/v1/tickets/{id:long}/due-date-proposals/{proposalId:long}/record"), HasPermission(SupportPermissions.TicketsManage)]
    public async Task<IActionResult> Record(long id, long proposalId, [FromBody] DueDateRecordRequest body, CancellationToken ct)
    { await _svc.RecordResponseAsync(id, proposalId, body, ct); return NoContent(); }

    [HttpPost("api/v1/tickets/{id:long}/due-date-proposals/{proposalId:long}/withdraw"), HasPermission(SupportPermissions.TicketsManage)]
    public async Task<IActionResult> Withdraw(long id, long proposalId, CancellationToken ct) { await _svc.WithdrawAsync(id, proposalId, ct); return NoContent(); }

    // ---- agreed deadline (portal: own company's tickets only)
    [HttpGet("api/v1/portal/tickets/{id:long}/due-date-proposals"), HasPermission(ProjectPermissions.PortalTickets)]
    public Task<IReadOnlyList<DueDateProposalDto>> PortalProposals(long id, CancellationToken ct) { _portal.RequireCustomer(); return _svc.ListProposalsAsync(id, ct); }

    [HttpPost("api/v1/portal/tickets/{id:long}/due-date-proposals/{proposalId:long}/respond"), HasPermission(ProjectPermissions.PortalTickets)]
    public async Task<IActionResult> Respond(long id, long proposalId, [FromBody] DueDateResponseRequest body, CancellationToken ct)
    { _portal.RequireCustomer(); await _svc.RespondAsync(id, proposalId, body, ct); return NoContent(); }

    // ---- conversions
    [HttpPost("api/v1/tickets/{id:long}/opportunity"), HasPermission(Permissions.OpportunitiesCreate)]
    public async Task<IActionResult> ToOpportunity(long id, [FromBody] ConvertToOpportunityRequest body, CancellationToken ct)
        => Ok(new { id = await _svc.ConvertToOpportunityAsync(id, body, ct) });

    [HttpGet("api/v1/tickets/{id:long}/conversions"), HasPermission(SupportPermissions.TicketsView)]
    public Task<IReadOnlyList<TicketConversionDto>> Conversions(long id, CancellationToken ct) => _svc.ListConversionsAsync(id, ct);

    [HttpGet("api/v1/opportunities/{id:long}/source-tickets"), HasPermission(Permissions.OpportunitiesView)]
    public Task<IReadOnlyList<TicketConversionDto>> SourceTickets(long id, CancellationToken ct) => _svc.ListOpportunitySourcesAsync(id, ct);
}
