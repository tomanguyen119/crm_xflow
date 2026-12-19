using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Discovery;

namespace XFlow.Crm.Api.Controllers.Discovery;

/// <summary>Company check of a lead (business register + company website), also run automatically for website / import leads.</summary>
[ApiController]
[Route("api/v1/leads/{id:long}/company-check")]
public sealed class LeadCompanyCheckController : ControllerBase
{
    private readonly LeadCompanyCheckService _svc;
    private readonly LeadService _leads;
    public LeadCompanyCheckController(LeadCompanyCheckService svc, LeadService leads) { _svc = svc; _leads = leads; }

    /// <summary>Runs the check again (e.g. after a source was configured). Only for leads in the caller's data scope.</summary>
    [HttpPost, HasPermission(Permissions.LeadsUpdate)]
    public async Task<CompanyCheckResult> Run(long id, CancellationToken ct)
    {
        await _leads.GetAsync(id, ct);            // data scope (NotFound outside the caller's scope)
        return await _svc.CheckAsync(id, "manual", ct);
    }
}

/// <summary>AI web research of a discovery result (optional LLM pass over the analysed website text).</summary>
[ApiController]
[Route("api/v1/discovery/results/{id:long}/research")]
public sealed class DiscoveryResearchController : ControllerBase
{
    private readonly DiscoveryAiResearcher _research;
    private readonly IDiscoveryResultService _results;
    public DiscoveryResearchController(DiscoveryAiResearcher research, IDiscoveryResultService results) { _research = research; _results = results; }

    [HttpPost, HasPermission(DiscoveryPermissions.Manage)]
    public async Task<ResultDto> Run(long id, CancellationToken ct)
    {
        await _results.GetAsync(id, ct);
        await _research.ResearchAsync(id, ct);
        return await _results.GetAsync(id, ct);
    }
}
