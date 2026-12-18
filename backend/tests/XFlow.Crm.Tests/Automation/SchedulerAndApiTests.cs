using XFlow.Crm.Core.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Infrastructure.Automation;

namespace XFlow.Crm.Tests.Automation;

public class SchedulerTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public SchedulerTests(AutomationApiFactory f) => _f = f;

    private async Task<ScanResult> ScanAsync(DateTime now)
    {
        await using var scope = ActorScope.Create(_f.Services, ActorScope.Scheduler);
        return await scope.ServiceProvider.GetRequiredService<IScheduledScanner>().RunAsync(now);
    }

    [Fact]
    public async Task Maintenance_expiring_is_emitted_once_per_bucket_and_runs_renewal_workflow()
    {
        await using var c = await _f.OpenAsync();
        await TestData.OnlyActiveAsync(c, "CONTRACT_MAINTENANCE_RENEWAL", "PAYMENT_OVERDUE_REMINDER");
        var owner = await _f.CreateUserAsync($"am-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_STAFF" });
        var email = $"it-{Guid.NewGuid():N}@congtyx.vn";
        var customerId = await TestData.CustomerAsync(c, "Công ty Bảo Trì", email, owner);
        var today = VietnamTime.Today(DateTime.UtcNow);
        var contractId = await TestData.ContractAsync(c, customerId, owner, today.AddDays(25));

        int Count(string type) => c.ExecuteScalar<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType=@type AND EntityType='CONTRACT' AND EntityId=@contractId",
            new { type, contractId });

        await ScanAsync(DateTime.UtcNow);
        Count("contract.maintenance_expiring").Should().Be(1);
        await ScanAsync(DateTime.UtcNow.AddHours(1));
        Count("contract.maintenance_expiring").Should().Be(1, "same bucket (30 days) is not emitted twice");
        var payload = await c.ExecuteScalarAsync<string>("SELECT PayloadJson FROM wf.DomainEvents WHERE EventType='contract.maintenance_expiring' AND EntityId=@contractId", new { contractId });
        JsonDocument.Parse(payload!).RootElement.GetProperty("bucket").GetInt32().Should().Be(30);

        await _f.DispatchAsync();
        var mail = _f.Email.Sent.Single(m => m.To == email);
        mail.Subject.Should().Contain("sắp hết hạn");
        mail.HtmlBody.Should().Contain("Công ty Bảo Trì").And.Contain(today.AddDays(25).ToString("dd/MM/yyyy")).And.Contain("còn 25 ngày");
        var task = await c.QuerySingleAsync<(string Title, long AssigneeUserId, string TaskType)>(
            "SELECT Title, AssigneeUserId, TaskType FROM crm.Tasks WHERE EntityType='CONTRACT' AND EntityId=@contractId", new { contractId });
        task.AssigneeUserId.Should().Be(owner);
        task.TaskType.Should().Be("RENEWAL");
        task.Title.Should().Contain("Gia hạn bảo trì HĐ HD");

        // 20 days later → 5 days remaining → bucket 7; 10 days after the end → bucket -7 (expired notice)
        await ScanAsync(DateTime.UtcNow.AddDays(20));
        Count("contract.maintenance_expiring").Should().Be(2);
        await ScanAsync(DateTime.UtcNow.AddDays(35));
        Count("contract.maintenance_expiring").Should().Be(3);
        await _f.DispatchAsync();
        _f.Email.Sent.Count(m => m.To == email).Should().Be(3);
        _f.Email.Sent.Last(m => m.To == email).Subject.Should().Contain("đã hết hạn");
    }

    [Fact]
    public async Task Payment_overdue_creates_collection_task_and_notifies_owner_once_per_bucket()
    {
        await using var c = await _f.OpenAsync();
        await TestData.OnlyActiveAsync(c, "CONTRACT_MAINTENANCE_RENEWAL", "PAYMENT_OVERDUE_REMINDER");
        var owner = await _f.CreateUserAsync($"acc-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_STAFF" });
        var customerId = await TestData.CustomerAsync(c, "Công ty Nợ", null, owner);
        var contractId = await TestData.ContractAsync(c, customerId, owner, null, status: "IN_PROGRESS");
        var scheduleId = await TestData.ScheduleAsync(c, contractId, 30000000m, VietnamTime.Today(DateTime.UtcNow).AddDays(-3));

        await ScanAsync(DateTime.UtcNow);
        await ScanAsync(DateTime.UtcNow);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='payment.overdue' AND EntityId=@scheduleId", new { scheduleId })).Should().Be(1);
        await _f.DispatchAsync();
        var title = await c.ExecuteScalarAsync<string>("SELECT Title FROM crm.Tasks WHERE EntityType='PAYMENT_SCHEDULE' AND EntityId=@scheduleId", new { scheduleId });
        title.Should().Contain("Đợt 1").And.Contain("quá hạn 3 ngày");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@owner", new { owner })).Should().Be(1);

        await ScanAsync(DateTime.UtcNow.AddDays(5)); // 8 days overdue → bucket 7
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='payment.overdue' AND EntityId=@scheduleId", new { scheduleId })).Should().Be(2);
    }

    [Fact]
    public async Task Sent_quotation_past_validity_is_expired_and_overdue_tasks_and_stale_opportunities_are_reported()
    {
        await using var c = await _f.OpenAsync();
        var customerId = await TestData.CustomerAsync(c, "Công ty Báo Giá", null, null);
        var qId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Quotations (CustomerId, Title, Status, IssueDate, ValidUntil) OUTPUT INSERTED.Id
VALUES (@customerId, N'Báo giá HrOnline', 'SENT', '2026-01-01', @vu)", new { customerId, vu = VietnamTime.Today(DateTime.UtcNow).AddDays(-1) });
        var taskId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Tasks (Title, DueAt) OUTPUT INSERTED.Id VALUES (N'Gọi lại', @due)", new { due = DateTime.UtcNow.AddHours(-2) });
        var oppId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Opportunities (Name, CustomerId, LastActivityAt) OUTPUT INSERTED.Id VALUES (N'Cơ hội cũ', @customerId, @la)",
            new { customerId, la = DateTime.UtcNow.AddDays(-8) });

        var r = await ScanAsync(DateTime.UtcNow);
        r.QuotationExpired.Should().BeGreaterThanOrEqualTo(1);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM sales.Quotations WHERE Id=@qId", new { qId })).Should().Be("EXPIRED");
        (await c.ExecuteScalarAsync<string>("SELECT ActorType FROM core.AuditLogs WHERE EntityType='QUOTATION' AND EntityId=@qId", new { qId })).Should().Be("SYSTEM");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='quotation.expired' AND EntityId=@qId", new { qId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='task.overdue' AND EntityId=@taskId", new { taskId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='opportunity.stale' AND EntityId=@oppId", new { oppId })).Should().Be(1);
        await ScanAsync(DateTime.UtcNow);
        (await c.ExecuteScalarAsync<int>(@"SELECT COUNT(*) FROM wf.DomainEvents WHERE (EventType='quotation.expired' AND EntityId=@qId)
  OR (EventType='task.overdue' AND EntityId=@taskId) OR (EventType='opportunity.stale' AND EntityId=@oppId)",
            new { qId, taskId, oppId })).Should().Be(3);
    }
}

