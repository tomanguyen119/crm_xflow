using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Tests.Crm;
using static XFlow.Crm.Tests.Ai.ScriptedAiChatClient;

namespace XFlow.Crm.Tests.Ai;

public class AiAgentTests : IClassFixture<AiFactory>, IAsyncLifetime
{
    private readonly AiFactory _f;
    public AiAgentTests(AiFactory f) => _f = f;
    public Task InitializeAsync() { _f.Ai.Reset(); return Task.CompletedTask; }
    public Task DisposeAsync() => Task.CompletedTask;

    private static string Phone() => "09" + Random.Shared.Next(10000000, 99999999);
    private static string U() => Guid.NewGuid().ToString("N")[..8];

    private static async Task<JsonElement> CreateLeadAsync(HttpClient c, string name)
    {
        var created = await c.PostJson("/api/v1/leads", new { fullName = name, phone = Phone(), companyName = "Cty " + name + " " + U(), productLine = "HRONLINE", needs = "chấm công" }, 201);
        return await c.GetJson($"/api/v1/leads/{created.Id("leadId")}");
    }

    private static async Task<long> StartAsync(HttpClient c, string agentType) =>
        (await c.PostJson("/api/v1/ai/conversations", new { agentType, title = "test" }, 201)).GetProperty("conversation").Id("id");

    private static Task<JsonElement> SendAsync(HttpClient c, long conversationId, string message, int expected = 200) =>
        c.PostJson($"/api/v1/ai/conversations/{conversationId}/messages", new { message }, expected);

    // ------------------------------------------------------------------ tool loop

    [Fact]
    public async Task Tool_loop_runs_real_tools_records_calls_usage_and_cites_records()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var lead = await CreateLeadAsync(s, "Trần Minh " + U());
        var leadId = lead.Id("id");
        var leadCode = lead.Str("code");

        _f.Ai.Enqueue(ToolUse(("search_leads", new { search = leadCode })));
        _f.Ai.Enqueue(req =>
        {
            // the model sees the real tool result
            var results = ToolResults(req);
            results.Should().HaveCount(1);
            IsError(results[0]).Should().BeFalse();
            ResultText(results[0]).Should().Contain(leadCode);
            return Answer($"Lead {leadCode} is NEW [LEAD#{leadId}].");
        });

        var conv = await StartAsync(s, AgentTypes.Sales);
        var turn = await SendAsync(s, conv, "Tình trạng lead " + leadCode + "?");

        var answer = turn.GetProperty("answer");
        answer.Str("outcome").Should().Be(AgentOutcomes.Completed);
        answer.Str("stopReason").Should().Be("end_turn");
        answer.GetProperty("citations").EnumerateArray().Should().ContainSingle(r => r.Str("entityType") == "LEAD" && r.Id("id") == leadId && r.Str("code") == leadCode);
        // every figure and citation is backed by the tool result: the answer passes the grounding gate unchanged
        answer.GetProperty("unverifiedNumbers").EnumerateArray().Should().BeEmpty();
        answer.GetProperty("unverifiedCitations").EnumerateArray().Should().BeEmpty();
        answer.GetProperty("withheld").GetBoolean().Should().BeFalse();
        answer.GetProperty("withheldText").ValueKind.Should().Be(JsonValueKind.Null);

        var calls = turn.GetProperty("toolCalls").EnumerateArray().ToList();
        calls.Should().ContainSingle();
        calls[0].Str("toolName").Should().Be("search_leads");
        calls[0].GetProperty("arguments").Str("search").Should().Be(leadCode);
        calls[0].Str("resultSummary").Should().Be("1 of 1 leads");
        calls[0].GetProperty("isError").GetBoolean().Should().BeFalse();
        turn.GetProperty("sources").EnumerateArray().Should().Contain(r => r.Id("id") == leadId);

        var usage = turn.GetProperty("usage");
        usage.GetProperty("modelCalls").GetInt32().Should().Be(2);
        usage.GetProperty("inputTokens").GetInt32().Should().Be(2700);
        usage.GetProperty("outputTokens").GetInt32().Should().Be(200);
        usage.GetProperty("cost").GetDecimal().Should().BeGreaterThan(0);

        // the request carried the grounding prompt and only the SALES tools the user may call
        var first = _f.Ai.Requests[0];
        first.System.Should().Contain("Never invent");
        first.Tools.Select(t => t.Name).Should().Contain(new[] { "search_leads", "get_lead", "propose_create_task" })
            .And.NotContain(new[] { "list_projects", "tickets_at_sla_risk", "lead_source_stats" });

