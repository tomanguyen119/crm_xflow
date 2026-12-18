using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Ai;

namespace XFlow.Crm.Tests.Automation;

/// <summary>Automation factory plus the scripted model client (run_ai_agent).</summary>
public sealed class AutomationXFactory : AutomationApiFactory
{
    public ScriptedAiChatClient Ai { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s => { s.RemoveAll<IAiChatClient>(); s.AddSingleton<IAiChatClient>(Ai); });
    }

    public async Task<ScanResult> ScanAsync(DateTime now)
    {
        await using var scope = ActorScope.Create(Services, ActorScope.Scheduler);
        return await scope.ServiceProvider.GetRequiredService<IScheduledScanner>().RunAsync(now);
    }
}

public class AutomationExtensionsTests : IClassFixture<AutomationXFactory>
{
    private readonly AutomationXFactory _f;
    public AutomationExtensionsTests(AutomationXFactory f) => _f = f;

    private static string Code(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..20].ToUpperInvariant();

    private static async Task<string?> ErrorCode(HttpResponseMessage r)
    {
        var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        return doc.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    /// <param name="isolate">pause every other active workflow on the same trigger so the test only observes its own workflow</param>
    private async Task<long> CreateAsync(HttpClient c, string trigger, string definition, object? triggerConfig = null, bool activate = true, bool isolate = true)
    {
        if (isolate)
        {
            await using var db = await _f.OpenAsync();
            await db.ExecuteAsync("UPDATE wf.Workflows SET Status='PAUSED' WHERE TriggerEvent=@trigger AND Status='ACTIVE'", new { trigger });
        }
        var res = await c.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = Code("WX"), name = "Quy trình mở rộng", triggerEvent = trigger, maxRunsPerEntityPerDay = 5, triggerConfig,
            definition = JsonDocument.Parse(definition).RootElement
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        if (activate) (await c.PostAsync($"/api/v1/workflows/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        return id;
    }

    private static string Single(string type, string config) =>
        $$"""{"start":"a1","nodes":[{"id":"a1","type":"{{type}}","config":{{config}},"next":"end"},{"id":"end","type":"end"}]}""";

    private static Task<long> OpportunityAsync(SqlConnection c, long customerId, long owner, decimal value) =>
        c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Opportunities (Name, CustomerId, Stage, EstimatedValue, OwnerUserId) OUTPUT INSERTED.Id
VALUES (N'Triển khai HrOnline 200 nhân sự', @customerId, 'QUOTING', @value, @owner)", new { customerId, value, owner });

    private static Task<(long Id, string Status, string? Error)> ExecAsync(SqlConnection c, long wfId, long evtId) =>
        c.QuerySingleAsync<(long, string, string?)>("SELECT Id, Status, Error FROM wf.WorkflowExecutions WHERE WorkflowId=@wfId AND DomainEventId=@evtId AND RerunOfExecutionId IS NULL",
            new { wfId, evtId });

    // ------------------------------------------------------------------ save-time validation
    [Fact]
    public async Task New_actions_and_triggers_are_validated_when_saved()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        async Task<string> Rejected(object body)
        {
            var r = await admin.PostAsJsonAsync("/api/v1/workflows", body);
            r.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            return await r.Content.ReadAsStringAsync();
        }
        (await Rejected(new { code = Code("V"), name = "x", triggerEvent = "opportunity.created",
            definition = JsonDocument.Parse(Single("create_quotation", """{"vatPercent":150}""")).RootElement }))
            .Should().Contain("create_quotation requires title").And.Contain("vatPercent must be 0..100");
        (await Rejected(new { code = Code("V"), name = "x", triggerEvent = "lead.created",
            definition = JsonDocument.Parse(Single("create_contract", """{"installments":"50,40"}""")).RootElement }))
            .Should().Contain("installments must be").And.Contain("needs a quotation in the context");
        (await Rejected(new { code = Code("V"), name = "x", triggerEvent = "ticket.created",
            definition = JsonDocument.Parse(Single("create_ticket", """{"title":"t","description":"d"}""")).RootElement }))
            .Should().Contain("cannot run on ticket.created");
        (await Rejected(new { code = Code("V"), name = "x", triggerEvent = "lead.created",
            definition = JsonDocument.Parse(Single("run_ai_agent", """{"agentType":"ROBOT","prompt":"p"}""")).RootElement }))
            .Should().Contain("agentType must be one of");
        (await Rejected(new { code = Code("V"), name = "x", triggerEvent = "lead.created",
            definition = JsonDocument.Parse(Single("create_reminder", """{"title":"t","user":"owner.id"}""")).RootElement }))
            .Should().Contain("requires a delay");
        (await Rejected(new { code = Code("V"), name = "x", triggerEvent = "schedule.fired", triggerConfig = new { frequency = "WEEKLY", time = "25:00" },
            definition = JsonDocument.Parse(Single("notify", """{"title":"t","userId":1}""")).RootElement }))
            .Should().Contain("triggerConfig.time").And.Contain("dayOfWeek");
        (await Rejected(new { code = Code("V"), name = "x", triggerEvent = "customer.inactive", triggerConfig = new { inactiveDays = 0 },
            definition = JsonDocument.Parse(Single("notify", """{"title":"t","userId":1}""")).RootElement }))
            .Should().Contain("inactiveDays");

        // the builder metadata lists the new actions and triggers
        var meta = await admin.GetFromJsonAsync<JsonElement>("/api/v1/automation/meta");
        var nodeTypes = meta.GetProperty("nodeTypes").EnumerateArray().Select(n => n.GetProperty("type").GetString()).ToList();
        nodeTypes.Should().Contain(ExtNodeTypes.All);
        meta.GetProperty("triggerEvents").EnumerateArray().Select(t => t.GetProperty("code").GetString()).Should().Contain(ExtTriggers.All);
    }

    // ------------------------------------------------------------------ create_quotation + re-run
    [Fact]
    public async Task Quotation_draft_runs_as_the_approver_and_failed_execution_can_be_rerun_once()
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "opportunity.created",
            Single("create_quotation", """{"title":"Báo giá {{opportunity.name}}","validDays":15,"vatPercent":8}"""));
        await using var c = await _f.OpenAsync();
        var owner = await _f.CreateUserAsync($"sale-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" });
        var customer = await TestData.CustomerAsync(c, "Công ty Bình Minh", null, owner);
        var opp = await OpportunityAsync(c, customer, owner, 0m); // no product and no value: the action cannot price a line
        var evt = await TestData.EventAsync(c, "opportunity.created", "OPPORTUNITY", opp);
        await _f.DispatchAsync();
        var failed = await ExecAsync(c, wfId, evt);
        failed.Status.Should().Be("FAILED");
        failed.Error.Should().Contain("neither a product");

