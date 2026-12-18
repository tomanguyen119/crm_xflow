using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Support;
using XFlow.Crm.Tests.Automation;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Review;

// =====================================================================================================================
// Delivery / support findings (real HTTP API, real SQL Server)
// =====================================================================================================================
public class ReviewDeliveryFindings : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ReviewDeliveryFindings(CrmApiFactory f) => _f = f;

    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    /// <summary>SIGNED contract whose only deployment-trigger installment (50%) is still unpaid ⇒ deployment conditions NOT met.</summary>
    private async Task<long> SignedButUnpaidContractAsync(long customerId, string status = "SIGNED")
    {
        await using var c = await _f.OpenAsync();
        var cid = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, TotalAmount, StartDate)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', @status, CASE WHEN @status='SIGNED' THEN SYSUTCDATETIME() END, 100000000, CAST(SYSUTCDATETIME() AS DATE))",
            new { customerId, status });
        await c.ExecuteAsync(@"INSERT INTO sales.PaymentSchedules (ContractId, InstallmentNo, Name, SharePercent, Amount, IsDeploymentTrigger)
VALUES (@cid, 1, N'Tạm ứng 50%', 50, 50000000, 1), (@cid, 2, N'Nghiệm thu 50%', 50, 50000000, 0)", new { cid });
        await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @cid, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { cid });
        return cid;
    }

    [Fact]
    public async Task R01_from_contract_endpoint_must_not_start_deployment_before_the_trigger_installment_is_paid()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await CustomerAsync("Công ty Chưa Thanh Toán");
        var contractId = await SignedButUnpaidContractAsync(customer);

        var res = await admin.PostAsync($"/api/v1/projects/from-contract/{contractId}", null);

        await using var c = await _f.OpenAsync();
        var projects = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE ContractId=@contractId", new { contractId });
        var status = await c.ExecuteScalarAsync<string>("SELECT Status FROM sales.Contracts WHERE Id=@contractId", new { contractId });
        projects.Should().Be(0, $"deployment may start only when the deployment-trigger installment is PAID (HTTP {(int)res.StatusCode})");
        status.Should().Be("SIGNED", "an unpaid contract must not be moved to IN_PROGRESS");
    }

    [Fact]
    public async Task R02_manual_project_creation_must_not_attach_a_deployment_project_to_an_unsigned_contract()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await CustomerAsync("Công ty Hợp Đồng Nháp");
        var contractId = await SignedButUnpaidContractAsync(customer, status: "DRAFT");

        var res = await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Triển khai sớm", customerId = customer, contractId });

        ((int)res.StatusCode).Should().BeGreaterOrEqualTo(400, "a DRAFT (unsigned, unpaid) contract must not get a deployment project");
    }

    [Fact]
    public async Task R03_billable_change_request_cannot_start_unapproved_by_flipping_isBillable_in_the_same_update()
    {
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var customer = await CustomerAsync("Công ty Yêu Cầu Thay Đổi");
        var created = await (await support.PostAsJsonAsync("/api/v1/tickets", new
        {
            customerId = customer, ticketType = "FEATURE_REQUEST", title = "Thêm báo cáo công nợ", description = "Báo cáo công nợ theo tuổi nợ", impact = "MEDIUM"
        })).Content.ReadFromJsonAsync<JsonElement>();
        var ticketId = created.GetProperty("ticket").GetProperty("id").GetInt64();
        // ticket scope is BILLABLE (suggested), never IN_SCOPE; the CR is created billable
        var cr = await (await support.PostAsJsonAsync($"/api/v1/tickets/{ticketId}/change-request",
            new { estimatedEffortDays = 10m, estimatedCost = 50000000m, isBillable = true })).Content.ReadFromJsonAsync<JsonElement>();
        var crId = cr.GetProperty("id").GetInt64();

        // same request flips the CR to free AND starts work: no approval, no quotation, ticket never judged IN_SCOPE
        var res = await support.PutAsJsonAsync($"/api/v1/change-requests/{crId}", new
        {
            title = "Thêm báo cáo công nợ", estimatedEffortDays = 10m, estimatedCost = 50000000m, isBillable = false, status = "IN_PROGRESS"
        });

        await using var c = await _f.OpenAsync();
        var row = await c.QuerySingleAsync<(string Status, bool IsBillable)>("SELECT Status, IsBillable FROM sup.ChangeRequests WHERE Id=@crId", new { crId });
        row.Should().NotBe(("IN_PROGRESS", false),
            $"a billable CR on a ticket that was never marked IN_SCOPE must not become free work in progress (HTTP {(int)res.StatusCode})");
    }
}

// =====================================================================================================================
// SLA pause/resume with business hours (deterministic clock)
// =====================================================================================================================
public sealed class MutableClock : IClock
{
    public DateTime UtcNow { get; set; } = DateTime.UtcNow;
}

