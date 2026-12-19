using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;
using Xunit;

namespace XFlow.Crm.Tests.Reporting;

/// <summary>
/// Screens added with the menu restructure (module catalogue, contract appendices, webhook management, payment / automation settings)
/// and the new project-cost / on-time-resolution KPIs of the project and support dashboards.
/// </summary>
public class MenuPagesTests : IClassFixture<CrmApiFactory>
{
    private const string Today = "CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE)";
    private readonly CrmApiFactory _f;
    public MenuPagesTests(CrmApiFactory f) => _f = f;

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<HttpClient> NoRoleClientAsync() =>
        await _f.ClientForAsync(await _f.CreateUserAsync($"norole-{Guid.NewGuid():N}@test.local", roles: Array.Empty<string>()));

    private async Task<long> CustomerAsync(string name, long? owner = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name), @owner)", new { name, owner });
    }

    private async Task<long> ContractAsync(long customerId, long? owner, string status = "SIGNED")
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, TotalAmount, SignedAt, OwnerUserId)
OUTPUT INSERTED.Id VALUES (@customerId, N'HĐ', @status, 100000000, SYSUTCDATETIME(), @owner)", new { customerId, owner, status });
    }

    [Fact]
    public async Task Module_catalogue_lists_modules_of_all_products_with_filters()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        long moduleId;
        await using (var c = await _f.OpenAsync())
        {
            var product = await c.ExecuteScalarAsync<long>("SELECT Id FROM crm.Products WHERE Code = 'HRONLINE'");
            moduleId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.ProductModules (ProductId, Code, Name, IsActive) OUTPUT INSERTED.Id
VALUES (@product, 'MNU-PAYROLL', N'Tính lương menu-test', 1)", new { product });
            await c.ExecuteAsync("INSERT INTO crm.ProductModules (ProductId, Code, Name, IsActive) VALUES (@product, 'MNU-OLD', N'Module cũ menu-test', 0)", new { product });
            var cust = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'KH module', N'KH MODULE')");
            var contract = await c.ExecuteScalarAsync<long>("INSERT INTO sales.Contracts (CustomerId, Title, Status, TotalAmount) OUTPUT INSERTED.Id VALUES (@cust, N'K', 'SIGNED', 1)", new { cust });
            await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ModuleId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