        // permission: re-run needs automation.manage
        var (_, sales) = await _f.LoginAsAsync("SALES_MANAGER");
        (await sales.PostAsJsonAsync($"/api/v1/workflow-executions/{failed.Id}/rerun", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.PostAsJsonAsync("/api/v1/workflow-executions/rerun", new { executionIds = new[] { failed.Id } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // fix the data and re-run: a new execution linked to the original creates the draft
        await c.ExecuteAsync("UPDATE crm.Opportunities SET EstimatedValue=150000000 WHERE Id=@opp", new { opp });
        var rerun = await admin.PostAsJsonAsync($"/api/v1/workflow-executions/{failed.Id}/rerun", new { reason = "Đã cập nhật giá trị cơ hội" });
        rerun.StatusCode.Should().Be(HttpStatusCode.OK, await rerun.Content.ReadAsStringAsync());
        var detail = await rerun.Content.ReadFromJsonAsync<JsonElement>();
        var newExec = detail.GetProperty("execution");
        newExec.GetProperty("status").GetString().Should().Be("COMPLETED", detail.GetRawText());
        newExec.GetProperty("rerunOfExecutionId").GetInt64().Should().Be(failed.Id);
        newExec.GetProperty("rerunBy").GetInt64().Should().Be(adminId);
        var result = detail.GetProperty("results").EnumerateArray().Single();
        result.GetProperty("resultType").GetString().Should().Be("QUOTATION");
        var qid = result.GetProperty("resultId").GetInt64();

        var q = await c.QuerySingleAsync<(string Status, long OpportunityId, long OwnerUserId, long CreatedBy, decimal TotalAmount, string Title, DateTime ValidUntil)>(
            "SELECT Status, OpportunityId, OwnerUserId, CreatedBy, TotalAmount, Title, CAST(ValidUntil AS DATETIME2) FROM sales.Quotations WHERE Id=@qid", new { qid });
        q.Status.Should().Be("DRAFT");
        q.OpportunityId.Should().Be(opp);
        q.OwnerUserId.Should().Be(owner);
        q.CreatedBy.Should().Be(adminId, "the action runs as the user who activated the workflow");
        q.TotalAmount.Should().Be(162000000m);
        q.Title.Should().Be("Báo giá Triển khai HrOnline 200 nhân sự");
        q.ValidUntil.Should().Be(VietnamTime.Today(DateTime.UtcNow).AddDays(15));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='RERUN' AND EntityType='WORKFLOW_EXECUTION' AND EntityId=@Id AND UserId=@adminId",
            new { failed.Id, adminId })).Should().Be(1);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.WorkflowExecutions WHERE Id=@Id", new { failed.Id })).Should().Be("FAILED");

        // the original was re-run successfully: no second re-run; bulk reports the refusal per execution
        var again = await admin.PostAsJsonAsync($"/api/v1/workflow-executions/{failed.Id}/rerun", new { });
        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(again)).Should().Be("execution_rerun_already_succeeded");
        var bulk = await admin.PostAsJsonAsync("/api/v1/workflow-executions/rerun", new { executionIds = new[] { failed.Id, newExec.GetProperty("id").GetInt64() } });
        bulk.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await bulk.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        items.Should().HaveCount(2).And.OnlyContain(i => i.GetProperty("newExecutionId").ValueKind == JsonValueKind.Null);
        items.Select(i => i.GetProperty("errorCode").GetString()).Should().BeEquivalentTo("execution_rerun_already_succeeded", "execution_rerun_not_failed");

        // an open quotation exists now: the same workflow on a new event skips instead of creating a duplicate
        var evt2 = await TestData.EventAsync(c, "opportunity.created", "OPPORTUNITY", opp);
        await _f.DispatchAsync();
        (await ExecAsync(c, wfId, evt2)).Status.Should().Be("COMPLETED");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Quotations WHERE OpportunityId=@opp", new { opp })).Should().Be(1);

        // execution log filters: origin RERUN / rerunOf / error search
        var reruns = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflow-executions?workflowId={wfId}&origin=RERUN");
        reruns.GetProperty("total").GetInt32().Should().Be(1);
        var byOriginal = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflow-executions?rerunOf={failed.Id}");
        byOriginal.GetProperty("total").GetInt32().Should().Be(1);
        var bySearch = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflow-executions?workflowId={wfId}&search=neither%20a%20product&status=FAILED");
        bySearch.GetProperty("total").GetInt32().Should().Be(1);
        var today = VietnamTime.Today(DateTime.UtcNow);
        var none = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflow-executions?workflowId={wfId}&from={today.AddDays(-10):yyyy-MM-dd}&to={today.AddDays(-5):yyyy-MM-dd}");
        none.GetProperty("total").GetInt32().Should().Be(0);
        (await admin.GetAsync($"/api/v1/workflow-executions?origin=BOGUS")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Actions_fail_when_the_approver_lacks_the_permission()
    {
        // MARKETING_MANAGER may approve workflows but may not create quotations: the action is refused by the quotation module
        var (_, marketing) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var wfId = await CreateAsync(marketing, "opportunity.created", Single("create_quotation", """{"title":"Báo giá"}"""));
        await using var c = await _f.OpenAsync();
        var customer = await TestData.CustomerAsync(c, "Công ty Quyền", null, null);
        var opp = await OpportunityAsync(c, customer, await _f.CreateUserAsync($"o-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_STAFF" }), 1000000m);
        var evt = await TestData.EventAsync(c, "opportunity.created", "OPPORTUNITY", opp);
        await _f.DispatchAsync();
        var exec = await ExecAsync(c, wfId, evt);
        exec.Status.Should().Be("FAILED");
        exec.Error.Should().Contain("does not have permission 'quotations.create'");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Quotations WHERE OpportunityId=@opp", new { opp })).Should().Be(0);
    }

    // ------------------------------------------------------------------ create_contract / create_ticket / create_project_task / reminder
    [Fact]
    public async Task Contract_draft_is_created_only_from_an_accepted_quotation()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await CreateAsync(admin, "opportunity.created", Single("create_quotation", """{"title":"BG {{opportunity.code}}","vatPercent":0}"""));
        var contractWf = await CreateAsync(admin, "quotation.accepted",
            Single("create_contract", """{"installments":"30,70","warrantyMonths":12,"maintenanceMonths":12,"startInDays":7}"""));
        await using var c = await _f.OpenAsync();
        var customer = await TestData.CustomerAsync(c, "Công ty Hợp Đồng", null, null);
        var opp = await OpportunityAsync(c, customer, await _f.CreateUserAsync($"o-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_STAFF" }), 50000000m);
        await TestData.EventAsync(c, "opportunity.created", "OPPORTUNITY", opp);
        await _f.DispatchAsync();
        var qid = await c.ExecuteScalarAsync<long>("SELECT Id FROM sales.Quotations WHERE OpportunityId=@opp", new { opp });