public class WorkflowApiTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public WorkflowApiTests(AutomationApiFactory f) => _f = f;

    private static JsonElement Def(string json) => JsonDocument.Parse(json).RootElement;
    private const string ValidDef = """{"start":"t1","nodes":[{"id":"t1","type":"create_task","config":{"title":"Việc {{lead.code}}"},"next":"end"},{"id":"end","type":"end"}]}""";

    [Fact]
    public async Task Invalid_workflows_are_rejected_with_400()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var res = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = "BAD_ONE", name = "Sai", triggerEvent = "lead.created",
            definition = Def("""
              {"start":"x","nodes":[{"id":"a","type":"teleport","next":"b"},
               {"id":"b","type":"update_field","config":{"field":"opportunity.stage","value":"WON"},"next":"m"},
               {"id":"m","type":"send_email","config":{"to":"lead.email","template":"NO_SUCH_TEMPLATE"},"next":"end"},{"id":"end","type":"end"}]}
              """)
        });
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("definition")
            .EnumerateArray().Select(e => e.GetString()!).ToList();
        errors.Should().Contain(e => e.Contains("unknown type 'teleport'"));
        errors.Should().Contain(e => e.Contains("Start node 'x' not found"));
        errors.Should().Contain(e => e.Contains("not allowed"));
        errors.Should().Contain(e => e.Contains("NO_SUCH_TEMPLATE"));

        var noTrigger = await admin.PostAsJsonAsync("/api/v1/workflows", new { code = "bad code", name = "", triggerEvent = "nope", definition = Def(ValidDef) });
        noTrigger.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var e2 = (await noTrigger.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        e2.TryGetProperty("code", out _).Should().BeTrue();
        e2.TryGetProperty("name", out _).Should().BeTrue();
        e2.TryGetProperty("triggerEvent", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Editing_active_workflow_creates_version_and_needs_reapproval_without_approve_permission()
    {
        var role = "AUTOMATION_EDITOR_" + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync("INSERT INTO sec.Roles (Code, Name, DataScope) VALUES (@role, @role, 'ALL')", new { role });
            await c.ExecuteAsync(@"INSERT INTO sec.RolePermissions (RoleId, PermissionId) SELECT r.Id, p.Id FROM sec.Roles r, sec.Permissions p
WHERE r.Code=@role AND p.Code IN ('automation.view','automation.manage')", new { role });
        }
        var (_, editor) = await _f.LoginAsAsync(role);
        var (_, approver) = await _f.LoginAsAsync("EXECUTIVE");
        var code = "VER_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var created = await editor.PostAsJsonAsync("/api/v1/workflows", new { code, name = "Phiên bản", triggerEvent = "lead.assigned", definition = Def(ValidDef) });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var wf = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = wf.GetProperty("id").GetInt64();
        wf.GetProperty("status").GetString().Should().Be("DRAFT");

        (await editor.PostAsync($"/api/v1/workflows/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var activated = await approver.PostAsync($"/api/v1/workflows/{id}/activate", null);
        activated.StatusCode.Should().Be(HttpStatusCode.OK);
        var rowVersion = (await activated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rowVersion").GetString();

        var put = await editor.PutAsJsonAsync($"/api/v1/workflows/{id}", new { name = "Phiên bản 2", triggerEvent = "lead.assigned", definition = Def(ValidDef), rowVersion });
        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        var v2 = await put.Content.ReadFromJsonAsync<JsonElement>();
        v2.GetProperty("versionNo").GetInt32().Should().Be(2);
        v2.GetProperty("status").GetString().Should().Be("DRAFT");

        (await editor.PutAsJsonAsync($"/api/v1/workflows/{id}", new { name = "stale", triggerEvent = "lead.assigned", definition = Def(ValidDef), rowVersion }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        var versions = await editor.GetFromJsonAsync<JsonElement>($"/api/v1/workflows/{id}/versions");
        versions.EnumerateArray().Select(v => v.GetProperty("versionNo").GetInt32()).Should().Equal(2, 1);

        var list = await editor.GetFromJsonAsync<JsonElement>($"/api/v1/workflows?search={code}");
        list.GetProperty("total").GetInt32().Should().Be(1);
        (await editor.DeleteAsync($"/api/v1/workflows/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await editor.GetAsync($"/api/v1/workflows/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var systemId = (await editor.GetFromJsonAsync<JsonElement>("/api/v1/workflows?search=WEBSITE_LEAD_INTAKE")).GetProperty("items")[0].GetProperty("id").GetInt64();
        (await editor.DeleteAsync($"/api/v1/workflows/{systemId}")).StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Fact]
    public async Task Meta_lists_triggers_and_node_schemas()
    {
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        var meta = await staff.GetFromJsonAsync<JsonElement>("/api/v1/automation/meta");
        meta.GetProperty("triggerEvents").EnumerateArray().Select(t => t.GetProperty("code").GetString()).Should().Contain("contract.maintenance_expiring");
        var nodeTypes = meta.GetProperty("nodeTypes").EnumerateArray().ToList();
        nodeTypes.Select(n => n.GetProperty("type").GetString()).Should().Contain(new[] { "condition", "delay", "send_email", "webhook", "ai_generate", "end" });
        nodeTypes.Single(n => n.GetProperty("type").GetString() == "send_email").GetProperty("configSchema").EnumerateArray()
            .Should().Contain(f => f.GetProperty("name").GetString() == "to" && f.GetProperty("required").GetBoolean());
        (await staff.PostAsJsonAsync("/api/v1/workflows", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _f.CreateClient().GetAsync("/api/v1/automation/meta")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
