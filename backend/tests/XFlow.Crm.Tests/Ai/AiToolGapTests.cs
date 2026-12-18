using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Tests.Crm;
using XFlow.Crm.Tests.Marketing;
using static XFlow.Crm.Tests.Ai.ScriptedAiChatClient;

namespace XFlow.Crm.Tests.Ai;

/// <summary>
/// The agent capabilities added to close the spec's gaps: deal forecast / risk, pipeline forecast, quotation / campaign / template drafts,
/// ticket reply and assignment proposals. The model is scripted (no Anthropic call); every tool runs against the real API and database.
/// </summary>
public class AiToolGapTests : IClassFixture<AiFactory>, IAsyncLifetime
{
    private readonly AiFactory _f;
    public AiToolGapTests(AiFactory f) => _f = f;
    public Task InitializeAsync() { _f.Ai.Reset(); return Task.CompletedTask; }
    public Task DisposeAsync() => Task.CompletedTask;

    private static string U() => Guid.NewGuid().ToString("N")[..8];
    private static DateTime Today => VietnamTime.Today(DateTime.UtcNow);

    private static async Task<long> StartAsync(HttpClient c, string agentType) =>
        (await c.PostJson("/api/v1/ai/conversations", new { agentType, title = "test" }, 201)).GetProperty("conversation").Id("id");

    private static Task<JsonElement> SendAsync(HttpClient c, long conversationId, string message) =>
        c.PostJson($"/api/v1/ai/conversations/{conversationId}/messages", new { message });

    /// <summary>Runs one turn in which the scripted model calls the given tools; returns the tool results it received and the turn.</summary>
    private async Task<(IReadOnlyList<JsonElement> Results, JsonElement Turn)> RunToolsAsync(HttpClient c, string agent, params (string Name, object Input)[] calls)
    {
        IReadOnlyList<JsonElement>? seen = null;
        _f.Ai.Enqueue(ToolUse(calls));
        _f.Ai.Enqueue(req => { seen = ToolResults(req); return Answer("Đã xem dữ liệu."); });
        var turn = await SendAsync(c, await StartAsync(c, agent), "test");
        seen.Should().NotBeNull();
        return (seen!, turn);
    }

    private static JsonElement Json(JsonElement toolResult) => JsonDocument.Parse(ResultText(toolResult)).RootElement;

    private static async Task<(long CustomerId, long OppId)> CustomerWithOpportunityAsync(HttpClient c, decimal value, DateTime? close)
    {
        var customer = await c.PostJson("/api/v1/customers", new { name = "Công ty CP Dự báo " + U() }, 201);
        var opp = await c.PostJson("/api/v1/opportunities", new { name = "HrOnline " + U(), customerId = customer.Id("id"), estimatedValue = value, expectedCloseDate = close }, 201);
        return (customer.Id("id"), opp.Id("id"));
    }

    // ------------------------------------------------------------------ Sales / Management: forecast and deal risk

    [Fact]
    public async Task Deal_risk_and_pipeline_forecast_are_computed_by_the_crm_within_the_callers_scope()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        var nextMonth = new DateTime(Today.Year, Today.Month, 1).AddMonths(1).AddDays(9);
        var (_, risky) = await CustomerWithOpportunityAsync(s, 400_000_000m, nextMonth);
        var (_, healthy) = await CustomerWithOpportunityAsync(s, 200_000_000m, nextMonth);
        var (_, foreign) = await CustomerWithOpportunityAsync(other, 999_000_000m, nextMonth);
        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync(@"UPDATE crm.Opportunities SET Probability=60, ExpectedCloseDate=DATEADD(DAY,-10,CAST(SYSUTCDATETIME() AS DATE)),
  CreatedAt=DATEADD(DAY,-40,CreatedAt), LastActivityAt=NULL WHERE Id=@risky", new { risky });
            await c.ExecuteAsync("UPDATE crm.Opportunities SET Probability=50 WHERE Id=@healthy", new { healthy });
        }

        var (r, _) = await RunToolsAsync(s, AgentTypes.Sales,
            ("opportunity_win_forecast", new { opportunityId = risky }),
            ("pipeline_forecast", new { months = 3 }),
            ("opportunity_win_forecast", new { opportunityId = foreign }));