        var e1 = await TestData.EventAsync(c, "quotation.accepted", "QUOTATION", qid); // still DRAFT
        await _f.DispatchAsync();
        (await c.QuerySingleAsync<string>("SELECT TOP 1 Message FROM wf.WorkflowExecutionLogs l JOIN wf.WorkflowExecutions e ON e.Id=l.ExecutionId WHERE e.DomainEventId=@e1 AND e.WorkflowId=@contractWf AND l.NodeId='a1'",
            new { e1, contractWf })).Should().Contain("only created from an ACCEPTED quotation");

        await c.ExecuteAsync("UPDATE sales.Quotations SET Status='ACCEPTED' WHERE Id=@qid", new { qid });
        var e2 = await TestData.EventAsync(c, "quotation.accepted", "QUOTATION", qid, depth: 1);
        await _f.DispatchAsync();
        (await ExecAsync(c, contractWf, e2)).Status.Should().Be("COMPLETED");
        var k = await c.QuerySingleAsync<(long Id, string Status, decimal TotalAmount, int WarrantyMonths)>(
            "SELECT Id, Status, TotalAmount, WarrantyMonths FROM sales.Contracts WHERE QuotationId=@qid", new { qid });
        k.Status.Should().Be("DRAFT");
        k.TotalAmount.Should().Be(50000000m);
        k.WarrantyMonths.Should().Be(12);
        (await c.QueryAsync<decimal>("SELECT SharePercent FROM sales.PaymentSchedules WHERE ContractId=@Id ORDER BY InstallmentNo", new { k.Id })).Should().Equal(30m, 70m);
        // the contract.created event published by the contract module carries the execution's causation depth + 1
        (await c.ExecuteScalarAsync<int>("SELECT CausationDepth FROM wf.DomainEvents WHERE EventType='contract.created' AND EntityId=@Id", new { k.Id })).Should().Be(2);

