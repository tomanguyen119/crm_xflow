using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Ai;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Api.Controllers.Ai;

public sealed record StartConversationInput(string AgentType, string? Title, string? Message);
public sealed record StartConversationResult(ConversationDto Conversation, TurnResultDto? Turn);
public sealed record SendMessageInput(string Message);
public sealed record ConversationStatusInput(string Status);
public sealed record ActionDecisionInput(string? Note);
public sealed record DigestRunInput(DateTime? ForDate);

/// <summary>AI Agent Center: agents, conversations and token usage of the calling user.</summary>
[ApiController]
[Route("api/v1/ai")]
public sealed class AiAgentsController : ControllerBase
{
    private readonly AgentConversationService _svc;
    public AiAgentsController(AgentConversationService svc) => _svc = svc;

    /// <summary>Agents the caller may use, with the tools each would expose to the model for this caller.</summary>
    [HttpGet("agents"), HasPermission(AiPermissions.Use)]
    public IReadOnlyList<AgentInfoDto> Agents() => _svc.ListAgents();

    /// <summary>Tokens used today (UTC) against the per-user daily budget.</summary>
    [HttpGet("usage"), HasPermission(AiPermissions.Use)]
    public Task<BudgetDto> Usage(CancellationToken ct) => _svc.GetBudgetAsync(ct);

    /// <summary>Starts a conversation with an agent; when a message is given the first turn runs immediately.</summary>
    [HttpPost("conversations"), HasPermission(AiPermissions.Use)]
    public async Task<ActionResult<StartConversationResult>> Start([FromBody] StartConversationInput input, CancellationToken ct)
    {
        var conv = await _svc.CreateAsync(input.AgentType, input.Title, input.Message, ct);
        TurnResultDto? turn = null;
        if (!string.IsNullOrWhiteSpace(input.Message))
        {
            turn = await _svc.SendAsync(conv.Id, input.Message, ct);
            conv = await _svc.GetConversationAsync(conv.Id, ct);
        }
        return CreatedAtAction(nameof(Get), new { id = conv.Id }, new StartConversationResult(conv, turn));
    }

    [HttpGet("conversations"), HasPermission(AiPermissions.Use)]
    public Task<PagedResult<ConversationDto>> List([FromQuery] PageRequest page, [FromQuery] string? agentType, [FromQuery] string? status, CancellationToken ct) =>
        _svc.ListAsync(agentType, status, page, ct);

    /// <summary>Full history: messages, tool calls (arguments + result summary), proposed actions.</summary>
    [HttpGet("conversations/{id:long}"), HasPermission(AiPermissions.Use)]
    public Task<ConversationDetailDto> Get(long id, CancellationToken ct) => _svc.GetDetailAsync(id, ct);

    /// <summary>Sends a message and runs the agent's tool loop to a final answer.</summary>
    [HttpPost("conversations/{id:long}/messages"), HasPermission(AiPermissions.Use)]
    public Task<TurnResultDto> Send(long id, [FromBody] SendMessageInput input, CancellationToken ct) => _svc.SendAsync(id, input.Message, ct);

    /// <summary>ACTIVE / ARCHIVED.</summary>
    [HttpPost("conversations/{id:long}/status"), HasPermission(AiPermissions.Use)]
    public Task<ConversationDto> SetStatus(long id, [FromBody] ConversationStatusInput input, CancellationToken ct) => _svc.SetStatusAsync(id, input.Status, ct);
}

/// <summary>Actions proposed by agents. Nothing executes until a user with the matching permissions confirms.</summary>
[ApiController]
[Route("api/v1/ai/actions")]
public sealed class AiActionsController : ControllerBase
{
    private readonly AgentActionService _svc;
    public AiActionsController(AgentActionService svc) => _svc = svc;

