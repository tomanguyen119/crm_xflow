using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Ai;

namespace XFlow.Crm.Api.Controllers.Ai;

/// <summary>AI knowledge sources (ai.KnowledgeSources): what the search_kb agent tool may use for grounding.</summary>
[ApiController]
[Route("api/v1/ai/knowledge-sources")]
[HasPermission(AiPermissions.SettingsManage)]
public sealed class AiKnowledgeSourcesController : ControllerBase
{
    private readonly KnowledgeSourceService _svc;
    public AiKnowledgeSourcesController(KnowledgeSourceService svc) => _svc = svc;

    [HttpGet]
    public Task<IReadOnlyList<KnowledgeSourceDto>> List(CancellationToken ct) => _svc.ListAsync(ct);

    [HttpGet("{id:long}")]
    public Task<KnowledgeSourceDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] KnowledgeSourceInput input, CancellationToken ct)
    {
        var created = await _svc.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:long}")]
    public Task<KnowledgeSourceDto> Update(long id, [FromBody] KnowledgeSourceInput input, CancellationToken ct) => _svc.UpdateAsync(id, input, ct);

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _svc.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Runs the search_kb grounding search as the calling administrator, to check what an agent would find.</summary>
    [HttpGet("search")]
    public async Task<KnowledgeSearchResult> Search([FromQuery] string? query, [FromQuery] string? agentType, [FromQuery] string? productLine, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200) throw ValidationException.For("query", "query is required (max 200 characters).");
        var agent = string.IsNullOrWhiteSpace(agentType) ? AgentTypes.Support : agentType.Trim().ToUpperInvariant();
        if (!AgentTypes.IsValid(agent)) throw ValidationException.For("agentType", "Unknown agent type.");
        var line = string.IsNullOrWhiteSpace(productLine) ? null : productLine.Trim().ToUpperInvariant();
        if (line is not null && !ProductLines.All.Contains(line)) throw ValidationException.For("productLine", "Unknown product line.");
        return await _svc.SearchAsync(query, line, agent, ct);
    }
}
