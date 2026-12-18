using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Integration;

namespace XFlow.Crm.Tests.Automation;

/// <summary>Automation factory that can also provision integration applications (signed inbound reply calls).</summary>
public sealed class CampaignNodeFactory : AutomationApiFactory
{
    public async Task<AppCredentials> ProvisionAsync(string code)
    {
        long id;
        await using (var c = await OpenAsync())
            id = await c.ExecuteScalarAsync<long>("SELECT Id FROM intg.IntegrationApplications WHERE Code=@code", new { code });
        var (_, admin) = await LoginAsAsync("ADMIN");
        var res = await admin.PostAsync($"/api/v1/integration/applications/{id}/rotate-key", null);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return new AppCredentials(id, code, body.GetProperty("apiKey").GetString()!, body.GetProperty("hmacSecret").GetString()!);
    }

    public async Task<int> ResumeAsync(DateTime? now = null)
    {
        await using var scope = AutomationScope();
        return await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().ResumeDueAsync(now ?? DateTime.UtcNow.AddSeconds(1));
    }
}

public class CampaignNodeTests : IClassFixture<CampaignNodeFactory>
{
    private readonly CampaignNodeFactory _f;
    public CampaignNodeTests(CampaignNodeFactory f) => _f = f;

    private const string RepliesPath = "/api/integration/v1/message-replies";
    private static string Code(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..20].ToUpperInvariant();
    private static string Email() => $"kh-{Guid.NewGuid():N}@binhminh.vn";

