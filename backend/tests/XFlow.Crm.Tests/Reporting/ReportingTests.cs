using XFlow.Crm.Core.Common;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Reporting;

/// <summary>
/// Dashboard / report numbers are asserted against data inserted directly into the database
/// (period 2026-03-01 .. 2026-03-31 unless stated otherwise).
/// </summary>
public partial class ReportingTests : IClassFixture<CrmApiFactory>
{
    private const string March = "from=2026-03-01&to=2026-03-31";
    private static readonly ConcurrentDictionary<string, Lazy<Task<Seed>>> Seeds = new();
    private readonly CrmApiFactory _f;
    public ReportingTests(CrmApiFactory f) => _f = f;

    private sealed record Seed(long StaffA, long StaffB, long Manager, HttpClient ManagerClient, HttpClient StaffAClient, HttpClient StaffBClient);

    private Task<Seed> SeedAsync() => Seeds.GetOrAdd(_f.DatabaseName, _ => new Lazy<Task<Seed>>(() => CreateSeedAsync(_f))).Value;

    private static async Task<Seed> CreateSeedAsync(CrmApiFactory f)
    {
        var a = await f.CreateUserAsync($"sales-a-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" }, fullName: "Sales A");
        var b = await f.CreateUserAsync($"sales-b-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" }, fullName: "Sales B");
        var m = await f.CreateUserAsync($"manager-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_MANAGER" }, fullName: "Manager");
        await using var c = await f.OpenAsync();
        var today = VietnamTime.Today(DateTime.UtcNow);

        async Task<long> Id(string sql, object p) => await c.ExecuteScalarAsync<long>(sql, p);
        long Product(string code) => c.ExecuteScalar<long>("SELECT Id FROM crm.Products WHERE Code = @code", new { code });

        var c1 = await Id("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId, Status) OUTPUT INSERTED.Id VALUES (N'Khách A', N'khach a', @a, 'ACTIVE')", new { a });
        var c2 = await Id("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId) OUTPUT INSERTED.Id VALUES (N'Khách B', N'khach b', @b)", new { b });

        const string lead = @"INSERT INTO crm.Leads (FullName, OwnerUserId, SourceChannel, SourceWebsite, Status, Grade, ProductLine, RequestType, UtmSource, UtmCampaign, CreatedAt)
OUTPUT INSERTED.Id VALUES (@n, @o, @ch, @web, @st, @g, @pl, @rt, @us, @uc, @at)";
        await Id(lead, new { n = "L1", o = a, ch = "WEBSITE", web = "hronline", st = "QUALIFIED", g = "HOT", pl = "HRONLINE", rt = "DEMO", us = "google", uc = "spring", at = new DateTime(2026, 3, 2) });
        var l2 = await Id(lead, new { n = "L2", o = a, ch = "WEBSITE", web = "hronline", st = "CONVERTED", g = "WARM", pl = "HRONLINE", rt = "PRICING", us = (string?)null, uc = (string?)null, at = new DateTime(2026, 3, 3) });
        await Id(lead, new { n = "L3", o = b, ch = "MANUAL", web = (string?)null, st = "NEW", g = "COLD", pl = "CONBASE", rt = "MANUAL", us = (string?)null, uc = (string?)null, at = new DateTime(2026, 3, 4) });
        await Id(lead, new { n = "L4", o = b, ch = "MANUAL", web = (string?)null, st = "NEW", g = "COLD", pl = "CONBASE", rt = "MANUAL", us = (string?)null, uc = (string?)null, at = new DateTime(2026, 2, 4) });

        const string opp = @"INSERT INTO crm.Opportunities (Name, CustomerId, LeadId, ProductId, Stage, EstimatedValue, Probability, OwnerUserId, CreatedAt, ClosedAt)
