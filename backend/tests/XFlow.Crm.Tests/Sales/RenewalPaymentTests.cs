using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Tests.Automation;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Sales;

/// <summary>
/// Migration 1131: renewal term type OTHER and renewal payment tracking (ExtendOn = PAYMENT: accepted / signed → AWAITING_PAYMENT,
/// the term is extended once the renewal contract is fully paid), plus the extendOn setting.
/// </summary>
public class RenewalPaymentTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    private readonly SalesTestKit _kit;
    public RenewalPaymentTests(AutomationApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static DateTime Today => VietnamTime.Today(DateTime.UtcNow);

    private async Task<long> ContractAsync(long owner, string name)
    {
        await using var c = await _f.OpenAsync();
        var customer = await TestData.CustomerAsync(c, name, $"kh-{Guid.NewGuid():N}@congty.vn", owner);
        return await TestData.ContractAsync(c, customer, owner, null);
    }

    private static object OtherTerm(long contractId, string? name, string? cycle, DateTime end) => new
    {
        contractId, termType = "OTHER", name, startDate = end.AddMonths(-12).AddDays(1), endDate = end, renewalPrice = 2_000_000m, vatPercent = 10m,
        billingCycle = cycle
    };

    private async Task AcceptQuotationAsync(HttpClient staff, HttpClient manager, long quotationId)
    {
        await PostAsync(staff, $"/api/v1/quotations/{quotationId}/submit");
        var q = await GetAsync(manager, $"/api/v1/quotations/{quotationId}");
        if (q.GetProperty("status").GetString() == "PENDING_APPROVAL") await PostAsync(manager, $"/api/v1/quotations/{quotationId}/approve", new { note = "OK" });
        await PostAsync(staff, $"/api/v1/quotations/{quotationId}/send");
        await PostAsync(staff, $"/api/v1/quotations/{quotationId}/accept");
    }

    private static async Task PayAsync(HttpClient recorder, HttpClient confirmer, long contractId, long scheduleId, decimal amount)
    {
        var p = await PostAsync(recorder, "/api/v1/payments",
            new { contractId, paymentScheduleId = scheduleId, amount, paidAt = DateTime.UtcNow, method = "BANK_TRANSFER" }, HttpStatusCode.Created);
        (await PostAsync(confirmer, $"/api/v1/payments/{p.GetProperty("id").GetInt64()}/confirm")).GetProperty("status").GetString().Should().Be("CONFIRMED");
    }

    [Fact]
    public async Task Other_service_term_is_renewed_only_once_the_renewal_contract_is_fully_paid()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant1) = await _f.LoginAsAsync("ACCOUNTANT");
        var (_, accountant2) = await _f.LoginAsAsync("ACCOUNTANT");
        var contractId = await ContractAsync(staffId, "Công ty Tên Miền " + Guid.NewGuid().ToString("N")[..6]);
        var end = Today.AddDays(20);

        // OTHER: a free name and a billing cycle are required
        await PostAsync(staff, "/api/v1/service-terms", OtherTerm(contractId, null, "ANNUAL", end), HttpStatusCode.BadRequest);
        await PostAsync(staff, "/api/v1/service-terms", OtherTerm(contractId, "Tên miền congty.vn", null, end), HttpStatusCode.BadRequest);
        var term = await PostAsync(staff, "/api/v1/service-terms", OtherTerm(contractId, "Tên miền congty.vn", "ANNUAL", end), HttpStatusCode.Created);
        term.GetProperty("termType").GetString().Should().Be("OTHER");
        var termId = term.GetProperty("id").GetInt64();

        var rc = await PostAsync(staff, $"/api/v1/service-terms/{termId}/renewal-case");
        var caseId = rc.GetProperty("id").GetInt64();
        rc.GetProperty("caseType").GetString().Should().Be("OTHER");
        rc.GetProperty("extendOn").GetString().Should().Be("PAYMENT", "new cases follow the renewals.extension setting (default PAYMENT)");
        rc.GetProperty("paymentStatus").GetString().Should().Be("NONE");

        var quotationId = (await PostAsync(staff, $"/api/v1/renewals/{caseId}/quotation", new { periods = 1 })).GetProperty("quotationId").GetInt64();
        var q = await GetAsync(staff, $"/api/v1/quotations/{quotationId}");
        q.GetProperty("items")[0].GetProperty("itemType").GetString().Should().Be("OTHER");

        // acceptance does not extend the term: the case waits for the payment
        await AcceptQuotationAsync(staff, manager, quotationId);
        await _f.DispatchAsync();
        var accepted = await GetAsync(staff, $"/api/v1/renewals/{caseId}");
        accepted.GetProperty("status").GetString().Should().Be("AWAITING_PAYMENT");
        accepted.GetProperty("acceptedAt").ValueKind.Should().Be(JsonValueKind.String);
        accepted.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("logType").GetString()).Should().Contain("ACCEPTED");
        (await GetAsync(staff, $"/api/v1/service-terms/{termId}")).GetProperty("endDate").GetDateTime().Should().Be(end);
        (await GetAsync(staff, "/api/v1/renewals?activeOnly=true&caseType=OTHER&pageSize=200")).GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("id").GetInt64()).Should().Contain(caseId, "AWAITING_PAYMENT is still an active case");
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@staffId AND Type='RENEWAL_AWAITING_PAYMENT' AND EntityId=@caseId",
                new { staffId, caseId })).Should().Be(1);
        // only LOST is a manual move from AWAITING_PAYMENT
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/status", new { status = "CONTACTED" }, HttpStatusCode.UnprocessableEntity);

        // the renewal contract (two installments) is signed: linked to the case, still unpaid
        var contract = await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId, startDate = end.AddDays(1),
            installments = new[]
            {
                new { name = "Đợt 1", percent = 50m, dueDate = Today.AddDays(5), isDeploymentTrigger = false },
                new { name = "Đợt 2", percent = 50m, dueDate = Today.AddDays(15), isDeploymentTrigger = false },
            }
        }, HttpStatusCode.Created);
        var renewalContractId = contract.GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/contracts/{renewalContractId}/submit");
        await PostAsync(manager, $"/api/v1/contracts/{renewalContractId}/approve");
        var signed = await PostAsync(manager, $"/api/v1/contracts/{renewalContractId}/sign",
            new { signedAt = DateTime.UtcNow, signedByCustomer = "Nguyễn Văn An", signedByCompany = "Trần Thị Bích" });
        var schedules = signed.GetProperty("paymentSchedules").EnumerateArray()
            .Select(s => (Id: s.GetProperty("id").GetInt64(), Amount: s.GetProperty("amount").GetDecimal())).ToArray();
        await _f.DispatchAsync();
        var awaiting = await GetAsync(staff, $"/api/v1/renewals/{caseId}");
        awaiting.GetProperty("status").GetString().Should().Be("AWAITING_PAYMENT");
        awaiting.GetProperty("renewalContractId").GetInt64().Should().Be(renewalContractId);
        awaiting.GetProperty("paymentStatus").GetString().Should().Be("UNPAID");
        awaiting.GetProperty("installmentCount").GetInt32().Should().Be(2);

        // first installment: progress logged, term unchanged
        await PayAsync(accountant1, accountant2, renewalContractId, schedules[0].Id, schedules[0].Amount);
        await _f.DispatchAsync();
        var partial = await GetAsync(staff, $"/api/v1/renewals/{caseId}");
        partial.GetProperty("status").GetString().Should().Be("AWAITING_PAYMENT");
        partial.GetProperty("paymentStatus").GetString().Should().Be("PARTIAL");
        partial.GetProperty("paidInstallmentCount").GetInt32().Should().Be(1);
        partial.GetProperty("paidAmount").GetDecimal().Should().Be(schedules[0].Amount);
        partial.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("logType").GetString()).Should().Contain("PAYMENT");
        (await GetAsync(staff, $"/api/v1/service-terms/{termId}")).GetProperty("endDate").GetDateTime().Should().Be(end);
        (await _kit.EventCountAsync(RenewalEvents.Succeeded, "CONTRACT", contractId)).Should().Be(0);

        // fully paid: WON, term extended by the billing cycle, renewal.succeeded once
        await PayAsync(accountant1, accountant2, renewalContractId, schedules[1].Id, schedules[1].Amount);
        await _f.DispatchAsync();
        await _f.DispatchAsync();
        var won = await GetAsync(staff, $"/api/v1/renewals/{caseId}");
        won.GetProperty("status").GetString().Should().Be("WON");
        won.GetProperty("paymentStatus").GetString().Should().Be("PAID");
        (await GetAsync(staff, $"/api/v1/service-terms/{termId}")).GetProperty("endDate").GetDateTime().Should().Be(end.AddDays(1).AddMonths(12).AddDays(-1));
        (await _kit.EventCountAsync(RenewalEvents.Succeeded, "CONTRACT", contractId)).Should().Be(1);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='RENEWAL_CASE' AND EntityId=@caseId AND Action='RENEWAL_CASE_ACCEPTED'",
                new { caseId })).Should().Be(1);
    }

    [Fact]
    public async Task Extension_trigger_is_a_setting_for_new_cases_only_and_needs_settings_manage()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, salesManager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await GetAsync(staff, "/api/v1/renewals/settings/extension")).GetProperty("extendOn").GetString().Should().Be("PAYMENT");
        await PutAsync(salesManager, "/api/v1/renewals/settings/extension", new { extendOn = "ACCEPTANCE" }, HttpStatusCode.Forbidden);
        await PutAsync(admin, "/api/v1/renewals/settings/extension", new { extendOn = "SIGNATURE" }, HttpStatusCode.BadRequest);
        var before = await GetAsync(admin, "/api/v1/renewals/settings");

        var contractId = await ContractAsync(staffId, "Công ty Cài Đặt Gia Hạn " + Guid.NewGuid().ToString("N")[..6]);
        var existing = (await PostAsync(staff, "/api/v1/service-terms", OtherTerm(contractId, "Chứng chỉ SSL", "ANNUAL", Today.AddDays(30)), HttpStatusCode.Created))
            .GetProperty("id").GetInt64();
        var existingCase = (await PostAsync(staff, $"/api/v1/service-terms/{existing}/renewal-case")).GetProperty("id").GetInt64();
        try
        {
            // own ETag: a write with an out-of-date If-Match is refused (409)
            var etag = (await admin.GetAsync("/api/v1/renewals/settings/extension")).Headers.ETag;
            etag.Should().NotBeNull();
            // the extension trigger is its own setting: the reminder cycle is untouched
            var saved = await PutAsync(admin, "/api/v1/renewals/settings/extension", new { extendOn = "ACCEPTANCE" });
            saved.GetProperty("extendOn").GetString().Should().Be("ACCEPTANCE");
            using (var stale = new HttpRequestMessage(HttpMethod.Put, "/api/v1/renewals/settings/extension")
                   { Content = JsonContent.Create(new { extendOn = "PAYMENT" }) })
            {
                stale.Headers.IfMatch.Add(etag!);
                (await admin.SendAsync(stale)).StatusCode.Should().Be(HttpStatusCode.Conflict);
            }
            (await GetAsync(admin, "/api/v1/renewals/settings")).GetProperty("daysBefore").EnumerateArray().Select(x => x.GetInt32()).Should()
                .Equal(before.GetProperty("daysBefore").EnumerateArray().Select(x => x.GetInt32()));

            var newer = (await PostAsync(staff, "/api/v1/service-terms", OtherTerm(contractId, "Gói SMS brandname", "MONTHLY", Today.AddDays(30)), HttpStatusCode.Created))
                .GetProperty("id").GetInt64();
            (await PostAsync(staff, $"/api/v1/service-terms/{newer}/renewal-case")).GetProperty("extendOn").GetString().Should().Be("ACCEPTANCE");
            (await GetAsync(staff, $"/api/v1/renewals/{existingCase}")).GetProperty("extendOn").GetString().Should().Be("PAYMENT", "existing cases keep theirs");
            await using var c = await _f.OpenAsync();
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='SETTINGS_UPDATED' AND NewValues LIKE '%renewals.extension%'"))
                .Should().BeGreaterThan(0);
        }
        finally
        {
            await PutAsync(admin, "/api/v1/renewals/settings/extension", new { extendOn = RenewalExtendOn.Payment });
        }
    }
}