        // a second accepted event does not create another contract
        var e3 = await TestData.EventAsync(c, "quotation.accepted", "QUOTATION", qid);
        await _f.DispatchAsync();
        (await ExecAsync(c, contractWf, e3)).Status.Should().Be("COMPLETED");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Contracts WHERE QuotationId=@qid", new { qid })).Should().Be(1);
    }

    [Fact]
    public async Task Ticket_project_task_and_reminder_actions_use_the_module_services()
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        await using var c = await _f.OpenAsync();
        var pm = await _f.CreateUserAsync($"pm-{Guid.NewGuid():N}@t.local", roles: new[] { "PROJECT_MANAGER" });
        var customer = await TestData.CustomerAsync(c, "Công ty Dự Án", null, pm);
        var projectId = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.Projects (Name, CustomerId, ProjectManagerId, Status, ProductLine)
OUTPUT INSERTED.Id VALUES (N'Triển khai ERP', @customer, @pm, 'KICKOFF', 'HRONLINE')", new { customer, pm });

        var wfId = await CreateAsync(admin, "project.created", """
            {"start":"t1","nodes":[
             {"id":"t1","type":"create_ticket","config":{"title":"Hỗ trợ khởi động {{project.name}}","description":"Ticket tạo tự động","ticketType":"SUPPORT","priority":"HIGH","project":"project.id"},"next":"p1"},
             {"id":"p1","type":"create_project_task","config":{"title":"Họp khởi động {{project.code}}","assignee":"project.projectManagerId","dueInDays":5,"priority":"HIGH"},"next":"r1"},
             {"id":"r1","type":"create_reminder","config":{"user":"project.projectManagerId","title":"Nhắc kiểm tra {{project.name}}","delayHours":2,"link":"/projects/{{project.id}}"},"next":"end"},
             {"id":"end","type":"end"}]}
            """);
        var evt = await TestData.EventAsync(c, "project.created", "PROJECT", projectId);
        await _f.DispatchAsync();
        var exec = await ExecAsync(c, wfId, evt);
        exec.Status.Should().Be("COMPLETED", exec.Error);

        var ticket = await c.QuerySingleAsync<(long Id, string Title, string Priority, long CreatedBy, long ProjectId)>(
            "SELECT Id, Title, Priority, CreatedBy, ProjectId FROM sup.Tickets WHERE CustomerId=@customer", new { customer });
        ticket.Title.Should().Be("Hỗ trợ khởi động Triển khai ERP");
        ticket.Priority.Should().Be("HIGH");
        ticket.CreatedBy.Should().Be(adminId);
        ticket.ProjectId.Should().Be(projectId);
        (await c.ExecuteScalarAsync<int>("SELECT CausationDepth FROM wf.DomainEvents WHERE EventType='ticket.created' AND EntityId=@Id", new { ticket.Id })).Should().Be(1);

        var task = await c.QuerySingleAsync<(string Title, long AssigneeUserId, DateTime DueDate)>(
            "SELECT Title, AssigneeUserId, CAST(DueDate AS DATETIME2) FROM prj.ProjectTasks WHERE ProjectId=@projectId", new { projectId });
        task.Title.Should().StartWith("Họp khởi động");
        task.AssigneeUserId.Should().Be(pm);
        task.DueDate.Should().Be(VietnamTime.Today(DateTime.UtcNow).AddDays(5));

        var reminder = await c.QuerySingleAsync<(long Id, long UserId, string Status, DateTime DueAt, string Link)>(
            "SELECT Id, UserId, Status, DueAt, Link FROM wf.WorkflowReminders WHERE ExecutionId=@Id", new { exec.Id });
        reminder.UserId.Should().Be(pm);
        reminder.Status.Should().Be("PENDING");
        reminder.DueAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(2), TimeSpan.FromMinutes(2));
        reminder.Link.Should().Be($"/projects/{projectId}");
        (await c.QueryAsync<string>("SELECT ResultType FROM wf.WorkflowActionResults WHERE ExecutionId=@Id ORDER BY Id", new { exec.Id }))
            .Should().Equal("TICKET", "PROJECT_TASK", "REMINDER");

        await using (var scope = _f.AutomationScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<WorkflowReminderDispatcher>();
            (await dispatcher.DispatchDueAsync(DateTime.UtcNow.AddHours(1))).Should().Be(0, "not due yet");
            (await dispatcher.DispatchDueAsync(DateTime.UtcNow.AddHours(3))).Should().BeGreaterThan(0);
            (await dispatcher.DispatchDueAsync(DateTime.UtcNow.AddHours(3))).Should().Be(0, "each reminder is delivered once");
        }
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM wf.WorkflowReminders WHERE Id=@Id", new { reminder.Id })).Should().Be("SENT");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@pm AND Type='AUTOMATION_REMINDER'", new { pm })).Should().Be(1);
    }

    // ------------------------------------------------------------------ run_ai_agent
    [Fact]
    public async Task Ai_agent_result_is_logged_and_the_proposal_waits_for_a_human()
    {
        _f.Ai.Reset();
        _f.Ai.Enqueue(ScriptedAiChatClient.Answer("Nên gọi điện tư vấn gia hạn và gửi tài liệu giới thiệu."));
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        await using var c = await _f.OpenAsync();
        var owner = await _f.CreateUserAsync($"own-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_STAFF" });
        var wfId = await CreateAsync(admin, "customer.created", """
            {"start":"ai","nodes":[
             {"id":"ai","type":"run_ai_agent","config":{"agentType":"SALES","prompt":"Gợi ý bước tiếp theo cho khách {{customer.name}}","outputKey":"advice","proposeTask":true,"taskAssignee":"customer.ownerUserId"},"next":"n1"},
             {"id":"n1","type":"notify","config":{"user":"customer.ownerUserId","title":"AI: {{vars.advice}}"},"next":"end"},
             {"id":"end","type":"end"}]}
            """);
        var customer = await TestData.CustomerAsync(c, "Công ty AI", null, owner);
        var evt = await TestData.EventAsync(c, "customer.created", "CUSTOMER", customer);
        await _f.DispatchAsync();
        var exec = await ExecAsync(c, wfId, evt);
        exec.Status.Should().Be("COMPLETED", exec.Error);
        _f.Ai.Requests.Should().ContainSingle();

        var log = await c.QuerySingleAsync<string>("SELECT Message FROM wf.WorkflowExecutionLogs WHERE ExecutionId=@Id AND NodeId='ai'", new { exec.Id });
        log.Should().Contain("SALES agent").And.Contain("Nên gọi điện tư vấn gia hạn").And.Contain("awaiting confirmation");
        var action = await c.QuerySingleAsync<(string Status, string ActionType, long ProposedBy, string EntityType, long EntityId, long? ToolCallId)>(
            @"SELECT a.Status, a.ActionType, a.ProposedBy, a.EntityType, a.EntityId, a.ToolCallId FROM ai.AgentActions a
JOIN wf.WorkflowActionResults r ON r.ResultType='AI_ACTION' AND r.ResultId=a.Id WHERE r.ExecutionId=@Id", new { exec.Id });
        action.Status.Should().Be("PROPOSED", "important actions are never executed automatically");
        action.ActionType.Should().Be("CREATE_TASK");
        action.ProposedBy.Should().Be(adminId);
        (action.EntityType, action.EntityId).Should().Be(("CUSTOMER", customer));
        action.ToolCallId.Should().BeNull();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE EntityType='CUSTOMER' AND EntityId=@customer", new { customer })).Should().Be(0);
        (await c.ExecuteScalarAsync<string>("SELECT Title FROM core.Notifications WHERE UserId=@owner AND EntityId=@customer", new { owner, customer }))
            .Should().Be("AI: Nên gọi điện tư vấn gia hạn và gửi tài liệu giới thiệu.");

        // provider not configured: the step fails (the execution can be re-run later)
        _f.Ai.Configured = false;
        var customer2 = await TestData.CustomerAsync(c, "Công ty AI 2", null, owner);
        var evt2 = await TestData.EventAsync(c, "customer.created", "CUSTOMER", customer2);
        await _f.DispatchAsync();
        var exec2 = await ExecAsync(c, wfId, evt2);
        exec2.Status.Should().Be("FAILED");
        exec2.Error.Should().Contain("ai_not_configured");
        _f.Ai.Configured = true;
    }

    // ------------------------------------------------------------------ versions & rollback
    [Fact]
    public async Task Versions_are_immutable_and_rollback_publishes_a_copy()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wfId = await CreateAsync(admin, "lead.created", Single("notify", """{"title":"Phiên bản 1","userId":1}"""), activate: false);
        var wf = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}");
        var put = await admin.PutAsJsonAsync($"/api/v1/workflows/{wfId}", new
        {
            name = "Quy trình mở rộng", triggerEvent = "lead.created", rowVersion = wf.GetProperty("rowVersion").GetString(),
            definition = JsonDocument.Parse(Single("notify", """{"title":"Phiên bản 2","userId":1}""")).RootElement
        });
        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        (await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var versions = (await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}/versions")).EnumerateArray().ToList();
        versions.Select(v => v.GetProperty("versionNo").GetInt32()).Should().Equal(2, 1);
        versions[0].GetProperty("publishedAt").ValueKind.Should().Be(JsonValueKind.String);
        versions[0].GetProperty("isCurrent").GetBoolean().Should().BeTrue();
        versions[1].GetProperty("publishedAt").ValueKind.Should().Be(JsonValueKind.Null);

        // rollback needs automation.approve
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        (await staff.PostAsJsonAsync($"/api/v1/workflows/{wfId}/versions/1/rollback", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staff.GetAsync($"/api/v1/workflows/{wfId}/versions/1")).StatusCode.Should().Be(HttpStatusCode.OK);
        var current = await admin.PostAsJsonAsync($"/api/v1/workflows/{wfId}/versions/2/rollback", new { });
        current.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(current)).Should().Be("workflow_rollback_current");

        var rb = await admin.PostAsJsonAsync($"/api/v1/workflows/{wfId}/versions/1/rollback", new { });
        rb.StatusCode.Should().Be(HttpStatusCode.OK, await rb.Content.ReadAsStringAsync());
        var after = await rb.Content.ReadFromJsonAsync<JsonElement>();
        after.GetProperty("versionNo").GetInt32().Should().Be(3);
        after.GetProperty("status").GetString().Should().Be("ACTIVE");
        after.GetProperty("definition").GetRawText().Should().Contain("Phiên bản 1");
        var v3 = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}/versions/3");
        v3.GetProperty("rolledBackFromVersionNo").GetInt32().Should().Be(1);
        v3.GetProperty("publishedAt").ValueKind.Should().Be(JsonValueKind.String);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='ROLLBACK' AND EntityType='WORKFLOW' AND EntityId=@wfId", new { wfId })).Should().Be(1);
        var change = async () => await c.ExecuteAsync("UPDATE wf.WorkflowVersions SET DefinitionJson=N'{}' WHERE WorkflowId=@wfId AND VersionNo=1", new { wfId });
        await change.Should().ThrowAsync<SqlException>().WithMessage("*immutable*");
        var delete = async () => await c.ExecuteAsync("DELETE FROM wf.WorkflowVersions WHERE WorkflowId=@wfId", new { wfId });
        await delete.Should().ThrowAsync<SqlException>().WithMessage("*immutable*");
    }

    // ------------------------------------------------------------------ scheduler triggers
    [Fact]
    public async Task Schedule_trigger_fires_its_own_workflow_once_per_occurrence()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var notifyUser = await _f.CreateUserAsync($"sch-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_MANAGER" });
        var at = VietnamTime.ToLocal(DateTime.UtcNow.AddHours(2));
        var def = Single("notify", $$$"""{"title":"Báo cáo định kỳ {{event.payload.scheduledFor}}","userId":{{{notifyUser}}}}""");
        var wfId = await CreateAsync(admin, "schedule.fired", def, new { frequency = "DAILY", time = at.ToString("HH:mm") });
        var otherId = await CreateAsync(admin, "schedule.fired", def, new { frequency = "MONTHLY", time = "08:00", dayOfMonth = 31 }, isolate: false);
        var detail = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{wfId}");
        detail.GetProperty("triggerConfig").GetProperty("frequency").GetString().Should().Be("DAILY");
        detail.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.String);

        await using var c = await _f.OpenAsync();
        await _f.ScanAsync(DateTime.UtcNow); // before the first occurrence after activation: nothing for this workflow
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='schedule.fired' AND EntityId=@wfId", new { wfId })).Should().Be(0);

        var later = DateTime.UtcNow.AddHours(3);
        (await _f.ScanAsync(later)).ScheduledWorkflows.Should().BeGreaterThan(0);
        await _f.ScanAsync(later.AddMinutes(10));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='schedule.fired' AND EntityId=@wfId", new { wfId })).Should().Be(1);
        await _f.DispatchAsync();
        var exec = await c.QuerySingleAsync<(string Status, string EntityType, long EntityId)>(
            "SELECT Status, EntityType, EntityId FROM wf.WorkflowExecutions WHERE WorkflowId=@wfId", new { wfId });
        exec.Should().Be(("COMPLETED", "SCHEDULE", wfId));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutions WHERE WorkflowId=@otherId AND DomainEventId IN (SELECT Id FROM wf.DomainEvents WHERE EntityId=@wfId AND EventType='schedule.fired')",
            new { otherId, wfId })).Should().Be(0, "a schedule event only starts its own workflow");
        (await c.ExecuteScalarAsync<string>("SELECT TOP 1 Title FROM core.Notifications WHERE UserId=@notifyUser", new { notifyUser }))
            .Should().Be($"Báo cáo định kỳ {at:yyyy-MM-dd HH:mm}");
    }

    [Fact]
    public async Task Customer_inactive_trigger_is_idempotent_per_customer_and_period()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var owner = await _f.CreateUserAsync($"in-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_STAFF" });
        var def = Single("create_task", """{"title":"Chăm sóc lại {{customer.name}} ({{event.payload.daysInactive}} ngày)","assignee":"customer.ownerUserId"}""");
        var wf30 = await CreateAsync(admin, "customer.inactive", def, new { inactiveDays = 30 });
        var wf90 = await CreateAsync(admin, "customer.inactive", def, new { inactiveDays = 90 }, isolate: false);
        await using var c = await _f.OpenAsync();
        var customer = await TestData.CustomerAsync(c, "Công ty Lâu Ngày", null, owner);
        await c.ExecuteAsync("UPDATE crm.Customers SET CreatedAt=DATEADD(DAY, -45, SYSUTCDATETIME()) WHERE Id=@customer", new { customer });
        var active = await TestData.CustomerAsync(c, "Công ty Tương Tác", null, owner);
        await c.ExecuteAsync(@"UPDATE crm.Customers SET CreatedAt=DATEADD(DAY, -45, SYSUTCDATETIME()) WHERE Id=@active;
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, ActivityAt) VALUES ('CUSTOMER', @active, @active, 'CALL', N'Gọi', DATEADD(DAY, -3, SYSUTCDATETIME()))",
            new { active });

        await _f.ScanAsync(DateTime.UtcNow);
        await _f.ScanAsync(DateTime.UtcNow);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='customer.inactive' AND EntityId=@customer", new { customer })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='customer.inactive' AND EntityId=@active", new { active })).Should().Be(0);
        await _f.DispatchAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutions WHERE WorkflowId=@wf30 AND EntityId=@customer AND Status='COMPLETED'", new { wf30, customer })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutions WHERE WorkflowId=@wf90", new { wf90 })).Should().Be(0, "the 90-day workflow ignores the 30-day event");
        (await c.ExecuteScalarAsync<string>("SELECT Title FROM crm.Tasks WHERE EntityType='CUSTOMER' AND EntityId=@customer", new { customer }))
            .Should().Be("Chăm sóc lại Công ty Lâu Ngày (45 ngày)");

        // next period (60 days without interaction) emits again, once
        await _f.ScanAsync(DateTime.UtcNow.AddDays(16));
        await _f.ScanAsync(DateTime.UtcNow.AddDays(17));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='customer.inactive' AND EntityId=@customer", new { customer })).Should().Be(2);
    }
}

