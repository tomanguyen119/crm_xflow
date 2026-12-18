using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Ai.Tools;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Ai;

public sealed class ConversationDto
{
    public long Id { get; set; }
    public string AgentType { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Model { get; set; }
    public long TotalInputTokens { get; set; }
    public long TotalOutputTokens { get; set; }
    public decimal TotalCost { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed record ConversationMessageDto(long Id, Guid TurnId, string Role, string Kind, string? Text, string? Outcome, string? StopReason,
    string? RefusalCategory, IReadOnlyList<RecordRef> Citations, IReadOnlyList<string> UnverifiedNumbers, int InputTokens, int OutputTokens, decimal? Cost,
    DateTime CreatedAt);

public sealed record ToolCallDto(long Id, Guid TurnId, string ToolName, JsonElement Arguments, string? ResultSummary, IReadOnlyList<RecordRef> Records,
    bool IsError, int DurationMs, DateTime CreatedAt);

public sealed record ConversationDetailDto(ConversationDto Conversation, IReadOnlyList<ConversationMessageDto> Messages, IReadOnlyList<ToolCallDto> ToolCalls,
    IReadOnlyList<AgentActionDto> Actions);

public sealed record TurnAnswerDto(long MessageId, string Text, string Outcome, string? StopReason, string? RefusalCategory, IReadOnlyList<RecordRef> Citations,
    IReadOnlyList<string> UnverifiedCitations, IReadOnlyList<string> UnverifiedNumbers);

public sealed record TurnUsageDto(int InputTokens, int OutputTokens, int CacheReadTokens, int CacheWriteTokens, decimal? Cost, int ModelCalls);

public sealed record BudgetDto(long UsedToday, int DailyBudget, long Remaining, int MaxToolIterations);

public sealed record TurnResultDto(long ConversationId, Guid TurnId, TurnAnswerDto Answer, IReadOnlyList<ToolCallDto> ToolCalls,
    IReadOnlyList<RecordRef> Sources, IReadOnlyList<AgentActionDto> ProposedActions, TurnUsageDto Usage, BudgetDto Budget);

public sealed record AgentInfoDto(string AgentType, string Permission, IReadOnlyList<string> Tools);

/// <summary>
/// Conversations with the five agents. Each user question runs a Messages API tool loop: the model's tool_use blocks are executed by
/// <see cref="IAgentTool"/>s as the calling user, results go back as tool_result blocks, until the model answers, refuses, or a limit
/// (max tool iterations, daily token budget, max_tokens) stops the turn. Everything is persisted in the ai schema: exact message
/// content (replayed unchanged on later turns), tool calls with arguments and a result summary, token usage and cost.
/// </summary>
public sealed class AgentConversationService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAiChatClient _client;
    private readonly AgentToolRegistry _tools;
    private readonly AgentPolicyStore _policy;
    private readonly AgentActionService _actions;
    private readonly AiAgentOptions _opt;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<AgentConversationService> _log;

    public AgentConversationService(IDbConnectionFactory db, ICurrentUser user, IAiChatClient client, AgentToolRegistry tools, AgentPolicyStore policy,
        AgentActionService actions, AiAgentOptions opt, IAuditWriter audit, IClock clock, ILogger<AgentConversationService> log)
    {
        _db = db; _user = user; _client = client; _tools = tools; _policy = policy; _actions = actions; _opt = opt; _audit = audit; _clock = clock; _log = log;
    }

    // ------------------------------------------------------------------ access
    private void EnsureStaff()
    {
        if (!_user.IsAuthenticated || _user.UserId is null) throw new ForbiddenException();
        if (_user.CustomerId is not null || _user.DataScope == DataScope.Customer) throw new ForbiddenException("Customer portal accounts cannot use AI agents.");
        if (!_user.Has(AiPermissions.Use)) throw new ForbiddenException("Using AI agents requires ai.use.");
    }

    private void EnsureAgent(string agentType)
    {
        EnsureStaff();
        if (!AgentTypes.IsValid(agentType)) throw ValidationException.For("agentType", $"agentType must be one of: {string.Join(", ", AgentTypes.All)}.");
        var perm = AgentTypes.Permission(agentType);
        if (!_user.Has(perm)) throw new ForbiddenException($"The {agentType} agent requires {perm}.");
    }

    public IReadOnlyList<AgentInfoDto> ListAgents()
    {
        EnsureStaff();
        return AgentTypes.All.Where(t => _user.Has(AgentTypes.Permission(t)))
            .Select(t => new AgentInfoDto(t, AgentTypes.Permission(t), _tools.For(t, _user).Select(x => x.Name).ToList())).ToList();
    }

    public async Task<BudgetDto> GetBudgetAsync(CancellationToken ct)
    {
        EnsureStaff();
        var policy = await _policy.GetAsync(ct);
        await using var c = await _db.OpenAsync(ct);
        return await BudgetAsync(c, policy, ct);
    }

    private async Task<BudgetDto> BudgetAsync(SqlConnection c, AgentPolicy policy, CancellationToken ct)
    {
        var used = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
SELECT ISNULL(SUM(CAST(InputTokens AS BIGINT) + OutputTokens + CacheReadTokens + CacheWriteTokens), 0) FROM ai.Messages
WHERE UserId=@u AND CreatedAt >= @today", new { u = _user.UserId, today = _clock.UtcNow.Date }, cancellationToken: ct));
        return new BudgetDto(used, policy.DailyTokenBudgetPerUser, Math.Max(0, policy.DailyTokenBudgetPerUser - used), policy.MaxToolIterations);
    }

    // ------------------------------------------------------------------ conversations
    private const string ConvSelect = @"SELECT Id, AgentType, Title, Status, Model, TotalInputTokens, TotalOutputTokens, TotalCost, LastMessageAt, CreatedAt FROM ai.Conversations";

    public async Task<ConversationDto> CreateAsync(string agentType, string? title, string? firstMessage, CancellationToken ct)
    {
        agentType = (agentType ?? "").Trim().ToUpperInvariant();
        EnsureAgent(agentType);
        var t = AgentActionService.Trim(title, 200) ?? AgentActionService.Trim(firstMessage, 80) ?? $"{agentType} {_clock.UtcNow:yyyy-MM-dd HH:mm}";
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO ai.Conversations (UserId, AgentType, Title, CreatedBy) OUTPUT INSERTED.Id VALUES (@me, @agentType, @t, @me)",
            new { me = _user.UserId, agentType, t }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "ai.conversation.created", "AI_CONVERSATION", id, null, new { agentType, title = t }, ct);
        await tx.CommitAsync(ct);
        return await GetConversationAsync(id, ct);
    }

    public async Task<PagedResult<ConversationDto>> ListAsync(string? agentType, string? status, PageRequest page, CancellationToken ct)
    {
        EnsureStaff();
        var where = "UserId=@me AND IsDeleted=0 AND (@agentType IS NULL OR AgentType=@agentType) AND (@status IS NULL OR Status=@status)" +
                    (string.IsNullOrWhiteSpace(page.Search) ? "" : " AND Title LIKE @like");
        var p = new { me = _user.UserId, agentType = agentType?.Trim().ToUpperInvariant(), status = status?.Trim().ToUpperInvariant(),
            like = $"%{page.Search?.Trim()}%", offset = page.Offset, size = page.SafePageSize };
        await using var c = await _db.OpenAsync(ct);
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM ai.Conversations WHERE {where}", p, cancellationToken: ct));
        var items = (await c.QueryAsync<ConversationDto>(new CommandDefinition(
            $"{ConvSelect} WHERE {where} ORDER BY COALESCE(LastMessageAt, CreatedAt) DESC, Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<ConversationDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<ConversationDto> GetConversationAsync(long id, CancellationToken ct)
    {
        EnsureStaff();
        await using var c = await _db.OpenAsync(ct);
        return await LoadOwnAsync(c, id, ct);
    }

    private async Task<ConversationDto> LoadOwnAsync(SqlConnection c, long id, CancellationToken ct) =>
        await c.QuerySingleOrDefaultAsync<ConversationDto>(new CommandDefinition($"{ConvSelect} WHERE Id=@id AND UserId=@me AND IsDeleted=0",
            new { id, me = _user.UserId }, cancellationToken: ct)) ?? throw new NotFoundException("Conversation", id);

    public async Task<ConversationDetailDto> GetDetailAsync(long id, CancellationToken ct)
    {
        EnsureStaff();
        await using var c = await _db.OpenAsync(ct);
        var conv = await LoadOwnAsync(c, id, ct);
        var msgs = (await c.QueryAsync<MsgRow>(new CommandDefinition(@"
SELECT Id, TurnId, Role, Kind, DisplayText, Outcome, StopReason, RefusalCategory, CitationsJson, UnverifiedNumbersJson, InputTokens, OutputTokens, Cost, CreatedAt
FROM ai.Messages WHERE ConversationId=@id AND Kind IN ('PROMPT','ANSWER') AND DisplayText IS NOT NULL ORDER BY Id", new { id }, cancellationToken: ct)))
            .Select(m => m.ToDto()).ToList();
        var calls = await LoadToolCallsAsync(c, id, null, ct);
        var actions = await _actions.ListAsync(new AgentActionQuery(null, id, null, null), new PageRequest(1, 200), ct);
        return new ConversationDetailDto(conv, msgs, calls, actions.Items);
    }

    public async Task<ConversationDto> SetStatusAsync(long id, string status, CancellationToken ct)
    {
        EnsureStaff();
        status = (status ?? "").Trim().ToUpperInvariant();
        if (status is not ("ACTIVE" or "ARCHIVED")) throw ValidationException.For("status", "status must be ACTIVE or ARCHIVED.");
        await using var c = await _db.OpenAsync(ct);
        var conv = await LoadOwnAsync(c, id, ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE ai.Conversations SET Status=@status, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@me WHERE Id=@id",
            new { id, status, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "ai.conversation.status_changed", "AI_CONVERSATION", id, new { conv.Status }, new { Status = status }, ct);
        await tx.CommitAsync(ct);
        return await LoadOwnAsync(c, id, ct);
    }

    private sealed record MsgRow(long Id, Guid TurnId, string Role, string Kind, string? DisplayText, string? Outcome, string? StopReason, string? RefusalCategory,
        string? CitationsJson, string? UnverifiedNumbersJson, int InputTokens, int OutputTokens, decimal? Cost, DateTime CreatedAt)
    {
        public ConversationMessageDto ToDto() => new(Id, TurnId, Role, Kind, DisplayText, Outcome, StopReason, RefusalCategory,
            CitationsJson is null ? Array.Empty<RecordRef>() : JsonSerializer.Deserialize<List<RecordRef>>(CitationsJson, JsonDefaults.Options) ?? new(),
            UnverifiedNumbersJson is null ? Array.Empty<string>() : JsonSerializer.Deserialize<List<string>>(UnverifiedNumbersJson, JsonDefaults.Options) ?? new(),
            InputTokens, OutputTokens, Cost, CreatedAt);
    }

    private sealed record ToolRow(long Id, Guid TurnId, string ToolName, string ArgumentsJson, string? ResultSummary, string? RecordsJson, bool IsError, int DurationMs, DateTime CreatedAt);

    private static async Task<List<ToolCallDto>> LoadToolCallsAsync(SqlConnection c, long conversationId, Guid? turnId, CancellationToken ct) =>
        (await c.QueryAsync<ToolRow>(new CommandDefinition(@"
SELECT Id, TurnId, ToolName, ArgumentsJson, ResultSummary, RecordsJson, IsError, DurationMs, CreatedAt FROM ai.ToolCalls
WHERE ConversationId=@conversationId AND (@turnId IS NULL OR TurnId=@turnId) ORDER BY Id", new { conversationId, turnId }, cancellationToken: ct)))
        .Select(r => new ToolCallDto(r.Id, r.TurnId, r.ToolName, JsonDocument.Parse(r.ArgumentsJson).RootElement.Clone(), r.ResultSummary,
            r.RecordsJson is null ? Array.Empty<RecordRef>() : JsonSerializer.Deserialize<List<RecordRef>>(r.RecordsJson, JsonDefaults.Options) ?? new(),
            r.IsError, r.DurationMs, r.CreatedAt)).ToList();

    // ------------------------------------------------------------------ the tool loop
    public async Task<TurnResultDto> SendAsync(long conversationId, string message, CancellationToken ct)
    {
        EnsureStaff();
        var text = (message ?? "").Trim();
        if (text.Length == 0) throw ValidationException.For("message", "Message is required.");
        if (text.Length > 8000) throw ValidationException.For("message", "Message must be at most 8000 characters.");

        // one turn at a time per conversation: session applock held on a dedicated connection for the whole turn
        await using var lockConn = await _db.OpenAsync(ct);
        var got = await lockConn.ExecuteScalarAsync<int>(new CommandDefinition(
            "DECLARE @r INT; EXEC @r = sp_getapplock @Resource=@res, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=0; SELECT @r;",
            new { res = $"ai:conversation:{conversationId}" }, cancellationToken: ct));
        if (got < 0) throw new ConflictException("The agent is still answering the previous message of this conversation.");
        try
        {
            return await RunTurnAsync(conversationId, text, ct);
        }
        finally
        {
            await lockConn.ExecuteAsync(new CommandDefinition("EXEC sp_releaseapplock @Resource=@res, @LockOwner='Session'",
                new { res = $"ai:conversation:{conversationId}" }));
        }
    }

    private async Task<TurnResultDto> RunTurnAsync(long conversationId, string text, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var conv = await LoadOwnAsync(c, conversationId, ct);
        EnsureAgent(conv.AgentType);
        if (conv.Status != "ACTIVE") throw new BusinessRuleException("ai_conversation_archived", "This conversation is archived; start a new one.");
        var stored = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM ai.Messages WHERE ConversationId=@conversationId",
            new { conversationId }, cancellationToken: ct));
        if (stored >= _opt.MaxMessagesPerConversation)
            throw new BusinessRuleException("ai_conversation_full", "This conversation reached its maximum length; start a new conversation.");

        var policy = await _policy.GetAsync(ct);
        var budget = await BudgetAsync(c, policy, ct);
        if (budget.Remaining <= 0)
            throw new BusinessRuleException("ai_token_budget_exceeded", $"Your daily AI token budget ({policy.DailyTokenBudgetPerUser:N0} tokens) is used up. It resets at 00:00 UTC.");

        var tools = _tools.For(conv.AgentType, _user);
        var toolDefs = tools.Select(t => new AiToolDefinition(t.Name, t.Description, t.InputSchema)).ToList();
        var system = AgentPrompts.For(conv.AgentType, _user, _clock.UtcNow);
        var history = await LoadContextAsync(c, conversationId, ct);
        var turnId = Guid.NewGuid();

        var promptContent = Json(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }));
        await InsertMessageAsync(c, conversationId, turnId, "USER", "PROMPT", promptContent, text, 0, ct);
        AppendUser(history, promptContent);

        var usage = new AiUsage(0, 0);
        decimal? cost = 0m;
        var calls = 0;
        string? lastModel = null;
        TurnAnswerDto answer;
        var turnRecords = new List<RecordRef>();

        try
        {
            while (true)
            {
                if (calls > 0)
                {
                    var b = await BudgetAsync(c, policy, ct);
                    if (b.Remaining <= 0)
                    {
                        await AnswerToolUseWithErrorsAsync(c, conversationId, turnId, history, "Not executed: the user's daily token budget is used up.", calls, ct);
                        answer = await SyntheticAnswerAsync(c, conversationId, turnId, AgentOutcomes.BudgetExceeded, null, null, BudgetExceededText, calls, ct);
                        break;
                    }
                }

                calls++;
                var sw = Stopwatch.StartNew();
                var res = await _client.CompleteAsync(new AiChatRequest(system, history, toolDefs, policy.MaxTokensPerResponse), ct);
                lastModel = res.Model;
                var callCost = _policy.PricingFor(res.Model)?.Cost(res.Usage);
                usage = new AiUsage(usage.InputTokens + res.Usage.InputTokens, usage.OutputTokens + res.Usage.OutputTokens,
                    usage.CacheReadTokens + res.Usage.CacheReadTokens, usage.CacheWriteTokens + res.Usage.CacheWriteTokens);
                cost = cost is null || callCost is null ? null : cost + callCost;
                _log.LogInformation("AI {Agent} conversation {ConversationId} call {Call}: stop={Stop} in={In} out={Out} {Ms}ms",
                    conv.AgentType, conversationId, calls, res.StopReason, res.Usage.InputTokens, res.Usage.OutputTokens, sw.ElapsedMilliseconds);

                var toolUses = res.ToolUses;
                var assistantId = await InsertMessageAsync(c, conversationId, turnId, "ASSISTANT", toolUses.Count > 0 ? "TOOL_USE" : "ANSWER", res.Content,
                    null, calls, ct, res, callCost);
                history.Add(new AiChatMessage("assistant", res.Content));

                if (res.StopReason == StopReasons.Refusal)
                {
                    // never run tools of a refused turn; drop the turn from the context so later turns stay valid
                    await ExcludeTurnAsync(c, turnId, ct);
                    answer = await SyntheticAnswerAsync(c, conversationId, turnId, AgentOutcomes.Refused, res.StopReason, res.RefusalCategory,
                        "Mô hình AI đã từ chối yêu cầu này nên không có câu trả lời. Hãy diễn đạt lại câu hỏi về dữ liệu CRM. / The AI model declined this request.",
                        calls, ct);
                    _log.LogWarning("AI model refused in conversation {ConversationId} (category {Category})", conversationId, res.RefusalCategory);
                    break;
                }
                if (res.StopReason == StopReasons.MaxTokens)
                {
                    if (toolUses.Count > 0)
                    {
                        // a truncated tool call must not run
                        await ExcludeTurnAsync(c, turnId, ct);
                        answer = await SyntheticAnswerAsync(c, conversationId, turnId, AgentOutcomes.MaxTokens, res.StopReason, null,
                            "Câu trả lời bị cắt do vượt giới hạn độ dài; không có công cụ nào được chạy. Hãy hỏi cụ thể hơn. / The response hit the length limit.",
                            calls, ct);
                    }
                    else answer = await FinishAnswerAsync(c, conversationId, assistantId, res, AgentOutcomes.MaxTokens, ct);
                    break;
                }
                if (res.StopReason == StopReasons.PauseTurn) continue;
                if (res.StopReason == StopReasons.ToolUse && toolUses.Count > 0)
                {
                    if (calls >= policy.MaxToolIterations)
                    {
                        await AnswerToolUseWithErrorsAsync(c, conversationId, turnId, history, "Not executed: the tool-call limit for this question was reached.", calls, ct);
                        var partial = res.Text;
                        answer = await SyntheticAnswerAsync(c, conversationId, turnId, AgentOutcomes.MaxIterations, res.StopReason, null,
                            $"Đã đạt giới hạn {policy.MaxToolIterations} lượt gọi công cụ cho câu hỏi này nên câu trả lời chưa hoàn tất. Hãy thu hẹp câu hỏi. / " +
                            $"Reached the limit of {policy.MaxToolIterations} tool iterations." + (partial.Length > 0 ? "\n\n" + partial : ""), calls, ct);
                        break;
                    }
                    if ((await BudgetAsync(c, policy, ct)).Remaining <= 0)
                    {
                        // the model could not be called again to use the results, so the tools are not run
                        await AnswerToolUseWithErrorsAsync(c, conversationId, turnId, history, "Not executed: the user's daily token budget is used up.", calls, ct);
                        answer = await SyntheticAnswerAsync(c, conversationId, turnId, AgentOutcomes.BudgetExceeded, res.StopReason, null, BudgetExceededText, calls, ct);
                        break;
                    }
                    var results = new JsonArray();
                    foreach (var use in toolUses)
                    {
                        var (block, records) = await RunToolAsync(c, conv, turnId, assistantId, use, tools, ct);
                        results.Add(block);
                        turnRecords.AddRange(records);
                    }
                    var resultContent = Json(results);
                    await InsertMessageAsync(c, conversationId, turnId, "USER", "TOOL_RESULT", resultContent, null, calls, ct);
                    history.Add(new AiChatMessage("user", resultContent));
                    continue;
                }
                answer = await FinishAnswerAsync(c, conversationId, assistantId, res, AgentOutcomes.Completed, ct);
                break;
            }
        }
        catch (Exception ex) when (ex is AiNotConfiguredException or AiProviderException)
        {
            await ExcludeTurnAsync(c, turnId, ct);
            await SyntheticAnswerAsync(c, conversationId, turnId, AgentOutcomes.Error, null, null, ex.Message, calls, ct);
            await UpdateTotalsAsync(c, conversationId, usage, cost, lastModel, ct);
            _log.LogWarning(ex, "AI provider error in conversation {ConversationId}", conversationId);
            throw ex is AiNotConfiguredException
                ? new BusinessRuleException("ai_not_configured", ex.Message)
                : new BusinessRuleException("ai_provider_error", "The AI provider failed: " + ex.Message);
        }

        await UpdateTotalsAsync(c, conversationId, usage, cost, lastModel, ct);
        var turnCalls = await LoadToolCallsAsync(c, conversationId, turnId, ct);
        var proposed = (await _actions.ListAsync(new AgentActionQuery(null, conversationId, null, null), new PageRequest(1, 200), ct)).Items
            .Where(a => turnCalls.Any(tc => tc.Records.Any(r => r.EntityType == "AI_ACTION" && r.Id == a.Id))).ToList();
        var sources = turnRecords.DistinctBy(r => (r.EntityType, r.Id)).ToList();
        return new TurnResultDto(conversationId, turnId, answer, turnCalls, sources, proposed,
            new TurnUsageDto(usage.InputTokens, usage.OutputTokens, usage.CacheReadTokens, usage.CacheWriteTokens, cost, calls),
            await BudgetAsync(c, policy, ct));
    }

    private const string BudgetExceededText =
        "Đã dùng hết ngân sách token AI trong ngày nên tôi dừng lại trước khi hoàn tất câu trả lời. / The daily AI token budget is used up; the answer is incomplete.";

    /// <summary>Adds user content; merged into the previous message when that is also a user message (e.g. error tool results of a stopped turn).</summary>
    private static void AppendUser(List<AiChatMessage> history, JsonElement content)
    {
        if (history.Count == 0 || history[^1].Role != "user") { history.Add(new AiChatMessage("user", content)); return; }
        var merged = new JsonArray();
        foreach (var b in history[^1].Content.EnumerateArray()) merged.Add(JsonNode.Parse(b.GetRawText()));
        foreach (var b in content.EnumerateArray()) merged.Add(JsonNode.Parse(b.GetRawText()));
        history[^1] = new AiChatMessage("user", Json(merged));
    }

    private static JsonElement Json(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();

    /// <summary>History replayed to the model: every in-context message in order; consecutive messages of one role are merged.</summary>
    private static async Task<List<AiChatMessage>> LoadContextAsync(SqlConnection c, long conversationId, CancellationToken ct)
    {
        var rows = await c.QueryAsync<(string Role, string ContentJson)>(new CommandDefinition(
            "SELECT Role, ContentJson FROM ai.Messages WHERE ConversationId=@conversationId AND IncludeInContext=1 ORDER BY Id", new { conversationId }, cancellationToken: ct));
        var merged = new List<(string Role, JsonArray Content)>();
        foreach (var (role, json) in rows)
        {
            var r = role == "USER" ? "user" : "assistant";
            var arr = JsonNode.Parse(json) as JsonArray ?? new JsonArray();
            if (merged.Count > 0 && merged[^1].Role == r)
                foreach (var b in arr.ToList()) { arr.Remove(b); merged[^1].Content.Add(b); }
            else merged.Add((r, arr));
        }
        // the model sees user content first; drop leading assistant messages (cannot occur unless rows were excluded mid-turn)
        while (merged.Count > 0 && merged[0].Role != "user") merged.RemoveAt(0);
        return merged.Select(m => new AiChatMessage(m.Role, Json(m.Content))).ToList();
    }

    private async Task<long> InsertMessageAsync(SqlConnection c, long conversationId, Guid turnId, string role, string kind, JsonElement content, string? displayText,
        int iteration, CancellationToken ct, AiChatResponse? res = null, decimal? cost = null) =>
        await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO ai.Messages (ConversationId, UserId, TurnId, Role, Kind, ContentJson, DisplayText, Iteration, StopReason, RefusalCategory, Model,
  InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens, Cost, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@conversationId, @me, @turnId, @role, @kind, @content, @displayText, @iteration, @stop, @category, @model,
  @inTok, @outTok, @cacheR, @cacheW, @cost, @now, @me)",
            new
            {
                conversationId, me = _user.UserId, turnId, role, kind, content = content.GetRawText(), displayText, iteration,
                stop = res?.StopReason, category = res?.RefusalCategory, model = res?.Model,
                inTok = res?.Usage.InputTokens ?? 0, outTok = res?.Usage.OutputTokens ?? 0, cacheR = res?.Usage.CacheReadTokens ?? 0,
                cacheW = res?.Usage.CacheWriteTokens ?? 0, cost, now = _clock.UtcNow
            }, cancellationToken: ct));

    private static Task ExcludeTurnAsync(SqlConnection c, Guid turnId, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition("UPDATE ai.Messages SET IncludeInContext=0 WHERE TurnId=@turnId", new { turnId }, cancellationToken: ct));

    /// <summary>Answers every pending tool_use of the last assistant message with an is_error result (keeps the history valid).</summary>
    private async Task AnswerToolUseWithErrorsAsync(SqlConnection c, long conversationId, Guid turnId, List<AiChatMessage> history, string message, int iteration, CancellationToken ct)
    {
        var last = history.LastOrDefault();
        if (last is null || last.Role != "assistant") return;
        var pending = new AiChatResponse(StopReasons.ToolUse, last.Content, new AiUsage(0, 0), "").ToolUses;
        if (pending.Count == 0) return;
        var arr = new JsonArray(pending.Select(u => (JsonNode)new JsonObject
        {
            ["type"] = "tool_result", ["tool_use_id"] = u.Id, ["content"] = message, ["is_error"] = true
        }).ToArray());
        var content = Json(arr);
        await InsertMessageAsync(c, conversationId, turnId, "USER", "TOOL_RESULT", content, null, iteration, ct);
        history.Add(new AiChatMessage("user", content));
    }

    /// <summary>Stores a user-visible answer produced by the application (refusal, limit, error). Never replayed to the model.</summary>
    private async Task<TurnAnswerDto> SyntheticAnswerAsync(SqlConnection c, long conversationId, Guid turnId, string outcome, string? stopReason, string? category,
        string text, int iteration, CancellationToken ct)
    {
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO ai.Messages (ConversationId, UserId, TurnId, Role, Kind, ContentJson, DisplayText, IncludeInContext, Iteration, StopReason, Outcome, RefusalCategory, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@conversationId, @me, @turnId, 'ASSISTANT', 'ANSWER', '[]', @text, 0, @iteration, @stopReason, @outcome, @category, @now, @me)",
            new { conversationId, me = _user.UserId, turnId, text, iteration, stopReason, outcome, category, now = _clock.UtcNow }, cancellationToken: ct));
        return new TurnAnswerDto(id, text, outcome, stopReason, category, Array.Empty<RecordRef>(), Array.Empty<string>(), Array.Empty<string>());
    }

    /// <summary>Final model answer: grounding checks against the records and results the tools returned in this conversation.</summary>
    private async Task<TurnAnswerDto> FinishAnswerAsync(SqlConnection c, long conversationId, long messageId, AiChatResponse res, string outcome, CancellationToken ct)
    {
        var text = res.Text;
        if (text.Length == 0) text = "Không có dữ liệu để trả lời. / No answer was produced.";
        var recordsJson = await c.QueryAsync<string>(new CommandDefinition(
            "SELECT RecordsJson FROM ai.ToolCalls WHERE ConversationId=@conversationId AND IsError=0 AND RecordsJson IS NOT NULL", new { conversationId }, cancellationToken: ct));
        var evidence = recordsJson.SelectMany(j => JsonSerializer.Deserialize<List<RecordRef>>(j, JsonDefaults.Options) ?? new()).ToList();
        var (verified, unverifiedCitations) = AgentGrounding.ResolveCitations(text, evidence);
        var evidenceTexts = (await c.QueryAsync<(string Kind, string ContentJson)>(new CommandDefinition(
            "SELECT Kind, ContentJson FROM ai.Messages WHERE ConversationId=@conversationId AND Kind IN ('PROMPT','TOOL_RESULT')", new { conversationId }, cancellationToken: ct)))
            .Select(r => AgentGrounding.EvidenceText(JsonDocument.Parse(r.ContentJson).RootElement)).ToList();
        var unverifiedNumbers = AgentGrounding.UnverifiedNumbers(text, evidenceTexts);
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.Messages SET Kind='ANSWER', DisplayText=@text, Outcome=@outcome, CitationsJson=@cit, UnverifiedNumbersJson=@nums WHERE Id=@messageId",
            new { messageId, text, outcome, cit = JsonDefaults.Serialize(verified), nums = JsonDefaults.Serialize(unverifiedNumbers) }, cancellationToken: ct));
        if (unverifiedNumbers.Count > 0 || unverifiedCitations.Count > 0)
            _log.LogWarning("AI answer {MessageId} has unverified numbers {Numbers} / citations {Citations}", messageId, unverifiedNumbers, unverifiedCitations);
        return new TurnAnswerDto(messageId, text, outcome, res.StopReason, null, verified, unverifiedCitations, unverifiedNumbers);
    }

    private async Task<(JsonObject Block, IReadOnlyList<RecordRef> Records)> RunToolAsync(SqlConnection c, ConversationDto conv, Guid turnId, long assistantMessageId,
        AiToolUse use, IReadOnlyList<IAgentTool> offered, CancellationToken ct)
    {
        var argsJson = use.Input.ValueKind == JsonValueKind.Object ? use.Input.GetRawText() : "{}";
        var callId = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO ai.ToolCalls (ConversationId, MessageId, TurnId, ToolUseId, ToolName, ArgumentsJson, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@ConversationId, @assistantMessageId, @turnId, @ToolUseId, @ToolName, @argsJson, @now, @me)",
            new { ConversationId = conv.Id, assistantMessageId, turnId, ToolUseId = Cut(use.Id, 100), ToolName = Cut(use.Name, 100), argsJson, now = _clock.UtcNow, me = _user.UserId },
            cancellationToken: ct));
        var sw = Stopwatch.StartNew();
        AgentToolResult result;
        var tool = offered.FirstOrDefault(t => t.Name == use.Name);
        try
        {
            if (tool is null)
            {
                var exists = _tools.All.FirstOrDefault(t => t.Name == use.Name);
                result = exists is null
                    ? AgentToolResult.Error($"Unknown tool '{use.Name}'.")
                    : AgentToolResult.Error($"Permission denied: the user may not use '{use.Name}' with the {conv.AgentType} agent.");
            }
            else if (!tool.RequiredPermissions.All(_user.Has))
                result = AgentToolResult.Error($"Permission denied: '{use.Name}' requires {string.Join(", ", tool.RequiredPermissions)}.");
            else
                result = await tool.ExecuteAsync(new ToolArgs(use.Input), new AgentToolContext(conv.Id, conv.AgentType, turnId, callId, use.Id), ct);
        }
        catch (ToolArgumentException ex) { result = AgentToolResult.Error("Invalid arguments: " + ex.Message); }
        catch (ForbiddenException ex) { result = AgentToolResult.Error("Permission denied: " + ex.Message); }
        catch (NotFoundException ex) { result = AgentToolResult.Error(ex.Message + " (it does not exist or is outside the user's data scope)"); }
        catch (AppException ex) { result = AgentToolResult.Error(ex.Message); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "AI tool {Tool} failed in conversation {ConversationId}", use.Name, conv.Id);
            result = AgentToolResult.Error("The tool failed with an internal error.");
        }
        sw.Stop();

        var payload = JsonDefaults.Serialize(result.Data);
        if (payload.Length > _opt.ToolResultMaxChars)
            payload = payload[.._opt.ToolResultMaxChars] + "… [truncated: narrow the query (filters / limit) to see the rest]";
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.ToolCalls SET ResultSummary=@summary, RecordsJson=@records, IsError=@isError, DurationMs=@ms WHERE Id=@callId",
            new { callId, summary = Cut(result.Summary, 1000), records = result.Records.Count == 0 ? null : JsonDefaults.Serialize(result.Records), isError = result.IsError,
                ms = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds) }, cancellationToken: ct));
        var block = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = use.Id, ["content"] = payload };
        if (result.IsError) block["is_error"] = true;
        return (block, result.IsError ? Array.Empty<RecordRef>() : result.Records);
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    private async Task UpdateTotalsAsync(SqlConnection c, long conversationId, AiUsage usage, decimal? cost, string? model, CancellationToken ct) =>
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.Conversations SET TotalInputTokens = TotalInputTokens + @inTok, TotalOutputTokens = TotalOutputTokens + @outTok,
  TotalCost = TotalCost + ISNULL(@cost, 0), Model = COALESCE(@model, Model), LastMessageAt = @now, UpdatedAt = @now, UpdatedBy = @me
WHERE Id = @conversationId",
            new { conversationId, inTok = (long)usage.InputTokens + usage.CacheReadTokens + usage.CacheWriteTokens, outTok = (long)usage.OutputTokens, cost, model,
                now = _clock.UtcNow, me = _user.UserId }, cancellationToken: ct));
}
