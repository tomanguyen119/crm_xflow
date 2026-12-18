using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Review;

/// <summary>Deployment readiness on every project-creation path (R01/R02) and the change-request state machine (R03).</summary>
public class ReviewFixesDeliveryTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ReviewFixesDeliveryTests(CrmApiFactory f) => _f = f;

    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    /// <summary>SIGNED contract with a 50% deployment-trigger installment in the given status.</summary>
    private async Task<long> ContractAsync(long customerId, string triggerStatus)
    {
        await using var c = await _f.OpenAsync();
        var cid = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, TotalAmount, StartDate)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', 'SIGNED', SYSUTCDATETIME(), 100000000, CAST(SYSUTCDATETIME() AS DATE))", new { customerId });
        await c.ExecuteAsync(@"INSERT INTO sales.PaymentSchedules (ContractId, InstallmentNo, Name, SharePercent, Amount, PaidAmount, Status, IsDeploymentTrigger)
VALUES (@cid, 1, N'Tạm ứng 50%', 50, 50000000, CASE WHEN @triggerStatus='PAID' THEN 50000000 ELSE 0 END, @triggerStatus, 1),
       (@cid, 2, N'Nghiệm thu 50%', 50, 50000000, 0, 'PENDING', 0)", new { cid, triggerStatus });
        return cid;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;

    [Fact]
    public async Task From_contract_endpoint_answers_422_deployment_not_ready_and_starts_deployment_once_the_trigger_is_paid()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await CustomerAsync("Công ty Sẵn Sàng Triển Khai");
        var unpaid = await ContractAsync(customer, "PARTIAL");
        var res = await admin.PostAsync($"/api/v1/projects/from-contract/{unpaid}", null);
        res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(res)).Should().Be("deployment_not_ready");
        (await admin.PostAsync("/api/v1/projects/from-contract/999999999", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var paid = await ContractAsync(customer, "PAID");
        var ok = await admin.PostAsync($"/api/v1/projects/from-contract/{paid}", null);
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await admin.PostAsync($"/api/v1/projects/from-contract/{paid}", null)).StatusCode.Should().Be(HttpStatusCode.OK, "idempotent");

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE ContractId=@paid", new { paid })).Should().Be(1);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM sales.Contracts WHERE Id=@paid", new { paid })).Should().Be("IN_PROGRESS");
        var evt = await c.QuerySingleAsync<string>("SELECT PayloadJson FROM wf.DomainEvents WHERE EventType='contract.status_changed' AND EntityId=@paid", new { paid });
        var extra = JsonDocument.Parse(evt).RootElement.GetProperty("extra");
        (extra.GetProperty("fromStatus").GetString(), extra.GetProperty("toStatus").GetString()).Should().Be(("SIGNED", "IN_PROGRESS"));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='CONTRACT_IN_PROGRESS' AND EntityType='CONTRACT' AND EntityId=@paid", new { paid }))
            .Should().Be(1);
    }

    [Fact]
    public async Task Manual_project_linked_to_a_contract_needs_the_same_readiness_and_moves_the_contract_to_in_progress()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await CustomerAsync("Công ty Dự Án Tay");
        var unpaid = await ContractAsync(customer, "PENDING");
        var refused = await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Triển khai sớm", customerId = customer, contractId = unpaid });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(refused)).Should().Be("deployment_not_ready");

        var paid = await ContractAsync(customer, "PAID");
        var created = await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Triển khai", customerId = customer, contractId = paid });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        // a project without contract is still allowed (internal / pre-sales work)
        (await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Khảo sát nội bộ", customerId = customer })).StatusCode.Should().Be(HttpStatusCode.Created);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM sales.Contracts WHERE Id=@paid", new { paid })).Should().Be("IN_PROGRESS");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='contract.status_changed' AND EntityId=@paid", new { paid })).Should().Be(1);
    }
}