public class ClockedApiFactory : CrmApiFactory
{
    public MutableClock Clock { get; } = new();
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s => { s.RemoveAll<IClock>(); s.AddSingleton<IClock>(Clock); });
    }
}

internal sealed class StaffActor : ICurrentUser
{
    public long? UserId => null;
    public string? DisplayName => "review-staff";
    public string ActorType => "USER";
    public bool IsAuthenticated => true;
    public long? DepartmentId => null;
    public long? CustomerId => null;
    public DataScope DataScope => DataScope.All;
    public IReadOnlySet<string> Permissions { get; } = new HashSet<string> { "tickets.manage", "tickets.view", "sla.manage" };
    public string? IpAddress => null;
    public string? CorrelationId => null;
}

public class ReviewSlaFindings : IClassFixture<ClockedApiFactory>
{
    private readonly ClockedApiFactory _f;
    public ReviewSlaFindings(ClockedApiFactory f) => _f = f;

    private static readonly TimeZoneInfo Vn = SlaCalculator.FindVietnam();
    private static DateTime VnToUtc(int y, int m, int d, int h, int min) => TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, m, d, h, min, 0, DateTimeKind.Unspecified), Vn);

    [Fact]
    public async Task R04_resuming_a_business_hours_ticket_must_extend_the_deadline_by_business_time_not_wall_clock()
    {
        var sla = new SlaCalculator();
        // Mon 14 Dec 2026 16:00 ICT created, 480 business minutes ⇒ due Tue 15 Dec 14:30 ICT
        var created = VnToUtc(2026, 12, 14, 16, 0);
        var due = sla.AddMinutes(created, 480, true);
        due.Should().Be(VnToUtc(2026, 12, 15, 14, 30));
        var pausedAt = VnToUtc(2026, 12, 14, 17, 0);   // waiting for customer from Mon 17:00
        var resumeAt = VnToUtc(2026, 12, 15, 9, 0);    // customer answers Tue 09:00
        var remaining = sla.ElapsedMinutes(pausedAt, due, true); // 420 business minutes were left
        var expected = sla.AddMinutes(resumeAt, remaining, true); // Tue 16:00 ICT

        long ticketId;
        await using (var c = await _f.OpenAsync())
        {
            var customerId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'Công ty SLA', N'CONG TY SLA')");
            var policyId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.SlaPolicies (Name, Priority, FirstResponseMinutes, ResolutionMinutes, BusinessHoursOnly, WarningPercent, IsActive)
OUTPUT INSERTED.Id VALUES (N'Review BH', 'HIGH', 60, 480, 1, 80, 1)");
            ticketId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.Tickets (CustomerId, TicketType, Title, Description, Impact, Priority, Status, Channel, SlaPolicyId,
  FirstResponseDueAt, ResolutionDueAt, FirstRespondedAt, SlaPausedAt, CreatedAt)
OUTPUT INSERTED.Id VALUES (@customerId, 'BUG', N'Lỗi tính lương', N'...', 'HIGH', 'HIGH', 'WAITING_CUSTOMER', 'STAFF', @policyId, @created, @due, @created, @pausedAt, @created)",
                new { customerId, policyId, created, due, pausedAt });
        }

        _f.Clock.UtcNow = resumeAt;
        await using (var scope = ActorScope.Create(_f.Services, new StaffActor()))
            await scope.ServiceProvider.GetRequiredService<SupportService>().ChangeStatusAsync(ticketId, new TicketStatusRequest("IN_PROGRESS", "Khách đã gửi dữ liệu"));

        await using var c2 = await _f.OpenAsync();
        var newDue = await c2.ExecuteScalarAsync<DateTime>("SELECT ResolutionDueAt FROM sup.Tickets WHERE Id=@ticketId", new { ticketId });
        newDue.Should().Be(expected, "420 business minutes were left at pause, so the deadline is Tue 16:00 ICT (not Tue 14:30 + 16 wall-clock hours = Wed 06:30 ICT)");
    }
}