    private static async Task<string?> ErrorCode(HttpResponseMessage r)
    {
        var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        return doc.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private async Task<long> CreateAsync(HttpClient c, string trigger, string definition)
    {
        await using (var db = await _f.OpenAsync())
            await db.ExecuteAsync("UPDATE wf.Workflows SET Status='PAUSED' WHERE TriggerEvent=@trigger AND Status='ACTIVE'", new { trigger });
        var res = await c.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = Code("CN"), name = "Chiến dịch nuôi dưỡng", triggerEvent = trigger, maxRunsPerEntityPerDay = 5,
            definition = JsonDocument.Parse(definition).RootElement
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        (await c.PostAsync($"/api/v1/workflows/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        return id;
    }

    private const string WaitFlow = """
        {"start":"w1","nodes":[
         {"id":"w1","type":"wait_for_reply","config":{"days":3,"channel":"EMAIL"},"next":"yes","else":"no"},
         {"id":"yes","type":"end"},{"id":"no","type":"end"}]}
        """;

    private static int Count(JsonElement stats, string nodeId, string outcome) =>
        stats.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("nodeId").GetString() == nodeId).GetProperty("outcomes").EnumerateArray()
            .Where(o => o.GetProperty("code").GetString() == outcome).Select(o => o.GetProperty("count").GetInt32()).SingleOrDefault();

    private sealed record Exec(long Id, string Status, string? CurrentNodeId, DateTime? ResumeAt, string? Error);

    private static Task<Exec> ExecAsync(SqlConnection c, long wfId, long entityId) =>
        c.QuerySingleAsync<Exec>("SELECT Id, Status, CurrentNodeId, ResumeAt, Error FROM wf.WorkflowExecutions WHERE WorkflowId=@wfId AND EntityId=@entityId",
            new { wfId, entityId });

    private static async Task<List<string>> OutcomesAsync(SqlConnection c, long execId, string nodeId) =>
        (await c.QueryAsync<string>("SELECT Outcome FROM wf.CampaignNodeOutcomes WHERE ExecutionId=@execId AND NodeId=@nodeId ORDER BY Id", new { execId, nodeId })).ToList();

    /// <summary>A lead, its lead.created event dispatched, and the workflow execution started for it.</summary>
    private async Task<(long LeadId, Exec Exec)> StartAsync(SqlConnection c, long wfId, string? email, long? owner = null, string? phone = null)
    {
        var lead = await TestData.LeadAsync(c, email, owner, phone: phone);
        await c.ExecuteAsync("UPDATE crm.Leads SET NormalizedEmail=LOWER(Email) WHERE Id=@lead", new { lead });
        await TestData.EventAsync(c, "lead.created", "LEAD", lead);
        await _f.DispatchAsync();
        return (lead, await ExecAsync(c, wfId, lead));
    }

    // ------------------------------------------------------------------ save validation
    [Fact]
    public async Task Campaign_nodes_are_validated_when_saved_and_listed_in_the_builder_metadata()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var bad = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = Code("V"), name = "x", triggerEvent = "lead.created",
            definition = JsonDocument.Parse("""
                {"start":"w1","nodes":[
                 {"id":"w1","type":"wait_for_reply","config":{"days":0},"next":"b1","else":"b1"},
                 {"id":"b1","type":"branch_field","config":{"field":"lead.score","op":"has","value":"x"},"next":"u1","else":"end"},
                 {"id":"u1","type":"update_opportunity","config":{"stage":"WON"},"next":"end"},
                 {"id":"end","type":"end"}]}
                """).RootElement
        });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bad.Content.ReadAsStringAsync()).Should().Contain("requires days or hours").And.Contain("op for lead.score").And.Contain("open stage");

        var convertOnCustomer = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = Code("V"), name = "x", triggerEvent = "customer.created",
            definition = JsonDocument.Parse("""{"start":"c1","nodes":[{"id":"c1","type":"convert_lead","config":{},"next":"end"},{"id":"end","type":"end"}]}""").RootElement
        });
        convertOnCustomer.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var meta = await admin.GetFromJsonAsync<JsonElement>("/api/v1/automation/meta");
        meta.GetProperty("nodeTypes").EnumerateArray().Select(n => n.GetProperty("type").GetString()).Should().Contain(CampaignNodeTypes.All);
    }

    // ------------------------------------------------------------------ wait_for_reply + inbound reply
    [Fact]
    public async Task Inbound_reply_wakes_the_waiting_flow_and_takes_the_replied_branch()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "lead.created", WaitFlow);
        await using var c = await _f.OpenAsync();
        var email = Email();
        var (lead, exec) = await StartAsync(c, wfId, email);
        exec.Status.Should().Be("WAITING");
        await _f.ResumeAsync(); // immediate re-check after the wait row is committed: no reply yet
        exec = await ExecAsync(c, wfId, lead);
        exec.Status.Should().Be("WAITING");
        exec.CurrentNodeId.Should().Be("w1");
        exec.ResumeAt.Should().BeCloseTo(DateTime.UtcNow.AddDays(3), TimeSpan.FromMinutes(5));
        (await OutcomesAsync(c, exec.Id, "w1")).Should().Equal(CampaignNodeOutcomes.Waiting);

        var app = await _f.ProvisionAsync("xflow");
        var client = _f.CreateClient();
        var messageId = Guid.NewGuid().ToString("N");
        var payload = new { channel = "EMAIL", from = email.ToUpperInvariant(), messageId, subject = "Re: Demo HrOnline", text = "Chúng tôi muốn hẹn lịch demo tuần sau." };
        var res = await client.PostSignedAsync(app, RepliesPath, payload);
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var body = await res.JsonAsync();
        body.GetProperty("leadId").GetInt64().Should().Be(lead);
        body.GetProperty("wokenExecutions").GetInt32().Should().Be(1);
        // idempotent on messageId
        var again = await client.PostSignedAsync(app, RepliesPath, payload);
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await again.JsonAsync()).GetProperty("duplicate").GetBoolean().Should().BeTrue();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageReplies WHERE ExternalMessageId=@messageId", new { messageId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Activities WHERE EntityType='LEAD' AND EntityId=@lead", new { lead })).Should().BeGreaterThan(0);

        await _f.ResumeAsync();
        exec = await ExecAsync(c, wfId, lead);
        exec.Status.Should().Be("COMPLETED");
        (await OutcomesAsync(c, exec.Id, "w1")).Should().Equal(CampaignNodeOutcomes.Waiting, CampaignNodeOutcomes.Replied);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutionLogs WHERE ExecutionId=@Id AND NodeId='yes'", new { exec.Id })).Should().Be(1);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.ReplyWaits WHERE ExecutionId=@Id", new { exec.Id })).Should().Be("REPLIED");

        // invalid input and unsigned calls are refused
        (await client.PostSignedAsync(app, RepliesPath, new { channel = "FAX", from = "", messageId = "x" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync(RepliesPath, payload)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // replies list (campaigns.view) and per-node statistics (automation.view)
        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");
        var list = await marketing.GetFromJsonAsync<JsonElement>($"/api/v1/message-replies?leadId={lead}");
        list.GetProperty("items").EnumerateArray().Should().ContainSingle(i => i.GetProperty("channel").GetString() == "EMAIL");
        var stats = await marketing.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}/node-stats");
        var w1 = stats.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("nodeId").GetString() == "w1");
        Count(stats, "w1", "REPLIED").Should().Be(1);
        w1.GetProperty("waitingNow").GetInt32().Should().Be(0);
        var recipients = await marketing.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}/node-stats/w1/recipients?outcome=REPLIED");
        recipients.GetProperty("items").EnumerateArray().Should().ContainSingle(i => i.GetProperty("recipientId").GetInt64() == lead);
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        (await support.GetAsync($"/api/v1/message-replies?leadId={lead}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.GetAsync("/api/v1/workflows/999999999/node-stats")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Manual_mark_replied_needs_automation_manage_and_only_works_while_waiting()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "lead.created", WaitFlow);
        await using var c = await _f.OpenAsync();
        var (lead, exec) = await StartAsync(c, wfId, Email());
        await _f.ResumeAsync();
        var waitId = await c.ExecuteScalarAsync<long>("SELECT Id FROM wf.ReplyWaits WHERE ExecutionId=@Id", new { exec.Id });

        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");
        (await marketing.PostAsJsonAsync($"/api/v1/reply-waits/{waitId}/mark-replied", new { note = "Khách gọi điện" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync("/api/v1/reply-waits/999999999/mark-replied", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.PostAsJsonAsync($"/api/v1/reply-waits/{waitId}/mark-replied", new { note = new string('x', 501) })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var ok = await admin.PostAsJsonAsync($"/api/v1/reply-waits/{waitId}/mark-replied", new { note = "Khách gọi điện xác nhận" });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='REPLY_MARKED' AND EntityId=@Id", new { exec.Id })).Should().Be(1);

        await _f.ResumeAsync();
        exec = await ExecAsync(c, wfId, lead);
        exec.Status.Should().Be("COMPLETED");
        (await OutcomesAsync(c, exec.Id, "w1")).Last().Should().Be(CampaignNodeOutcomes.Replied);

        var late = await admin.PostAsJsonAsync($"/api/v1/reply-waits/{waitId}/mark-replied", new { });
        late.IsSuccessStatusCode.Should().BeFalse();
        (await ErrorCode(late)).Should().Be("reply_wait_not_waiting");
    }

    [Fact]
    public async Task Without_reply_the_flow_takes_the_no_reply_branch_at_the_deadline_and_cancel_closes_the_wait()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "lead.created", WaitFlow);
        await using var c = await _f.OpenAsync();
        var (lead, exec) = await StartAsync(c, wfId, Email());
        await _f.ResumeAsync();
        // a reply on another channel does not count for an EMAIL wait
        await c.ExecuteAsync(@"INSERT INTO mkt.MessageReplies (Channel, Sender, LeadId, Source, ReceivedAt) VALUES ('SMS', '84901234567', @lead, 'MANUAL', SYSUTCDATETIME())", new { lead });
        await c.ExecuteAsync("UPDATE wf.ReplyWaits SET DeadlineAt=DATEADD(MINUTE,-1,SYSUTCDATETIME()) WHERE ExecutionId=@Id", new { exec.Id });
        await c.ExecuteAsync("UPDATE wf.WorkflowExecutions SET ResumeAt=DATEADD(MINUTE,-1,SYSUTCDATETIME()) WHERE Id=@Id", new { exec.Id });
        await _f.ResumeAsync();
        exec = await ExecAsync(c, wfId, lead);
        exec.Status.Should().Be("COMPLETED");
        (await OutcomesAsync(c, exec.Id, "w1")).Last().Should().Be(CampaignNodeOutcomes.TimedOut);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutionLogs WHERE ExecutionId=@Id AND NodeId='no'", new { exec.Id })).Should().Be(1);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.ReplyWaits WHERE ExecutionId=@Id", new { exec.Id })).Should().Be("TIMED_OUT");

        // cancelling a waiting execution cancels its wait
        var (lead2, exec2) = await StartAsync(c, wfId, Email());
        (await admin.PostAsync($"/api/v1/workflow-executions/{exec2.Id}/cancel", null)).IsSuccessStatusCode.Should().BeTrue();
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.ReplyWaits WHERE ExecutionId=@Id", new { exec2.Id })).Should().Be("CANCELLED");
        lead2.Should().BeGreaterThan(0);
    }

    // ------------------------------------------------------------------ update_opportunity
    [Fact]
    public async Task Update_opportunity_creates_then_moves_forward_as_the_approver_and_fails_without_permission()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "lead.assigned", """
            {"start":"u1","nodes":[{"id":"u1","type":"update_opportunity","config":{"stage":"DEMO","name":"Cơ hội {{lead.fullName}}","estimatedValue":"150000000"},"next":"end"},
             {"id":"end","type":"end"}]}
            """);
        await using var c = await _f.OpenAsync();
        var owner = await _f.CreateUserAsync($"sale-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" });
        var customer = await TestData.CustomerAsync(c, $"Công ty Bình Minh {Guid.NewGuid():N}"[..30], null, owner);
        var lead = await TestData.LeadAsync(c, Email(), owner);
        await c.ExecuteAsync("UPDATE crm.Leads SET CustomerId=@customer WHERE Id=@lead", new { customer, lead });

        var evt = await TestData.EventAsync(c, "lead.assigned", "LEAD", lead);
        await _f.DispatchAsync();
        var exec = await ExecAsync(c, wfId, lead);
        exec.Status.Should().Be("COMPLETED", exec.Error);
        var opp = await c.QuerySingleAsync<(long Id, string Stage, long? LeadId, decimal? EstimatedValue, long? OwnerUserId, string Name)>(
            "SELECT Id, Stage, LeadId, EstimatedValue, OwnerUserId, Name FROM crm.Opportunities WHERE CustomerId=@customer", new { customer });
        opp.Stage.Should().Be("DEMO");
        opp.LeadId.Should().Be(lead);
        opp.EstimatedValue.Should().Be(150_000_000m);
        opp.OwnerUserId.Should().Be(owner);
        opp.Name.Should().StartWith("Cơ hội ");
        (await OutcomesAsync(c, exec.Id, "u1")).Should().Equal(CampaignNodeOutcomes.Created);
        evt.Should().BeGreaterThan(0);

        // a second workflow moves the same deal forward; a stage behind is not applied
        var moveId = await CreateAsync(admin, "lead.assigned", """
            {"start":"u1","nodes":[{"id":"u1","type":"update_opportunity","config":{"stage":"NEGOTIATION"},"next":"u2"},
             {"id":"u2","type":"update_opportunity","config":{"stage":"CONTACTED"},"next":"end"},{"id":"end","type":"end"}]}
            """);
        await c.ExecuteAsync("UPDATE wf.Workflows SET MaxRunsPerEntityPerDay=50 WHERE Id=@moveId", new { moveId });
        await TestData.EventAsync(c, "lead.assigned", "LEAD", lead);
        await _f.DispatchAsync();
        var move = await ExecAsync(c, moveId, lead);
        move.Status.Should().Be("COMPLETED", move.Error);
        (await c.ExecuteScalarAsync<string>("SELECT Stage FROM crm.Opportunities WHERE Id=@Id", new { opp.Id })).Should().Be("NEGOTIATION");
        (await OutcomesAsync(c, move.Id, "u1")).Should().Equal(CampaignNodeOutcomes.Moved);
        (await OutcomesAsync(c, move.Id, "u2")).Should().Equal(CampaignNodeOutcomes.Unchanged);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Opportunities WHERE CustomerId=@customer", new { customer })).Should().Be(1);

        // the approver loses the permission: the step fails with a readable reason
        var marketer = await _f.CreateUserAsync($"mkt-{Guid.NewGuid():N}@test.local", roles: new[] { "MARKETING_STAFF" });
        await c.ExecuteAsync("UPDATE wf.Workflows SET ApprovedBy=@marketer WHERE Id=@moveId", new { marketer, moveId });
        var customer2 = await TestData.CustomerAsync(c, $"Công ty Hoà Phát {Guid.NewGuid():N}"[..30], null, owner);
        var lead2 = await TestData.LeadAsync(c, Email(), owner);
        await c.ExecuteAsync("UPDATE crm.Leads SET CustomerId=@customer2 WHERE Id=@lead2", new { customer2, lead2 });
        await c.ExecuteAsync("UPDATE wf.Workflows SET Status='PAUSED' WHERE Id=@wfId", new { wfId });
        await TestData.EventAsync(c, "lead.assigned", "LEAD", lead2);
        await _f.DispatchAsync();
        var failed = await ExecAsync(c, moveId, lead2);
        failed.Status.Should().Be("FAILED");
        failed.Error.Should().Contain("opportunities.create");

        // a lead without customer is skipped
        var lone = await TestData.LeadAsync(c, Email(), owner);
        await c.ExecuteAsync("UPDATE wf.Workflows SET Status='ACTIVE' WHERE Id=@wfId; UPDATE wf.Workflows SET Status='PAUSED' WHERE Id=@moveId", new { wfId, moveId });
        await TestData.EventAsync(c, "lead.assigned", "LEAD", lone);
        await _f.DispatchAsync();
        var skipped = await ExecAsync(c, wfId, lone);
        (await OutcomesAsync(c, skipped.Id, "u1")).Should().Equal(CampaignNodeOutcomes.NoCustomer);
    }

    // ------------------------------------------------------------------ branch_field + convert_lead
    [Fact]
    public async Task Tagged_leads_are_converted_once_and_others_take_the_else_branch()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "lead.created", """
            {"start":"b1","nodes":[
             {"id":"b1","type":"branch_field","config":{"field":"tag","op":"has","value":"VIP"},"next":"c1","else":"end"},
             {"id":"c1","type":"convert_lead","config":{"createOpportunity":true,"opportunityName":"HrOnline cho {{lead.fullName}}"},"next":"c2"},
             {"id":"c2","type":"convert_lead","config":{},"next":"end"},
             {"id":"end","type":"end"}]}
            """);
        await using var c = await _f.OpenAsync();
        var owner = await _f.CreateUserAsync($"sale-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" });

        var vip = await TestData.LeadAsync(c, Email(), owner, fullName: "Phạm Minh Châu");
        await c.ExecuteAsync("INSERT INTO mkt.EntityTags (EntityType, EntityId, Tag) VALUES ('LEAD', @vip, N'vip')", new { vip });
        await TestData.EventAsync(c, "lead.created", "LEAD", vip);
        var plain = await TestData.LeadAsync(c, Email(), owner);
        await TestData.EventAsync(c, "lead.created", "LEAD", plain);
        await _f.DispatchAsync();

        var e1 = await ExecAsync(c, wfId, vip);
        e1.Status.Should().Be("COMPLETED", e1.Error);
        (await OutcomesAsync(c, e1.Id, "b1")).Should().Equal(CampaignNodeOutcomes.True);
        (await OutcomesAsync(c, e1.Id, "c1")).Should().Equal(CampaignNodeOutcomes.Converted);
        (await OutcomesAsync(c, e1.Id, "c2")).Should().Equal(CampaignNodeOutcomes.AlreadyConverted);
        var converted = await c.QuerySingleAsync<(string Status, long? CustomerId)>("SELECT Status, CustomerId FROM crm.Leads WHERE Id=@vip", new { vip });
        converted.Status.Should().Be("CONVERTED");
        converted.CustomerId.Should().NotBeNull();
        (await c.ExecuteScalarAsync<string>("SELECT Name FROM crm.Opportunities WHERE CustomerId=@CustomerId", new { converted.CustomerId }))
            .Should().Be("HrOnline cho Phạm Minh Châu");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowActionResults WHERE ExecutionId=@Id AND NodeId='c1'", new { e1.Id })).Should().Be(2);

        var e2 = await ExecAsync(c, wfId, plain);
        (await OutcomesAsync(c, e2.Id, "b1")).Should().Equal(CampaignNodeOutcomes.False);
        (await OutcomesAsync(c, e2.Id, "c1")).Should().BeEmpty();
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Leads WHERE Id=@plain", new { plain })).Should().Be("NEW");

        var stats = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}/node-stats");
        Count(stats, "b1", "TRUE").Should().Be(1);
        Count(stats, "b1", "FALSE").Should().Be(1);
    }

    [Fact]
    public async Task Test_runs_change_nothing_and_are_excluded_from_stats_by_default()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "lead.created", """
            {"start":"c1","nodes":[{"id":"c1","type":"convert_lead","config":{},"next":"w1"},
             {"id":"w1","type":"wait_for_reply","config":{"hours":2},"next":"end","else":"end"},{"id":"end","type":"end"}]}
            """);
        await using var c = await _f.OpenAsync();
        var lead = await TestData.LeadAsync(c, Email(), null);
        var res = await admin.PostAsJsonAsync($"/api/v1/workflows/{wfId}/test-run", new { entityType = "LEAD", entityId = lead });
        res.IsSuccessStatusCode.Should().BeTrue(await res.Content.ReadAsStringAsync());
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Leads WHERE Id=@lead", new { lead })).Should().Be("NEW");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.CampaignNodeOutcomes WHERE WorkflowId=@wfId AND IsTestRun=1 AND Outcome='TEST_RUN'", new { wfId })).Should().Be(2);
        var stats = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}/node-stats");
        stats.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("nodeId").GetString() == "c1").GetProperty("outcomes").GetArrayLength().Should().Be(0);
        var withTests = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}/node-stats?includeTestRuns=true");
        Count(withTests, "c1", "TEST_RUN").Should().Be(1);
    }
}
