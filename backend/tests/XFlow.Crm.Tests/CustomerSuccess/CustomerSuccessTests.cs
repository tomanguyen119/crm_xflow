using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.CustomerSuccess;
using XFlow.Crm.Tests.Infrastructure;
using XFlow.Crm.Tests.Sales;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.CustomerSuccess;

/// <summary>Pure scoring rules (no database).</summary>
public class HealthScorerTests
{
    private static readonly HealthSettings S = new();

    [Fact]
    public void A_customer_without_problems_is_healthy_with_score_100()
    {
        var r = HealthScorer.Score(new HealthMetrics(), S);
        r.Score.Should().Be(100);
        r.Band.Should().Be(HealthBands.Healthy);
        r.Factors.Should().HaveCount(HealthFactorCodes.All.Length).And.OnlyContain(f => f.Penalty == 0);
    }

    [Fact]
    public void Penalties_follow_the_documented_weights_and_thresholds()
    {
        var r = HealthScorer.Score(new HealthMetrics
        {
            OverdueAmount = 1_000_000, MaxOverdueDays = 60, SlaBreachedTickets = 1, OpenTickets = 1, CsatAverage = 2m, CsatResponses = 3,
        }, S);
        r.Factors.Single(f => f.Code == HealthFactorCodes.OverdueDebt).Penalty.Should().Be(25);
        r.Factors.Single(f => f.Code == HealthFactorCodes.SlaBreaches).Penalty.Should().Be(5);
        r.Factors.Single(f => f.Code == HealthFactorCodes.OpenTickets).Penalty.Should().Be(2);
        r.Factors.Single(f => f.Code == HealthFactorCodes.LowCsat).Penalty.Should().Be(10);
        r.Score.Should().Be(58);
        r.Band.Should().Be(HealthBands.AtRisk);
        r.Factors[0].Code.Should().Be(HealthFactorCodes.OverdueDebt, "factors are ordered by the points they take off");
    }

    [Fact]
    public void Small_overdue_still_costs_a_quarter_of_its_weight_and_inactivity_is_linear()
    {
        var r = HealthScorer.Score(new HealthMetrics { OverdueAmount = 10, MaxOverdueDays = 1, DaysSinceLastContact = 60 }, S);
        r.Factors.Single(f => f.Code == HealthFactorCodes.OverdueDebt).Penalty.Should().Be(6.3m);
        r.Factors.Single(f => f.Code == HealthFactorCodes.Inactivity).Penalty.Should().Be(5);   // (60-30)/(90-30) × 10
    }

    [Fact]
    public void Everything_wrong_is_critical()
    {
        var r = HealthScorer.Score(new HealthMetrics
        {
            OverdueAmount = 1, MaxOverdueDays = 400, SlaBreachedTickets = 9, OpenTickets = 9, CsatAverage = 1m, CsatResponses = 1, LateProjects = 2,
            DaysSinceLastContact = 365, ExpiringServices = 1
        }, S);
        r.Score.Should().Be(0);
        r.Band.Should().Be(HealthBands.Critical);
    }

    [Fact]
    public void Settings_validation_requires_weights_adding_up_to_100_and_ordered_thresholds()
    {
        var act = () => (S with { WeightOverdueDebt = 30 }).Validate();
        act.Should().Throw<ValidationException>().Which.Errors.Should().ContainKey("weights");
        var bands = () => (S with { AtRiskMinScore = 80 }).Validate();
        bands.Should().Throw<ValidationException>().Which.Errors.Should().ContainKey("atRiskMinScore");
        S.Validate();
    }
}