LineSubTotal, LineDiscount, LineVat, LineTotal) VALUES (@contract, 1, @product, @moduleId, 'LICENSE', N'x', 1, N'gói', 1, 0, 0, 1, 0, 0, 1)", new { contract, product, moduleId });
        }

        var page = await Ok(await admin.GetAsync("/api/v1/product-modules?search=menu-test&pageSize=50"));
        page.GetProperty("total").GetInt32().Should().Be(2);
        var active = await Ok(await admin.GetAsync("/api/v1/product-modules?search=menu-test&isActive=true&productLine=HRONLINE"));
        active.GetProperty("total").GetInt32().Should().Be(1);
        var m = active.GetProperty("items")[0];
        m.GetProperty("id").GetInt64().Should().Be(moduleId);
        m.GetProperty("productCode").GetString().Should().Be("HRONLINE");
        m.GetProperty("contractCount").GetInt32().Should().Be(1);
        (await Ok(await admin.GetAsync("/api/v1/product-modules?search=menu-test&productLine=CONBASE"))).GetProperty("total").GetInt32().Should().Be(0);

        (await admin.GetAsync("/api/v1/product-modules?productLine=NOPE")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await (await NoRoleClientAsync()).GetAsync("/api/v1/product-modules")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Contract_appendix_list_spans_contracts_and_follows_the_data_scope()
    {
        var a = await _f.CreateUserAsync($"apx-a-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" });
        var b = await _f.CreateUserAsync($"apx-b-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" });
        var ka = await ContractAsync(await CustomerAsync("Appendix KH A", a), a);
        var kb = await ContractAsync(await CustomerAsync("Appendix KH B", b), b);
        await using (var c = await _f.OpenAsync())
        {
            const string sql = @"INSERT INTO sales.ContractAppendices (ContractId, AppendixNumber, Title, EffectiveDate, Reason, Status, ValueDelta)
VALUES (@k, @no, @title, @eff, N'Điều chỉnh', @status, @delta)";
            await c.ExecuteAsync(sql, new { k = ka, no = "PL-A1", title = "Bổ sung module", eff = new DateTime(2026, 5, 1), status = "APPROVED", delta = 10_000_000m });
            await c.ExecuteAsync(sql, new { k = ka, no = "PL-A2", title = "Gia hạn thời gian", eff = new DateTime(2026, 7, 1), status = "DRAFT", delta = 0m });
            await c.ExecuteAsync(sql, new { k = kb, no = "PL-B1", title = "Bổ sung người dùng", eff = new DateTime(2026, 6, 1), status = "PENDING_APPROVAL", delta = 5_000_000m });
        }
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var all = await Ok(await admin.GetAsync("/api/v1/contract-appendices?search=PL-&pageSize=50"));
        all.GetProperty("total").GetInt32().Should().Be(3);
        (await Ok(await admin.GetAsync("/api/v1/contract-appendices?search=PL-&status=APPROVED"))).GetProperty("total").GetInt32().Should().Be(1);
        (await Ok(await admin.GetAsync($"/api/v1/contract-appendices?contractId={ka}"))).GetProperty("total").GetInt32().Should().Be(2);
        var june = await Ok(await admin.GetAsync("/api/v1/contract-appendices?search=PL-&from=2026-06-01&to=2026-06-30"));
        june.GetProperty("total").GetInt32().Should().Be(1);
        june.GetProperty("items")[0].GetProperty("appendixNumber").GetString().Should().Be("PL-B1");
        june.GetProperty("items")[0].GetProperty("customerName").GetString().Should().Be("Appendix KH B");

        var own = await Ok(await (await _f.ClientForAsync(a)).GetAsync("/api/v1/contract-appendices?pageSize=50"));
        own.GetProperty("total").GetInt32().Should().Be(2);
        own.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("contractId").GetInt64()).Should().OnlyContain(id => id == ka);

        (await admin.GetAsync("/api/v1/contract-appendices?status=EVIL")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.GetAsync("/api/v1/contract-appendices?from=2026-06-02&to=2026-06-01")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await (await NoRoleClientAsync()).GetAsync("/api/v1/contract-appendices")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Webhook_management_lists_subscriptions_of_every_application_with_delivery_health()
    {
        long subId;
        await using (var c = await _f.OpenAsync())
        {
            var app = await c.ExecuteScalarAsync<long>("INSERT INTO intg.IntegrationApplications (Code, Name) OUTPUT INSERTED.Id VALUES ('menu-hooks', N'Website menu')");
            subId = await c.ExecuteScalarAsync<long>(@"INSERT INTO intg.WebhookSubscriptions (ApplicationId, Name, Url, SecretEnc, EventTypesCsv)
OUTPUT INSERTED.Id VALUES (@app, N'CRM → web', N'https://example.test/hook', N'x', 'lead.created,contract.signed')", new { app });
            await c.ExecuteAsync(@"INSERT INTO intg.WebhookSubscriptions (ApplicationId, Name, Url, SecretEnc, EventTypesCsv, IsActive)
VALUES (@app, N'Tắt', N'https://example.test/off', N'x', 'lead.created', 0)", new { app });
            const string log = @"INSERT INTO intg.IntegrationSyncLogs (ApplicationId, SubscriptionId, EventType, EntityType, EntityId, PayloadJson, PayloadHash, Status, SentAt, CreatedAt)
VALUES (@app, @subId, 'lead.created', 'LEAD', @e, N'{}', REPLICATE('a', 64 - LEN(@h)) + @h, @status, @sent, @created)";
            await c.ExecuteAsync(log, new { app, subId, e = 1, h = "1", status = "SENT", sent = (DateTime?)DateTime.UtcNow.AddDays(-1), created = DateTime.UtcNow.AddDays(-1) });
            await c.ExecuteAsync(log, new { app, subId, e = 2, h = "2", status = "FAILED", sent = (DateTime?)null, created = DateTime.UtcNow.AddHours(-2) });
            await c.ExecuteAsync(log, new { app, subId, e = 3, h = "3", status = "PENDING", sent = (DateTime?)null, created = DateTime.UtcNow.AddHours(-1) });
        }
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var list = await Ok(await admin.GetAsync("/api/v1/integration/webhook-subscriptions?search=menu-hooks"));
        list.GetArrayLength().Should().Be(2);
        var s = list.EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == subId);
        s.GetProperty("applicationCode").GetString().Should().Be("menu-hooks");
        s.GetProperty("eventTypes").GetArrayLength().Should().Be(2);
        s.GetProperty("pendingCount").GetInt32().Should().Be(1);
        s.GetProperty("failedCount").GetInt32().Should().Be(1);
        s.GetProperty("sentLast7Days").GetInt32().Should().Be(1);
        s.GetProperty("lastDeliveryStatus").GetString().Should().Be("PENDING");
        (await Ok(await admin.GetAsync("/api/v1/integration/webhook-subscriptions?search=menu-hooks&isActive=false"))).GetArrayLength().Should().Be(1);

        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync("/api/v1/integration/webhook-subscriptions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Payment_and_automation_settings_overviews_show_effective_configuration()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.PutAsJsonAsync("/api/v1/settings/reminders", new { paymentDueDays = new[] { 5, 2 }, notifyAccountants = false, defaultActivityReminderMinutes = 15 }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        long wfId;
        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync(@"INSERT INTO sales.BankTransactions (ExternalTransactionId, Amount, TransactionAt, Status) VALUES (N'menu-tx-1', 1000, SYSUTCDATETIME(), 'UNMATCHED')");
            wfId = await c.ExecuteScalarAsync<long>(@"INSERT INTO wf.Workflows (Code, Name, TriggerEvent, DefinitionJson, Status, MaxRunsPerEntityPerDay)
OUTPUT INSERTED.Id VALUES ('menu-limit-wf', N'Giới hạn chạy', 'lead.created', N'{}', 'ACTIVE', 2)");
            const string exec = @"INSERT INTO wf.WorkflowExecutions (WorkflowId, VersionNo, EntityType, EntityId, Status, Error, StartedAt)
VALUES (@wfId, 1, 'LEAD', 1, @status, @error, SYSUTCDATETIME())";
            await c.ExecuteAsync(exec, new { wfId, status = "COMPLETED", error = (string?)null });
            await c.ExecuteAsync(exec, new { wfId, status = "CANCELLED", error = "Skipped: MaxRunsPerEntityPerDay (2) reached for LEAD 1" });
            await c.ExecuteAsync(exec, new { wfId, status = "CANCELLED", error = "Skipped: causation depth 5 reached the limit of 5 (infinite loop protection)" });
        }

        var pay = await Ok(await admin.GetAsync("/api/v1/settings/payments"));
        pay.GetProperty("bankWebhookConfigured").GetBoolean().Should().BeFalse();
        pay.GetProperty("bankWebhookPath").GetString().Should().Be("/api/integration/v1/payments/bank-webhook");
        pay.GetProperty("unmatchedBankTransactions").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        pay.GetProperty("reminders").GetProperty("paymentDueDays").EnumerateArray().Select(x => x.GetInt32()).Should().Equal(5, 2);
        pay.GetProperty("reminders").GetProperty("notifyAccountants").GetBoolean().Should().BeFalse();
        pay.ToString().Should().NotContainEquivalentOf("secret\":");

        var auto = await Ok(await admin.GetAsync("/api/v1/automation/settings"));
        auto.GetProperty("maxCausationDepth").GetInt32().Should().Be(5);
        auto.GetProperty("defaultMaxRunsPerEntityPerDay").GetInt32().Should().Be(5);
        auto.GetProperty("workersEnabled").GetBoolean().Should().BeFalse();
        var wf = auto.GetProperty("workflows").EnumerateArray().Single(w => w.GetProperty("id").GetInt64() == wfId);
        wf.GetProperty("maxRunsPerEntityPerDay").GetInt32().Should().Be(2);
        wf.GetProperty("runsLast24h").GetInt32().Should().Be(1);
        wf.GetProperty("skippedByLimitLast24h").GetInt32().Should().Be(1);
        wf.GetProperty("skippedByDepthLast24h").GetInt32().Should().Be(1);

        var none = await NoRoleClientAsync();
        (await none.GetAsync("/api/v1/settings/payments")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await none.GetAsync("/api/v1/automation/settings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Project_dashboard_reports_budget_vs_actual_cost_and_support_dashboard_on_time_resolution()
    {
        var cust = await CustomerAsync("KH chi phí");
        await using (var c = await _f.OpenAsync())
        {
            const string prj = @"INSERT INTO prj.Projects (Name, CustomerId, ProductLine, Status, Budget, PlannedEndDate) OUTPUT INSERTED.Id
VALUES (@name, @cust, 'HRONLINE', @status, @budget, DATEADD(DAY, 30, " + Today + "))";
            var p1 = await c.ExecuteScalarAsync<long>(prj, new { name = "P1", cust, status = "CONFIGURATION", budget = (decimal?)100_000_000m });
            var p2 = await c.ExecuteScalarAsync<long>(prj, new { name = "P2", cust, status = "KICKOFF", budget = (decimal?)null });
            var p3 = await c.ExecuteScalarAsync<long>(prj, new { name = "P3", cust, status = "COMPLETED", budget = (decimal?)50_000_000m });
            const string cost = "INSERT INTO prj.ProjectCostEntries (ProjectId, EntryDate, Category, Amount, Description) VALUES (@p, " + Today + ", 'LABOR', @amount, N'x')";
            await c.ExecuteAsync(cost, new { p = p1, amount = 70_000_000m });
            await c.ExecuteAsync(cost, new { p = p1, amount = 50_000_000m });
            await c.ExecuteAsync(cost, new { p = p2, amount = 10_000_000m });
            await c.ExecuteAsync(cost, new { p = p3, amount = 99_000_000m });

            const string ticket = @"INSERT INTO sup.Tickets (CustomerId, TicketType, Title, Description, Priority, Status, ResolvedAt, ResolutionBreached)
VALUES (@cust, 'SUPPORT', N't', N'd', 'MEDIUM', 'RESOLVED', DATEADD(DAY, -@days, SYSUTCDATETIME()), @breached)";
            await c.ExecuteAsync(ticket, new { cust, days = 1, breached = false });
            await c.ExecuteAsync(ticket, new { cust, days = 2, breached = false });
            await c.ExecuteAsync(ticket, new { cust, days = 3, breached = true });
            await c.ExecuteAsync(ticket, new { cust, days = 45, breached = true });   // outside the 30-day window
        }

        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");   // projects.view + projects.costs.view + tickets.view, organisation-wide
        var d = await Ok(await exec.GetAsync("/api/v1/dashboard/delivery"));
        var costs = d.GetProperty("projects").GetProperty("costs");
        costs.GetProperty("projects").GetInt32().Should().Be(2);
        costs.GetProperty("budgetedProjects").GetInt32().Should().Be(1);
        costs.GetProperty("budget").GetDecimal().Should().Be(100_000_000m);
        costs.GetProperty("actualCost").GetDecimal().Should().Be(130_000_000m);
        costs.GetProperty("variance").GetDecimal().Should().Be(20_000_000m);
        costs.GetProperty("budgetUsedPercent").GetDecimal().Should().Be(120m);
        costs.GetProperty("overBudgetProjects").GetInt32().Should().Be(1);
        var sup = d.GetProperty("support");
        sup.GetProperty("resolvedLast30Days").GetInt32().Should().Be(3);
        sup.GetProperty("resolvedOnTimeLast30Days").GetInt32().Should().Be(2);
        sup.GetProperty("onTimeResolutionRateLast30Days").GetDecimal().Should().Be(66.7m);

        var (_, salesManager) = await _f.LoginAsAsync("SALES_MANAGER");   // projects.view without projects.costs.view
        var noCost = await Ok(await salesManager.GetAsync("/api/v1/dashboard/delivery?section=projects"));
        noCost.GetProperty("projects").GetProperty("costs").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
