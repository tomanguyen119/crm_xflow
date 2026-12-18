using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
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

    /// <summary>
    /// Same turn as <see cref="Send"/>, reported as Server-Sent Events (text/event-stream): <c>status</c> {phase, tool?}, <c>tool_result</c>
    /// {tool, isError, recordCount}, then <c>answer</c> (exactly the JSON body of <see cref="Send"/>) or <c>error</c> {code, title, status}.
    /// Failures before the turn starts (validation, permission, budgets, provider not configured, 404/409) are ordinary problem+json responses.
    /// The answer text is not streamed token by token: it must pass the grounding gate before anyone sees it.
    /// </summary>
    [HttpPost("conversations/{id:long}/messages/stream"), HasPermission(AiPermissions.Use)]
    [Produces("text/event-stream")]
    public async Task SendStream(long id, [FromBody] SendMessageInput input, [FromServices] IOptions<JsonOptions> json,
        [FromServices] ILogger<AiAgentsController> log)
    {
        var ct = HttpContext.RequestAborted;
        var sse = new SseTurnWriter(Response, json.Value.JsonSerializerOptions, log);
        try
        {
            var result = await _svc.SendAsync(id, input.Message, ct, sse);
            await sse.WriteAsync("answer", result, ct);
        }
        catch (Exception ex) when (sse.Started)
        {
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                log.LogInformation("AI stream of conversation {ConversationId} closed by the client", id);
                return;
            }
            var (status, code, title) = ex switch
            {
                NotFoundException e => (404, e.Code, e.Message),
                ValidationException e => (400, e.Code, e.Message),
                ConflictException e => (409, e.Code, e.Message),
                ForbiddenException e => (403, e.Code, e.Message),
                BusinessRuleException e => (422, e.Code, e.Message),
                _ => (500, "internal_error", "An unexpected error occurred.")
            };
            if (status == 500) log.LogError(ex, "AI stream of conversation {ConversationId} failed {TraceId}", id, HttpContext.TraceIdentifier);
            else log.LogInformation("AI stream of conversation {ConversationId} ended with {Code}: {Message}", id, code, ex.Message);
            await sse.WriteAsync("error", new { code, title, status }, CancellationToken.None);
        }
    }

    /// <summary>ACTIVE / ARCHIVED.</summary>
    [HttpPost("conversations/{id:long}/status"), HasPermission(AiPermissions.Use)]
    public Task<ConversationDto> SetStatus(long id, [FromBody] ConversationStatusInput input, CancellationToken ct) => _svc.SetStatusAsync(id, input.Status, ct);
}

/// <summary>Writes a turn as Server-Sent Events. The response starts only when the turn has passed every pre-check.</summary>
internal sealed class SseTurnWriter : IAgentTurnObserver
{
    private readonly HttpResponse _res;
    private readonly System.Text.Json.JsonSerializerOptions _json;
    private readonly ILogger _log;

    public SseTurnWriter(HttpResponse res, System.Text.Json.JsonSerializerOptions json, ILogger log) { _res = res; _json = json; _log = log; }

    public bool Started { get; private set; }

    public async Task StartedAsync(CancellationToken ct)
    {
        _res.StatusCode = StatusCodes.Status200OK;
        _res.ContentType = "text/event-stream; charset=utf-8";
        _res.Headers.CacheControl = "no-cache, no-transform";
        _res.Headers["X-Accel-Buffering"] = "no";
        _res.HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Started = true;
        await _res.StartAsync(ct);
    }

    public Task StatusAsync(string phase, string? tool, CancellationToken ct) =>
        WriteAsync("status", tool is null ? new { phase } : (object)new { phase, tool }, ct);

    public Task ToolResultAsync(string tool, bool isError, int recordCount, CancellationToken ct) =>
        WriteAsync("tool_result", new { tool, isError, recordCount }, ct);

    public async Task WriteAsync(string evt, object data, CancellationToken ct)
    {
        if (!Started) await StartedAsync(ct);
        var payload = $"event: {evt}\ndata: {System.Text.Json.JsonSerializer.Serialize(data, data.GetType(), _json)}\n\n";
        try
        {
            await _res.WriteAsync(payload, System.Text.Encoding.UTF8, ct);
            await _res.Body.FlushAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // the client is gone: the turn notices through the request-aborted token and stops cleanly
            _log.LogDebug(ex, "SSE write of {Event} failed", evt);
        }
    }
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
