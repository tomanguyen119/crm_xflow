using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Crm;

namespace XFlow.Crm.Tests.Automation;

/// <summary>AI calls made by the ai_generate workflow node count against (and are blocked by) the organisation daily token budget.</summary>
public class AiUsageLedgerTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public AiUsageLedgerTests(AutomationApiFactory f) => _f = f;

    [Fact]
    public async Task Workflow_ai_generate_usage_is_recorded_and_blocked_by_the_org_budget()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var res = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = "AIB_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "AI ngân sách", triggerEvent = "opportunity.won",
            definition = JsonDocument.Parse("""
              {"start":"g1","nodes":[{"id":"g1","type":"ai_generate","config":{"prompt":"Tóm tắt {{opportunity.name}}","outputKey":"summary"},"next":"end"},
               {"id":"end","type":"end"}]}
              """).RootElement
        });
        var wfId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null);
        await admin.PutJson("/api/v1/ai/settings", new { dailyTokenBudgetOrg = 10_000 });

        await using var c = await _f.OpenAsync();
        var customerId = await TestData.CustomerAsync(c, "Công ty Ngân sách AI", null, null);
        async Task<(long ExecId, string Status)> RunAsync()
        {
            var oppId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Opportunities (Name, CustomerId) OUTPUT INSERTED.Id VALUES (N'CRM 200 NV', @customerId)", new { customerId });
            var evtId = await TestData.EventAsync(c, "opportunity.won", "OPPORTUNITY", oppId);
            await _f.DispatchAsync();
            return await c.QuerySingleAsync<(long, string)>("SELECT Id, Status FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId AND WorkflowId=@wfId", new { evtId, wfId });
        }

        // within budget: the call runs and its usage (stub: 1 in + 1 out) is recorded against the execution
        var (exec1, status1) = await RunAsync();
        status1.Should().Be("COMPLETED");
        var row = await c.QuerySingleAsync<(string Source, string Model, int In, int Out, string RefType, long RefId)>(
            "SELECT Source, Model, InputTokens, OutputTokens, RefType, RefId FROM ai.UsageLedger WHERE RefId=@exec1", new { exec1 });
        row.Should().Be(("WORKFLOW", "stub-model", 1, 1, "WORKFLOW_EXECUTION", exec1));
        var usage = await admin.GetJson("/api/v1/ai/usage");
        usage.GetProperty("orgUsed").GetInt64().Should().Be(2);
        usage.GetProperty("orgLimit").GetInt64().Should().Be(10_000);
        usage.GetProperty("usedToday").GetInt64().Should().Be(0); // the per-user figure counts the user's own agent conversations only

        // org budget used up (other usage today) → the node fails without calling the model, nothing more is recorded
        await c.ExecuteAsync("INSERT INTO ai.UsageLedger (Source, Model, InputTokens, OutputTokens, CreatedAt) VALUES ('PROVIDER_TEST', 'm', 9000, 1000, SYSUTCDATETIME())");
        (await admin.GetJson("/api/v1/ai/usage")).GetProperty("orgRemaining").GetInt64().Should().Be(0);
        var (exec2, status2) = await RunAsync();
        status2.Should().Be("FAILED");
        (await c.ExecuteScalarAsync<string>("SELECT Message FROM wf.WorkflowExecutionLogs WHERE ExecutionId=@exec2 AND NodeId='g1'", new { exec2 }))
            .Should().Contain("organisation's daily AI token budget");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ai.UsageLedger WHERE RefId=@exec2", new { exec2 })).Should().Be(0);

        // 0 = no organisation cap
        await admin.PutJson("/api/v1/ai/settings", new { dailyTokenBudgetOrg = 0 });
        (await RunAsync()).Status.Should().Be("COMPLETED");
    }
}