OUTPUT INSERTED.Id VALUES (@n, @cu, @l, @p, @s, @v, @pr, @o, @at, @closed)";
        var o1 = await Id(opp, new { n = "O1", cu = c1, l = (long?)l2, p = Product("HRONLINE"), s = "WON", v = 100_000_000m, pr = 100, o = a, at = new DateTime(2026, 3, 5), closed = (DateTime?)new DateTime(2026, 3, 20) });
        await Id(opp, new { n = "O2", cu = c1, l = (long?)null, p = Product("HRONLINE"), s = "NEGOTIATION", v = 50_000_000m, pr = 70, o = a, at = new DateTime(2026, 3, 10), closed = (DateTime?)null });
        await Id(opp, new { n = "O3", cu = c2, l = (long?)null, p = Product("CONBASE"), s = "DEMO", v = 20_000_000m, pr = 45, o = b, at = new DateTime(2026, 2, 1), closed = (DateTime?)null });
        await Id(opp, new { n = "O4", cu = c2, l = (long?)null, p = Product("CONBASE"), s = "LOST", v = 30_000_000m, pr = 0, o = b, at = new DateTime(2026, 2, 2), closed = (DateTime?)new DateTime(2026, 3, 15) });
        await c.ExecuteAsync("UPDATE crm.Leads SET ConvertedOpportunityId = @o1 WHERE Id = @l2", new { o1, l2 });

        const string contract = @"INSERT INTO sales.Contracts (CustomerId, Title, Status, TotalAmount, SignedAt, OwnerUserId, MaintenanceEndDate)
OUTPUT INSERTED.Id VALUES (@cu, @t, @s, @total, @signed, @o, @mEnd)";
        var k1 = await Id(contract, new { cu = c1, t = "K1", s = "SIGNED", total = 110_000_000m, signed = (DateTime?)new DateTime(2026, 3, 21), o = a, mEnd = (DateTime?)today.AddDays(30) });
        var k2 = await Id(contract, new { cu = c2, t = "K2", s = "IN_PROGRESS", total = 40_000_000m, signed = (DateTime?)new DateTime(2026, 3, 5), o = b, mEnd = (DateTime?)today.AddDays(120) });
        await Id(contract, new { cu = c2, t = "K3", s = "PENDING_SIGNATURE", total = 15_000_000m, signed = (DateTime?)null, o = b, mEnd = (DateTime?)null });
        await Id(contract, new { cu = c1, t = "K4", s = "SIGNED", total = 7_000_000m, signed = (DateTime?)new DateTime(2026, 1, 10), o = a, mEnd = (DateTime?)null });

        // renewable service terms: maintenance of K1 (30 days) and hosting of K2 (60 days) are up for renewal; K2 support (120 days) and a cancelled term are not
        const string term = @"INSERT INTO sales.ServiceTerms (ContractId, TermType, Name, StartDate, EndDate, BillingCycle, Status, CancelReason, RenewalPrice)
VALUES (@k, @type, N'term', @start, @end, @cycle, @st, @reason, @price)";
        await c.ExecuteAsync(term, new { k = k1, type = "LICENSE_MAINTENANCE", start = today.AddYears(-1), end = today.AddDays(30), cycle = "ANNUAL", st = "ACTIVE", reason = (string?)null, price = 12_000_000m });
        await c.ExecuteAsync(term, new { k = k2, type = "HOSTING", start = today.AddYears(-1), end = today.AddDays(60), cycle = "ANNUAL", st = "ACTIVE", reason = (string?)null, price = 6_000_000m });
        await c.ExecuteAsync(term, new { k = k2, type = "SUPPORT", start = today.AddYears(-1), end = today.AddDays(120), cycle = "ANNUAL", st = "ACTIVE", reason = (string?)null, price = 3_000_000m });
        await c.ExecuteAsync(term, new { k = k1, type = "HOSTING", start = today.AddYears(-1), end = today.AddDays(10), cycle = "ANNUAL", st = "CANCELLED", reason = "stop", price = 1m });

        const string item = @"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
LineSubTotal, LineDiscount, LineVat, LineTotal) VALUES (@k, @no, @p, @type, N'item', 1, N'gói', @v, 0, 0, @v, 0, 0, @v)";
        await c.ExecuteAsync(item, new { k = k1, no = 1, p = Product("HRONLINE"), type = "LICENSE", v = 100_000_000m });
        await c.ExecuteAsync(item, new { k = k1, no = 2, p = Product("SVC-TRAINING"), type = "TRAINING", v = 10_000_000m });
        await c.ExecuteAsync(item, new { k = k2, no = 1, p = Product("CONBASE"), type = "LICENSE", v = 40_000_000m });

        const string sched = @"INSERT INTO sales.PaymentSchedules (ContractId, InstallmentNo, Name, Amount, PaidAmount, Status, DueDate)
