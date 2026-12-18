using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Sales;

/// <summary>Refunds / reversals of confirmed payments (request → approve | reject), allocation reversal and deployment condition.</summary>
public class PaymentRefundTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    private readonly SalesTestKit _kit;
    public PaymentRefundTests(CrmApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private sealed record Setup(long StaffId, HttpClient Staff, HttpClient Manager, long Accountant1Id, HttpClient Accountant1, HttpClient Accountant2,
        long ContractId, decimal Total, long[] ScheduleIds, decimal[] Amounts);

    private async Task<Setup> SetupAsync(string customer, decimal[]? percents = null, bool[]? triggers = null)
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (a1Id, a1) = await _f.LoginAsAsync("ACCOUNTANT");
        var (_, a2) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync(customer, $"kt{Guid.NewGuid():N}@kh.vn", staffId);
        var (cid, _, total, scheduleIds) = await _kit.SignedContractAsync(staff, manager, customerId, percents, triggers);
        await using var c = await _f.OpenAsync();
        var amounts = (await c.QueryAsync<decimal>("SELECT Amount FROM sales.PaymentSchedules WHERE ContractId=@cid ORDER BY InstallmentNo", new { cid })).ToArray();
        return new Setup(staffId, staff, manager, a1Id, a1, a2, cid, total, scheduleIds, amounts);
    }

    /// <summary>Records a payment (accountant 1) and confirms it (accountant 2). Returns the payment id.</summary>
    private static async Task<long> PaidAsync(Setup s, decimal amount, long? scheduleId = null)
    {
        var p = await PostAsync(s.Accountant1, "/api/v1/payments",
            new { contractId = s.ContractId, paymentScheduleId = scheduleId, amount, paidAt = DateTime.UtcNow, method = "BANK_TRANSFER" }, HttpStatusCode.Created);
        var id = p.GetProperty("id").GetInt64();
        (await PostAsync(s.Accountant2, $"/api/v1/payments/{id}/confirm")).GetProperty("status").GetString().Should().Be("CONFIRMED");
        return id;
    }

    private static object RefundBody(decimal amount, string method = "BANK_TRANSFER") =>
        new { amount, reason = "Khách hàng thanh toán trùng, hoàn lại phần thừa", method, refundedAt = DateTime.UtcNow.AddHours(7).Date, reference = "UNC-0001" };

    private async Task<Dictionary<long, (decimal Paid, string Status)>> SchedulesAsync(long contractId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<(long Id, decimal PaidAmount, string Status)>(
            "SELECT Id, PaidAmount, Status FROM sales.PaymentSchedules WHERE ContractId=@contractId", new { contractId }))
            .ToDictionary(x => x.Id, x => (x.PaidAmount, x.Status));
    }

    private async Task DispatchAllAsync()
    {
        for (var i = 0; i < 20; i++)
        {
            await using var scope = ActorScope.Create(_f.Services, ActorScope.Automation);
            if (await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync() == 0) return;
        }
    }

    [Fact]
    public async Task Partial_then_full_refund_reverses_installments_and_marks_the_payment_refunded()
    {
        var s = await SetupAsync("Công ty Hoàn Tiền Một Phần");
        var paymentId = await PaidAsync(s, s.Total);
        var part = Math.Floor(s.Amounts[2] / 2);

        var r1 = await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(part), HttpStatusCode.Created);
        r1.GetProperty("status").GetString().Should().Be("PENDING_APPROVAL");
        r1.GetProperty("paymentCode").GetString().Should().NotBeNullOrEmpty();
        r1.GetProperty("requestedByName").GetString().Should().NotBeNullOrEmpty();
        var approved = await PostAsync(s.Accountant2, $"/api/v1/payments/refunds/{r1.GetProperty("id").GetInt64()}/approve", new { note = "Đã chuyển khoản" });
        approved.GetProperty("status").GetString().Should().Be("CONFIRMED");
        approved.GetProperty("decidedByName").GetString().Should().NotBeNullOrEmpty();
        approved.GetProperty("decisionNote").GetString().Should().Be("Đã chuyển khoản");

        var payment = await GetAsync(s.Accountant1, $"/api/v1/payments/{paymentId}");
        payment.GetProperty("status").GetString().Should().Be("CONFIRMED");
        payment.GetProperty("refundedAmount").GetDecimal().Should().Be(part);
        payment.GetProperty("refunds").GetArrayLength().Should().Be(1);
        var sch = await SchedulesAsync(s.ContractId);
        sch[s.ScheduleIds[2]].Should().Be((s.Amounts[2] - part, "PARTIAL"), "the latest installment is reversed first");
        sch[s.ScheduleIds[0]].Status.Should().Be("PAID");
        sch[s.ScheduleIds[1]].Status.Should().Be("PAID");

        // the rest of the payment
        var r2 = await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(s.Total - part, "CASH"), HttpStatusCode.Created);
        await PostAsync(s.Accountant2, $"/api/v1/payments/refunds/{r2.GetProperty("id").GetInt64()}/approve", new { });
        payment = await GetAsync(s.Accountant1, $"/api/v1/payments/{paymentId}");
        payment.GetProperty("status").GetString().Should().Be("REFUNDED");
        payment.GetProperty("refundedAmount").GetDecimal().Should().Be(s.Total);
        payment.GetProperty("refunds").GetArrayLength().Should().Be(2);
        (await SchedulesAsync(s.ContractId)).Values.Should().OnlyContain(x => x.Paid == 0 && x.Status == "PENDING");

        (await _kit.EventCountAsync(SalesEvents.PaymentRefunded, "PAYMENT", paymentId)).Should().Be(2);
        using (var last = JsonDocument.Parse((await _kit.LastEventPayloadAsync(SalesEvents.PaymentRefunded, "PAYMENT", paymentId))!))
        {
            last.RootElement.GetProperty("fullyRefunded").GetBoolean().Should().BeTrue();
            last.RootElement.GetProperty("paymentId").GetInt64().Should().Be(paymentId);
            last.RootElement.GetProperty("contractId").GetInt64().Should().Be(s.ContractId);
            last.RootElement.GetProperty("amount").GetDecimal().Should().Be(s.Total - part);
            last.RootElement.GetProperty("refundId").GetInt64().Should().Be(r2.GetProperty("id").GetInt64());
        }

        // list item shape, filters and receivables / dashboard net of refunds
        var list = await GetAsync(s.Accountant1, $"/api/v1/payments/refunds?contractId={s.ContractId}&status=CONFIRMED");
        list.GetProperty("total").GetInt32().Should().Be(2);
        var item = list.GetProperty("items")[0];
        foreach (var field in new[] { "id", "paymentId", "paymentCode", "contractId", "contractCode", "customerName", "amount", "reason", "method", "refundedAt",
                     "reference", "status", "requestedBy", "requestedByName", "requestedAt", "decidedBy", "decidedByName", "decidedAt", "decisionNote", "rowVersion" })
            item.TryGetProperty(field, out _).Should().BeTrue(field);
        (await GetAsync(s.Accountant1, $"/api/v1/payments?contractId={s.ContractId}")).GetProperty("items")[0].GetProperty("refundedAmount").GetDecimal().Should().Be(s.Total);
        var rec = await GetAsync(s.Accountant1, $"/api/v1/receivables?contractId={s.ContractId}");
        rec.GetProperty("totals").GetProperty("paid").GetDecimal().Should().Be(0);
        rec.GetProperty("items").EnumerateArray().Sum(i => i.GetProperty("refundedAmount").GetDecimal()).Should().Be(s.Total);
        var dash = await GetAsync(s.Accountant1, $"/api/v1/dashboard/executive?ownerUserId={s.StaffId}");
        dash.GetProperty("revenue").GetProperty("collectedRevenue").GetDecimal().Should().Be(0);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='PAYMENT_REFUNDED' AND EntityId=@paymentId", new { paymentId })).Should().Be(2);
    }

    [Fact]
    public async Task Over_refund_counting_pending_requests_is_refused_with_422()
    {
        var s = await SetupAsync("Công ty Hoàn Vượt");
        var paymentId = await PaidAsync(s, s.Amounts[0]);
        var res = await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/{paymentId}/refunds", RefundBody(s.Amounts[0] + 1), Json);
        var body = await ReadAsync(res, HttpStatusCode.UnprocessableEntity);
        body.GetProperty("code").GetString().Should().Be("refund_exceeds_payment");

        await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(s.Amounts[0] - 1000), HttpStatusCode.Created);
        (await ReadAsync(await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/{paymentId}/refunds", RefundBody(1001), Json), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("refund_exceeds_payment", "a pending refund already holds most of the payment");
        await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(1000), HttpStatusCode.Created);

        // validation: fractional VND, missing reason, unknown method, future date
        var bad = await ReadAsync(await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/{paymentId}/refunds",
            new { amount = 10.5m, reason = "", method = "CHEQUE", refundedAt = DateTime.UtcNow.AddDays(5) }, Json), HttpStatusCode.BadRequest);
        bad.GetProperty("errors").EnumerateObject().Select(e => e.Name).Should().Contain(new[] { "amount", "reason", "method", "refundedAt" });

        // a payment that is not confirmed cannot be refunded
        var pending = await PostAsync(s.Accountant1, "/api/v1/payments",
            new { contractId = s.ContractId, amount = 1000m, paidAt = DateTime.UtcNow, method = "CASH" }, HttpStatusCode.Created);
        (await ReadAsync(await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/{pending.GetProperty("id").GetInt64()}/refunds", RefundBody(1000), Json),
            HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("payment_not_refundable");
    }

    [Fact]
    public async Task Requester_cannot_approve_and_a_rejected_refund_changes_nothing()
    {
        var s = await SetupAsync("Công ty Tách Bạch Nhiệm Vụ");
        var paymentId = await PaidAsync(s, s.Amounts[0]);
        var r = await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(5_000_000m), HttpStatusCode.Created);
        var refundId = r.GetProperty("id").GetInt64();

        var sod = await ReadAsync(await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/approve", new { }, Json), HttpStatusCode.Forbidden);
        sod.GetProperty("code").GetString().Should().Be("separation_of_duties");
        (await s.Staff.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/approve", new { }, Json)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await s.Accountant2.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/reject", new { note = "" }, Json)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var rejected = await PostAsync(s.Accountant2, $"/api/v1/payments/refunds/{refundId}/reject", new { note = "Không có chứng từ chuyển tiền" });
        rejected.GetProperty("status").GetString().Should().Be("REJECTED");
        rejected.GetProperty("decisionNote").GetString().Should().Be("Không có chứng từ chuyển tiền");
        (await ReadAsync(await s.Accountant2.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/approve", new { }, Json), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("invalid_status_transition");

        var payment = await GetAsync(s.Accountant1, $"/api/v1/payments/{paymentId}");
        payment.GetProperty("refundedAmount").GetDecimal().Should().Be(0);
        payment.GetProperty("status").GetString().Should().Be("CONFIRMED");
        (await SchedulesAsync(s.ContractId))[s.ScheduleIds[0]].Status.Should().Be("PAID");
        (await _kit.EventCountAsync(SalesEvents.PaymentRefundRejected, "PAYMENT", paymentId)).Should().Be(1);
        (await _kit.EventCountAsync(SalesEvents.PaymentRefunded, "PAYMENT", paymentId)).Should().Be(0);
        // the rejected amount is free again
        await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(s.Amounts[0]), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Requester_cannot_reject_but_can_cancel_their_own_request_and_others_cannot_cancel_it()
    {
        var s = await SetupAsync("Công ty Rút Yêu Cầu Hoàn Tiền");
        var paymentId = await PaidAsync(s, s.Amounts[0]);
        var refundId = (await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(s.Amounts[0]), HttpStatusCode.Created))
            .GetProperty("id").GetInt64();

        (await ReadAsync(await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/reject", new { note = "Tự từ chối" }, Json),
            HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("separation_of_duties");
        (await ReadAsync(await s.Accountant2.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/cancel", new { }, Json),
            HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("refund_cancel_not_requester");

        var cancelled = await PostAsync(s.Accountant1, $"/api/v1/payments/refunds/{refundId}/cancel", new { note = "Nhập nhầm số tiền" });
        cancelled.GetProperty("status").GetString().Should().Be("CANCELLED");
        cancelled.GetProperty("decisionNote").GetString().Should().Be("Nhập nhầm số tiền");
        (await ReadAsync(await s.Accountant2.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/approve", new { }, Json), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("invalid_status_transition");
        (await ReadAsync(await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/cancel", new { }, Json), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("invalid_status_transition");

        var payment = await GetAsync(s.Accountant1, $"/api/v1/payments/{paymentId}");
        payment.GetProperty("refundedAmount").GetDecimal().Should().Be(0);
        (await _kit.EventCountAsync(SalesEvents.PaymentRefunded, "PAYMENT", paymentId)).Should().Be(0);
        var list = await GetAsync(s.Accountant1, $"/api/v1/payments/refunds?status=CANCELLED&paymentId={paymentId}");
        list.GetProperty("items").GetArrayLength().Should().Be(1);
        // the cancelled amount is free again
        await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(s.Amounts[0]), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Refund_of_an_imported_payment_without_allocation_rows_still_shows_as_refunded_in_receivables()
    {
        var s = await SetupAsync("Công ty Dữ Liệu Nhập Ngoài");
        var paymentId = await PaidAsync(s, s.Amounts[0]);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("DELETE FROM sales.PaymentAllocations WHERE PaymentId=@paymentId", new { paymentId }); // as if imported without history
        var refundId = (await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(3_000_000m), HttpStatusCode.Created))
            .GetProperty("id").GetInt64();
        await PostAsync(s.Accountant2, $"/api/v1/payments/refunds/{refundId}/approve", new { });

        await using var check = await _f.OpenAsync();
        var row = await check.QuerySingleAsync<(decimal PaidAmount, decimal RefundedAmount)>(
            "SELECT PaidAmount, RefundedAmount FROM sales.vReceivables WHERE PaymentScheduleId=@id", new { id = s.ScheduleIds[0] });
        row.RefundedAmount.Should().Be(3_000_000m);
        row.PaidAmount.Should().Be(s.Amounts[0] - 3_000_000m);
        (await check.QuerySingleAsync<(decimal Amount, decimal RefundedAmount)>(
            "SELECT Amount, RefundedAmount FROM sales.PaymentAllocations WHERE PaymentId=@paymentId", new { paymentId }))
            .Should().Be((3_000_000m, 3_000_000m));
    }

    [Fact]
    public async Task Confirming_your_own_payment_is_refused_with_the_separation_of_duties_code()
    {
        var s = await SetupAsync("Công ty Tự Xác Nhận");
        var p = await PostAsync(s.Accountant1, "/api/v1/payments",
            new { contractId = s.ContractId, amount = 1000m, paidAt = DateTime.UtcNow, method = "CASH" }, HttpStatusCode.Created);
        (await ReadAsync(await s.Accountant1.PostAsJsonAsync($"/api/v1/payments/{p.GetProperty("id").GetInt64()}/confirm", new { }, Json),
            HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("separation_of_duties");
    }

    [Fact]
    public async Task Own_scope_user_cannot_refund_or_see_payments_of_others()
    {
        var s = await SetupAsync("Công ty Phạm Vi Dữ Liệu");
        var paymentId = await PaidAsync(s, s.Amounts[0]);
        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync(@"
IF NOT EXISTS (SELECT 1 FROM sec.Roles WHERE Code='TEST_REFUND_CLERK')
BEGIN
  INSERT INTO sec.Roles (Code, Name, IsSystem, DataScope) VALUES ('TEST_REFUND_CLERK', N'Refund clerk (own)', 0, 'OWN');
  INSERT INTO sec.RolePermissions (RoleId, PermissionId) SELECT r.Id, p.Id FROM sec.Roles r JOIN sec.Permissions p ON p.Code IN ('payments.view','payments.record','payments.confirm')
  WHERE r.Code='TEST_REFUND_CLERK';
END");
        }
        var (_, clerk) = await _f.LoginAsAsync("TEST_REFUND_CLERK");
        (await ReadAsync(await clerk.PostAsJsonAsync($"/api/v1/payments/{paymentId}/refunds", RefundBody(1000), Json), HttpStatusCode.NotFound))
            .GetProperty("code").GetString().Should().Be("not_found");
        var r = await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(1000), HttpStatusCode.Created);
        var refundId = r.GetProperty("id").GetInt64();
        (await clerk.PostAsJsonAsync($"/api/v1/payments/refunds/{refundId}/approve", new { }, Json)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetAsync(clerk, $"/api/v1/payments/refunds?contractId={s.ContractId}")).GetProperty("total").GetInt32().Should().Be(0);
        // the contract owner (OWN scope) sees the refund of their own contract
        (await GetAsync(s.Staff, $"/api/v1/payments/refunds?contractId={s.ContractId}")).GetProperty("total").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Refund_reverses_the_payments_allocation_latest_installment_first()
    {
        var s = await SetupAsync("Công ty Phân Bổ Ngược");
        var first = await PaidAsync(s, s.Amounts[0] / 2);                     // installment 1 half paid by another payment
        var paymentId = await PaidAsync(s, s.Amounts[0] / 2 + s.Amounts[1]);  // rest of 1 + all of 2
        var refund = s.Amounts[1] + 1_000_000m;
        var r = await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(refund), HttpStatusCode.Created);
        await PostAsync(s.Accountant2, $"/api/v1/payments/refunds/{r.GetProperty("id").GetInt64()}/approve", new { });

        var sch = await SchedulesAsync(s.ContractId);
        sch[s.ScheduleIds[1]].Should().Be((0m, "PENDING"));
        sch[s.ScheduleIds[0]].Should().Be((s.Amounts[0] - 1_000_000m, "PARTIAL"));
        sch[s.ScheduleIds[2]].Should().Be((0m, "PENDING"));
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<decimal>("SELECT RefundedAmount FROM sales.PaymentAllocations WHERE PaymentId=@first", new { first })).Should().Be(0,
            "the other payment's allocation is untouched");
        (await c.ExecuteScalarAsync<decimal>("SELECT SUM(RefundedAmount) FROM sales.PaymentAllocations WHERE PaymentId=@paymentId", new { paymentId })).Should().Be(refund);
        // the reopened balance can be paid again
        var again = await PaidAsync(s, s.Amounts[1], s.ScheduleIds[1]);
        (await SchedulesAsync(s.ContractId))[s.ScheduleIds[1]].Status.Should().Be("PAID");
        again.Should().BePositive();
    }

    [Fact]
    public async Task Deployment_condition_is_lost_after_refund_notified_and_restored_without_a_second_project()
    {
        var s = await SetupAsync("Công ty Mất Điều Kiện Triển Khai", new[] { 40m, 60m }, new[] { true, false });
        var pmId = await _f.CreateUserAsync($"pm-{Guid.NewGuid():N}@test.local", roles: new[] { "PROJECT_MANAGER" });
        var paymentId = await PaidAsync(s, s.Amounts[0]);
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", s.ContractId)).Should().Be(1);
        await DispatchAllAsync();
        await using var c = await _f.OpenAsync();
        var projectId = await c.ExecuteScalarAsync<long>("SELECT Id FROM prj.Projects WHERE ContractId=@ContractId AND IsDeleted=0", new { s.ContractId });
        await c.ExecuteAsync("UPDATE prj.Projects SET ProjectManagerId=@pmId WHERE Id=@projectId", new { pmId, projectId });
        var projectStatus = await c.ExecuteScalarAsync<string>("SELECT Status FROM prj.Projects WHERE Id=@projectId", new { projectId });

        var r = await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(2_000_000m), HttpStatusCode.Created);
        await PostAsync(s.Accountant2, $"/api/v1/payments/refunds/{r.GetProperty("id").GetInt64()}/approve", new { });

        var contract = await GetAsync(s.Staff, $"/api/v1/contracts/{s.ContractId}");
        contract.GetProperty("deploymentConditionLostAt").ValueKind.Should().Be(JsonValueKind.String);
        contract.GetProperty("deploymentReadyAt").ValueKind.Should().Be(JsonValueKind.String);
        (await _kit.EventCountAsync(SalesEvents.ContractDeploymentConditionLost, "CONTRACT", s.ContractId)).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@StaffId AND Type='CONTRACT_DEPLOYMENT_CONDITION_LOST'", new { s.StaffId }))
            .Should().Be(1, "the contract owner is told at once");
        await DispatchAllAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@pmId AND Type='PROJECT_DEPLOYMENT_CONDITION_LOST' AND EntityId=@projectId",
            new { pmId, projectId })).Should().Be(1, "the project manager is told by Delivery");
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM prj.Projects WHERE Id=@projectId", new { projectId })).Should().Be(projectStatus, "the project is not stopped");

        // a second refund does not raise the event again
        var r2 = await PostAsync(s.Accountant1, $"/api/v1/payments/{paymentId}/refunds", RefundBody(1_000_000m), HttpStatusCode.Created);
        await PostAsync(s.Accountant2, $"/api/v1/payments/refunds/{r2.GetProperty("id").GetInt64()}/approve", new { });
        (await _kit.EventCountAsync(SalesEvents.ContractDeploymentConditionLost, "CONTRACT", s.ContractId)).Should().Be(1);

        // paid back in full: condition restored, deployment_ready not raised again, still exactly one project
        await PaidAsync(s, 3_000_000m, s.ScheduleIds[0]);
        contract = await GetAsync(s.Staff, $"/api/v1/contracts/{s.ContractId}");
        contract.GetProperty("deploymentConditionLostAt").ValueKind.Should().Be(JsonValueKind.Null);
        (await _kit.EventCountAsync(SalesEvents.ContractDeploymentConditionRestored, "CONTRACT", s.ContractId)).Should().Be(1);
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", s.ContractId)).Should().Be(1);
        await DispatchAllAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE ContractId=@ContractId", new { s.ContractId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@pmId AND Type='PROJECT_DEPLOYMENT_CONDITION_RESTORED'", new { pmId }))
            .Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='CONTRACT' AND EntityId=@ContractId AND Action IN ('CONTRACT_DEPLOYMENT_CONDITION_LOST','CONTRACT_DEPLOYMENT_CONDITION_RESTORED')",
            new { s.ContractId })).Should().Be(2);
    }

    [Fact]
    public async Task Concurrent_requests_and_approvals_never_refund_more_than_the_payment()
    {
        var s = await SetupAsync("Công ty Hoàn Tiền Đồng Thời");
        var paymentId = await PaidAsync(s, s.Total);
        var (_, a3) = await _f.LoginAsAsync("ACCOUNTANT");
        var share = Math.Floor(s.Total * 0.4m);

        // four racing requests of 40%: at most two fit into the payment
        var requests = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            s.Accountant1.PostAsJsonAsync($"/api/v1/payments/{paymentId}/refunds", RefundBody(share), Json)));
        requests.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.UnprocessableEntity);
        var created = new List<long>();
        foreach (var r in requests.Where(r => r.StatusCode == HttpStatusCode.Created))
            created.Add((await ReadAsync(r, HttpStatusCode.Created)).GetProperty("id").GetInt64());
        created.Should().HaveCount(2);

        // the two refunds approved at the same time by two approvers, plus a duplicate approval of the first one
        var approvals = await Task.WhenAll(
            s.Accountant2.PostAsJsonAsync($"/api/v1/payments/refunds/{created[0]}/approve", new { }, Json),
            a3.PostAsJsonAsync($"/api/v1/payments/refunds/{created[1]}/approve", new { }, Json),
            a3.PostAsJsonAsync($"/api/v1/payments/refunds/{created[0]}/approve", new { }, Json));
        approvals.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.UnprocessableEntity);
        approvals.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(2);

        await using var c = await _f.OpenAsync();
        var refunded = await c.ExecuteScalarAsync<decimal>("SELECT RefundedAmount FROM sales.Payments WHERE Id=@paymentId", new { paymentId });
        refunded.Should().Be(share * 2).And.BeLessThanOrEqualTo(s.Total);
        (await c.ExecuteScalarAsync<decimal>("SELECT SUM(Amount) FROM sales.PaymentRefunds WHERE PaymentId=@paymentId AND Status='CONFIRMED'", new { paymentId }))
            .Should().Be(refunded);
        (await c.ExecuteScalarAsync<decimal>("SELECT SUM(PaidAmount) FROM sales.PaymentSchedules WHERE ContractId=@ContractId", new { s.ContractId }))
            .Should().Be(s.Total - refunded);
    }
}