        // the history (messages, tool calls) is stored and listed
        var detail = await s.GetJson($"/api/v1/ai/conversations/{conv}");
        detail.GetProperty("messages").EnumerateArray().Select(m => m.Str("kind")).Should().Equal("PROMPT", "ANSWER");
        detail.GetProperty("toolCalls").EnumerateArray().Should().ContainSingle();
        var list = await s.GetJson("/api/v1/ai/conversations");
        list.GetProperty("items").EnumerateArray().Should().Contain(x => x.Id("id") == conv && x.GetProperty("totalInputTokens").GetInt64() == 2700);
        (await s.GetJson("/api/v1/ai/usage")).GetProperty("usedToday").GetInt64().Should().Be(2900);

        // a second turn replays the stored history (prompt, tool use, tool result, answer) before the new prompt
        _f.Ai.Enqueue(Answer("Không có dữ liệu khác."));
        await SendAsync(s, conv, "Còn gì nữa?");
        var replay = _f.Ai.Requests[^1].Messages;
        replay.Select(m => m.Role).Should().Equal("user", "assistant", "user", "assistant", "user");

        // another user cannot open the conversation
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        (await other.GetAsync($"/api/v1/ai/conversations/{conv}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ------------------------------------------------------------------ data scope

    [Fact]
    public async Task Sales_staff_agent_cannot_read_leads_of_another_owner()
    {
        var (_, s1) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, s2) = await _f.LoginAsAsync("SALES_STAFF");
        var mine = await CreateLeadAsync(s1, "Lead của tôi " + U());
        var theirs = await CreateLeadAsync(s2, "Lead người khác " + U());

        _f.Ai.Enqueue(ToolUse(("get_lead", new { leadId = theirs.Id("id") }), ("search_leads", new { limit = 50 }),
            ("search_leads", new { search = theirs.Str("code") })));
        IReadOnlyList<JsonElement>? seen = null;
        _f.Ai.Enqueue(req => { seen = ToolResults(req); return Answer("Tôi không tìm thấy dữ liệu về lead đó."); });

        var conv = await StartAsync(s1, AgentTypes.Sales);
        var turn = await SendAsync(s1, conv, "Cho tôi xem lead " + theirs.Str("code"));

        seen!.Should().HaveCount(3);
        IsError(seen![0]).Should().BeTrue();
        ResultText(seen[0]).Should().Contain("outside the user's data scope").And.NotContain(theirs.Str("fullName"));
        var listed = JsonDocument.Parse(ResultText(seen[1])).RootElement.GetProperty("leads").EnumerateArray().Select(l => l.Id("id")).ToList();
        listed.Should().Contain(mine.Id("id")).And.NotContain(theirs.Id("id"));
        JsonDocument.Parse(ResultText(seen[2])).RootElement.GetProperty("total").GetInt32().Should().Be(0);
        ResultText(seen[1]).Should().NotContain(theirs.Str("code"));

        var calls = turn.GetProperty("toolCalls").EnumerateArray().ToList();
        calls[0].GetProperty("isError").GetBoolean().Should().BeTrue();
        turn.GetProperty("sources").EnumerateArray().Should().NotContain(r => r.Id("id") == theirs.Id("id") && r.Str("entityType") == "LEAD");
    }

    // ------------------------------------------------------------------ permissions

    [Fact]
    public async Task Each_agent_type_requires_its_own_permission_and_customers_have_no_access()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        var agents = await sales.GetJson("/api/v1/ai/agents");
        agents.EnumerateArray().Select(a => a.Str("agentType")).Should().Equal("SALES");

        foreach (var t in new[] { "MARKETING", "PROJECT", "SUPPORT", "MANAGEMENT" })
            (await sales.PostAsJsonAsync("/api/v1/ai/conversations", new { agentType = t })).StatusCode.Should().Be(HttpStatusCode.Forbidden, t);
        (await sales.PostAsJsonAsync("/api/v1/ai/conversations", new { agentType = "SALES" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await sales.PostAsJsonAsync("/api/v1/ai/conversations", new { agentType = "HR" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        (await support.GetJson("/api/v1/ai/agents")).EnumerateArray().Select(a => a.Str("agentType")).Should().Equal("SUPPORT");
        (await support.PostAsJsonAsync("/api/v1/ai/conversations", new { agentType = "SALES" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");
        (await exec.GetJson("/api/v1/ai/agents")).EnumerateArray().Should().HaveCount(5);
        (await exec.GetAsync("/api/v1/ai/settings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var settings = await admin.GetJson("/api/v1/ai/settings");
        settings.GetProperty("policy").GetProperty("maxToolIterations").GetInt32().Should().BeGreaterThan(0);
        settings.GetProperty("provider").GetProperty("configured").GetBoolean().Should().BeFalse();

        var custId = await _f.CreateUserAsync($"cust-{U()}@test.local", roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER");
        var cust = await _f.ClientForAsync(custId);
        (await cust.GetAsync("/api/v1/ai/agents")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await cust.PostAsJsonAsync("/api/v1/ai/conversations", new { agentType = "SUPPORT" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await cust.GetAsync("/api/v1/ai/actions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        _f.Ai.Requests.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ proposals

    [Fact]
    public async Task Proposed_action_does_not_execute_until_confirmed_by_a_user_with_permission()
    {
        var (ownerId, s) = await _f.LoginAsAsync("SALES_STAFF");
        var lead = await CreateLeadAsync(s, "Phạm Hà " + U());
        var leadId = lead.Id("id");

        _f.Ai.Enqueue(ToolUse(("propose_update_lead_status", new { leadId, status = "CONTACTED", reason = $"Đã gọi điện [LEAD#{leadId}]" }),
            ("propose_create_task", new { title = "Gọi lại khách", taskType = "CALL", entityType = "LEAD", entityId = leadId, reason = "Theo dõi" })));
        _f.Ai.Enqueue(Answer($"Tôi đã đề xuất 2 hành động cho [LEAD#{leadId}]; cần bạn xác nhận."));

        var conv = await StartAsync(s, AgentTypes.Sales);
        var turn = await SendAsync(s, conv, "Cập nhật lead và tạo việc gọi lại");
        var proposed = turn.GetProperty("proposedActions").EnumerateArray().ToList();
        proposed.Should().HaveCount(2).And.OnlyContain(a => a.Str("status") == "PROPOSED");
        var statusAction = proposed.Single(a => a.Str("actionType") == "UPDATE_LEAD_STATUS");
        var taskAction = proposed.Single(a => a.Str("actionType") == "CREATE_TASK");

        // nothing changed yet
        (await s.GetJson($"/api/v1/leads/{leadId}")).Str("status").Should().Be("NEW");
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId=@leadId AND Title=N'Gọi lại khách'", new { leadId })).Should().Be(0);

        // PRESALES can use the SALES agent but has no ai.actions.confirm
        var (_, presales) = await _f.LoginAsAsync("PRESALES");
        (await presales.PostAsJsonAsync($"/api/v1/ai/actions/{statusAction.Id("id")}/confirm", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // another sales staff has the permission but cannot see someone else's proposal
        var (_, s2) = await _f.LoginAsAsync("SALES_STAFF");
        (await s2.PostAsJsonAsync($"/api/v1/ai/actions/{statusAction.Id("id")}/confirm", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.GetJson($"/api/v1/leads/{leadId}")).Str("status").Should().Be("NEW");

        // the owner confirms → executed through LeadService
        var done = await s.PostJson($"/api/v1/ai/actions/{statusAction.Id("id")}/confirm", new { note = "ok" });
        done.Str("status").Should().Be("EXECUTED");
        (await s.GetJson($"/api/v1/leads/{leadId}")).Str("status").Should().Be("CONTACTED");
        (await s.PostAsJsonAsync($"/api/v1/ai/actions/{statusAction.Id("id")}/confirm", new { })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // a sales manager (scope ALL) may confirm the task proposal
        var (mgrId, mgr) = await _f.LoginAsAsync("SALES_MANAGER");
        var taskDone = await mgr.PostJson($"/api/v1/ai/actions/{taskAction.Id("id")}/confirm", new { });
        taskDone.Str("status").Should().Be("EXECUTED");
        taskDone.Id("decidedBy").Should().Be(mgrId);
        await using (var c = await _f.OpenAsync())
        {
            var task = await c.QuerySingleAsync("SELECT Title, AssigneeUserId FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId=@leadId AND Title=N'Gọi lại khách'", new { leadId });
            ((string)task.Title).Should().Be("Gọi lại khách");
            ((long)task.AssigneeUserId).Should().Be(mgrId);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='AI_ACTION' AND EntityId=@id AND Action IN ('ai.action.proposed','ai.action.confirmed','ai.action.executed')",
                new { id = statusAction.Id("id") })).Should().Be(3);
        }

        var mine = await s.GetJson($"/api/v1/ai/actions?conversationId={conv}");
        mine.GetProperty("items").EnumerateArray().Should().HaveCount(2).And.OnlyContain(a => a.Str("status") == "EXECUTED");
        ownerId.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Action_list_filters_by_agent_and_conversation_on_the_server_with_paging_and_scope()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var lead = await CreateLeadAsync(admin, "Phan Hà " + U());
        var leadId = lead.Id("id");
        async Task<long> ProposeAsync(string agentType, int tasks)
        {
            _f.Ai.Enqueue(ToolUse(Enumerable.Range(1, tasks)
                .Select(i => (Name: "propose_create_task", Input: (object)new { title = $"{agentType} việc {i}", taskType = "CALL", entityType = "LEAD", entityId = leadId, reason = "Theo dõi" }))
                .ToArray()));
            _f.Ai.Enqueue(Answer("Đã đề xuất."));
            var conv = await StartAsync(admin, agentType);
            (await SendAsync(admin, conv, "Đề xuất việc cần làm")).GetProperty("proposedActions").GetArrayLength().Should().Be(tasks);
            return conv;
        }
        var sales1 = await ProposeAsync(AgentTypes.Sales, 2);
        var sales2 = await ProposeAsync(AgentTypes.Sales, 1);
        var marketing = await ProposeAsync(AgentTypes.Marketing, 2);

        var salesPage1 = await admin.GetJson("/api/v1/ai/actions?mineOnly=true&agentType=sales&pageSize=2&page=1");
        salesPage1.GetProperty("total").GetInt32().Should().Be(3);
        salesPage1.GetProperty("items").EnumerateArray().Should().HaveCount(2).And.OnlyContain(a => a.Str("agentType") == "SALES");
        var salesPage2 = await admin.GetJson("/api/v1/ai/actions?mineOnly=true&agentType=SALES&pageSize=2&page=2");
        salesPage2.GetProperty("items").EnumerateArray().Should().ContainSingle().Which.Id("conversationId").Should().Be(sales1, "newest first: the oldest is last");
        var ids = salesPage1.GetProperty("items").EnumerateArray().Concat(salesPage2.GetProperty("items").EnumerateArray()).Select(a => a.Id("id")).ToList();
        ids.Should().OnlyHaveUniqueItems().And.BeInDescendingOrder();

        var mkt = await admin.GetJson("/api/v1/ai/actions?mineOnly=true&agentType=MARKETING");
        mkt.GetProperty("total").GetInt32().Should().Be(2);
        mkt.GetProperty("items").EnumerateArray().Should().OnlyContain(a => a.Id("conversationId") == marketing);

        var byConversation = await admin.GetJson($"/api/v1/ai/actions?agentType=SALES&conversationId={sales2}");
        byConversation.GetProperty("items").EnumerateArray().Should().ContainSingle().Which.Str("title").Should().Be("Tạo công việc: SALES việc 1");
        (await admin.GetJson($"/api/v1/ai/actions?agentType=MARKETING&conversationId={sales2}")).GetProperty("total").GetInt32().Should().Be(0);

        // unknown agent → 400; scope unchanged: a sales rep does not see the admin's proposals
        (await admin.GetAsync("/api/v1/ai/actions?agentType=FINANCE")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (_, rep) = await _f.LoginAsAsync("SALES_STAFF");
        (await rep.GetJson($"/api/v1/ai/actions?agentType=SALES&conversationId={sales1}")).GetProperty("total").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Rejected_proposal_is_recorded_and_never_executes()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var lead = await CreateLeadAsync(s, "Đỗ Nam " + U());
        _f.Ai.Enqueue(ToolUse(("propose_update_lead_status", new { leadId = lead.Id("id"), status = "UNQUALIFIED", reason = "Không có ngân sách" })));
        _f.Ai.Enqueue(Answer("Đã đề xuất."));
        var conv = await StartAsync(s, AgentTypes.Sales);
        var action = (await SendAsync(s, conv, "Loại lead này")).GetProperty("proposedActions")[0];

        var rejected = await s.PostJson($"/api/v1/ai/actions/{action.Id("id")}/reject", new { note = "Khách vẫn quan tâm" });
        rejected.Str("status").Should().Be("REJECTED");
        rejected.Str("decisionNote").Should().Be("Khách vẫn quan tâm");
        (await s.PostAsJsonAsync($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await s.GetJson($"/api/v1/leads/{lead.Id("id")}")).Str("status").Should().Be("NEW");
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='AI_ACTION' AND EntityId=@id AND Action='ai.action.rejected'",
            new { id = action.Id("id") })).Should().Be(1);
    }

    [Fact]
    public async Task Proposal_for_a_record_outside_scope_is_refused_to_the_model()
    {
        var (_, s1) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, s2) = await _f.LoginAsAsync("SALES_STAFF");
        var theirs = await CreateLeadAsync(s2, "Vũ Lan " + U());
        _f.Ai.Enqueue(ToolUse(("propose_update_lead_status", new { leadId = theirs.Id("id"), status = "CONTACTED", reason = "x" })));
        IReadOnlyList<JsonElement>? seen = null;
        _f.Ai.Enqueue(req => { seen = ToolResults(req); return Answer("Không thể đề xuất."); });
        var conv = await StartAsync(s1, AgentTypes.Sales);
        var turn = await SendAsync(s1, conv, "Cập nhật lead " + theirs.Str("code"));
        IsError(seen![0]).Should().BeTrue();
        turn.GetProperty("proposedActions").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async Task Message_proposal_is_never_sent_automatically_and_is_sent_once_after_confirmation()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var email = $"khach.{U()}@congty.vn";
        var created = await s.PostJson("/api/v1/leads", new { fullName = "Lê Thu " + U(), email, phone = Phone(), companyName = "Cty Thu " + U(), productLine = "HRONLINE" }, 201);
        var leadId = created.Id("leadId");

        _f.Ai.Enqueue(ToolUse(("propose_send_message", new
        {
            channel = "EMAIL", templateCode = "LEAD_RECEIVED", language = "vi", recipientEntityType = "LEAD", recipientEntityId = leadId,
            variables = new Dictionary<string, string> { ["productName"] = "HrOnline", ["requestTypeLabel"] = "tư vấn" }, reason = "Xác nhận đăng ký"
        })));
        IReadOnlyList<JsonElement>? seen = null;
        _f.Ai.Enqueue(req => { seen = ToolResults(req); return Answer("Đã soạn email, chờ bạn xác nhận."); });
        var conv = await StartAsync(s, AgentTypes.Sales);
        var turn = await SendAsync(s, conv, "Soạn email xác nhận cho lead");

        IsError(seen![0]).Should().BeFalse(ResultText(seen[0]));
        var preview = JsonDocument.Parse(ResultText(seen[0])).RootElement.GetProperty("preview");
        preview.Str("recipient").Should().Be(email);
        preview.Str("subject").Should().Contain("HrOnline");
        var action = turn.GetProperty("proposedActions")[0];
        action.Str("actionType").Should().Be("SEND_MESSAGE");

        await _f.DispatchAsync();
        _f.Email.Sent.Should().NotContain(e => e.To == email, "a proposal never sends anything");

        var confirmed = await s.PostJson($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { });
        confirmed.Str("status").Should().Be("CONFIRMED");      // sent asynchronously through the outbox
        _f.Email.Sent.Should().NotContain(e => e.To == email);

        await _f.DispatchAsync();
        _f.Email.Sent.Count(e => e.To == email).Should().Be(1);
        var executed = await s.GetJson($"/api/v1/ai/actions/{action.Id("id")}");
        executed.Str("status").Should().Be("EXECUTED");
        await _f.DispatchAsync();
        _f.Email.Sent.Count(e => e.To == email).Should().Be(1);
    }

    [Fact]
    public async Task Provider_not_configured_is_reported_as_a_business_error()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(_ => throw new XFlow.Crm.Core.Automation.AiNotConfiguredException("AI is not configured."));
        var conv = await StartAsync(s, AgentTypes.Sales);
        var body = await (await s.PostAsJsonAsync($"/api/v1/ai/conversations/{conv}/messages", new { message = "xin chào" })).Json(422);
        body.Str("code").Should().Be("ai_not_configured");
        var detail = await s.GetJson($"/api/v1/ai/conversations/{conv}");
        detail.GetProperty("messages").EnumerateArray().Should().Contain(m => m.Str("kind") == "ANSWER" && m.GetProperty("outcome").GetString() == "ERROR");
    }

    // ------------------------------------------------------------------ daily digest

    [Fact]
    public async Task Management_digest_is_built_from_real_kpis_stored_and_notified_once_per_day()
    {
        var (execId, exec) = await _f.LoginAsAsync("EXECUTIVE");
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        await CreateLeadAsync(sales, "Digest " + U());
        var (_, admin) = await _f.LoginAsAsync("ADMIN");

        (await sales.PostAsJsonAsync("/api/v1/ai/insights/digest/run", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var run = await admin.PostJson("/api/v1/ai/insights/digest/run", new { });
        run.GetProperty("created").GetInt32().Should().BeGreaterThan(0);
        (await admin.PostJson("/api/v1/ai/insights/digest/run", new { })).GetProperty("created").GetInt32().Should().Be(0);

        var insights = (await exec.GetJson("/api/v1/ai/insights")).GetProperty("items").EnumerateArray().ToList();
        insights.Should().ContainSingle();
        await using var c = await _f.OpenAsync();
        var leadsThisMonth = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM crm.Leads WHERE IsDeleted=0 AND CreatedAt >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()), MONTH(SYSUTCDATETIME()), 1)");
        insights[0].Str("body").Should().Contain(leadsThisMonth.ToString());
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@execId AND Type='AI_DAILY_DIGEST'", new { execId })).Should().Be(1);
        // a sales staff without the management agent gets no digest
        (await sales.GetJson("/api/v1/ai/insights")).GetProperty("items").EnumerateArray().Should().BeEmpty();
        _f.Ai.Requests.Should().BeEmpty("the digest is computed from KPIs, not generated by the model");
    }

    // ------------------------------------------------------------------ limits and stop reasons

    [Fact]
    public async Task Token_budget_exceeded_stops_the_loop_and_blocks_further_turns()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(ToolUseWithUsage(new AiUsage(250_000, 500), ("list_tasks", new { })));
        var conv = await StartAsync(s, AgentTypes.Sales);
        var turn = await SendAsync(s, conv, "Việc của tôi hôm nay?");

        turn.GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.BudgetExceeded);
        _f.Ai.Requests.Should().HaveCount(1);              // no second model call
        turn.GetProperty("toolCalls").EnumerateArray().Should().BeEmpty();
        turn.GetProperty("budget").GetProperty("remaining").GetInt64().Should().Be(0);

        var res = await s.PostAsJsonAsync($"/api/v1/ai/conversations/{conv}/messages", new { message = "tiếp" });
        var body = await res.Json(422);
        body.Str("code").Should().Be("ai_token_budget_exceeded");
        _f.Ai.Requests.Should().HaveCount(1);
        // also blocks a brand-new conversation
        (await s.PostAsJsonAsync("/api/v1/ai/conversations", new { agentType = "SALES", message = "xin chào" })).StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Fact]
    public async Task Max_tool_iterations_stops_the_loop_and_keeps_the_history_valid()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var max = (await s.GetJson("/api/v1/ai/usage")).GetProperty("maxToolIterations").GetInt32();
        for (var i = 0; i < max + 3; i++) _f.Ai.Enqueue(ToolUse(("list_tasks", new { })));
        var conv = await StartAsync(s, AgentTypes.Sales);
        var turn = await SendAsync(s, conv, "Lặp mãi");

        turn.GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.MaxIterations);
        _f.Ai.Requests.Should().HaveCount(max);
        turn.GetProperty("toolCalls").EnumerateArray().Count().Should().Be(max - 1);

        // the next turn starts from a valid history: the unanswered tool_use got error results, merged with the new prompt
        _f.Ai.Reset();
        _f.Ai.Enqueue(Answer("Xong."));
        var next = await SendAsync(s, conv, "Tóm tắt lại");
        next.GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.Completed);
        var msgs = _f.Ai.Requests[0].Messages;
        for (var i = 1; i < msgs.Count; i++) msgs[i].Role.Should().NotBe(msgs[i - 1].Role);
        var last = msgs[^1].Content.EnumerateArray().ToList();
        last.Should().Contain(b => b.GetProperty("type").GetString() == "tool_result" && b.GetProperty("is_error").GetBoolean());
        last[^1].GetProperty("text").GetString().Should().Be("Tóm tắt lại");
    }

    [Fact]
    public async Task Refusal_stop_reason_runs_no_tools_and_is_excluded_from_later_context()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        _f.Ai.Enqueue(Refusal("cyber"));
        var conv = await StartAsync(s, AgentTypes.Sales);
        var turn = await SendAsync(s, conv, "Câu hỏi bị từ chối");

        var answer = turn.GetProperty("answer");
        answer.Str("outcome").Should().Be(AgentOutcomes.Refused);
        answer.Str("stopReason").Should().Be("refusal");
        answer.Str("refusalCategory").Should().Be("cyber");
        turn.GetProperty("toolCalls").EnumerateArray().Should().BeEmpty();

        _f.Ai.Enqueue(Answer("Chào bạn."));
        await SendAsync(s, conv, "Xin chào");
        var msgs = _f.Ai.Requests[^1].Messages;
        msgs.Should().ContainSingle();
        msgs[0].Content.EnumerateArray().Select(b => b.GetProperty("text").GetString()).Should().Equal("Xin chào");

        // the refused turn is still visible in the stored history
        var detail = await s.GetJson($"/api/v1/ai/conversations/{conv}");
        detail.GetProperty("messages").EnumerateArray().Should().Contain(m => m.Str("kind") == "ANSWER" && m.GetProperty("outcome").GetString() == "REFUSED");
    }

    [Fact]
    public async Task Truncated_tool_call_is_not_executed()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var truncated = ToolUse(("propose_create_task", new { title = "half" }));
        _f.Ai.Enqueue(truncated with { StopReason = StopReasons.MaxTokens });
        var conv = await StartAsync(s, AgentTypes.Sales);
        var turn = await SendAsync(s, conv, "Tạo việc");
        turn.GetProperty("answer").Str("outcome").Should().Be(AgentOutcomes.MaxTokens);
        turn.GetProperty("toolCalls").EnumerateArray().Should().BeEmpty();
        turn.GetProperty("proposedActions").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async Task Archived_conversation_rejects_new_messages()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var conv = await StartAsync(s, AgentTypes.Sales);
        (await s.PostJson($"/api/v1/ai/conversations/{conv}/status", new { status = "ARCHIVED" })).Str("status").Should().Be("ARCHIVED");
        var body = await (await s.PostAsJsonAsync($"/api/v1/ai/conversations/{conv}/messages", new { message = "x" })).Json(422);
        body.Str("code").Should().Be("ai_conversation_archived");
        _f.Ai.Requests.Should().BeEmpty();
    }
    // ------------------------------------------------------------------ every read tool runs against the real schema

    [Theory]
    [InlineData("SALES")]
    [InlineData("MARKETING")]
    [InlineData("PROJECT")]
    [InlineData("SUPPORT")]
    [InlineData("MANAGEMENT")]
    public async Task Every_read_tool_of_an_agent_executes_without_internal_errors(string agentType)
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        var w = await SeedWorldAsync(admin, adminId);
        var lead = w.Lead;
        var args = new Dictionary<string, object>
        {
            ["get_lead"] = new { leadId = lead.Id("id") },
            ["next_action_context"] = new { entityType = "OPPORTUNITY", entityId = w.OpportunityId },
            ["get_opportunity"] = new { opportunityId = w.OpportunityId },
            ["get_customer"] = new { customerId = w.CustomerId },
            ["customer_health"] = new { customerId = w.CustomerId },
            ["project_health"] = new { projectId = w.ProjectId },
            ["delayed_tasks"] = new { projectId = w.ProjectId },
            ["critical_path"] = new { projectId = w.ProjectId },
            ["get_ticket"] = new { ticketId = w.OpenTicketId },
            ["suggest_staff"] = new { skillCode = "DOTNET" },
            ["similar_resolved_tickets"] = new { text = "không đăng nhập được sau khi đổi mật khẩu" },
            ["search_kb"] = new { query = "chấm công" },
            ["run_report"] = new { name = "pipeline" },
            ["find_stale_opportunities"] = new { inactiveDays = 1 },
            ["opportunity_win_forecast"] = new { opportunityId = w.OpportunityId },
            ["project_risk"] = new { projectId = w.ProjectId },
            ["project_meetings"] = new { projectId = w.ProjectId },
            ["suggest_ticket_assignee"] = new { ticketId = w.OpenTicketId },
            ["product_recommendations"] = new { productLine = "HRONLINE", customerId = w.CustomerId },
        };
        var agent = (await admin.GetJson("/api/v1/ai/agents")).EnumerateArray().Single(a => a.Str("agentType") == agentType);
        var tools = agent.GetProperty("tools").EnumerateArray().Select(t => t.GetString()!).Where(t => !t.StartsWith("propose_")).ToList();
        tools.Should().NotBeEmpty();

        _f.Ai.Enqueue(ToolUse(tools.Select(t => (t, args.GetValueOrDefault(t) ?? new { })).ToArray()));
        IReadOnlyList<JsonElement>? seen = null;
        _f.Ai.Enqueue(req => { seen = ToolResults(req); return Answer("ok"); });
        var conv = await StartAsync(admin, agentType);
        await SendAsync(admin, conv, "smoke");

        seen!.Should().HaveCount(tools.Count);
        var requested = _f.Ai.Requests[0];
        requested.Tools.Should().OnlyContain(t => t.InputSchema.GetProperty("type").GetString() == "object");
        for (var i = 0; i < tools.Count; i++)
        {
            var text = ResultText(seen![i]);
            IsError(seen[i]).Should().BeFalse($"{tools[i]} returned {text}");
            JsonDocument.Parse(text).RootElement.ValueKind.Should().Be(JsonValueKind.Object, tools[i]);
        }
        string Result(string tool) => ResultText(seen![tools.IndexOf(tool)]);
        if (tools.Contains("get_lead")) Result("get_lead").Should().Contain(lead.Str("code"));
        if (tools.Contains("find_stale_opportunities")) Result("find_stale_opportunities").Should().Contain(w.OpportunityCode);
        if (tools.Contains("get_customer")) Result("get_customer").Should().Contain(w.CustomerName);
        if (tools.Contains("customer_health")) Result("customer_health").Should().Contain(w.CustomerName).And.Contain("\"factors\"");
        if (tools.Contains("project_health")) Result("project_health").Should().Contain($"\"id\":{w.ProjectId}");
        if (tools.Contains("get_ticket")) Result("get_ticket").Should().Contain("Không tính được lương");
        if (tools.Contains("opportunity_win_forecast")) Result("opportunity_win_forecast").Should().Contain("NO_RECENT_ACTIVITY");
        if (tools.Contains("project_risk")) Result("project_risk").Should().Contain("\"riskLevel\"");
        if (tools.Contains("recurring_issues")) Result("recurring_issues").Should().Contain(w.OpenTicketId.ToString());
        if (tools.Contains("similar_resolved_tickets")) Result("similar_resolved_tickets").Should().Contain(w.ResolvedTicketId.ToString());
    }

    private sealed record World(JsonElement Lead, long CustomerId, string CustomerName, long OpportunityId, string OpportunityCode, long ProjectId,
        long OpenTicketId, long ResolvedTicketId);

    /// <summary>Real records through the module APIs/handlers: customer, stale opportunity, deployment project, open and resolved tickets.</summary>
    private async Task<World> SeedWorldAsync(HttpClient admin, long adminId)
    {
        var lead = await CreateLeadAsync(admin, "Smoke " + U());
        var customerName = "Công ty CP Thép " + U();
        var customer = await admin.PostJson("/api/v1/customers", new { name = customerName }, 201);
        var customerId = customer.Id("id");
        var opp = await admin.PostJson("/api/v1/opportunities", new { name = "HrOnline 500 NV", customerId, estimatedValue = 150_000_000 }, 201);
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE crm.Opportunities SET CreatedAt=DATEADD(DAY,-40,CreatedAt), UpdatedAt=DATEADD(DAY,-40,SYSUTCDATETIME()), LastActivityAt=NULL WHERE Id=@id",
            new { id = opp.Id("id") });

        // deployment conditions met (DeploymentReadyAt is set by Sales when the deployment installment is confirmed)
        var contractId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, OwnerUserId, TotalAmount, StartDate, DeploymentReadyAt)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', 'SIGNED', SYSUTCDATETIME(), @adminId, 100000000, CAST(SYSUTCDATETIME() AS DATE), SYSUTCDATETIME())", new { customerId, adminId });
        await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @contractId, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { contractId });
        await using (var scope = ActorScope.Create(_f.Services, ActorScope.Automation))
        {
            var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().OfType<DeploymentReadyHandler>().Single();
            await handler.HandleAsync(new DomainEventEnvelope(1, "contract.deployment_ready", "CONTRACT", contractId, null, null, null, $"test:{contractId}", 0, DateTime.UtcNow), default);
        }
        var projectId = await c.ExecuteScalarAsync<long>("SELECT Id FROM prj.Projects WHERE ContractId=@contractId AND IsDeleted=0", new { contractId });
        projectId.Should().BePositive();

        var portalId = await _f.CreateUserAsync($"portal-{U()}@khachhang.vn", roles: new[] { "CUSTOMER_USER" }, userType: "CUSTOMER", customerId: customerId);
        var portal = await _f.ClientForAsync(portalId);
        var resolved = await portal.PostJson("/api/v1/portal/tickets", new
        {
            ticketType = "BUG", title = "Không đăng nhập được sau khi đổi mật khẩu", description = "Đổi mật khẩu xong thì không đăng nhập được vào HrOnline.", impact = "HIGH"
        }, 201);
        var resolvedId = resolved.GetProperty("ticket").Id("id");
        await admin.PostJson($"/api/v1/tickets/{resolvedId}/status", new { status = "IN_PROGRESS" });
        await admin.PostJson($"/api/v1/tickets/{resolvedId}/status", new { status = "RESOLVED", note = "Xóa cache phiên đăng nhập" });
        var open = await portal.PostJson("/api/v1/portal/tickets", new
        {
            ticketType = "BUG", title = "Không tính được lương tháng 11", description = "Bấm Tính lương báo lỗi timeout.", impact = "HIGH"
        }, 201);
        return new World(lead, customerId, customerName, opp.Id("id"), opp.Str("code"), projectId, open.GetProperty("ticket").Id("id"), resolvedId);
    }
}