        IsError(r[0]).Should().BeFalse(ResultText(r[0]));
        var f = Json(r[0]);
        f.Str("riskLevel").Should().Be("HIGH");
        var codes = f.GetProperty("riskFactors").EnumerateArray().Select(x => x.Str("code")).ToList();
        codes.Should().Contain(new[] { "CLOSE_DATE_PASSED", "NO_RECENT_ACTIVITY", "NO_NEXT_STEP" });
        f.GetProperty("recordedProbability").GetInt32().Should().Be(60);
        f.GetProperty("adjustedProbability").GetInt32().Should().BeLessThanOrEqualTo(25);
        f.Str("forecastCategory").Should().Be("PIPELINE");
        f.GetProperty("historicalWinRate").GetProperty("overall").GetProperty("closed").GetInt32().Should().BeGreaterThanOrEqualTo(0);

        var p = Json(r[1]);
        var month = nextMonth.ToString("yyyy-MM");
        var bucket = p.GetProperty("forecastByMonth").EnumerateArray().Single(x => x.Str("month") == month && x.Str("currency") == "VND");
        bucket.GetProperty("count").GetInt32().Should().Be(1);                       // the foreign opportunity is outside the data scope
        bucket.GetProperty("totalValue").GetDecimal().Should().Be(200_000_000m);
        bucket.GetProperty("weightedValue").GetDecimal().Should().Be(100_000_000m);
        p.GetProperty("overdue").EnumerateArray().Single().GetProperty("totalValue").GetDecimal().Should().Be(400_000_000m);
        ResultText(r[1]).Should().NotContain("999000000");

