using System.Net;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Automation;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Sales;

public class RenewalRulesTests
{
    [Theory]
    [InlineData(95, null)]
    [InlineData(90, 90)]
    [InlineData(45, 60)]
    [InlineData(7, 7)]
    [InlineData(0, 0)]
    [InlineData(-3, 0)]
    [InlineData(-10, -7)]
    [InlineData(-31, null)]
    public void Default_policy_matches_the_former_fixed_reminder_list(int daysRemaining, int? bucket)
    {
        RenewalReminderPolicy.Default.Bucket(daysRemaining).Should().Be(bucket);
        RenewalReminderPolicy.Default.Bucket(daysRemaining).Should().Be(XFlow.Crm.Core.Automation.ReminderBuckets.ExpiryBucket(daysRemaining));
    }

    [Fact]
    public void Custom_policy_is_normalised_and_drives_window_buckets_and_lookback()
    {
        var p = RenewalReminderPolicy.Normalize(new[] { 14, 120, 45 }, new[] { 60, 15 });
        p.DaysBefore.Should().Equal(120, 45, 14);
        p.DaysAfter.Should().Equal(15, 60);
        p.WindowDays.Should().Be(120);
        p.LookbackDays.Should().Be(60);
        p.Bucket(121).Should().BeNull();
        p.Bucket(100).Should().Be(120);
        p.Bucket(3).Should().Be(14);
        p.Bucket(-20).Should().Be(-15);
        p.Bucket(-59).Should().Be(-15, "-59 has reached -15 but not -60");
        p.Bucket(-60).Should().Be(-60);
        p.Bucket(-61).Should().BeNull();
    }

    [Theory]
    [InlineData(new int[0], new int[0], "daysBefore")]
    [InlineData(new[] { 30, 30 }, new int[0], "daysBefore")]
    [InlineData(new[] { 400 }, new int[0], "daysBefore")]
    [InlineData(new[] { -1 }, new int[0], "daysBefore")]
    [InlineData(new[] { 30 }, new[] { 0 }, "daysAfter")]
    [InlineData(new[] { 30 }, new[] { 7, 7 }, "daysAfter")]
    public void Invalid_policies_are_rejected(int[] before, int[] after, string field)
    {
        var act = () => RenewalReminderPolicy.Normalize(before, after);
        act.Should().Throw<ValidationException>().Which.Errors.Should().ContainKey(field);
    }

    [Fact]
    public void Extension_continues_the_day_after_the_current_end()
    {
        RenewalDates.Extend(new DateTime(2026, 12, 31), 12).Should().Be(new DateTime(2027, 12, 31));
        RenewalDates.Extend(new DateTime(2026, 1, 31), 1).Should().Be(new DateTime(2026, 2, 28));
        RenewalDates.Extend(new DateTime(2026, 6, 30), 3).Should().Be(new DateTime(2026, 9, 30));
    }

    [Fact]
    public void Workflow_allows_only_the_pipeline_moves()
    {
        RenewalWorkflow.CanTransition("OPEN", "CONTACTED").Should().BeTrue();
        RenewalWorkflow.CanTransition("QUOTED", "LOST").Should().BeTrue();
        RenewalWorkflow.CanTransition("LOST", "OPEN").Should().BeTrue();
        RenewalWorkflow.CanTransition("OPEN", "WON").Should().BeFalse("WON only comes from an accepted quotation / signed renewal contract");
        RenewalWorkflow.CanTransition("WON", "OPEN").Should().BeFalse();
        BillingCycles.Months("QUARTERLY").Should().Be(3);
        ServiceTermTypes.ItemType("HOSTING").Should().Be("HOSTING");
    }
}

