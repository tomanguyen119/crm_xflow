using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Infrastructure.Automation;

namespace XFlow.Crm.Tests.Automation;

public class WorkflowEngineTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public WorkflowEngineTests(AutomationApiFactory f) => _f = f;

    private async Task<long> OwnerAsync() => await _f.CreateUserAsync($"sale-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" }, fullName: "Lê Sales");

    [Fact]
    public async Task Lead_created_runs_seeded_intake_workflow_exactly_once()
    {
        await using var c = await _f.OpenAsync();
        await TestData.OnlyActiveAsync(c, "WEBSITE_LEAD_INTAKE");
        var owner = await OwnerAsync();
        var email = $"lead-{Guid.NewGuid():N}@khachhang.vn";
        var leadId = await TestData.LeadAsync(c, email, owner);
        var evtId = await TestData.EventAsync(c, "lead.created", "LEAD", leadId);

        (await _f.DispatchAsync()).Should().BeGreaterThan(0);

        var mails = _f.Email.Sent.Where(m => m.To == email).ToList();
        mails.Should().HaveCount(1);
        mails[0].Subject.Should().Be("HrOnline - Đã nhận yêu cầu của anh/chị");
        mails[0].HtmlBody.Should().Contain("Nguyễn Văn An").And.Contain("đăng ký demo").And.Contain("LD");
        var tasks = (await c.QueryAsync<(string Title, long? AssigneeUserId, string Priority, string SourceKey)>(
            "SELECT Title, AssigneeUserId, Priority, SourceKey FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId=@leadId", new { leadId })).ToList();
        tasks.Should().ContainSingle();
        tasks[0].Title.Should().StartWith("Gọi tư vấn lead LD").And.EndWith("Nguyễn Văn An");
        tasks[0].AssigneeUserId.Should().Be(owner);
        tasks[0].Priority.Should().Be("HIGH");
        tasks[0].SourceKey.Should().StartWith("wf:");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@owner AND EntityId=@leadId", new { owner, leadId })).Should().Be(1);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.DomainEvents WHERE Id=@evtId", new { evtId })).Should().Be("PROCESSED");
        var exec = await c.QuerySingleAsync<(long Id, string Status, int StepCount)>(
            "SELECT Id, Status, StepCount FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId", new { evtId });
        exec.Status.Should().Be("COMPLETED");
        exec.StepCount.Should().Be(5);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutionLogs WHERE ExecutionId=@Id", new { exec.Id })).Should().Be(5);

        // the same event delivered again (re-queued) and handled again directly: still one email, one task, one execution
        await c.ExecuteAsync("UPDATE wf.DomainEvents SET Status='PENDING', LockedUntil=NULL WHERE Id=@evtId", new { evtId });
        await c.ExecuteAsync("DELETE FROM wf.DomainEventHandlerRuns WHERE DomainEventId=@evtId", new { evtId });
        await _f.DispatchAsync();
        await using (var scope = _f.AutomationScope())
        {
            var evt = new XFlow.Crm.Core.Contracts.DomainEventEnvelope(evtId, "lead.created", "LEAD", leadId, null, null, null, null, 0, DateTime.UtcNow);
            (await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().StartForEventAsync(evt)).Should().BeEmpty();
        }
        _f.Email.Sent.Count(m => m.To == email).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId=@leadId", new { leadId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId", new { evtId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE Recipient=@email", new { email })).Should().Be(1);
    }

    [Fact]
    public async Task Non_website_lead_skips_email_but_creates_task()
    {
        await using var c = await _f.OpenAsync();
        await TestData.OnlyActiveAsync(c, "WEBSITE_LEAD_INTAKE");
        var owner = await OwnerAsync();
        var email = $"manual-{Guid.NewGuid():N}@khachhang.vn";
        var leadId = await TestData.LeadAsync(c, email, owner, sourceChannel: "MANUAL");
        await TestData.EventAsync(c, "lead.created", "LEAD", leadId);
        await _f.DispatchAsync();
        _f.Email.Sent.Should().NotContain(m => m.To == email);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId=@leadId", new { leadId })).Should().Be(1);
    }

    [Fact]
    public async Task Causation_depth_guard_prevents_execution()
    {
        await using var c = await _f.OpenAsync();
        await TestData.OnlyActiveAsync(c, "WEBSITE_LEAD_INTAKE");
        var email = $"deep-{Guid.NewGuid():N}@khachhang.vn";
        var leadId = await TestData.LeadAsync(c, email, await OwnerAsync());
        var evtId = await TestData.EventAsync(c, "lead.created", "LEAD", leadId, depth: 5);
        await _f.DispatchAsync();
        var exec = await c.QuerySingleAsync<(string Status, string Error)>("SELECT Status, Error FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId", new { evtId });
        exec.Status.Should().Be("CANCELLED");
        exec.Error.Should().Contain("causation depth");
        _f.Email.Sent.Should().NotContain(m => m.To == email);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId=@leadId", new { leadId })).Should().Be(0);
    }

    [Fact]
    public async Task Delay_node_waits_and_resumes_and_actions_publish_caused_events()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var code = "DELAY_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var res = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code, name = "Nuôi dưỡng lead", triggerEvent = "lead.status_changed", maxRunsPerEntityPerDay = 5,
            definition = JsonDocument.Parse("""
              {"start":"d1","nodes":[
               {"id":"d1","type":"delay","config":{"hours":2},"next":"u1"},
               {"id":"u1","type":"update_field","config":{"field":"lead.status","value":"NURTURING"},"next":"t1"},
               {"id":"t1","type":"create_task","config":{"title":"Theo dõi {{lead.code}}","assignee":"lead.ownerUserId","dueInHours":1},"next":"end"},
               {"id":"end","type":"end"}]}
              """).RootElement
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var wfId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        (await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        await using var c = await _f.OpenAsync();
        var leadId = await TestData.LeadAsync(c, $"n-{Guid.NewGuid():N}@kh.vn", await OwnerAsync(), sourceChannel: "MANUAL");
        var evtId = await TestData.EventAsync(c, "lead.status_changed", "LEAD", leadId, depth: 1);
        await _f.DispatchAsync();

        var exec = await c.QuerySingleAsync<(long Id, string Status, DateTime ResumeAt, string CurrentNodeId)>(
            "SELECT Id, Status, ResumeAt, CurrentNodeId FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId AND WorkflowId=@wfId", new { evtId, wfId });
        exec.Status.Should().Be("WAITING");
        exec.CurrentNodeId.Should().Be("u1");
        exec.ResumeAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(2), TimeSpan.FromMinutes(1));

        await using (var scope = _f.AutomationScope())
        {
            var engine = scope.ServiceProvider.GetRequiredService<IWorkflowEngine>();
            (await engine.ResumeDueAsync(DateTime.UtcNow.AddHours(1))).Should().Be(0);
            (await engine.ResumeDueAsync(exec.ResumeAt.AddSeconds(1))).Should().BeGreaterThanOrEqualTo(1);
        }
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.WorkflowExecutions WHERE Id=@Id", new { exec.Id })).Should().Be("COMPLETED");
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Leads WHERE Id=@leadId", new { leadId })).Should().Be("NURTURING");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE SourceKey=@k", new { k = $"wf:{exec.Id}:t1" })).Should().Be(1);
        // the status change raised by automation carries depth+1 and is audited as AUTOMATION
        (await c.ExecuteScalarAsync<int>("SELECT CausationDepth FROM wf.DomainEvents WHERE EventType='lead.status_changed' AND EntityId=@leadId AND Id<>@evtId",
            new { leadId, evtId })).Should().Be(2);
        (await c.ExecuteScalarAsync<string>("SELECT TOP 1 ActorType FROM core.AuditLogs WHERE EntityType='LEAD' AND EntityId=@leadId ORDER BY Id DESC", new { leadId }))
            .Should().Be("AUTOMATION");
    }

    [Fact]
    public async Task Waiting_execution_can_be_cancelled()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var code = "CANCEL_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var res = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code, name = "Chờ rồi tạo việc", triggerEvent = "customer.created",
            definition = JsonDocument.Parse("""
              {"start":"d1","nodes":[{"id":"d1","type":"delay","config":{"days":1},"next":"t1"},
               {"id":"t1","type":"create_task","config":{"title":"Chào mừng {{customer.name}}"},"next":"end"},{"id":"end","type":"end"}]}
              """).RootElement
        });
        var wfId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null);
        await using var c = await _f.OpenAsync();
        var customerId = await TestData.CustomerAsync(c, "Công ty Hủy", null, null);
        var evtId = await TestData.EventAsync(c, "customer.created", "CUSTOMER", customerId);
        await _f.DispatchAsync();
        var execId = await c.ExecuteScalarAsync<long>("SELECT Id FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId AND WorkflowId=@wfId", new { evtId, wfId });

        var cancel = await admin.PostAsync($"/api/v1/workflow-executions/{execId}/cancel", null);
        cancel.StatusCode.Should().Be(HttpStatusCode.OK);
        (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("execution").GetProperty("status").GetString().Should().Be("CANCELLED");
        await using (var scope = _f.AutomationScope())
            await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().ResumeDueAsync(DateTime.UtcNow.AddDays(2));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE SourceKey=@k", new { k = $"wf:{execId}:t1" })).Should().Be(0);
        (await admin.PostAsync($"/api/v1/workflow-executions/{execId}/cancel", null)).StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Fact]
    public async Task Assign_owner_round_robins_among_role_members()
    {
        var role = "RR_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("INSERT INTO sec.Roles (Code, Name, DataScope) VALUES (@role, @role, 'OWN')", new { role });
        var u1 = await _f.CreateUserAsync($"rr1-{Guid.NewGuid():N}@t.local", roles: new[] { role });
        var u2 = await _f.CreateUserAsync($"rr2-{Guid.NewGuid():N}@t.local", roles: new[] { role });
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var res = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = "ASSIGN_" + role, name = "Phân công xoay vòng", triggerEvent = "lead.converted",
            definition = JsonDocument.Parse($$"""{"start":"a1","nodes":[{"id":"a1","type":"assign_owner","config":{"role":"{{role}}"},"next":"end"},{"id":"end","type":"end"}]}""").RootElement
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var wfId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null);

        var owners = new List<long?>();
        for (var i = 0; i < 3; i++)
        {
            var leadId = await TestData.LeadAsync(c, null, null, sourceChannel: "MANUAL");
            await TestData.EventAsync(c, "lead.converted", "LEAD", leadId);
            await _f.DispatchAsync();
            owners.Add(await c.ExecuteScalarAsync<long?>("SELECT OwnerUserId FROM crm.Leads WHERE Id=@leadId", new { leadId }));
        }
        owners.Should().Equal(u1, u2, u1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='lead.assigned' AND CausationDepth=1 AND EntityId IN (SELECT Id FROM crm.Leads WHERE OwnerUserId IN (@u1,@u2))",
            new { u1, u2 })).Should().Be(3);
    }

    [Fact]
    public async Task Test_run_renders_but_sends_nothing_and_creates_no_task()
    {
        await using var c = await _f.OpenAsync();
        var email = $"test-run-{Guid.NewGuid():N}@khachhang.vn";
        var leadId = await TestData.LeadAsync(c, email, await OwnerAsync());
        var wfId = await c.ExecuteScalarAsync<long>("SELECT Id FROM wf.Workflows WHERE Code='WEBSITE_LEAD_INTAKE'");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var res = await admin.PostAsJsonAsync($"/api/v1/workflows/{wfId}/test-run", new { entityType = "LEAD", entityId = leadId });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("execution").GetProperty("status").GetString().Should().Be("COMPLETED");
        body.GetProperty("execution").GetProperty("isTestRun").GetBoolean().Should().BeTrue();
        var msg = body.GetProperty("messages").EnumerateArray().Single();
        msg.GetProperty("status").GetString().Should().Be("BLOCKED");
        msg.GetProperty("blockReason").GetString().Should().Be("TEST_RUN");
        _f.Email.Sent.Should().NotContain(m => m.To == email);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId=@leadId", new { leadId })).Should().Be(0);
        body.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("status").GetString()).Should().Contain("SKIPPED");

        (await admin.PostAsJsonAsync($"/api/v1/workflows/{wfId}/test-run", new { entityType = "LEAD", entityId = 987654321 }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Ai_generate_output_is_available_to_later_nodes()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var res = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = "AI_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "AI tóm tắt", triggerEvent = "opportunity.won",
            definition = JsonDocument.Parse("""
              {"start":"g1","nodes":[{"id":"g1","type":"ai_generate","config":{"prompt":"Tóm tắt {{opportunity.name}}","outputKey":"summary"},"next":"t1"},
               {"id":"t1","type":"create_task","config":{"title":"{{vars.summary}}"},"next":"end"},{"id":"end","type":"end"}]}
              """).RootElement
        });
        var wfId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null);
        await using var c = await _f.OpenAsync();
        var customerId = await TestData.CustomerAsync(c, "Công ty AI", null, null);
        var oppId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Opportunities (Name, CustomerId) OUTPUT INSERTED.Id VALUES (N'HrOnline 500 NV', @customerId)", new { customerId });
        var evtId = await TestData.EventAsync(c, "opportunity.won", "OPPORTUNITY", oppId);
        await _f.DispatchAsync();
        var execId = await c.ExecuteScalarAsync<long>("SELECT Id FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId AND WorkflowId=@wfId", new { evtId, wfId });
        (await c.ExecuteScalarAsync<string>("SELECT Title FROM crm.Tasks WHERE SourceKey=@k", new { k = $"wf:{execId}:t1" })).Should().Be("AI: Tóm tắt HrOnline 500 NV");
    }

    [Fact]
    public async Task Webhook_is_hmac_signed_and_retried_after_server_error()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.PutAsJsonAsync("/api/v1/messaging/providers/webhook", new Dictionary<string, string?> { ["secret"] = "webhook-secret-0123456789" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var res = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = "HOOK_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Đồng bộ ERP", triggerEvent = "contract.signed",
            definition = JsonDocument.Parse("""
              {"start":"w1","nodes":[{"id":"w1","type":"webhook","config":{"url":"https://erp.example.com/hooks/crm","maxAttempts":3},"next":"end"},{"id":"end","type":"end"}]}
              """).RootElement
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var wfId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null);

        await using var c = await _f.OpenAsync();
        var customerId = await TestData.CustomerAsync(c, "Công ty Webhook", null, null);
        var contractId = await TestData.ContractAsync(c, customerId, null, null);
        _f.Webhook.Responses.Enqueue(HttpStatusCode.InternalServerError);
        var evtId = await TestData.EventAsync(c, "contract.signed", "CONTRACT", contractId);
        await _f.DispatchAsync();

        var exec = await c.QuerySingleAsync<(long Id, string Status, DateTime ResumeAt)>(
            "SELECT Id, Status, ResumeAt FROM wf.WorkflowExecutions WHERE DomainEventId=@evtId AND WorkflowId=@wfId", new { evtId, wfId });
        exec.Status.Should().Be("WAITING");
        await using (var scope = _f.AutomationScope())
            await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().ResumeDueAsync(exec.ResumeAt.AddSeconds(1));
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.WorkflowExecutions WHERE Id=@Id", new { exec.Id })).Should().Be("COMPLETED");
        (await c.QueryAsync<string>("SELECT Status FROM wf.WorkflowExecutionLogs WHERE ExecutionId=@Id ORDER BY Id", new { exec.Id }))
            .Should().Equal("RETRY", "OK", "OK");

        var calls = _f.Webhook.Requests.Where(r => r.Request.Headers.GetValues("Idempotency-Key").Single() == $"wf:{exec.Id}:w1").ToList();
        calls.Should().HaveCount(2);
        foreach (var (req, body) in calls)
        {
            var ts = req.Headers.GetValues("X-XFlow-Timestamp").Single();
            var sig = req.Headers.GetValues("X-XFlow-Signature").Single();
            XFlow.Crm.Core.Security.RequestSigning.Verify("webhook-secret-0123456789", ts, "POST", "/hooks/crm", body, sig, DateTimeOffset.UtcNow).Should().BeTrue();
            JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("code").GetString().Should().StartWith("HD");
        }
    }

    [Fact]
    public async Task Dispatcher_retries_failed_handlers_with_backoff_then_marks_failed()
    {
        await using var c = await _f.OpenAsync();
        var evtId = await TestData.EventAsync(c, "website.event_received", "WEBSITE_EVENT", 1, """{"fail":true}""");
        await _f.DispatchAsync();
        var e = await c.QuerySingleAsync<(string Status, int Attempts, DateTime LockedUntil, string LastError)>(
            "SELECT Status, Attempts, LockedUntil, LastError FROM wf.DomainEvents WHERE Id=@evtId", new { evtId });
        e.Status.Should().Be("PENDING");
        e.Attempts.Should().Be(1);
        e.LastError.Should().Contain("flaky handler failed");
        e.LockedUntil.Should().BeAfter(DateTime.UtcNow.AddSeconds(20));
        (await c.QueryAsync<string>("SELECT HandlerName FROM wf.DomainEventHandlerRuns WHERE DomainEventId=@evtId", new { evtId }))
            .Should().Equal("automation.workflows");

        await _f.DispatchAsync();
        (await c.ExecuteScalarAsync<int>("SELECT Attempts FROM wf.DomainEvents WHERE Id=@evtId", new { evtId })).Should().Be(1, "backoff not elapsed");

        await c.ExecuteAsync("UPDATE wf.DomainEvents SET Attempts=4, LockedUntil=DATEADD(SECOND,-1,SYSUTCDATETIME()) WHERE Id=@evtId", new { evtId });
        await _f.DispatchAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.DomainEvents WHERE Id=@evtId", new { evtId })).Should().Be("FAILED");
    }
}
