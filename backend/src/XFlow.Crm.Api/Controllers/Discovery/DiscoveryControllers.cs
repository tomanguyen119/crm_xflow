using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Discovery;

namespace XFlow.Crm.Api.Controllers.Discovery;

[ApiController]
[Route("api/v1/discovery/sources")]
public sealed class DiscoverySourcesController : ControllerBase
{
    private readonly IDiscoverySourceService _svc;
    public DiscoverySourcesController(IDiscoverySourceService svc) => _svc = svc;

    /// <summary>Connector configuration; secrets are masked.</summary>
    [HttpGet]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<IReadOnlyList<DiscoverySourceDto>> List(CancellationToken ct) => _svc.ListAsync(ct);

    [HttpPut("{code}")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<DiscoverySourceDto> Update(string code, [FromBody] UpdateDiscoverySourceRequest req, CancellationToken ct) =>
        _svc.UpdateAsync(code.Trim().ToUpperInvariant(), req, ct);
}

[ApiController]
[Route("api/v1/discovery/campaigns")]
public sealed class DiscoveryCampaignsController : ControllerBase
{
    private readonly IDiscoveryCampaignService _svc;
    private readonly IDiscoveryRunner _runner;
    public DiscoveryCampaignsController(IDiscoveryCampaignService svc, IDiscoveryRunner runner) { _svc = svc; _runner = runner; }

    [HttpGet]
    [HasPermission(DiscoveryPermissions.View)]
    public Task<PagedResult<CampaignDto>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null,
        [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = true, [FromQuery] string? status = null, CancellationToken ct = default) =>
        _svc.ListAsync(new PageRequest(page, pageSize, search, sortBy, sortDesc), status, ct);

    /// <summary>Campaign with dashboard statistics (found, valid, duplicates, verified, approved, potential, cost, conversion, breakdowns) and recent runs.</summary>
    [HttpGet("{id:long}")]
    [HasPermission(DiscoveryPermissions.View)]
    public Task<CampaignDetailDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(DiscoveryPermissions.Manage)]
    public async Task<ActionResult<CampaignDto>> Create([FromBody] CampaignRequest req, CancellationToken ct)
    {
        var c = await _svc.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = c.Id }, c);
    }

    [HttpPut("{id:long}")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<CampaignDto> Update(long id, [FromBody] CampaignRequest req, CancellationToken ct) => _svc.UpdateAsync(id, req, ct);

    /// <summary>Starts (or resumes) the campaign and runs one batch now. Scheduled campaigns continue in the background worker.</summary>
    [HttpPost("{id:long}/run")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<CampaignRunDto> Run(long id, CancellationToken ct) => _runner.RunCampaignAsync(id, "MANUAL", ct);

    [HttpPost("{id:long}/pause")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<CampaignDto> Pause(long id, CancellationToken ct) => _svc.PauseAsync(id, ct);
}

[ApiController]
[Route("api/v1/discovery/results")]
public sealed class DiscoveryResultsController : ControllerBase
{
    private readonly IDiscoveryResultService _svc;
    public DiscoveryResultsController(IDiscoveryResultService svc) => _svc = svc;

    [HttpGet]
    [HasPermission(DiscoveryPermissions.View)]
    public Task<PagedResult<ResultDto>> List([FromQuery] long? campaignId, [FromQuery] string? status, [FromQuery] int? minScore,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _svc.ListAsync(new PageRequest(page, pageSize, search, sortBy, sortDesc), campaignId, status?.Trim().ToUpperInvariant(), minScore, ct);

    [HttpGet("{id:long}")]
    [HasPermission(DiscoveryPermissions.View)]
    public Task<ResultDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    /// <summary>Approves the company and creates a lead (SourceChannel DISCOVERY) through the CRM lead intake.</summary>
    [HttpPost("{id:long}/approve")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<ApproveResultResponse> Approve(long id, [FromBody] ApproveResultRequest? req, CancellationToken ct) =>
        _svc.ApproveAsync(id, req?.OwnerUserId, ct);

    [HttpPost("{id:long}/reject")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<ResultDto> Reject(long id, [FromBody] RejectResultRequest req, CancellationToken ct) => _svc.RejectAsync(id, req.Reason, ct);
}