public class RenewalApiTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    private readonly SalesTestKit _kit;
    public RenewalApiTests(AutomationApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static DateTime Today => VietnamTime.Today(DateTime.UtcNow);

    private async Task ScanAsync(DateTime now)
    {
        await using var scope = ActorScope.Create(_f.Services, ActorScope.Scheduler);
        await scope.ServiceProvider.GetRequiredService<IScheduledScanner>().RunAsync(now);
    }

    private static object Term(long contractId, string type, DateTime start, DateTime end, decimal? price, string? cycle = "ANNUAL", string name = "Hosting máy chủ xFlow") =>
        new { contractId, termType = type, name, startDate = start, endDate = end, renewalPrice = price, vatPercent = 10m, billingCycle = cycle };

    private async Task<(long Customer, long Contract)> ContractAsync(long owner, string name, DateTime? maintenanceEnd = null)
    {
        await using var c = await _f.OpenAsync();
        var customer = await TestData.CustomerAsync(c, name, $"kh-{Guid.NewGuid():N}@congty.vn", owner);
        var contract = await TestData.ContractAsync(c, customer, owner, maintenanceEnd);
        return (customer, contract);
    }

    private async Task<JsonElement> CaseOfTermAsync(HttpClient client, long termId)
    {
        var terms = await GetAsync(client, $"/api/v1/service-terms/{termId}");
        terms.GetProperty("caseId").ValueKind.Should().Be(JsonValueKind.Number, "the scheduler opened a renewal case");
        return await GetAsync(client, $"/api/v1/renewals/{terms.GetProperty("caseId").GetInt64()}");
    }

    /// <summary>New cases extend on PAYMENT by default (migration 1131); these tests cover the ACCEPTANCE mode (see RenewalPaymentTests).</summary>
    private async Task ExtendOnAcceptanceAsync(long caseId)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE sales.RenewalCases SET ExtendOn='ACCEPTANCE' WHERE Id=@caseId", new { caseId });
    }

    private async Task AcceptQuotationAsync(HttpClient staff, HttpClient manager, long quotationId)
    {
        await PostAsync(staff, $"/api/v1/quotations/{quotationId}/submit");
        var q = await GetAsync(manager, $"/api/v1/quotations/{quotationId}");
        if (q.GetProperty("status").GetString() == "PENDING_APPROVAL") await PostAsync(manager, $"/api/v1/quotations/{quotationId}/approve", new { note = "OK" });
        await PostAsync(staff, $"/api/v1/quotations/{quotationId}/send");
        await PostAsync(staff, $"/api/v1/quotations/{quotationId}/accept");
    }

    [Fact]
    public async Task Hosting_term_runs_the_whole_pipeline_quotation_accept_extends_term_and_publishes_renewal_succeeded()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, contractId) = await ContractAsync(staffId, "Công ty Hosting Gia Hạn");

        // sales adds the hosting term (accountant / sales permission renewals.terms.manage)
        var end = Today.AddDays(20);
        var term = await PostAsync(staff, "/api/v1/service-terms", Term(contractId, "HOSTING", Today.AddMonths(-12).AddDays(21), end, 12_000_000m), HttpStatusCode.Created);
        var termId = term.GetProperty("id").GetInt64();
        term.GetProperty("daysRemaining").GetInt32().Should().Be(20);

        await ScanAsync(DateTime.UtcNow);
        await ScanAsync(DateTime.UtcNow.AddMinutes(5));
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.RenewalCases WHERE ServiceTermId=@termId", new { termId })).Should().Be(1, "idempotent case creation");
        (await _kit.EventCountAsync(RenewalEvents.ServiceExpiring, "CONTRACT", contractId)).Should().Be(1, "bucket 30 emitted once");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@staffId AND Type='RENEWAL_CASE_OPENED'", new { staffId })).Should().Be(1);

        var rc = await CaseOfTermAsync(staff, termId);
        var caseId = rc.GetProperty("id").GetInt64();
        rc.GetProperty("status").GetString().Should().Be("OPEN");
        rc.GetProperty("caseType").GetString().Should().Be("HOSTING");
        rc.GetProperty("ownerUserId").GetInt64().Should().Be(staffId, "owner = contract owner");
        await ExtendOnAcceptanceAsync(caseId);

        // listed in the pipeline (window 30) and in the expiring list
        var list = await GetAsync(staff, "/api/v1/renewals?windowDays=30&caseType=HOSTING&activeOnly=true");
        list.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(caseId);
        var expiring = await GetAsync(staff, "/api/v1/renewals/expiring?windowDays=30&termType=HOSTING");
        expiring.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(termId);

        // contact attempt + customer response
        var contacted = await PostAsync(staff, $"/api/v1/renewals/{caseId}/interactions", new { kind = "CONTACT", channel = "CALL", note = "Gọi kế toán trưởng" });
        contacted.GetProperty("status").GetString().Should().Be("CONTACTED");
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/interactions", new { kind = "CONTACT" }, HttpStatusCode.BadRequest); // channel required
        var responded = await PostAsync(staff, $"/api/v1/renewals/{caseId}/interactions",
            new { kind = "RESPONSE", response = "INTERESTED", note = "Đồng ý gia hạn nếu giữ giá", nextFollowUpDate = Today.AddDays(3) });
        responded.GetProperty("lastResponse").GetString().Should().Be("INTERESTED");
        responded.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("logType").GetString()).Should().Contain(new[] { "CREATED", "CONTACT", "RESPONSE" });

        // renewal quotation through QuotationService
        var quoted = await PostAsync(staff, $"/api/v1/renewals/{caseId}/quotation", new { periods = 2 });
        quoted.GetProperty("status").GetString().Should().Be("QUOTED");
        quoted.GetProperty("proposedMonths").GetInt32().Should().Be(24);
        var quotationId = quoted.GetProperty("quotationId").GetInt64();
        var q = await GetAsync(staff, $"/api/v1/quotations/{quotationId}");
        q.GetProperty("quotationType").GetString().Should().Be("RENEWAL");
        q.GetProperty("status").GetString().Should().Be("DRAFT");
        q.GetProperty("sourceContractId").GetInt64().Should().Be(contractId);
        q.GetProperty("totalAmount").GetDecimal().Should().Be(26_400_000m, "2 × 12,000,000 + 10% VAT");
        var line = q.GetProperty("items").EnumerateArray().Single();
        line.GetProperty("itemType").GetString().Should().Be("HOSTING");
        line.GetProperty("quantity").GetDecimal().Should().Be(2m);
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/quotation", new { periods = 1 }, HttpStatusCode.UnprocessableEntity); // still open

        await AcceptQuotationAsync(staff, manager, quotationId);
        await _f.DispatchAsync();

        var won = await GetAsync(staff, $"/api/v1/renewals/{caseId}");
        won.GetProperty("status").GetString().Should().Be("WON");
        won.GetProperty("newEndDate").GetDateTime().Should().Be(end.AddDays(1).AddMonths(24).AddDays(-1));
        var extended = await GetAsync(staff, $"/api/v1/service-terms/{termId}");
        extended.GetProperty("endDate").GetDateTime().Should().Be(end.AddDays(1).AddMonths(24).AddDays(-1));
        extended.GetProperty("caseId").ValueKind.Should().Be(JsonValueKind.Null, "the new period has no case yet");
        (await _kit.EventCountAsync(RenewalEvents.Succeeded, "CONTRACT", contractId)).Should().Be(1);
        var payload = JsonDocument.Parse((await _kit.LastEventPayloadAsync(RenewalEvents.Succeeded, "CONTRACT", contractId))!).RootElement;
        payload.GetProperty("renewal").GetProperty("caseId").GetInt64().Should().Be(caseId);
        payload.GetProperty("extra").GetProperty("months").GetInt32().Should().Be(24);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='RENEWAL_CASE' AND EntityId=@caseId AND Action='RENEWAL_CASE_WON'", new { caseId })).Should().Be(1);

        // re-delivery is harmless; a closed case accepts no new interaction
        await _f.DispatchAsync();
        (await _kit.EventCountAsync(RenewalEvents.Succeeded, "CONTRACT", contractId)).Should().Be(1);
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/interactions", new { kind = "CONTACT", channel = "EMAIL" }, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Signed_renewal_contract_wins_the_case_and_gets_no_terms_of_its_own()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, contractId) = await ContractAsync(staffId, "Công ty Hợp Đồng Gia Hạn");
        var term = await PostAsync(staff, "/api/v1/service-terms",
            Term(contractId, "SUPPORT", Today.AddMonths(-3), Today.AddDays(10), 3_000_000m, "QUARTERLY", "Hỗ trợ 24/7"), HttpStatusCode.Created);
        var termId = term.GetProperty("id").GetInt64();
        var rc = await PostAsync(staff, $"/api/v1/service-terms/{termId}/renewal-case");
        var caseId = rc.GetProperty("id").GetInt64();
        (await PostAsync(staff, $"/api/v1/service-terms/{termId}/renewal-case")).GetProperty("id").GetInt64().Should().Be(caseId, "one case per term and end date");
        await ExtendOnAcceptanceAsync(caseId);

        var quotationId = (await PostAsync(staff, $"/api/v1/renewals/{caseId}/quotation", new { periods = 1 })).GetProperty("quotationId").GetInt64();
        await PostAsync(staff, $"/api/v1/quotations/{quotationId}/submit");
        var q = await GetAsync(manager, $"/api/v1/quotations/{quotationId}");
        if (q.GetProperty("status").GetString() == "PENDING_APPROVAL") await PostAsync(manager, $"/api/v1/quotations/{quotationId}/approve", new { note = "OK" });
        var contract = await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId, startDate = Today.AddDays(11), maintenanceMonths = 12,
            installments = new[] { new { name = "Thanh toán 100%", percent = 100m, dueDate = Today.AddDays(15), isDeploymentTrigger = false } }
        }, HttpStatusCode.Created);
        var renewalContractId = contract.GetProperty("id").GetInt64();
        contract.GetProperty("contractType").GetString().Should().Be("RENEWAL");
        await PostAsync(staff, $"/api/v1/contracts/{renewalContractId}/submit");
        await PostAsync(manager, $"/api/v1/contracts/{renewalContractId}/approve");
        await PostAsync(manager, $"/api/v1/contracts/{renewalContractId}/sign", new { signedAt = DateTime.UtcNow, signedByCustomer = "Nguyễn Văn An", signedByCompany = "Trần Thị Bích" });
        await _f.DispatchAsync();
        await ScanAsync(DateTime.UtcNow);

        var won = await GetAsync(staff, $"/api/v1/renewals/{caseId}");
        won.GetProperty("status").GetString().Should().Be("WON");
        won.GetProperty("renewalContractId").GetInt64().Should().Be(renewalContractId);
        (await GetAsync(staff, $"/api/v1/service-terms/{termId}")).GetProperty("endDate").GetDateTime().Should().Be(Today.AddDays(11).AddMonths(3).AddDays(-1));
        (await GetAsync(staff, $"/api/v1/service-terms?contractId={renewalContractId}")).GetArrayLength().Should().Be(0,
            "the renewed term was extended instead of duplicated on the renewal contract");
        (await _kit.EventCountAsync(RenewalEvents.Succeeded, "CONTRACT", contractId)).Should().Be(1);
    }

    [Fact]
    public async Task Signed_contract_gets_terms_from_its_dates_and_covered_warranty_opens_no_case()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty Có Bảo Trì", ownerUserId: staffId);
        var (contractId, _, _, _) = await _kit.SignedContractAsync(staff, manager, customerId);
        await _f.DispatchAsync();
        var terms = await GetAsync(staff, $"/api/v1/service-terms?contractId={contractId}");
        terms.EnumerateArray().Select(t => t.GetProperty("termType").GetString()).Should().BeEquivalentTo(new[] { "LICENSE_MAINTENANCE", "WARRANTY" });
        terms.EnumerateArray().Should().OnlyContain(t => t.GetProperty("source").GetString() == "CONTRACT");
        var warranty = terms.EnumerateArray().Single(t => t.GetProperty("termType").GetString() == "WARRANTY");
        warranty.GetProperty("endDate").GetDateTime().Should().Be(Today.AddMonths(12).AddDays(-1));

        // 15 days before the warranty ends: reminder published, but maintenance follows the warranty → no conversion case
        await ScanAsync(DateTime.UtcNow.AddMonths(12).AddDays(-16));
        (await _kit.EventCountAsync("contract.warranty_expiring", "CONTRACT", contractId)).Should().Be(1);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.RenewalCases WHERE ContractId=@contractId", new { contractId })).Should().Be(0);
    }

    [Fact]
    public async Task Warranty_case_offers_maintenance_package_and_winning_creates_the_maintenance_term()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, contractId) = await ContractAsync(staffId, "Công ty Hết Bảo Hành");
        var warrantyEnd = Today.AddDays(25);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sales.Contracts SET WarrantyEndDate=@warrantyEnd, StartDate=@start WHERE Id=@contractId",
                new { warrantyEnd, start = warrantyEnd.AddMonths(-12).AddDays(1), contractId });

        await ScanAsync(DateTime.UtcNow); // generates the WARRANTY term from the contract and opens the case (no maintenance)
        var terms = await GetAsync(staff, $"/api/v1/service-terms?contractId={contractId}");
        var w = terms.EnumerateArray().Single(t => t.GetProperty("termType").GetString() == "WARRANTY");
        w.GetProperty("caseStatus").GetString().Should().Be("OPEN");
        (await _kit.EventCountAsync("contract.warranty_expiring", "CONTRACT", contractId)).Should().Be(1);

        // price of the maintenance package offered after the warranty
        var termId = w.GetProperty("id").GetInt64();
        await PutAsync(staff, $"/api/v1/service-terms/{termId}", new
        {
            termType = "WARRANTY", name = "Bảo hành", startDate = w.GetProperty("startDate").GetDateTime(), endDate = warrantyEnd, renewalPrice = 40_000_000m,
            vatPercent = 8m, rowVersion = w.GetProperty("rowVersion").GetString()
        });
        var rc = await CaseOfTermAsync(staff, termId);
        rc.GetProperty("caseType").GetString().Should().Be("WARRANTY");
        var caseId = rc.GetProperty("id").GetInt64();
        await ExtendOnAcceptanceAsync(caseId);
        var quoted = await PostAsync(staff, $"/api/v1/renewals/{caseId}/quotation", new { periods = 1, note = "Đề xuất gói bảo trì năm đầu" });
        var quotationId = quoted.GetProperty("quotationId").GetInt64();
        var q = await GetAsync(staff, $"/api/v1/quotations/{quotationId}");
        q.GetProperty("items")[0].GetProperty("itemType").GetString().Should().Be("MAINTENANCE");
        q.GetProperty("totalAmount").GetDecimal().Should().Be(43_200_000m);

        await AcceptQuotationAsync(staff, manager, quotationId);
        await _f.DispatchAsync();

        (await GetAsync(staff, $"/api/v1/renewals/{caseId}")).GetProperty("status").GetString().Should().Be("WON");
        var after = await GetAsync(staff, $"/api/v1/service-terms?contractId={contractId}");
        var m = after.EnumerateArray().Single(t => t.GetProperty("termType").GetString() == "LICENSE_MAINTENANCE");
        m.GetProperty("source").GetString().Should().Be("RENEWAL");
        m.GetProperty("startDate").GetDateTime().Should().Be(warrantyEnd.AddDays(1));
        m.GetProperty("endDate").GetDateTime().Should().Be(warrantyEnd.AddDays(1).AddMonths(12).AddDays(-1));
        m.GetProperty("renewalPrice").GetDecimal().Should().Be(40_000_000m);
        (await _kit.EventCountAsync(RenewalEvents.Succeeded, "CONTRACT", contractId)).Should().Be(1);
    }

    [Fact]
    public async Task Configured_cycle_drives_reminders_and_unrenewed_term_publishes_renewal_expired_once()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, salesManager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        await PutAsync(salesManager, "/api/v1/renewals/settings", new { daysBefore = new[] { 45 }, daysAfter = new[] { 3 } }, HttpStatusCode.Forbidden);
        await PutAsync(admin, "/api/v1/renewals/settings", new { daysBefore = new[] { 30, 30 }, daysAfter = Array.Empty<int>() }, HttpStatusCode.BadRequest);
        var saved = await PutAsync(admin, "/api/v1/renewals/settings", new { daysBefore = new[] { 0, 45 }, daysAfter = new[] { 3 } });
        saved.GetProperty("daysBefore").EnumerateArray().Select(x => x.GetInt32()).Should().Equal(45, 0);
        saved.GetProperty("windowDays").GetInt32().Should().Be(45);
        (await GetAsync(staff, "/api/v1/renewals/settings")).GetProperty("daysAfter")[0].GetInt32().Should().Be(3);
        try
        {
            var (_, contractId) = await ContractAsync(staffId, "Công ty Chu Kỳ Riêng");
            var near = (await PostAsync(staff, "/api/v1/service-terms", Term(contractId, "HOSTING", Today.AddMonths(-11), Today.AddDays(40), 5_000_000m), HttpStatusCode.Created)).GetProperty("id").GetInt64();
            var far = (await PostAsync(staff, "/api/v1/service-terms", Term(contractId, "SUPPORT", Today.AddMonths(-11), Today.AddDays(50), 5_000_000m, name: "Hỗ trợ"), HttpStatusCode.Created)).GetProperty("id").GetInt64();
            var ended = (await PostAsync(staff, "/api/v1/service-terms", Term(contractId, "HOSTING", Today.AddMonths(-12), Today.AddDays(-2), 5_000_000m, name: "Hosting cũ"), HttpStatusCode.Created)).GetProperty("id").GetInt64();

            await ScanAsync(DateTime.UtcNow);
            await ScanAsync(DateTime.UtcNow.AddMinutes(1));
            await using var c = await _f.OpenAsync();
            var buckets = (await c.QueryAsync<string>("SELECT Bucket FROM wf.ScheduledEventMarks WHERE EventType='contract.service_expiring' AND EntityType='SERVICE_TERM' AND EntityId=@near",
                new { near })).ToList();
            buckets.Should().ContainSingle().Which.Should().EndWith(":45", "40 days remaining reached the configured 45-day reminder");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.RenewalCases WHERE ServiceTermId=@far", new { far })).Should().Be(0, "50 days is outside the 45-day window");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.RenewalCases WHERE ServiceTermId=@near", new { near })).Should().Be(1);

            (await _kit.EventCountAsync(RenewalEvents.Expired, "CONTRACT", contractId)).Should().Be(1, "renewal.expired is published once");
            var expiredCase = await CaseOfTermAsync(staff, ended);
            expiredCase.GetProperty("expiredAt").ValueKind.Should().Be(JsonValueKind.String);
            expiredCase.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("logType").GetString()).Should().Contain("EXPIRED");
            var expiredMarks = await c.QueryAsync<string>("SELECT Bucket FROM wf.ScheduledEventMarks WHERE EventType='contract.service_expiring' AND EntityId=@ended", new { ended });
            expiredMarks.Should().ContainSingle().Which.Should().EndWith(":0", "2 days after the end, the 3-day after-reminder is not reached yet");

            // the expiring list includes the expired term, and excludes it on request
            var all = await GetAsync(staff, "/api/v1/renewals/expiring?windowDays=60");
            all.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(new[] { near, far, ended });
            var upcoming = await GetAsync(staff, "/api/v1/renewals/expiring?windowDays=60&includeExpired=false");
            upcoming.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().NotContain(ended);
            await GetAsync(staff, "/api/v1/renewals/expiring?windowDays=0", HttpStatusCode.BadRequest);
        }
        finally
        {
            await PutAsync(admin, "/api/v1/renewals/settings", new { daysBefore = new[] { 90, 60, 30, 7, 0 }, daysAfter = new[] { 7 } });
        }
    }

    [Fact]
    public async Task Lost_requires_reason_and_access_follows_roles_and_data_scope()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, otherStaff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, contractId) = await ContractAsync(staffId, "Công ty Phân Quyền");

        // validation of terms
        await PostAsync(staff, "/api/v1/service-terms", Term(contractId, "HOSTING", Today, Today.AddDays(-1), 1m), HttpStatusCode.BadRequest);
        await PostAsync(staff, "/api/v1/service-terms", Term(contractId, "HOSTING", Today, Today.AddDays(10), 1m, cycle: null), HttpStatusCode.BadRequest);
        await PostAsync(marketing, "/api/v1/service-terms", Term(contractId, "HOSTING", Today, Today.AddDays(10), 1m), HttpStatusCode.Forbidden);
        await PostAsync(otherStaff, "/api/v1/service-terms", Term(contractId, "HOSTING", Today, Today.AddDays(10), 1m), HttpStatusCode.NotFound);
        // the accountant may maintain terms
        var termId = (await PostAsync(accountant, "/api/v1/service-terms", Term(contractId, "HOSTING", Today.AddMonths(-1), Today.AddDays(10), 2_000_000m, "MONTHLY"),
            HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var caseId = (await PostAsync(staff, $"/api/v1/service-terms/{termId}/renewal-case")).GetProperty("id").GetInt64();

        await GetAsync(marketing, "/api/v1/renewals", HttpStatusCode.Forbidden);
        await GetAsync(otherStaff, $"/api/v1/renewals/{caseId}", HttpStatusCode.NotFound);
        (await GetAsync(otherStaff, "/api/v1/renewals")).GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().NotContain(caseId);
        await GetAsync(otherStaff, $"/api/v1/service-terms?contractId={contractId}", HttpStatusCode.NotFound);
        (await GetAsync(accountant, $"/api/v1/renewals/{caseId}")).GetProperty("id").GetInt64().Should().Be(caseId);
        await PostAsync(accountant, $"/api/v1/renewals/{caseId}/interactions", new { kind = "CONTACT", channel = "CALL" }, HttpStatusCode.Forbidden);
        await PostAsync(otherStaff, $"/api/v1/renewals/{caseId}/interactions", new { kind = "CONTACT", channel = "CALL" }, HttpStatusCode.NotFound);
        await PutAsync(staff, $"/api/v1/renewals/{caseId}/owner", new { ownerUserId = staffId }, HttpStatusCode.Forbidden);

        // reassignment by the manager; lost reason required; reopen
        var (otherId, _) = await _f.LoginAsAsync("SALES_STAFF");
        (await PutAsync(manager, $"/api/v1/renewals/{caseId}/owner", new { ownerUserId = otherId })).GetProperty("ownerUserId").GetInt64().Should().Be(otherId);
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/status", new { status = "LOST" }, HttpStatusCode.BadRequest);
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/status", new { status = "WON" }, HttpStatusCode.BadRequest);
        var lost = await PostAsync(staff, $"/api/v1/renewals/{caseId}/status", new { status = "LOST", reason = "Khách chuyển sang nhà cung cấp khác" });
        lost.GetProperty("status").GetString().Should().Be("LOST");
        lost.GetProperty("lostReason").GetString().Should().Contain("nhà cung cấp khác");
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/quotation", new { periods = 1 }, HttpStatusCode.UnprocessableEntity);
        (await PostAsync(staff, $"/api/v1/renewals/{caseId}/status", new { status = "OPEN" })).GetProperty("status").GetString().Should().Be("OPEN");

        // cancelling the term closes its open case
        await PostAsync(accountant, $"/api/v1/service-terms/{termId}/cancel", new { reason = "" }, HttpStatusCode.BadRequest);
        var cancelled = await PostAsync(accountant, $"/api/v1/service-terms/{termId}/cancel", new { reason = "Khách ngừng dùng hosting" });
        cancelled.GetProperty("status").GetString().Should().Be("CANCELLED");
        (await GetAsync(staff, $"/api/v1/renewals/{caseId}")).GetProperty("status").GetString().Should().Be("LOST");
        await PostAsync(staff, $"/api/v1/renewals/{caseId}/status", new { status = "OPEN" }, HttpStatusCode.UnprocessableEntity);
    }
}