// =====================================================================================================================
// Scheduler / renewal reminders / receivables
// =====================================================================================================================
public class ReviewSchedulerFindings : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public ReviewSchedulerFindings(AutomationApiFactory f) => _f = f;

    private async Task<ScanResult> ScanAsync(DateTime now)
    {
        await using var scope = ActorScope.Create(_f.Services, ActorScope.Scheduler);
        return await scope.ServiceProvider.GetRequiredService<IScheduledScanner>().RunAsync(now);
    }

    [Fact]
    public async Task R05_renewed_contract_must_not_keep_receiving_maintenance_expiring_reminders()
    {
        await using var c = await _f.OpenAsync();
        await TestData.OnlyActiveAsync(c, "CONTRACT_MAINTENANCE_RENEWAL");
        var owner = await _f.CreateUserAsync($"am-{Guid.NewGuid():N}@t.local", roles: new[] { "SALES_STAFF" });
        var email = $"renewed-{Guid.NewGuid():N}@congty.vn";
        var customerId = await TestData.CustomerAsync(c, "Công ty Đã Gia Hạn", email, owner);
        var end = VietnamTime.Today(DateTime.UtcNow).AddDays(25);
        var parentId = await TestData.ContractAsync(c, customerId, owner, end);
        // maintenance already renewed: RENEWAL contract signed, covering the next 12 months
        await c.ExecuteAsync(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, ContractType, ParentContractId, StartDate, MaintenanceStartDate, MaintenanceEndDate, OwnerUserId, TotalAmount, SignedAt)
VALUES (@customerId, N'Gia hạn bảo trì', 'SIGNED', 'RENEWAL', @parentId, @s, @s, @e, @owner, 20000000, SYSUTCDATETIME())",
            new { customerId, parentId, s = end.AddDays(1), e = end.AddDays(1).AddMonths(12).AddDays(-1), owner });

        await ScanAsync(DateTime.UtcNow);
        await _f.DispatchAsync();

        var events = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='contract.maintenance_expiring' AND EntityId=@parentId", new { parentId });
        events.Should().Be(0, "the maintenance was already renewed by a signed RENEWAL contract");
        _f.Email.Sent.Count(m => m.To == email).Should().Be(0, "the customer must not be told their (renewed) maintenance is expiring");
    }

    [Fact]
    public async Task R06_expiry_day_reminder_uses_the_vietnam_calendar_day_not_the_utc_day()
    {
        await using var c = await _f.OpenAsync();
        var customerId = await TestData.CustomerAsync(c, "Công ty Múi Giờ", null, null);
        var end = VietnamTime.Today(DateTime.UtcNow).AddDays(300);                 // maintenance ends on this (Vietnam) calendar day
        var contractId = await TestData.ContractAsync(c, customerId, null, end);
        var now = end.AddDays(-1).AddHours(18);                      // = end-day 01:00 in Asia/Ho_Chi_Minh

        await ScanAsync(now);

        var payload = await c.ExecuteScalarAsync<string>(
            "SELECT TOP 1 PayloadJson FROM wf.DomainEvents WHERE EventType='contract.maintenance_expiring' AND EntityId=@contractId ORDER BY Id DESC", new { contractId });
        var root = JsonDocument.Parse(payload!).RootElement;
        root.GetProperty("daysRemaining").GetInt32().Should().Be(0, "at 01:00 ICT on the end date the maintenance expires today");
        root.GetProperty("bucket").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task R07_unsigned_contract_installments_are_not_receivables_and_never_overdue()
    {
        await using var c = await _f.OpenAsync();
        var customerId = await TestData.CustomerAsync(c, "Công ty Chưa Ký", null, null);
        var contractId = await TestData.ContractAsync(c, customerId, null, null, status: "PENDING_SIGNATURE");
        var scheduleId = await TestData.ScheduleAsync(c, contractId, 30000000m, VietnamTime.Today(DateTime.UtcNow).AddDays(-3));

        await ScanAsync(DateTime.UtcNow);

        var inView = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.vReceivables WHERE PaymentScheduleId=@scheduleId", new { scheduleId });
        var overdue = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='payment.overdue' AND EntityId=@scheduleId", new { scheduleId });
        (inView, overdue).Should().Be((0, 0), "money is not owed (and cannot even be recorded: payments need SIGNED/IN_PROGRESS/COMPLETED) before the contract is signed");
    }
}

// =====================================================================================================================
// Opportunity pipeline race
// =====================================================================================================================
public class ReviewOpportunityFindings : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ReviewOpportunityFindings(CrmApiFactory f) => _f = f;

    [Fact]
    public async Task R08_concurrent_close_as_won_publishes_opportunity_won_once()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        long customerId;
        await using (var c = await _f.OpenAsync())
            customerId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, Status) OUTPUT INSERTED.Id VALUES (N'Công ty Đua', N'CONG TY DUA', 'PROSPECT')");
        var raced = 0;
        for (var attempt = 0; attempt < 5 && raced == 0; attempt++)
        {
            var opp = await (await admin.PostAsJsonAsync("/api/v1/opportunities", new { name = $"Cơ hội {attempt}", customerId, estimatedValue = 100000000m, stage = "NEGOTIATION" }))
                .Content.ReadFromJsonAsync<JsonElement>();
            var oppId = opp.GetProperty("id").GetInt64();
            var clients = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _f.LoginAsAsync("ADMIN")));
            var results = await Task.WhenAll(clients.Select(x => x.Client.PostAsJsonAsync($"/api/v1/opportunities/{oppId}/stage",
                new { stage = "WON", winLossReason = "Khách ký" })));
            await using var c = await _f.OpenAsync();
            var won = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='opportunity.won' AND EntityId=@oppId", new { oppId });
            var history = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.OpportunityStageHistory WHERE OpportunityId=@oppId AND ToStage='WON'", new { oppId });
            if (won > 1) raced = won;
            won.Should().Be(1, $"8 concurrent 'mark WON' requests ({results.Count(r => r.IsSuccessStatusCode)} succeeded) must close the deal once; history rows WON = {history}");
        }
    }
}

