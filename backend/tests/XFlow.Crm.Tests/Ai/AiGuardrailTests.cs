using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Infrastructure.Ai;
using XFlow.Crm.Tests.Crm;
using static XFlow.Crm.Tests.Ai.ScriptedAiChatClient;

namespace XFlow.Crm.Tests.Ai;

/// <summary>Organisation token budget, the grounding gate (BLOCK / WARN) and the SSE progress endpoint.</summary>
public class AiGuardrailTests : IClassFixture<AiFactory>, IAsyncLifetime
{
    private readonly AiFactory _f;
    private HttpClient _admin = null!;
    public AiGuardrailTests(AiFactory f) => _f = f;

    public async Task InitializeAsync()
    {
        _f.Ai.Reset();
        (_, _admin) = await _f.LoginAsAsync("ADMIN");
        // every test starts from the defaults it relies on (tests of this class share one database)
        await _admin.PutJson("/api/v1/ai/settings", new { dailyTokenBudgetOrg = 0, groundingMode = "BLOCK", maxToolIterations = 8 });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static string Phone() => "09" + Random.Shared.Next(10000000, 99999999);
    private static string U() => Guid.NewGuid().ToString("N")[..8];

    private static async Task<JsonElement> CreateLeadAsync(HttpClient c, string name)
    {
        var created = await c.PostJson("/api/v1/leads", new { fullName = name, phone = Phone(), companyName = "Cty " + name + " " + U(), productLine = "HRONLINE" }, 201);
        return await c.GetJson($"/api/v1/leads/{created.Id("leadId")}");
    }

    private static async Task<long> StartAsync(HttpClient c, string agentType = AgentTypes.Sales) =>
        (await c.PostJson("/api/v1/ai/conversations", new { agentType, title = "test" }, 201)).GetProperty("conversation").Id("id");

    private static Task<JsonElement> SendAsync(HttpClient c, long conversationId, string message, int expected = 200) =>
        c.PostJson($"/api/v1/ai/conversations/{conversationId}/messages", new { message }, expected);

    // ------------------------------------------------------------------ organisation budget

    [Fact]
    public async Task Org_budget_blocks_every_user_once_used_up_and_is_reported_in_usage()
    {
        var (_, a) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, b) = await _f.LoginAsAsync("SALES_STAFF");
        var orgUsedBefore = (await a.GetJson("/api/v1/ai/usage")).GetProperty("orgUsed").GetInt64();
        var limit = Math.Max(10_000, orgUsedBefore + 5_000);
        await _admin.PutJson("/api/v1/ai/settings", new { dailyTokenBudgetOrg = limit });

        var usage = await a.GetJson("/api/v1/ai/usage");
        usage.GetProperty("orgLimit").GetInt64().Should().Be(limit);
        usage.GetProperty("orgRemaining").GetInt64().Should().Be(limit - orgUsedBefore);
        usage.GetProperty("usedToday").GetInt64().Should().Be(0);
        usage.GetProperty("dailyBudget").GetInt32().Should().BeGreaterThan(0);

        // user A's first model call uses more than the org has left: the loop stops before running the tool
        _f.Ai.Enqueue(ToolUseWithUsage(new AiUsage(12_000, 100), ("list_tasks", new { })));
        var convA = await StartAsync(a);
        var turn = await SendAsync(a, convA, "Việc của tôi?");
        turn.GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.BudgetExceeded);
        turn.GetProperty("answer").Str("text").Should().Contain("toàn tổ chức");
        turn.GetProperty("toolCalls").EnumerateArray().Should().BeEmpty();
        var budget = turn.GetProperty("budget");
        budget.GetProperty("orgRemaining").GetInt64().Should().Be(0);
        budget.GetProperty("orgUsed").GetInt64().Should().Be(orgUsedBefore + 12_100);
        budget.GetProperty("remaining").GetInt64().Should().BeGreaterThan(0, "the user's own budget is not used up");

