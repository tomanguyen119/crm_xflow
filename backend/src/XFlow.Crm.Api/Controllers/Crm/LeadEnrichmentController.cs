using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Crm;

namespace XFlow.Crm.Api.Controllers.Crm;

/// <summary>Lead enrichment log, duplicate / merge suggestions and the merge action.</summary>
[ApiController]
[Route("api/v1/leads/{id:long}")]
public sealed class LeadEnrichmentController : ControllerBase
{
    private readonly LeadMergeService _svc;
    public LeadEnrichmentController(LeadMergeService svc) => _svc = svc;

    /// <summary>What the intake pipeline normalised, derived and matched for this lead, and how the owner was chosen.</summary>
    [HttpGet("enrichment"), HasPermission(Permissions.LeadsView)]
    public Task<IReadOnlyList<EnrichmentLogDto>> Enrichment(long id, CancellationToken ct) => _svc.EnrichmentAsync(id, ct);

    /// <summary>Leads that look like the same person / company (phone, e-mail, tax code, company domain or name), with match reasons and confidence.</summary>
    [HttpGet("merge-candidates"), HasPermission(Permissions.LeadsView)]
    public Task<IReadOnlyList<MergeCandidateDto>> Candidates(long id, CancellationToken ct) => _svc.CandidatesAsync(id, ct);

    /// <summary>Merges another lead into this one (activities, notes, tasks, files, tags and opportunities move here).</summary>
    [HttpPost("merge"), HasPermission(LeadNurturePermissions.LeadsMerge)]
    public Task<LeadMergeResult> Merge(long id, [FromBody] LeadMergeInput input, CancellationToken ct) => _svc.MergeAsync(id, input, ct);
}

public sealed record AssignmentTestRequest(string? ProductLine, string? Province, string? SourceChannel, string? SourceWebsite);

/// <summary>Configurable lead auto-assignment rules (product line / province / source → round robin or least loaded).</summary>
[ApiController]
[Route("api/v1/lead-assignment-rules")]
public sealed class LeadAssignmentRulesController : ControllerBase
{
    private readonly LeadAssignmentRuleService _svc;
    public LeadAssignmentRulesController(LeadAssignmentRuleService svc) => _svc = svc;

    [HttpGet, HasPermission(LeadNurturePermissions.LeadRulesManage)]
    public Task<IReadOnlyList<AssignmentRuleDto>> List(CancellationToken ct) => _svc.ListAsync(ct);

    [HttpGet("{id:long}"), HasPermission(LeadNurturePermissions.LeadRulesManage)]
    public Task<AssignmentRuleDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(LeadNurturePermissions.LeadRulesManage)]
    public async Task<IActionResult> Create([FromBody] AssignmentRuleInput input, CancellationToken ct)
    {
        var r = await _svc.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id = r.Id }, r);
    }

    [HttpPut("{id:long}"), HasPermission(LeadNurturePermissions.LeadRulesManage)]
    public Task<AssignmentRuleDto> Update(long id, [FromBody] AssignmentRuleInput input, CancellationToken ct) => _svc.UpdateAsync(id, input, ct);

    [HttpDelete("{id:long}"), HasPermission(LeadNurturePermissions.LeadRulesManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Preview: which rule / owner a lead with these facts would get now (does not advance round robin).</summary>
    [HttpPost("test"), HasPermission(LeadNurturePermissions.LeadRulesManage)]
    public Task<object> Test([FromBody] AssignmentTestRequest r, CancellationToken ct) =>
        _svc.TestAsync(new AssignmentFacts(r.ProductLine, r.Province, r.SourceChannel ?? "MANUAL", r.SourceWebsite), ct);
}
