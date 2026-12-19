using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Automation;

/// <summary>The create_project workflow action: deployment project of a deployment-ready contract, once per contract.</summary>
public class CreateProjectActionTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public CreateProjectActionTests(AutomationApiFactory f) => _f = f;

    private async Task<long> CreateWorkflowAsync(HttpClient c, string trigger, string definition)
    {
        await using (var db = await _f.OpenAsync())
            await db.ExecuteAsync("UPDATE wf.Workflows SET Status='PAUSED' WHERE TriggerEvent=@trigger AND Status='ACTIVE'", new { trigger });
        var res = await c.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = $"CP_{Guid.NewGuid():N}"[..20].ToUpperInvariant(), name = "Tạo dự án khi ký hợp đồng", triggerEvent = trigger, maxRunsPerEntityPerDay = 10,
            definition = JsonDocument.Parse(definition).RootElement
        });
        var body = await res.Content.ReadAsStringAsync();
        if (res.StatusCode != HttpStatusCode.Created) return -1;
        var id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt64();
        (await c.PostAsync($"/api/v1/workflows/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        return id;
    }

    private const string Definition = """{"start":"a1","nodes":[{"id":"a1","type":"create_project","config":{},"next":"end"},{"id":"end","type":"end"}]}""";

    [Fact]
    public async Task Project_is_created_only_for_a_ready_contract_and_only_once()
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        // needs a contract in the context: refused on a lead trigger
        (await CreateWorkflowAsync(admin, "lead.created", Definition)).Should().Be(-1);
        var wf = await CreateWorkflowAsync(admin, "contract.signed", Definition);
        wf.Should().BePositive();

        await using var c = await _f.OpenAsync();
        var customer = await TestData.CustomerAsync(c, "Công ty CP Dệt may Thành Công", null, null);
        var contract = await TestData.ContractAsync(c, customer, null, null);
        await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @contract, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { contract });
        var schedule = await TestData.ScheduleAsync(c, contract, 100000000, DateTime.UtcNow.Date);
        await c.ExecuteAsync("UPDATE sales.PaymentSchedules SET IsDeploymentTrigger=1 WHERE Id=@schedule", new { schedule });

        // signed but the deployment installment is unpaid: skipped with the readiness reason
        var e1 = await TestData.EventAsync(c, "contract.signed", "CONTRACT", contract);
        await _f.DispatchAsync();
        (await c.QuerySingleAsync<string>(@"SELECT TOP 1 l.Message FROM wf.WorkflowExecutionLogs l JOIN wf.WorkflowExecutions e ON e.Id=l.ExecutionId
WHERE e.DomainEventId=@e1 AND e.WorkflowId=@wf AND l.NodeId='a1'", new { e1, wf })).Should().Contain("No project created");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE ContractId=@contract", new { contract })).Should().Be(0);

        // ready: the project is created through ProjectService as the workflow's approver, the contract moves to IN_PROGRESS
        await c.ExecuteAsync("UPDATE sales.PaymentSchedules SET PaidAmount=Amount, Status='PAID' WHERE Id=@schedule", new { schedule });
        var e2 = await TestData.EventAsync(c, "contract.signed", "CONTRACT", contract);
        await _f.DispatchAsync();
        var exec = await c.QuerySingleAsync<(long Id, string Status, string? Error)>("SELECT Id, Status, Error FROM wf.WorkflowExecutions WHERE WorkflowId=@wf AND DomainEventId=@e2",
            new { wf, e2 });
        exec.Status.Should().Be("COMPLETED", exec.Error);
        var project = await c.QuerySingleAsync<(long Id, long CreatedBy)>("SELECT Id, CreatedBy FROM prj.Projects WHERE ContractId=@contract", new { contract });
        project.CreatedBy.Should().Be(adminId);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM sales.Contracts WHERE Id=@contract", new { contract })).Should().Be("IN_PROGRESS");
        (await c.QueryAsync<string>("SELECT ResultType FROM wf.WorkflowActionResults WHERE ExecutionId=@Id", new { exec.Id })).Should().Equal("PROJECT");

        // idempotent per contract
        var e3 = await TestData.EventAsync(c, "contract.signed", "CONTRACT", contract);
        await _f.DispatchAsync();
        (await c.QuerySingleAsync<string>(@"SELECT TOP 1 l.Message FROM wf.WorkflowExecutionLogs l JOIN wf.WorkflowExecutions e ON e.Id=l.ExecutionId
WHERE e.DomainEventId=@e3 AND e.WorkflowId=@wf AND l.NodeId='a1'", new { e3, wf })).Should().Contain("already has deployment project");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE ContractId=@contract", new { contract })).Should().Be(1);
    }
}
