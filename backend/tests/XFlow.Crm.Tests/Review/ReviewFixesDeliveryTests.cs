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

    // ------------------------------------------------------------------ R03 change requests
    private async Task<(long TicketId, long CrId, long CustomerId)> BillableCrAsync(HttpClient support, string name)
    {
        var customer = await CustomerAsync(name);
        var created = await (await support.PostAsJsonAsync("/api/v1/tickets", new
        {
            customerId = customer, ticketType = "FEATURE_REQUEST", title = "Báo cáo mới", description = "Cần báo cáo mới", impact = "MEDIUM"
        })).Content.ReadFromJsonAsync<JsonElement>();
        var ticketId = created.GetProperty("ticket").GetProperty("id").GetInt64();
        var cr = await (await support.PostAsJsonAsync($"/api/v1/tickets/{ticketId}/change-request",
            new { estimatedEffortDays = 3m, estimatedCost = 15000000m, isBillable = true })).Content.ReadFromJsonAsync<JsonElement>();
        return (ticketId, cr.GetProperty("id").GetInt64(), customer);
    }

    private static Task<HttpResponseMessage> PutCr(HttpClient c, long crId, bool isBillable, string status, long? quotationId = null, string? reason = null) =>
        c.PutAsJsonAsync($"/api/v1/change-requests/{crId}", new
        {
            title = "Báo cáo mới", estimatedEffortDays = 3m, estimatedCost = 15000000m, isBillable, status, quotationId, reason
        });

    [Fact]
    public async Task Making_a_billable_change_request_free_needs_a_manager_a_reason_and_an_in_scope_ticket()
    {
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (ticketId, crId, _) = await BillableCrAsync(support, "Công ty CR Miễn Phí");

        (await PutCr(support, crId, false, "ESTIMATED", reason: "Thiện chí")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "support cannot commit free work");
        (await PutCr(manager, crId, false, "ESTIMATED")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a reason is mandatory");
        var noScope = await PutCr(manager, crId, false, "ESTIMATED", reason: "Lỗi thuộc bảo hành");
        noScope.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(noScope)).Should().Be("scope_not_confirmed");

        (await support.PostAsJsonAsync($"/api/v1/tickets/{ticketId}/scope", new { scopeDecision = "IN_SCOPE", scopeNote = "Thuộc phạm vi bảo trì" }))
            .IsSuccessStatusCode.Should().BeTrue();
        (await PutCr(manager, crId, false, "ESTIMATED", reason: "Lỗi thuộc bảo hành")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        // free work still needs an explicit approval before it starts
        (await PutCr(support, crId, false, "IN_PROGRESS")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await PutCr(support, crId, false, "APPROVED")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PutCr(manager, crId, false, "APPROVED")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PutCr(support, crId, true, "APPROVED")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "billing is frozen once approved");
        (await PutCr(support, crId, false, "IN_PROGRESS")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='MADE_FREE' AND EntityType='CHANGE_REQUEST' AND EntityId=@crId", new { crId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='change_request.billing_changed' AND EntityId=@crId", new { crId })).Should().Be(1);
        (await c.QueryAsync<string>("SELECT JSON_VALUE(PayloadJson,'$.to') FROM wf.DomainEvents WHERE EventType='change_request.status_changed' AND EntityId=@crId ORDER BY Id", new { crId }))
            .Should().Equal("APPROVED", "IN_PROGRESS");
        (await c.ExecuteScalarAsync<long?>("SELECT ApprovedBy FROM sup.ChangeRequests WHERE Id=@crId", new { crId })).Should().NotBeNull();
    }

    [Fact]
    public async Task Billable_change_request_needs_an_approved_quotation_before_approval_and_closed_requests_are_frozen()
    {
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, crId, customerId) = await BillableCrAsync(support, "Công ty CR Tính Phí");
        long quotationId;
        await using (var c = await _f.OpenAsync())
            quotationId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Quotations (CustomerId, QuotationType, Title, Status, IssueDate, TotalAmount)
OUTPUT INSERTED.Id VALUES (@customerId, 'CHANGE_REQUEST', N'Báo giá CR', 'DRAFT', CAST(SYSUTCDATETIME() AS DATE), 15000000)", new { customerId });

        (await PutCr(support, crId, true, "QUOTED")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "QUOTED needs the quotation");
        (await PutCr(support, crId, true, "QUOTED", quotationId)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var draftQuote = await PutCr(manager, crId, true, "APPROVED", quotationId);
        draftQuote.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(draftQuote)).Should().Be("quotation_not_approved");

        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sales.Quotations SET Status='ACCEPTED' WHERE Id=@quotationId", new { quotationId });
        (await PutCr(manager, crId, true, "APPROVED", quotationId)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PutCr(support, crId, true, "IN_PROGRESS", quotationId)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PutCr(support, crId, true, "DONE", quotationId)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var closed = await PutCr(support, crId, true, "CANCELLED", quotationId, "Khách hủy");
        closed.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(closed)).Should().Be("change_request_closed");

        var (_, cr2, _) = await BillableCrAsync(support, "Công ty CR Hủy");
        (await PutCr(support, cr2, true, "CANCELLED")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "cancelling needs a reason");
        (await PutCr(support, cr2, true, "CANCELLED", reason: "Khách không tiếp tục")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }
}