        // user B has used nothing, but the organisation has
        var convB = await StartAsync(b);
        var body = await (await b.PostAsJsonAsync($"/api/v1/ai/conversations/{convB}/messages", new { message = "xin chào" })).Json(422);
        body.Str("code").Should().Be("ai_org_token_budget_exceeded");
        body.Str("title").Should().Contain("organisation");
        _f.Ai.Requests.Should().HaveCount(1);
        (await b.GetJson("/api/v1/ai/usage")).GetProperty("usedToday").GetInt64().Should().Be(0);

        // raising the cap (or 0 = unlimited) lets work continue
        await _admin.PutJson("/api/v1/ai/settings", new { dailyTokenBudgetOrg = 0 });
        var unlimited = await b.GetJson("/api/v1/ai/usage");
        unlimited.GetProperty("orgLimit").GetInt64().Should().Be(0);
        unlimited.GetProperty("orgRemaining").ValueKind.Should().Be(JsonValueKind.Null);
        unlimited.GetProperty("orgUsed").GetInt64().Should().BeGreaterThan(limit - 5_000);
        _f.Ai.Enqueue(Answer("Chào bạn."));
        (await SendAsync(b, convB, "xin chào")).GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.Completed);
    }

    [Fact]
    public async Task Org_budget_setting_is_validated_and_exposed_like_the_other_policy_keys()
    {
        async Task<JsonElement> Bad(object body) => await (await _admin.PutAsJsonAsync("/api/v1/ai/settings", body)).Json(400);
        (await Bad(new { dailyTokenBudgetOrg = 9_999 })).GetProperty("errors").TryGetProperty("dailyTokenBudgetOrg", out _).Should().BeTrue();
        (await Bad(new { dailyTokenBudgetOrg = -1 })).GetProperty("errors").TryGetProperty("dailyTokenBudgetOrg", out _).Should().BeTrue();
        (await Bad(new { dailyTokenBudgetOrg = 1_000_000_001 })).GetProperty("errors").TryGetProperty("dailyTokenBudgetOrg", out _).Should().BeTrue();
        (await Bad(new { groundingMode = "STRICT" })).GetProperty("errors").TryGetProperty("groundingMode", out _).Should().BeTrue();

        var saved = await _admin.PutJson("/api/v1/ai/settings", new { dailyTokenBudgetOrg = 1_000_000_000, groundingMode = "warn" });
        saved.GetProperty("dailyTokenBudgetOrg").GetInt32().Should().Be(1_000_000_000);
        saved.Str("groundingMode").Should().Be("WARN");
        var policy = (await _admin.GetJson("/api/v1/ai/settings")).GetProperty("policy");
        policy.GetProperty("dailyTokenBudgetOrg").GetInt32().Should().Be(1_000_000_000);
        policy.Str("groundingMode").Should().Be("WARN");
        policy.GetProperty("dailyTokenBudgetPerUser").GetInt32().Should().BeGreaterThan(0, "keys not sent keep their value");
        (await _admin.PutJson("/api/v1/ai/settings", new { dailyTokenBudgetOrg = 10_000 })).GetProperty("dailyTokenBudgetOrg").GetInt32().Should().Be(10_000);

        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.PutAsJsonAsync("/api/v1/ai/settings", new { dailyTokenBudgetOrg = 0 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='ai.settings.updated' AND NewValues LIKE '%dailyTokenBudgetOrg%'"))
            .Should().BeGreaterThan(0);
    }

    // ------------------------------------------------------------------ grounding gate

    [Fact]
    public async Task Grounded_answer_passes_the_gate_with_one_model_call_after_the_tools()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var lead = await CreateLeadAsync(s, "Ngô Bình " + U());
        _f.Ai.Enqueue(ToolUse(("get_lead", new { leadId = lead.Id("id") })));
        _f.Ai.Enqueue(Answer($"Lead {lead.Str("code")} [LEAD#{lead.Id("id")}] đang ở trạng thái NEW."));
        var turn = await SendAsync(s, await StartAsync(s), "Lead " + lead.Str("code") + "?");
        var answer = turn.GetProperty("answer");
        answer.Str("outcome").Should().Be(AgentOutcomes.Completed);
        answer.GetProperty("withheld").GetBoolean().Should().BeFalse();
        answer.Str("text").Should().Contain(lead.Str("code"));
        _f.Ai.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Ungrounded_answer_gets_one_correction_and_the_corrected_answer_is_shown()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var lead = await CreateLeadAsync(s, "Hà Vy " + U());
        var leadId = lead.Id("id");
        _f.Ai.Enqueue(ToolUse(("get_lead", new { leadId })));
        _f.Ai.Enqueue(Answer($"Lead [LEAD#{leadId}] có doanh thu 987654321 và liên quan [CUSTOMER#987654]."));
        AiChatRequest? correctionRequest = null;
        _f.Ai.Enqueue(req => { correctionRequest = req; return Answer($"Lead [LEAD#{leadId}] chưa có dữ liệu doanh thu trong CRM."); });

        var conv = await StartAsync(s);
        var turn = await SendAsync(s, conv, "Doanh thu của lead?");
        var answer = turn.GetProperty("answer");
        answer.Str("text").Should().Contain("chưa có dữ liệu doanh thu");
        answer.Str("outcome").Should().Be(AgentOutcomes.Completed);
        answer.GetProperty("withheld").GetBoolean().Should().BeFalse();
        answer.GetProperty("unverifiedNumbers").EnumerateArray().Should().BeEmpty();
        turn.GetProperty("usage").GetProperty("modelCalls").GetInt32().Should().Be(3);

        // the corrective follow-up names exactly what is unsupported, as a user message after the ungrounded answer
        var last = correctionRequest!.Messages[^1];
        last.Role.Should().Be("user");
        var correction = last.Content[0].GetProperty("text").GetString();
        correction.Should().Contain("987654321").And.Contain("[CUSTOMER#987654]").And.Contain("Never invent");
        correctionRequest.Messages[^2].Role.Should().Be("assistant");

        // only the question and the corrected answer are displayed; the correction is stored but never evidence nor later context
        var detail = await s.GetJson($"/api/v1/ai/conversations/{conv}");
        detail.GetProperty("messages").EnumerateArray().Select(m => m.Str("kind")).Should().Equal("PROMPT", "ANSWER");
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ai.Messages WHERE ConversationId=@conv AND Kind='CORRECTION' AND IncludeInContext=0", new { conv }))
                .Should().Be(1);
        _f.Ai.Enqueue(Answer("Không còn gì khác."));
        await SendAsync(s, conv, "Còn gì nữa?");
        var replay = string.Join("\n", _f.Ai.Requests[^1].Messages.Select(m => AgentGrounding.EvidenceText(m.Content)));
        replay.Should().NotContain("987654321").And.Contain("chưa có dữ liệu doanh thu");
    }

    [Fact]
    public async Task Answer_still_ungrounded_after_the_correction_is_withheld_and_only_admins_see_the_original()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(Answer("Doanh thu quý là 4567890 [LEAD#999999999]."));
        _f.Ai.Enqueue(Answer("Doanh thu quý chắc chắn là 4567890."));
        var conv = await StartAsync(s);
        var turn = await SendAsync(s, conv, "Doanh thu quý?");
        var answer = turn.GetProperty("answer");
        answer.Str("outcome").Should().Be(AgentOutcomes.Withheld);
        answer.Str("text").Should().Be(AgentConversationService.WithheldNotice).And.StartWith("Câu trả lời bị giữ lại");
        answer.GetProperty("withheld").GetBoolean().Should().BeTrue();
        answer.GetProperty("unverifiedNumbers").EnumerateArray().Select(x => x.GetString()).Should().Equal("4567890");
        answer.GetProperty("withheldText").ValueKind.Should().Be(JsonValueKind.Null, "a sales user does not manage AI settings");
        _f.Ai.Requests.Should().HaveCount(2);

        var shown = (await s.GetJson($"/api/v1/ai/conversations/{conv}")).GetProperty("messages").EnumerateArray().Last();
        shown.Str("text").Should().Be(AgentConversationService.WithheldNotice);
        shown.GetProperty("withheld").GetBoolean().Should().BeTrue();
        shown.GetProperty("withheldText").ValueKind.Should().Be(JsonValueKind.Null);
        shown.GetProperty("unverifiedNumbers").EnumerateArray().Select(x => x.GetString()).Should().Equal("4567890");

        var messageId = answer.Id("messageId");
        await using (var c = await _f.OpenAsync())
        {
            var row = await c.QuerySingleAsync<(string Outcome, string DisplayText, string WithheldText, bool IncludeInContext)>(
                "SELECT Outcome, DisplayText, WithheldText, IncludeInContext FROM ai.Messages WHERE Id=@messageId", new { messageId });
            row.Outcome.Should().Be("WITHHELD");
            row.WithheldText.Should().Be("Doanh thu quý chắc chắn là 4567890.");
            row.IncludeInContext.Should().BeFalse();
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='ai.answer.withheld' AND EntityType='AI_MESSAGE' AND EntityId=@messageId",
                new { messageId })).Should().Be(1);
        }

        // an AI administrator sees what was withheld in their own conversation (turn result and history)
        _f.Ai.Enqueue(Answer("Có 31415926 khách hàng [CUSTOMER#271828]."));
        _f.Ai.Enqueue(Answer("Có 31415926 khách hàng."));
        var adminConv = await StartAsync(_admin, AgentTypes.Management);
        var adminAnswer = (await SendAsync(_admin, adminConv, "Bao nhiêu khách hàng?")).GetProperty("answer");
        adminAnswer.GetProperty("withheld").GetBoolean().Should().BeTrue();
        adminAnswer.Str("withheldText").Should().Be("Có 31415926 khách hàng.");
        adminAnswer.GetProperty("unverifiedCitations").EnumerateArray().Should().BeEmpty("the second attempt dropped the citation");
        var adminShown = (await _admin.GetJson($"/api/v1/ai/conversations/{adminConv}")).GetProperty("messages").EnumerateArray().Last();
        adminShown.Str("withheldText").Should().Be("Có 31415926 khách hàng.");
    }

    [Fact]
    public async Task Ungrounded_answer_is_withheld_at_once_when_the_iteration_limit_leaves_no_room_for_a_retry()
    {
        await _admin.PutJson("/api/v1/ai/settings", new { maxToolIterations = 1 });
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(Answer("Có [LEAD#123456789] mới."));
        var answer = (await SendAsync(s, await StartAsync(s), "Lead mới?")).GetProperty("answer");
        answer.Str("outcome").Should().Be(AgentOutcomes.Withheld);
        answer.GetProperty("unverifiedCitations").EnumerateArray().Select(x => x.GetString()).Should().Equal("LEAD#123456789");
        _f.Ai.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task Warn_mode_shows_the_answer_and_only_flags_the_unverified_items()
    {
        await _admin.PutJson("/api/v1/ai/settings", new { groundingMode = "WARN" });
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(Answer("Doanh thu là 987654321 [OPPORTUNITY#55555]."));
        var answer = (await SendAsync(s, await StartAsync(s), "Doanh thu?")).GetProperty("answer");
        answer.Str("outcome").Should().Be(AgentOutcomes.Completed);
        answer.Str("text").Should().Be("Doanh thu là 987654321 [OPPORTUNITY#55555].");
        answer.GetProperty("withheld").GetBoolean().Should().BeFalse();
        answer.GetProperty("unverifiedNumbers").EnumerateArray().Select(x => x.GetString()).Should().Equal("987654321");
        answer.GetProperty("unverifiedCitations").EnumerateArray().Select(x => x.GetString()).Should().Equal("OPPORTUNITY#55555");
        _f.Ai.Requests.Should().HaveCount(1);
    }

    // ------------------------------------------------------------------ SSE

    private sealed record Sse(string Event, JsonElement Data);

    private static async Task<(HttpResponseMessage Response, List<Sse> Events)> StreamAsync(HttpClient c, long conversationId, string message)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai/conversations/{conversationId}/messages/stream")
        {
            Content = JsonContent.Create(new { message })
        };
        var res = await c.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        var body = await res.Content.ReadAsStringAsync();
        var events = new List<Sse>();
        if (res.Content.Headers.ContentType?.MediaType == "text/event-stream")
            foreach (var block in body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                var lines = block.Split('\n');
                var evt = lines.Single(l => l.StartsWith("event: "))["event: ".Length..];
                var data = lines.Single(l => l.StartsWith("data: "))["data: ".Length..];
                events.Add(new Sse(evt, JsonDocument.Parse(data).RootElement.Clone()));
            }
        else
            events.Add(new Sse("body", string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone()));
        return (res, events);
    }

    private static string Describe(Sse e) => e.Event switch
    {
        "status" => "status:" + e.Data.Str("phase") + (e.Data.TryGetProperty("tool", out var t) ? ":" + t.GetString() : ""),
        "tool_result" => "tool_result:" + e.Data.Str("tool"),
        _ => e.Event
    };

    private static IEnumerable<string> Keys(JsonElement e) => e.EnumerateObject().Select(p => p.Name).OrderBy(x => x);

    [Fact]
    public async Task Stream_reports_progress_in_order_and_ends_with_the_same_answer_object_as_the_json_endpoint()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var lead = await CreateLeadAsync(s, "Lý Sơn " + U());
        _f.Ai.Enqueue(ToolUse(("get_lead", new { leadId = lead.Id("id") })));
        _f.Ai.Enqueue(Answer($"Lead [LEAD#{lead.Id("id")}] đang NEW."));
        var conv = await StartAsync(s);
        var (res, events) = await StreamAsync(s, conv, "Lead này?");

        res.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        res.Headers.CacheControl!.NoCache.Should().BeTrue();
        events.Select(Describe).Should().Equal("status:thinking", "status:tool:get_lead", "tool_result:get_lead", "status:thinking", "status:verifying", "answer");
        var toolResult = events[2].Data;
        toolResult.GetProperty("isError").GetBoolean().Should().BeFalse();
        toolResult.GetProperty("recordCount").GetInt32().Should().BeGreaterThan(0);

        var streamed = events[^1].Data;
        streamed.Id("conversationId").Should().Be(conv);
        streamed.GetProperty("answer").Str("text").Should().Contain($"[LEAD#{lead.Id("id")}]");
        streamed.GetProperty("toolCalls").EnumerateArray().Should().ContainSingle();
        streamed.GetProperty("sources").EnumerateArray().Should().Contain(r => r.Id("id") == lead.Id("id"));

        // the same shape as POST .../messages
        _f.Ai.Enqueue(Answer("Không còn gì khác."));
        var plain = await SendAsync(s, conv, "Còn gì nữa?");
        Keys(streamed).Should().Equal(Keys(plain));
        Keys(streamed.GetProperty("answer")).Should().Equal(Keys(plain.GetProperty("answer")));
        Keys(streamed.GetProperty("budget")).Should().Equal(Keys(plain.GetProperty("budget")));
        Keys(streamed.GetProperty("usage")).Should().Equal(Keys(plain.GetProperty("usage")));
        Keys(streamed.GetProperty("budget")).Should().Contain(new[] { "orgUsed", "orgLimit", "orgRemaining" });
    }

    [Fact]
    public async Task Stream_reports_the_corrective_retry()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(Answer("Có 7654321 lead."));
        _f.Ai.Enqueue(Answer("CRM không cung cấp con số này."));
        var (_, events) = await StreamAsync(s, await StartAsync(s), "Bao nhiêu lead?");
        events.Select(Describe).Should().Equal("status:thinking", "status:verifying", "status:retrying", "status:thinking", "status:verifying", "answer");
        events[^1].Data.GetProperty("answer").GetProperty("withheld").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Failures_before_the_stream_starts_are_ordinary_problem_responses()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var conv = await StartAsync(s);

        _f.Ai.Configured = false;
        var (res, events) = await StreamAsync(s, conv, "xin chào");
        res.StatusCode.Should().Be((HttpStatusCode)422);
        res.Content.Headers.ContentType!.MediaType.Should().NotBe("text/event-stream");
        events.Single().Data.Str("code").Should().Be("ai_not_configured");
        _f.Ai.Requests.Should().BeEmpty();
        _f.Ai.Configured = true;

        (await StreamAsync(s, conv, "  ")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        (await StreamAsync(other, conv, "xin chào")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var supportConv = await StartAsync(support, AgentTypes.Support);
        // a conversation of an agent the caller may not (or no longer) use
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE ai.Conversations SET AgentType='SALES' WHERE Id=@supportConv", new { supportConv });
        (await StreamAsync(support, supportConv, "xin chào")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _f.Ai.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Provider_failure_mid_turn_ends_the_stream_with_an_error_event()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(ToolUse(("list_tasks", new { })));
        _f.Ai.Enqueue(_ => throw new AiProviderException("Anthropic API 529: overloaded", 529));
        var conv = await StartAsync(s);
        var (res, events) = await StreamAsync(s, conv, "Việc của tôi?");

        res.StatusCode.Should().Be(HttpStatusCode.OK);
        events.Select(Describe).Should().Equal("status:thinking", "status:tool:list_tasks", "tool_result:list_tasks", "status:thinking", "error");
        var error = events[^1].Data;
        error.Str("code").Should().Be("ai_provider_error");
        error.GetProperty("status").GetInt32().Should().Be(422);
        error.Str("title").Should().Contain("overloaded");

        // the conversation stays consistent: the failed turn is out of the model context and the next turn works
        var detail = await s.GetJson($"/api/v1/ai/conversations/{conv}");
        detail.GetProperty("messages").EnumerateArray().Last().Str("outcome").Should().Be(AgentOutcomes.Error);
        _f.Ai.Enqueue(Answer("Chào bạn."));
        (await SendAsync(s, conv, "xin chào")).GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.Completed);
        _f.Ai.Requests[^1].Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task Client_disconnect_stops_the_turn_and_leaves_the_conversation_consistent()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var conv = await StartAsync(s);
        using var cts = new CancellationTokenSource();
        // the client goes away while the model is answering with a tool call
        _f.Ai.Enqueue(_ => { cts.Cancel(); return ToolUse(("list_tasks", new { })); });
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ai/conversations/{conv}/messages/stream") { Content = JsonContent.Create(new { message = "Việc?" }) };
        var send = async () =>
        {
            using var res = await s.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            await res.Content.ReadAsStringAsync(cts.Token);
        };
        // depending on timing the client sees a cancellation or an aborted response body
        await send.Should().ThrowAsync<Exception>();

        string? outcome = null;
        for (var i = 0; i < 100 && outcome is null; i++)
        {
            await using var c = await _f.OpenAsync();
            outcome = await c.ExecuteScalarAsync<string?>("SELECT TOP 1 Outcome FROM ai.Messages WHERE ConversationId=@conv AND Outcome IS NOT NULL ORDER BY Id DESC", new { conv });
            if (outcome is null) await Task.Delay(100);
        }
        outcome.Should().Be(AgentOutcomes.Cancelled);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ai.Messages WHERE ConversationId=@conv AND IncludeInContext=1", new { conv })).Should().Be(0);

        // the lock is released and the next turn starts from a valid (empty) history
        _f.Ai.Enqueue(Answer("Chào bạn."));
        var next = await SendAsync(s, conv, "xin chào");
        next.GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.Completed);
        _f.Ai.Requests[^1].Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task A_second_message_while_a_turn_is_still_running_gets_409_after_a_short_wait()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var conv = await StartAsync(s);
        using var started = new ManualResetEventSlim();
        // the model call of the first turn takes longer than the lock wait
        _f.Ai.Enqueue(_ => { started.Set(); Thread.Sleep(4000); return Answer("Xong."); });
        var first = SendAsync(s, conv, "câu hỏi dài");
        started.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var second = await s.PostAsJsonAsync($"/api/v1/ai/conversations/{conv}/messages", new { message = "câu hỏi thứ hai" });
        ((int)second.StatusCode).Should().Be(409);
        sw.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(1500, "the new turn waits for the lock before giving up");
        (await first).GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.Completed);
    }

    [Fact]
    public async Task Unexpected_failure_mid_turn_is_reported_without_details()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(_ => throw new InvalidOperationException("secret connection string xyz"));
        var (_, events) = await StreamAsync(s, await StartAsync(s), "xin chào");
        var error = events.Single(e => e.Event == "error").Data;
        error.Str("code").Should().Be("internal_error");
        error.GetProperty("status").GetInt32().Should().Be(500);
        error.GetRawText().Should().NotContain("secret");
    }
}