/// <summary>Installed base, Customer 360, health score, churn risk and upsell through the real API.</summary>
public class CustomerSuccessApiTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    private readonly SalesTestKit _kit;
    public CustomerSuccessApiTests(CrmApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static string U() => Guid.NewGuid().ToString("N")[..8];

    private async Task DispatchAllAsync()
    {
        for (var i = 0; i < 20; i++)
        {
            await using var scope = ActorScope.Create(_f.Services, ActorScope.Automation);
            if (await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync() == 0) return;
        }
    }

    private sealed record World(long StaffId, HttpClient Staff, HttpClient Manager, long CustomerId, long ContractId, long[] ScheduleIds);

    /// <summary>A customer owned by a sales staff with one contract signed through the sales API, events dispatched.</summary>
    private async Task<World> SignedCustomerAsync()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty CP Dệt May " + U(), ownerUserId: staffId);
        var (contractId, _, _, schedules) = await _kit.SignedContractAsync(staff, manager, customerId);
        await DispatchAllAsync();
        return new World(staffId, staff, manager, customerId, contractId, schedules);
    }

    private async Task<long> InsertTicketAsync(long customerId, string status, bool breached = false, int? csat = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.Tickets (CustomerId, TicketType, Title, Description, Status, ResolutionBreached, SatisfactionScore, ClosedAt)
OUTPUT INSERTED.Id VALUES (@customerId, 'BUG', N'Lỗi tính lương tháng', N'Bảng lương sai phụ cấp', @status, @breached, @csat,
  CASE WHEN @status = 'CLOSED' THEN SYSUTCDATETIME() END)", new { customerId, status, breached, csat });
    }

    [Fact]
    public async Task Installed_base_follows_the_contract_lifecycle()
    {
        var w = await SignedCustomerAsync();
        await using var c = await _f.OpenAsync();
        var rows = (await c.QueryAsync<(string Status, string LicenseType, decimal Quantity, string ItemType)>(
            "SELECT Status, LicenseType, Quantity, ItemType FROM cs.CustomerProducts WHERE ContractId=@id", new { id = w.ContractId })).ToList();
        rows.Should().ContainSingle("only the licence line has a product; the implementation service line is not installed base");
        rows[0].Should().Be(("ACTIVE", "PERPETUAL", 1m, "LICENSE"));

        var list = await GetAsync(w.Staff, $"/api/v1/customer-success/customers/{w.CustomerId}/installed-products");
        list.EnumerateArray().Single().GetProperty("productCode").GetString().Should().Be("XFLOW-PLATFORM");

        await PostAsync(w.Manager, $"/api/v1/contracts/{w.ContractId}/status", new { status = "LIQUIDATED", reason = "Thanh lý theo thỏa thuận" });
        await DispatchAllAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM cs.CustomerProducts WHERE ContractId=@id", new { id = w.ContractId })).Should().Be("EXPIRED");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='INSTALLED_BASE_SYNCED' AND EntityId=@id", new { id = w.ContractId }))
            .Should().BeGreaterThan(0);

        // a signed contract that is then cancelled (no money received) leaves nothing in the installed base
        var (second, _, _, _) = await _kit.SignedContractAsync(w.Staff, w.Manager, w.CustomerId);
        await DispatchAllAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM cs.CustomerProducts WHERE ContractId=@id", new { id = second })).Should().Be(1);
        await PostAsync(w.Manager, $"/api/v1/contracts/{second}/status", new { status = "CANCELLED", reason = "Khách hủy" });
        await DispatchAllAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM cs.CustomerProducts WHERE ContractId=@id", new { id = second })).Should().Be(0);

        // other staff cannot read the installed base of a customer outside their scope
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        (await other.GetAsync($"/api/v1/customer-success/customers/{w.CustomerId}/installed-products")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Go_live_of_the_deployment_project_is_recorded_on_the_installed_products()
    {
        var w = await SignedCustomerAsync();
        await using var c = await _f.OpenAsync();
        var projectId = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.Projects (Name, CustomerId, ContractId, Status) OUTPUT INSERTED.Id
VALUES (N'Triển khai xFlow', @customerId, @contractId, 'GO_LIVE')", new { customerId = w.CustomerId, contractId = w.ContractId });
        await using (var scope = ActorScope.Create(_f.Services, ActorScope.Automation))
        {
            var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().OfType<InstalledBaseSyncHandler>().Single();
            var at = new DateTime(2026, 11, 30, 20, 0, 0, DateTimeKind.Utc);   // 03:00 on 1 Dec in Vietnam
            await handler.HandleAsync(new DomainEventEnvelope(1, "project.status_changed", "PROJECT", projectId,
                JsonSerializer.Serialize(new { projectId, from = "UAT", to = "GO_LIVE" }), null, null, null, 0, at), default);
        }
        (await c.ExecuteScalarAsync<DateTime?>("SELECT GoLiveDate FROM cs.CustomerProducts WHERE ContractId=@id", new { id = w.ContractId }))
            .Should().Be(new DateTime(2026, 12, 1));
    }

    [Fact]
    public async Task Customer_360_aggregates_every_section_within_scope_and_permissions()
    {
        var w = await SignedCustomerAsync();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sales.PaymentSchedules SET DueDate = DATEADD(DAY, -10, @today) WHERE Id = @id",
                new { id = w.ScheduleIds[0], today = VietnamTime.Today(DateTime.UtcNow) });
        await InsertTicketAsync(w.CustomerId, "IN_PROGRESS", breached: true);
        await InsertTicketAsync(w.CustomerId, "CLOSED", csat: 2);

        var mine = await GetAsync(w.Staff, $"/api/v1/customer-success/customers/{w.CustomerId}/360");
        mine.GetProperty("customer").GetProperty("id").GetInt64().Should().Be(w.CustomerId);
        mine.GetProperty("sales").GetProperty("contractCount").GetInt32().Should().Be(1);
        mine.GetProperty("sales").GetProperty("quotationCount").GetInt32().Should().Be(1);
        var finance = mine.GetProperty("finance");
        finance.GetProperty("overdueCount").GetInt32().Should().Be(1);
        finance.GetProperty("overdueAmount").GetDecimal().Should().BeGreaterThan(0);
        finance.GetProperty("openInstallments")[0].GetProperty("daysOverdue").GetInt32().Should().Be(10);
        mine.GetProperty("installedProducts").GetArrayLength().Should().Be(1);
        mine.GetProperty("services").EnumerateArray().Select(s => s.GetProperty("kind").GetString()).Should().BeEquivalentTo(new[] { "WARRANTY", "MAINTENANCE" });
        mine.GetProperty("health").GetProperty("band").GetString().Should().NotBeNullOrEmpty();
        mine.GetProperty("tickets").ValueKind.Should().Be(JsonValueKind.Null, "sales staff have no tickets.view");
        mine.GetProperty("projects").ValueKind.Should().Be(JsonValueKind.Null, "sales staff have no projects.view");

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var full = await GetAsync(admin, $"/api/v1/customer-success/customers/{w.CustomerId}/360");
        var tickets = full.GetProperty("tickets");
        tickets.GetProperty("open").GetInt32().Should().Be(1);
        tickets.GetProperty("slaBreached").GetInt32().Should().Be(1);
        tickets.GetProperty("csatAverage").GetDecimal().Should().Be(2m);
        tickets.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("slaState").GetString()).Should().Contain("BREACHED");
        full.GetProperty("projects").GetProperty("total").GetInt32().Should().Be(0);

        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        (await other.GetAsync($"/api/v1/customer-success/customers/{w.CustomerId}/360")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var portalId = await _f.CreateUserAsync($"kh-{U()}@khachhang.vn", roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER", customerId: w.CustomerId);
        var portal = await _f.ClientForAsync(portalId);
        (await portal.GetAsync($"/api/v1/customer-success/customers/{w.CustomerId}/360")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Health_score_is_computed_from_real_data_and_a_band_change_is_published()
    {
        var w = await SignedCustomerAsync();
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE sales.PaymentSchedules SET DueDate = DATEADD(DAY, -60, @today) WHERE Id = @id",
            new { id = w.ScheduleIds[0], today = VietnamTime.Today(DateTime.UtcNow) });
        await InsertTicketAsync(w.CustomerId, "IN_PROGRESS", breached: true);
        await InsertTicketAsync(w.CustomerId, "CLOSED", csat: 2);

        (await w.Staff.PostAsync($"/api/v1/customer-success/customers/{w.CustomerId}/health/recompute", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var h = await PostAsync(w.Manager, $"/api/v1/customer-success/customers/{w.CustomerId}/health/recompute");
        h.GetProperty("score").GetInt32().Should().Be(58);
        h.GetProperty("band").GetString().Should().Be("AT_RISK");
        h.GetProperty("maxOverdueDays").GetInt32().Should().Be(60);
        var factors = h.GetProperty("factors").EnumerateArray().ToList();
        factors[0].GetProperty("code").GetString().Should().Be("OVERDUE_DEBT");
        factors[0].GetProperty("penalty").GetDecimal().Should().Be(25);
        factors.Where(f => f.GetProperty("penalty").GetDecimal() > 0).Select(f => f.GetProperty("code").GetString())
            .Should().BeEquivalentTo(new[] { "OVERDUE_DEBT", "LOW_CSAT", "SLA_BREACHES", "OPEN_TICKETS" });

        (await _kit.EventCountAsync("customer.health_changed", "CUSTOMER", w.CustomerId)).Should().Be(1);
        var payload = JsonDocument.Parse((await _kit.LastEventPayloadAsync("customer.health_changed", "CUSTOMER", w.CustomerId))!).RootElement;
        payload.GetProperty("fromBand").GetString().Should().Be("HEALTHY");
        payload.GetProperty("toBand").GetString().Should().Be("AT_RISK");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@u AND Type='CUSTOMER_HEALTH_CHANGED' AND EntityId=@id",
            new { u = w.StaffId, id = w.CustomerId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='CUSTOMER_HEALTH_CHANGED' AND EntityId=@id", new { id = w.CustomerId }))
            .Should().Be(1);

        // recomputing with the same data changes nothing
        await PostAsync(w.Manager, $"/api/v1/customer-success/customers/{w.CustomerId}/health/recompute");
        (await _kit.EventCountAsync("customer.health_changed", "CUSTOMER", w.CustomerId)).Should().Be(1);

        // churn-risk list follows the customer owner's data scope
        var risk = await GetAsync(w.Staff, "/api/v1/customer-success/health?pageSize=200");
        risk.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("customerId").GetInt64()).Should().Contain(w.CustomerId);
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        var theirs = await GetAsync(other, "/api/v1/customer-success/health?pageSize=200");
        theirs.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("customerId").GetInt64()).Should().NotContain(w.CustomerId);
        (await other.GetAsync($"/api/v1/customer-success/customers/{w.CustomerId}/health")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // settings: validated, manage permission, and they drive the band
        var settings = await GetAsync(w.Staff, "/api/v1/customer-success/settings");
        settings.GetProperty("weightOverdueDebt").GetInt32().Should().Be(25);
        (await w.Staff.PutAsJsonAsync("/api/v1/customer-success/settings", new HealthSettings { HealthyMinScore = 50 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var bad = await w.Manager.PutAsJsonAsync("/api/v1/customer-success/settings", new HealthSettings { WeightOverdueDebt = 40 });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bad.Content.ReadAsStringAsync()).Should().Contain("weights");
        await PutAsync(w.Manager, "/api/v1/customer-success/settings", new HealthSettings { HealthyMinScore = 50 });
        var scan = await PostAsync(w.Manager, "/api/v1/customer-success/health/recompute");
        scan.GetProperty("customers").GetInt32().Should().BeGreaterThan(0);
        (await GetAsync(w.Staff, $"/api/v1/customer-success/customers/{w.CustomerId}/health")).GetProperty("band").GetString().Should().Be("HEALTHY");
        (await _kit.EventCountAsync("customer.health_changed", "CUSTOMER", w.CustomerId)).Should().Be(2);
        await PutAsync(w.Manager, "/api/v1/customer-success/settings", new HealthSettings());
    }

    [Fact]
    public async Task Upsell_suggestions_become_real_opportunities()
    {
        var w = await SignedCustomerAsync();
        await using var c = await _f.OpenAsync();
        var code = "XFLOW-ANALYTICS-" + U().ToUpperInvariant();
        var productId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Products (Code, Name, ProductLine, Category, LicenseModel) OUTPUT INSERTED.Id
VALUES (@code, N'xFlow Analytics', 'XFLOW', 'SOFTWARE', 'SUBSCRIPTION')", new { code });

        var list = await GetAsync(w.Staff, $"/api/v1/customer-success/upsell?customerId={w.CustomerId}&pageSize=200");
        list.GetProperty("items").EnumerateArray().Should().Contain(x => x.GetProperty("kind").GetString() == "MISSING_PRODUCT" && x.GetProperty("productId").GetInt64() == productId);

        // licence usage near the limit
        var installedId = await c.ExecuteScalarAsync<long>("SELECT Id FROM cs.CustomerProducts WHERE ContractId=@id", new { id = w.ContractId });
        (await w.Staff.PutAsJsonAsync($"/api/v1/customer-success/installed-products/{installedId}/usage", new { activeUsers = 1 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await w.Manager.PutAsJsonAsync($"/api/v1/customer-success/installed-products/{installedId}/usage", new { activeUsers = -1 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var usage = await PutAsync(w.Manager, $"/api/v1/customer-success/installed-products/{installedId}/usage", new { activeUsers = 1 });
        usage.GetProperty("activeUsers").GetInt32().Should().Be(1);
        var near = await GetAsync(w.Staff, $"/api/v1/customer-success/upsell?customerId={w.CustomerId}&kind=NEAR_LICENCE_LIMIT");
        near.GetProperty("items").EnumerateArray().Single().GetProperty("usagePercent").GetDecimal().Should().Be(100m);

        var body = new { customerId = w.CustomerId, kind = "MISSING_PRODUCT", productId, estimatedValue = 80_000_000m };
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        (await other.PostAsJsonAsync("/api/v1/customer-success/upsell/opportunities", body)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var opp = await PostAsync(w.Staff, "/api/v1/customer-success/upsell/opportunities", body, HttpStatusCode.Created);
        opp.GetProperty("productId").GetInt64().Should().Be(productId);
        opp.GetProperty("stage").GetString().Should().Be("NEW");
        opp.GetProperty("ownerUserId").GetInt64().Should().Be(w.StaffId);
        opp.GetProperty("name").GetString().Should().Contain("xFlow Analytics");

        var again = await w.Staff.PostAsJsonAsync("/api/v1/customer-success/upsell/opportunities", body);
        again.StatusCode.Should().Be((HttpStatusCode)422);
        (await again.Content.ReadAsStringAsync()).Should().Contain("upsell_opportunity_exists");
        var owned = await w.Staff.PostAsJsonAsync("/api/v1/customer-success/upsell/opportunities",
            new { customerId = w.CustomerId, kind = "MISSING_PRODUCT", productId = await _kit.ProductIdAsync("XFLOW-PLATFORM") });
        owned.StatusCode.Should().Be((HttpStatusCode)422);
        (await owned.Content.ReadAsStringAsync()).Should().Contain("upsell_not_applicable");

        var after = await GetAsync(w.Staff, $"/api/v1/customer-success/upsell?customerId={w.CustomerId}&kind=MISSING_PRODUCT&pageSize=200");
        after.GetProperty("items").EnumerateArray().Should().NotContain(x => x.GetProperty("productId").GetInt64() == productId);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='UPSELL_OPPORTUNITY_CREATED' AND EntityId=@id", new { id = w.CustomerId }))
            .Should().Be(1);
    }
}