public class AutomationExtensionsUnitTests
{
    private static DateTime Vn(int y, int m, int d, int h, int min) => VietnamTime.StartOfDayUtc(new DateTime(y, m, d)).AddHours(h).AddMinutes(min);

    [Fact]
    public void Schedule_occurrences_use_vietnam_time()
    {
        var daily = new TriggerSettings { Frequency = "DAILY", Time = "08:30" };
        ScheduleCalculator.LatestOccurrenceUtc(daily, Vn(2026, 12, 18, 8, 29)).Should().Be(Vn(2026, 12, 17, 8, 30));
        ScheduleCalculator.LatestOccurrenceUtc(daily, Vn(2026, 12, 18, 8, 30)).Should().Be(Vn(2026, 12, 18, 8, 30));
        ScheduleCalculator.NextOccurrenceUtc(daily, Vn(2026, 12, 18, 9, 0)).Should().Be(Vn(2026, 12, 19, 8, 30));
        // 18/12/2026 is a Friday; weekly on Monday (1)
        var weekly = new TriggerSettings { Frequency = "WEEKLY", Time = "07:00", DayOfWeek = 1 };
        ScheduleCalculator.LatestOccurrenceUtc(weekly, Vn(2026, 12, 18, 10, 0)).Should().Be(Vn(2026, 12, 14, 7, 0));
        ScheduleCalculator.NextOccurrenceUtc(weekly, Vn(2026, 12, 18, 10, 0)).Should().Be(Vn(2026, 12, 21, 7, 0));
        // monthly on the 31st is clamped to the last day of shorter months
        var monthly = new TriggerSettings { Frequency = "MONTHLY", Time = "06:00", DayOfMonth = 31 };
        ScheduleCalculator.LatestOccurrenceUtc(monthly, Vn(2027, 3, 1, 0, 0)).Should().Be(Vn(2027, 2, 28, 6, 0));
        ScheduleCalculator.NextOccurrenceUtc(monthly, Vn(2027, 3, 1, 0, 0)).Should().Be(Vn(2027, 3, 31, 6, 0));
        ScheduleCalculator.LatestOccurrenceUtc(new TriggerSettings { Frequency = "HOURLY", Time = "06:00" }, DateTime.UtcNow).Should().BeNull();
    }