// =====================================================================================================================
// Pure logic
// =====================================================================================================================
public class ReviewUnitFindings
{
    [Theory]
    [InlineData("+84 0912 345 678")]
    [InlineData("+84 (0) 912 345 678")]
    [InlineData("0084 0912345678")]
    public void R09_phone_written_with_country_code_and_trunk_zero_normalises_to_the_same_number(string input)
    {
        ContactNormalizer.NormalizePhone(input).Should().Be("0912345678", "otherwise the same person is not detected as a duplicate lead");
    }

    [Fact]
    public void R10_need_keyword_ai_must_not_match_inside_unrelated_vietnamese_words()
    {
        var r = LeadScorer.Score(new LeadScoringInput { Message = "Gọi lại cho tôi vào thứ hai", RequestType = "CONTACT" });
        r.Reasons.Single(x => x.Criterion == "software_need").Points.Should().Be(0,
            "'goi lai ... thu hai' contains no software need; 'ai' matched inside 'lai'/'hai'");
    }
}

// =====================================================================================================================
// Quotation versioning vs. contracts
// =====================================================================================================================
public class ReviewSalesFindings : IClassFixture<XFlow.Crm.Tests.Sales.SalesConfiguredApiFactory>
{
    private readonly XFlow.Crm.Tests.Sales.SalesConfiguredApiFactory _f;
    private readonly XFlow.Crm.Tests.Sales.SalesTestKit _kit;
    public ReviewSalesFindings(XFlow.Crm.Tests.Sales.SalesConfiguredApiFactory f) { _f = f; _kit = new XFlow.Crm.Tests.Sales.SalesTestKit(f); }

    [Fact]
    public async Task R11_revising_a_quotation_that_already_has_a_contract_must_not_allow_a_second_active_contract_for_the_deal()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty Hai Hợp Đồng", "kt@haihopdong.vn", staffId);
        var licence = await _kit.ProductIdAsync("XFLOW-PLATFORM");
        var q1 = (await XFlow.Crm.Tests.Sales.SalesTestKit.PostAsync(staff, "/api/v1/quotations",
            XFlow.Crm.Tests.Sales.SalesTestKit.QuotationBody(customerId, null, licenceProductId: licence), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await XFlow.Crm.Tests.Sales.SalesTestKit.PostAsync(staff, $"/api/v1/quotations/{q1}/submit");
        await XFlow.Crm.Tests.Sales.SalesTestKit.PostAsync(manager, $"/api/v1/quotations/{q1}/approve", new { note = "OK" });
        var installments = new[] { new { name = "Đợt 1", percent = 100m, isDeploymentTrigger = true } };
        await XFlow.Crm.Tests.Sales.SalesTestKit.PostAsync(staff, "/api/v1/contracts/from-quotation",
            new { quotationId = q1, startDate = VietnamTime.Today(DateTime.UtcNow), installments }, HttpStatusCode.Created);

        // revise the quotation that already produced a live contract
        var v2 = await staff.PostAsync($"/api/v1/quotations/{q1}/new-version", null);
        if (v2.IsSuccessStatusCode)
        {
            var q2 = (await v2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
            await XFlow.Crm.Tests.Sales.SalesTestKit.PostAsync(staff, $"/api/v1/quotations/{q2}/submit");
            await XFlow.Crm.Tests.Sales.SalesTestKit.PostAsync(manager, $"/api/v1/quotations/{q2}/approve", new { note = "OK" });
            await staff.PostAsJsonAsync("/api/v1/contracts/from-quotation", new { quotationId = q2, startDate = VietnamTime.Today(DateTime.UtcNow), installments });
        }

        await using var c = await _f.OpenAsync();
        var live = await c.ExecuteScalarAsync<int>(@"SELECT COUNT(*) FROM sales.Contracts ct JOIN sales.Quotations q ON q.Id=ct.QuotationId
WHERE COALESCE(q.QuotationGroupId, q.Id) = @q1 AND ct.IsDeleted=0 AND ct.Status<>'CANCELLED'", new { q1 });
        live.Should().Be(1, $"one deal (quotation group) must not end up with two active contracts (new-version HTTP {(int)v2.StatusCode})");
    }
}