    /// <summary>
    /// Actions the caller may see (own proposals, or proposals of users in the caller's data scope), newest first, filtered and paged on the
    /// server: status, agentType (SALES/MARKETING/PROJECT/SUPPORT/MANAGEMENT), conversationId, actionType, mineOnly.
    /// </summary>
    /// <remarks>The paging parameter is deliberately not called "page": a query key equal to the parameter name makes MVC bind the record
    /// with that prefix, and ?page=2&amp;pageSize=10 would then ignore pageSize.</remarks>
    [HttpGet, HasPermission(AiPermissions.Use)]
    public Task<PagedResult<AgentActionDto>> List([FromQuery] PageRequest paging, [FromQuery] string? status, [FromQuery] long? conversationId,
        [FromQuery] string? actionType, [FromQuery] bool? mineOnly, [FromQuery] string? agentType, CancellationToken ct) =>
        _svc.ListAsync(new AgentActionQuery(status, conversationId, actionType, mineOnly, agentType), paging, ct);

    [HttpGet("{id:long}"), HasPermission(AiPermissions.Use)]
    public Task<AgentActionDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    /// <summary>Confirms and executes through the owning module service (messages are sent asynchronously via the outbox).</summary>
    [HttpPost("{id:long}/confirm"), HasPermission(AiPermissions.ActionsConfirm)]
    public Task<AgentActionDto> Confirm(long id, [FromBody] ActionDecisionInput? input, CancellationToken ct) => _svc.ConfirmAsync(id, input?.Note, ct);

    [HttpPost("{id:long}/reject"), HasPermission(AiPermissions.ActionsConfirm)]
    public Task<AgentActionDto> Reject(long id, [FromBody] ActionDecisionInput? input, CancellationToken ct) => _svc.RejectAsync(id, input?.Note, ct);
}

/// <summary>Agent policy (budget, iteration limit, digest) and stored insights.</summary>
[ApiController]
[Route("api/v1/ai")]
public sealed class AiAdminController : ControllerBase
{
    private readonly AgentPolicyStore _policy;
    private readonly IProviderSettingsStore _settings;
    private readonly ManagementDigestService _digest;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IAuditWriter _audit;
    private readonly IDbConnectionFactory _db;

    public AiAdminController(AgentPolicyStore policy, IProviderSettingsStore settings, ManagementDigestService digest, ICurrentUser user, IClock clock,
        IAuditWriter audit, IDbConnectionFactory db)
    { _policy = policy; _settings = settings; _digest = digest; _user = user; _clock = clock; _audit = audit; _db = db; }

    /// <summary>Agent policy plus the (masked) Anthropic provider status. The API key itself is managed at PUT /api/v1/messaging/providers/ai.</summary>
    [HttpGet("settings"), HasPermission(AiPermissions.SettingsManage)]
    public async Task<object> GetSettings(CancellationToken ct) => new
    {
        policy = await _policy.GetAsync(ct),
        provider = await _settings.GetMaskedAsync(ProviderSchemas.Ai, ct)
    };

    [HttpPut("settings"), HasPermission(AiPermissions.SettingsManage)]
    public async Task<AgentPolicy> SaveSettings([FromBody] AgentPolicyInput input, CancellationToken ct)
    {
        var before = await _policy.GetAsync(ct);
        var after = await _policy.SaveAsync(input, ct);
        await using var c = await _db.OpenAsync(ct);
        await _audit.WriteAsync(c, null, "ai.settings.updated", "AI_SETTINGS", null, before, after, ct);
        return after;
    }

    /// <summary>Daily management digests stored for the caller.</summary>
    [HttpGet("insights"), HasPermission(AiPermissions.Use)]
    public Task<PagedResult<InsightDto>> Insights([FromQuery] PageRequest page, CancellationToken ct) =>
        _digest.ListForUserAsync(_user.UserId ?? throw new ForbiddenException(), page, ct);

    /// <summary>Runs the daily digest now (idempotent per user and day). Returns the number of digests created.</summary>
    [HttpPost("insights/digest/run"), HasPermission(AiPermissions.SettingsManage)]
    public async Task<object> RunDigest([FromBody] DigestRunInput? input, CancellationToken ct) =>
        new { created = await _digest.RunAsync((input?.ForDate ?? _clock.UtcNow).Date, ct) };
}