    [Fact]
    public void Trigger_settings_validation_and_matching()
    {
        TriggerConfig.Validate(ExtTriggers.CustomerInactive, new TriggerSettings { InactiveDays = 30 }).Should().BeEmpty();
        TriggerConfig.Validate(ExtTriggers.CustomerInactive, null).Should().ContainSingle();
        TriggerConfig.Validate(ExtTriggers.Schedule, new TriggerSettings { Frequency = "MONTHLY", Time = "8:00" }).Should().HaveCount(2);
        TriggerConfig.Validate("lead.created", null).Should().BeEmpty();
        TriggerConfig.Serialize(ExtTriggers.Schedule, new TriggerSettings { Frequency = "daily", Time = "08:00", DayOfMonth = 3, InactiveDays = 4 })
            .Should().Be("""{"frequency":"DAILY","time":"08:00"}""");

        var evt = new XFlow.Crm.Core.Contracts.DomainEventEnvelope(1, ExtTriggers.CustomerInactive, "CUSTOMER", 5, """{"inactiveDays":30}""", null, null, null, 0, DateTime.UtcNow);
        TriggerConfig.Matches(ExtTriggers.CustomerInactive, """{"inactiveDays":30}""", 9, evt).Should().BeTrue();
        TriggerConfig.Matches(ExtTriggers.CustomerInactive, """{"inactiveDays":90}""", 9, evt).Should().BeFalse();
        var sch = evt with { EventType = ExtTriggers.Schedule, EntityType = "SCHEDULE", EntityId = 9 };
        TriggerConfig.Matches(ExtTriggers.Schedule, null, 9, sch).Should().BeTrue();
        TriggerConfig.Matches(ExtTriggers.Schedule, null, 10, sch).Should().BeFalse();
        TriggerConfig.Matches("lead.created", null, 10, evt).Should().BeTrue();
    }

    [Fact]
    public void Installment_split_parsing()
    {
        ExtNodeCatalog.ParseInstallments(null).Should().Equal(100m);
        ExtNodeCatalog.ParseInstallments("30, 40;30").Should().Equal(30m, 40m, 30m);
        ExtNodeCatalog.ParseInstallments("50,40").Should().BeNull();
        ExtNodeCatalog.ParseInstallments("-50,150").Should().BeNull();
        ExtNodeCatalog.ParseInstallments("33.333,33.333,33.334").Should().BeNull();
        ExtNodeCatalog.ParseInstallments(string.Join(",", Enumerable.Repeat("5", 20))).Should().BeNull();
    }
}