VALUES (@k, @no, @n, @amt, @paid, @s, @due)";
        await c.ExecuteAsync(sched, new { k = k1, no = 1, n = "Đợt 1", amt = 55_000_000m, paid = 55_000_000m, s = "PAID", due = today.AddDays(-40) });
        await c.ExecuteAsync(sched, new { k = k1, no = 2, n = "Đợt 2", amt = 55_000_000m, paid = 0m, s = "PENDING", due = today.AddDays(-10) });
        await c.ExecuteAsync(sched, new { k = k2, no = 1, n = "Đợt 1", amt = 40_000_000m, paid = 10_000_000m, s = "PARTIAL", due = today.AddDays(20) });

        const string pay = "INSERT INTO sales.Payments (ContractId, CustomerId, Amount, PaidAt, Status) VALUES (@k, @cu, @amt, @at, @s)";
        await c.ExecuteAsync(pay, new { k = k1, cu = c1, amt = 55_000_000m, at = new DateTime(2026, 3, 25), s = "CONFIRMED" });
        await c.ExecuteAsync(pay, new { k = k2, cu = c2, amt = 10_000_000m, at = new DateTime(2026, 3, 28), s = "CONFIRMED" });
        await c.ExecuteAsync(pay, new { k = k2, cu = c2, amt = 5_000_000m, at = new DateTime(2026, 3, 29), s = "PENDING_CONFIRMATION" });

        const string quote = "INSERT INTO sales.Quotations (CustomerId, Title, Status, IssueDate, TotalAmount, OwnerUserId) VALUES (@cu, N'Q', @s, @d, @t, @o)";
        await c.ExecuteAsync(quote, new { cu = c1, s = "SENT", d = new DateTime(2026, 3, 3), t = 60_000_000m, o = a });
        await c.ExecuteAsync(quote, new { cu = c2, s = "DRAFT", d = new DateTime(2026, 3, 4), t = 10_000_000m, o = b });

        const string task = "INSERT INTO crm.Tasks (Title, AssigneeUserId, Status, DueAt) VALUES (N'T', @u, @s, @due)";
        await c.ExecuteAsync(task, new { u = a, s = "OPEN", due = DateTime.UtcNow.AddDays(-1) });
        await c.ExecuteAsync(task, new { u = b, s = "IN_PROGRESS", due = DateTime.UtcNow.AddDays(1) });
        await c.ExecuteAsync(task, new { u = a, s = "DONE", due = DateTime.UtcNow.AddDays(-3) });

        const string msg = "INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, Status, Cost, CreatedAt) VALUES (@ch, 'TRANSACTIONAL', N'x', @s, @cost, @at)";
        await c.ExecuteAsync(msg, new { ch = "EMAIL", s = "SENT", cost = (decimal?)null, at = new DateTime(2026, 3, 6) });
        await c.ExecuteAsync(msg, new { ch = "EMAIL", s = "SENT", cost = (decimal?)null, at = new DateTime(2026, 3, 7) });
        await c.ExecuteAsync(msg, new { ch = "ZALO", s = "FAILED", cost = (decimal?)500m, at = new DateTime(2026, 3, 8) });
        await c.ExecuteAsync(msg, new { ch = "ZALO", s = "SENT", cost = (decimal?)300m, at = new DateTime(2026, 4, 8) }); // outside period

        return new Seed(a, b, m, await f.ClientForAsync(m), await f.ClientForAsync(a), await f.ClientForAsync(b));
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Executive_dashboard_returns_exact_company_kpis()
    {
        var s = await SeedAsync();
        var d = await Json(await s.ManagerClient.GetAsync($"/api/v1/dashboard/executive?{March}"));

        d.GetProperty("leads").GetProperty("total").GetInt32().Should().Be(4);
        d.GetProperty("leads").GetProperty("newInPeriod").GetInt32().Should().Be(3);
        d.GetProperty("leads").GetProperty("qualified").GetInt32().Should().Be(1);
        d.GetProperty("leads").GetProperty("hot").GetInt32().Should().Be(1);
        d.GetProperty("customers").GetProperty("total").GetInt32().Should().Be(2);
        d.GetProperty("customers").GetProperty("active").GetInt32().Should().Be(1);
        var o = d.GetProperty("opportunities");
        o.GetProperty("openCount").GetInt32().Should().Be(2);
        o.GetProperty("pipelineValue").GetDecimal().Should().Be(70_000_000m);
        o.GetProperty("weightedValue").GetDecimal().Should().Be(44_000_000m);
        var r = d.GetProperty("revenue");
        r.GetProperty("signedContracts").GetInt32().Should().Be(2);
        r.GetProperty("signedRevenue").GetDecimal().Should().Be(150_000_000m);
        r.GetProperty("collectedRevenue").GetDecimal().Should().Be(65_000_000m);
        var rec = d.GetProperty("receivables");
        rec.GetProperty("outstanding").GetDecimal().Should().Be(85_000_000m);
        rec.GetProperty("overdue").GetDecimal().Should().Be(55_000_000m);
        rec.GetProperty("overdueInstallments").GetInt32().Should().Be(1);
        d.GetProperty("quotationsAwaitingResponse").GetProperty("count").GetInt32().Should().Be(1);
        d.GetProperty("quotationsAwaitingResponse").GetProperty("amount").GetDecimal().Should().Be(60_000_000m);
        d.GetProperty("contractsAwaitingSignature").GetProperty("count").GetInt32().Should().Be(1);
        d.GetProperty("contractsAwaitingSignature").GetProperty("amount").GetDecimal().Should().Be(15_000_000m);
        d.GetProperty("tasks").GetProperty("open").GetInt32().Should().Be(2);
        d.GetProperty("tasks").GetProperty("overdue").GetInt32().Should().Be(1);
        d.GetProperty("contractsUpForRenewal").GetInt32().Should().Be(2);
        d.GetProperty("renewalTermsExpiringIn90Days").GetInt32().Should().Be(2);
        // modules that are not built yet are not reported as zeros
        d.TryGetProperty("projects", out _).Should().BeFalse();
        d.TryGetProperty("tickets", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Sales_staff_only_sees_own_numbers()
    {
        var s = await SeedAsync();
        var d = await Json(await s.StaffAClient.GetAsync($"/api/v1/dashboard/executive?{March}"));
        d.GetProperty("leads").GetProperty("total").GetInt32().Should().Be(2);
        d.GetProperty("opportunities").GetProperty("openCount").GetInt32().Should().Be(1);
        d.GetProperty("opportunities").GetProperty("weightedValue").GetDecimal().Should().Be(35_000_000m);
        d.GetProperty("revenue").GetProperty("signedRevenue").GetDecimal().Should().Be(110_000_000m);
        d.GetProperty("revenue").GetProperty("collectedRevenue").GetDecimal().Should().Be(55_000_000m);
        d.GetProperty("receivables").GetProperty("outstanding").GetDecimal().Should().Be(55_000_000m);
        d.GetProperty("contractsAwaitingSignature").GetProperty("count").GetInt32().Should().Be(0);
        d.GetProperty("tasks").GetProperty("open").GetInt32().Should().Be(1);

        // staff B cannot widen the scope with ownerUserId
        var rep = await Json(await s.StaffBClient.GetAsync($"/api/v1/reports/sales-by-owner?{March}&ownerUserId={s.StaffA}"));
        rep.GetProperty("rows").GetArrayLength().Should().Be(0);
        var own = await Json(await s.StaffBClient.GetAsync($"/api/v1/reports/sales-by-owner?{March}"));
        own.GetProperty("rows").GetArrayLength().Should().Be(1);
        own.GetProperty("rows")[0].GetProperty("ownerName").GetString().Should().Be("Sales B");
        own.GetProperty("totals").GetProperty("signedAmount").GetDecimal().Should().Be(40_000_000m);
    }

    [Fact]
    public async Task Sales_dashboard_aggregates_revenue_conversion_and_pipeline()
    {
        var s = await SeedAsync();
        var d = await Json(await s.ManagerClient.GetAsync($"/api/v1/dashboard/sales?{March}"));

        var owners = d.GetProperty("revenueByOwner").EnumerateArray().ToList();
        owners.Should().HaveCount(2);
        var a = owners.Single(x => x.GetProperty("ownerUserId").GetInt64() == s.StaffA);
        a.GetProperty("signedAmount").GetDecimal().Should().Be(110_000_000m);
        a.GetProperty("collectedAmount").GetDecimal().Should().Be(55_000_000m);
        a.GetProperty("contractCount").GetInt32().Should().Be(1);
        var b = owners.Single(x => x.GetProperty("ownerUserId").GetInt64() == s.StaffB);
        b.GetProperty("signedAmount").GetDecimal().Should().Be(40_000_000m);
        b.GetProperty("collectedAmount").GetDecimal().Should().Be(10_000_000m);

        var products = d.GetProperty("revenueByProduct").EnumerateArray().ToDictionary(x => x.GetProperty("productCode").GetString()!, x => x.GetProperty("amount").GetDecimal());
        products.Should().BeEquivalentTo(new Dictionary<string, decimal> { ["HRONLINE"] = 100_000_000m, ["CONBASE"] = 40_000_000m, ["SVC-TRAINING"] = 10_000_000m });

        var months = d.GetProperty("revenueByMonth").EnumerateArray().ToList();
        months.Should().HaveCount(1);
        months[0].GetProperty("month").GetString().Should().Be("2026-03");
        months[0].GetProperty("signedAmount").GetDecimal().Should().Be(150_000_000m);
        months[0].GetProperty("collectedAmount").GetDecimal().Should().Be(65_000_000m);

        var conv = d.GetProperty("conversion");
        conv.GetProperty("leadsCreated").GetInt32().Should().Be(3);
        conv.GetProperty("leadsConverted").GetInt32().Should().Be(1);
        conv.GetProperty("opportunitiesCreated").GetInt32().Should().Be(2);
        conv.GetProperty("opportunitiesWon").GetInt32().Should().Be(1);
        conv.GetProperty("leadToOpportunityRate").GetDecimal().Should().Be(33.33m);

        var wl = d.GetProperty("winLoss");
        wl.GetProperty("wonCount").GetInt32().Should().Be(1);
        wl.GetProperty("wonValue").GetDecimal().Should().Be(100_000_000m);
        wl.GetProperty("lostCount").GetInt32().Should().Be(1);
        wl.GetProperty("winRate").GetDecimal().Should().Be(50m);

        var stages = d.GetProperty("pipelineByStage").EnumerateArray().ToDictionary(x => x.GetProperty("stage").GetString()!);
        stages["NEGOTIATION"].GetProperty("value").GetDecimal().Should().Be(50_000_000m);
        stages["DEMO"].GetProperty("weightedValue").GetDecimal().Should().Be(9_000_000m);
        stages["NEW"].GetProperty("count").GetInt32().Should().Be(0);

        var quotes = d.GetProperty("quotations").EnumerateArray().ToDictionary(x => x.GetProperty("status").GetString()!, x => x.GetProperty("amount").GetDecimal());
        quotes.Should().BeEquivalentTo(new Dictionary<string, decimal> { ["SENT"] = 60_000_000m, ["DRAFT"] = 10_000_000m });

        var web = d.GetProperty("leadSourceEffectiveness").EnumerateArray().Single(x => x.GetProperty("sourceChannel").GetString() == "WEBSITE");
        web.GetProperty("leads").GetInt32().Should().Be(2);
        web.GetProperty("qualified").GetInt32().Should().Be(2);
        web.GetProperty("converted").GetInt32().Should().Be(1);
        web.GetProperty("wonLeads").GetInt32().Should().Be(1);
        web.GetProperty("wonValue").GetDecimal().Should().Be(100_000_000m);

        // product line filter keeps contracts containing that product line only
        var con = await Json(await s.ManagerClient.GetAsync($"/api/v1/dashboard/sales?{March}&productLine=CONBASE"));
        con.GetProperty("revenueByOwner").EnumerateArray().Sum(x => x.GetProperty("signedAmount").GetDecimal()).Should().Be(40_000_000m);
        con.GetProperty("conversion").GetProperty("leadsCreated").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Marketing_dashboard_groups_leads_and_message_delivery()
    {
        var s = await SeedAsync();
        var d = await Json(await s.ManagerClient.GetAsync($"/api/v1/dashboard/marketing?{March}"));
        d.GetProperty("totalLeads").GetInt32().Should().Be(3);
        var utm = d.GetProperty("byUtmCampaign").EnumerateArray().Single();
        utm.GetProperty("utmCampaign").GetString().Should().Be("spring");
        utm.GetProperty("leads").GetInt32().Should().Be(1);
        d.GetProperty("byWebsite").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "hronline").GetProperty("leads").GetInt32().Should().Be(2);
        d.GetProperty("byRequestType").GetArrayLength().Should().Be(3);
        var delivery = d.GetProperty("messageDelivery").EnumerateArray().ToList();
        delivery.Should().HaveCount(2);
        delivery.Single(x => x.GetProperty("channel").GetString() == "EMAIL").GetProperty("count").GetInt32().Should().Be(2);
        delivery.Single(x => x.GetProperty("channel").GetString() == "ZALO").GetProperty("cost").GetDecimal().Should().Be(500m);

        // own-scope users do not see organisation-wide delivery stats
        var own = await Json(await s.StaffAClient.GetAsync($"/api/v1/dashboard/marketing?{March}"));
        own.GetProperty("messageDelivery").ValueKind.Should().Be(JsonValueKind.Null);
        own.GetProperty("totalLeads").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Reports_return_json_totals_and_xlsx_exports()
    {
        var s = await SeedAsync();
        var json = await Json(await s.ManagerClient.GetAsync($"/api/v1/reports/revenue-by-month?{March}"));
        json.GetProperty("totals").GetProperty("signedAmount").GetDecimal().Should().Be(150_000_000m);
        json.GetProperty("columns").GetArrayLength().Should().Be(4);

        var pipeline = await Json(await s.ManagerClient.GetAsync("/api/v1/reports/pipeline"));
        pipeline.GetProperty("totals").GetProperty("weightedValue").GetDecimal().Should().Be(44_000_000m);

        var rec = await Json(await s.ManagerClient.GetAsync("/api/v1/reports/receivables"));
        rec.GetProperty("rows").GetArrayLength().Should().Be(2);
        rec.GetProperty("totals").GetProperty("remainingAmount").GetDecimal().Should().Be(85_000_000m);
        rec.GetProperty("totals").GetProperty("overdueAmount").GetDecimal().Should().Be(55_000_000m);
        rec.GetProperty("rows")[0].GetProperty("daysOverdue").GetInt32().Should().Be(10);

        var res = await s.ManagerClient.GetAsync($"/api/v1/reports/sales-by-product?{March}&format=xlsx");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        await using var stream = await res.Content.ReadAsStreamAsync();
        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheet(1);
        ws.Cell(4, 2).GetString().Should().Be("Sản phẩm");
        ws.Cell(5, 1).GetString().Should().Be("HRONLINE");
        ws.Cell(5, 6).GetValue<decimal>().Should().Be(100_000_000m);
        ws.Cell(8, 6).GetValue<decimal>().Should().Be(150_000_000m); // totals row

        (await s.ManagerClient.GetAsync("/api/v1/reports/unknown-report")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.ManagerClient.GetAsync($"/api/v1/reports/pipeline?format=csv")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var pdf = await s.ManagerClient.GetAsync($"/api/v1/reports/pipeline?format=pdf");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        (await pdf.Content.ReadAsByteArrayAsync()).Take(4).Should().Equal((byte)'%', (byte)'P', (byte)'D', (byte)'F');
        (await s.ManagerClient.GetAsync($"/api/v1/dashboard/sales?productLine=NOPE")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Permissions_are_enforced()
    {
        await SeedAsync();
        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");   // dashboard.view but no receivables.view
        (await marketing.GetAsync("/api/v1/reports/receivables")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var exec = await Json(await marketing.GetAsync($"/api/v1/dashboard/executive?{March}"));
        exec.GetProperty("receivables").ValueKind.Should().Be(JsonValueKind.Null);

        var (_, dev) = await _f.LoginAsAsync("DEVELOPER");               // no dashboard.view
        (await dev.GetAsync("/api/v1/dashboard/executive")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await dev.GetAsync("/api/v1/reports/pipeline")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _f.CreateClient().GetAsync("/api/v1/dashboard/sales")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Dashboards_work_on_default_period_without_data_errors()
    {
        var s = await SeedAsync();
        (await s.ManagerClient.GetAsync("/api/v1/dashboard/executive")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.ManagerClient.GetAsync("/api/v1/dashboard/sales")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.ManagerClient.GetAsync("/api/v1/dashboard/marketing")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.ManagerClient.GetAsync("/api/v1/dashboard/sales?from=2026-03-31&to=2026-03-01")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