        IsError(r[2]).Should().BeTrue();                                          // another owner's opportunity
        ResultText(r[2]).Should().NotContain("999");
    }

    // ------------------------------------------------------------------ Sales: quotation draft (prices only from the price list)

    [Fact]
    public async Task Quotation_draft_is_priced_from_the_price_list_and_created_only_by_a_user_allowed_to_create_quotations()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        long productId;
        await using (var c = await _f.OpenAsync()) productId = await c.ExecuteScalarAsync<long>("SELECT Id FROM crm.Products WHERE Code='HRONLINE'");
        var pl = await admin.PostJson("/api/v1/price-lists", new { code = "PL-AI-" + U(), name = "Bảng giá AI", effectiveFrom = Today.AddDays(-1) }, 201);
        (await admin.PutAsJsonAsync($"/api/v1/price-lists/{pl.Id("id")}/items", new object[]
            { new { productId, itemType = "LICENSE", unit = "bộ", unitPrice = 300_000_000m } })).EnsureSuccessStatusCode();

        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var (customerId, oppId) = await CustomerWithOpportunityAsync(s, 600_000_000m, Today.AddDays(30));
        var title = "Báo giá HrOnline " + U();
        var (r, turn) = await RunToolsAsync(s, AgentTypes.Sales,
            ("propose_quotation_draft", new
            {
                customerId, opportunityId = oppId, title, reason = $"Khách cần 2 bộ [OPPORTUNITY#{oppId}]",
                items = new[] { new { productId, itemType = "LICENSE", quantity = 2, vatPercent = 0 } }
            }),
            ("propose_quotation_draft", new
            {
                customerId, title, reason = "thử", items = new[] { new { productId, itemType = "TRAINING", quantity = 1, vatPercent = 8 } }
            }));

        IsError(r[0]).Should().BeFalse(ResultText(r[0]));
        Json(r[0]).GetProperty("preview").GetProperty("subTotalBeforeVatAndDiscount").GetDecimal().Should().Be(600_000_000m);
        IsError(r[1]).Should().BeTrue();
        ResultText(r[1]).Should().Contain("no active");
        var action = turn.GetProperty("proposedActions").EnumerateArray().Single();
        action.Str("actionType").Should().Be("QUOTATION_DRAFT");
        action.GetProperty("requiredPermissions").EnumerateArray().Select(x => x.GetString()).Should().Contain("quotations.create");

        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Quotations WHERE CustomerId=@customerId", new { customerId })).Should().Be(0);
        // EXECUTIVE sees every proposal and may confirm AI actions, but may not create quotations
        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");
        (await exec.PostAsJsonAsync($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, mgr) = await _f.LoginAsAsync("SALES_MANAGER");
        var done = await mgr.PostJson($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { });
        done.Str("status").Should().Be("EXECUTED", done.ToString());
        var q = await mgr.GetJson($"/api/v1/quotations/{done.GetProperty("result").Id("quotationId")}");
        q.Str("status").Should().Be("DRAFT");
        q.GetProperty("customerId").GetInt64().Should().Be(customerId);
        q.GetProperty("opportunityId").GetInt64().Should().Be(oppId);
        q.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal().Should().Be(300_000_000m);
        q.GetProperty("totalAmount").GetDecimal().Should().Be(600_000_000m);
    }

    // ------------------------------------------------------------------ Support: assignee suggestion, reply and assignment proposals

    [Fact]
    public async Task Ticket_reply_and_assignment_are_proposed_and_applied_only_after_confirmation()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await admin.PostJson("/api/v1/customers", new { name = "Công ty Hỗ trợ " + U() }, 201);
        var created = await admin.PostJson("/api/v1/tickets", new
        {
            customerId = customer.Id("id"), ticketType = "BUG", title = "Không xuất được báo cáo chấm công", description = "Bấm Xuất Excel báo lỗi.", impact = "HIGH"
        }, 201);
        var ticketId = created.GetProperty("ticket").Id("id");
        var (supId, sup) = await _f.LoginAsAsync("SUPPORT");
        var (sup2Id, _) = await _f.LoginAsAsync("SUPPORT");

        var (r, turn) = await RunToolsAsync(sup, AgentTypes.Support,
            ("suggest_ticket_assignee", new { ticketId }),
            ("recurring_issues", new { days = 30 }),
            ("propose_ticket_reply", new { ticketId, body = "Chúng tôi đã tiếp nhận và đang kiểm tra lỗi xuất Excel.", reason = $"Phản hồi đầu tiên [TICKET#{ticketId}]" }),
            ("propose_assign_ticket", new { ticketId, assigneeUserId = sup2Id, reason = "Đang ít ticket nhất" }));

        r.Take(4).Should().OnlyContain(x => !IsError(x));
        Json(r[0]).GetProperty("candidates").EnumerateArray().Select(x => x.Id("userId")).Should().Contain(new[] { supId, sup2Id });
        Json(r[1]).GetProperty("ticketsAnalysed").GetInt32().Should().BeGreaterThan(0);
        var actions = turn.GetProperty("proposedActions").EnumerateArray().ToList();
        actions.Select(a => a.Str("actionType")).Should().BeEquivalentTo(new[] { "TICKET_REPLY", "TICKET_ASSIGN" });

        var before = await admin.GetJson($"/api/v1/tickets/{ticketId}");
        before.GetProperty("comments").EnumerateArray().Should().BeEmpty();
        before.GetProperty("ticket").GetProperty("assigneeUserId").ValueKind.Should().Be(JsonValueKind.Null);

        // a sales user cannot see support proposals of someone else, and has no ticket permission to confirm them
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.PostAsJsonAsync($"/api/v1/ai/actions/{actions[0].Id("id")}/confirm", new { })).StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);

        foreach (var a in actions)
            (await sup.PostJson($"/api/v1/ai/actions/{a.Id("id")}/confirm", new { })).Str("status").Should().Be("EXECUTED");
        var after = await admin.GetJson($"/api/v1/tickets/{ticketId}");
        var comment = after.GetProperty("comments").EnumerateArray().Single();
        comment.Str("body").Should().Be("Chúng tôi đã tiếp nhận và đang kiểm tra lỗi xuất Excel.");
        comment.GetProperty("isInternal").GetBoolean().Should().BeFalse();
        comment.Id("authorUserId").Should().Be(supId);
        after.GetProperty("ticket").Id("assigneeUserId").Should().Be(sup2Id);
    }

    // ------------------------------------------------------------------ Marketing: campaign performance, template and campaign drafts

    [Fact]
    public async Task Marketing_drafts_never_send_and_are_created_as_draft_or_inactive_after_confirmation()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (templateId, templateCode) = await Mk.EmailTemplateAsync(admin);
        var segmentId = await Mk.SegmentAsync(admin, Mk.TagSegment(Mk.UniqueTag()));
        var (_, ms) = await _f.LoginAsAsync("MARKETING_STAFF");
        var name = "Chiến dịch AI " + U();
        var code = "AI_DRAFT_" + U().ToUpperInvariant();

        var (r, turn) = await RunToolsAsync(ms, AgentTypes.Marketing,
            ("marketing_segments", new { segmentId, channel = "EMAIL" }),
            ("campaign_performance", new { }),
            ("propose_campaign_draft", new { name, channel = "EMAIL", templateCode, segmentId, budget = 5_000_000, reason = "Nuôi dưỡng lead HrOnline" }),
            ("propose_template_draft", new { code, channel = "EMAIL", purpose = "MARKETING", name = "Mẫu AI", subject = "Chào {{fullName}}", body = "<p>Chào {{fullName}}</p>", reason = "Nội dung mới" }),
            ("propose_template_draft", new { code = code + "_Z", channel = "ZALO", purpose = "TRANSACTIONAL", name = "Zalo", body = "{}", reason = "x" }));

        IsError(r[0]).Should().BeFalse(ResultText(r[0]));
        Json(r[0]).GetProperty("audience").GetInt32().Should().Be(0);
        IsError(r[1]).Should().BeFalse(ResultText(r[1]));
        IsError(r[2]).Should().BeFalse(ResultText(r[2]));
        IsError(r[3]).Should().BeFalse(ResultText(r[3]));
        IsError(r[4]).Should().BeTrue();                                           // Zalo ZNS content cannot be drafted
        var actions = turn.GetProperty("proposedActions").EnumerateArray().ToList();
        actions.Select(a => a.Str("actionType")).Should().BeEquivalentTo(new[] { "CAMPAIGN_DRAFT", "TEMPLATE_DRAFT" });

        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.Campaigns WHERE Name=@name", new { name })).Should().Be(0);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageTemplates WHERE Code=@code", new { code })).Should().Be(0);
        }
        // MARKETING_STAFF has no ai.actions.confirm
        (await ms.PostAsJsonAsync($"/api/v1/ai/actions/{actions[0].Id("id")}/confirm", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        foreach (var a in actions)
            (await admin.PostJson($"/api/v1/ai/actions/{a.Id("id")}/confirm", new { })).Str("status").Should().Be("EXECUTED");
        await using (var c = await _f.OpenAsync())
        {
            var campaign = await c.QuerySingleAsync("SELECT Status, TemplateId, SegmentId, Budget FROM mkt.Campaigns WHERE Name=@name", new { name });
            ((string)campaign.Status).Should().Be("DRAFT");
            ((long)campaign.TemplateId).Should().Be(templateId);
            ((long)campaign.SegmentId).Should().Be(segmentId);
            ((decimal)campaign.Budget).Should().Be(5_000_000m);
            (await c.ExecuteScalarAsync<bool>("SELECT IsActive FROM mkt.MessageTemplates WHERE Code=@code", new { code })).Should().BeFalse();
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.CampaignRecipients r JOIN mkt.Campaigns m ON m.Id=r.CampaignId WHERE m.Name=@name", new { name })).Should().Be(0);
        }
    }

    // ------------------------------------------------------------------ the new tools are only offered with the module permission

    [Fact]
    public async Task New_tools_are_offered_only_to_users_holding_the_module_permission()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        var salesTools = (await sales.GetJson("/api/v1/ai/agents")).EnumerateArray().Single(a => a.Str("agentType") == "SALES")
            .GetProperty("tools").EnumerateArray().Select(t => t.GetString()).ToList();
        salesTools.Should().Contain(new[] { "opportunity_win_forecast", "pipeline_forecast", "product_recommendations", "customers_at_risk", "renewal_pipeline",
            "propose_quotation_draft" });
        // PRESALES uses the SALES agent but has neither renewals.view nor customer_success.view
        var (_, presales) = await _f.LoginAsAsync("PRESALES");
        var presalesTools = (await presales.GetJson("/api/v1/ai/agents")).EnumerateArray().Single(a => a.Str("agentType") == "SALES")
            .GetProperty("tools").EnumerateArray().Select(t => t.GetString()).ToList();
        presalesTools.Should().Contain("opportunity_win_forecast").And.NotContain(new[] { "renewal_pipeline", "customers_at_risk" });

        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");
        var mgmt = (await exec.GetJson("/api/v1/ai/agents")).EnumerateArray().Single(a => a.Str("agentType") == "MANAGEMENT")
            .GetProperty("tools").EnumerateArray().Select(t => t.GetString()).ToList();
        mgmt.Should().Contain(new[] { "pipeline_forecast", "renewal_pipeline", "customers_at_risk", "campaign_performance" });
    }
}
