using XFlow.Crm.Core.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Sales;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Review;

/// <summary>Opportunity transition rules (R08/P2), one active contract per deal (R11), instalment splits (P7).</summary>
public class ReviewFixesSalesTests : IClassFixture<SalesConfiguredApiFactory>
{
    private readonly SalesConfiguredApiFactory _f;
    private readonly SalesTestKit _kit;
    public ReviewFixesSalesTests(SalesConfiguredApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static Task<HttpResponseMessage> StageAsync(HttpClient c, long id, string stage, string? note = null, string? reason = null) =>
        c.PostAsJsonAsync($"/api/v1/opportunities/{id}/stage", new { stage, note, winLossReason = reason });

    private static async Task ExpectAsync(HttpResponseMessage res, HttpStatusCode status, string? code = null)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(status, body);
        if (code is not null) body.Should().Contain($"\"{code}\"");
    }

    [Fact]
    public async Task Reopening_a_closed_deal_needs_the_reopen_permission_and_a_reason()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty Mở Lại", null, staffId);
        var opp = await _kit.InsertOpportunityAsync(customerId, staffId, "NEGOTIATION");

        await ExpectAsync(await StageAsync(staff, opp, "LOST", reason: "Khách chọn đối thủ"), HttpStatusCode.OK);
        await ExpectAsync(await StageAsync(staff, opp, "NEGOTIATION", note: "Khách quay lại"), HttpStatusCode.Forbidden);
        await ExpectAsync(await StageAsync(manager, opp, "NEGOTIATION"), HttpStatusCode.BadRequest);
        var reopened = await ReadAsync(await StageAsync(manager, opp, "NEGOTIATION", note: "Khách quay lại đàm phán"));
        reopened.GetProperty("stage").GetString().Should().Be("NEGOTIATION");
        reopened.GetProperty("probability").GetInt32().Should().Be(70);
        reopened.GetProperty("stageHistory").EnumerateArray().Last().GetProperty("note").GetString().Should().Be("Khách quay lại đàm phán");
    }

    [Fact]
    public async Task A_won_deal_with_a_live_contract_cannot_be_reopened_and_a_closed_deal_keeps_its_probability()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customerId = await _kit.InsertCustomerAsync("Công ty Đã Thắng", null);
        var opp = await _kit.InsertOpportunityAsync(customerId, null, "AWAITING_SIGNATURE");
        await ExpectAsync(await StageAsync(admin, opp, "WON", reason: "Khách ký"), HttpStatusCode.OK);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync(@"INSERT INTO sales.Contracts (CustomerId, OpportunityId, Title, Status, TotalAmount, StartDate)
VALUES (@customerId, @opp, N'HĐ đã ký', 'SIGNED', 1000, CAST(SYSUTCDATETIME() AS DATE))", new { customerId, opp });

        await ExpectAsync(await StageAsync(admin, opp, "NEGOTIATION", note: "Đàm phán lại"), HttpStatusCode.UnprocessableEntity, "opportunity_has_contract");
        await ExpectAsync(await StageAsync(admin, opp, "LOST", note: "Huỷ", reason: "Huỷ"), HttpStatusCode.UnprocessableEntity, "opportunity_has_contract");

        var current = await GetAsync(admin, $"/api/v1/opportunities/{opp}");
        var update = await admin.PutAsJsonAsync($"/api/v1/opportunities/{opp}", new
        {
            name = "Triển khai xFlow AI", customerId, probability = 40, rowVersion = current.GetProperty("rowVersion").GetString()
        });
        await ExpectAsync(update, HttpStatusCode.UnprocessableEntity, "probability_locked");
    }

    [Fact]
    public async Task Concurrent_won_requests_close_the_deal_once()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customerId = await _kit.InsertCustomerAsync("Công ty Song Song", null);
        var opp = await _kit.InsertOpportunityAsync(customerId, null, "NEGOTIATION");
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => StageAsync(admin, opp, "WON", reason: "Khách ký")));
        results.Count(r => r.IsSuccessStatusCode).Should().Be(1);
        results.Where(r => !r.IsSuccessStatusCode).Should().OnlyContain(r => r.StatusCode == HttpStatusCode.UnprocessableEntity);
        (await _kit.EventCountAsync("opportunity.won", "OPPORTUNITY", opp)).Should().Be(1);
    }

    [Fact]
    public async Task Signing_a_contract_whose_opportunity_is_lost_is_refused()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customerId = await _kit.InsertCustomerAsync("Công ty Đã Thua", "kt@dathua.vn", staffId);
        var opp = await _kit.InsertOpportunityAsync(customerId, staffId, "QUOTING");
        var licence = await _kit.ProductIdAsync("XFLOW-PLATFORM");
        var qid = (await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, opp, licenceProductId: licence), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/quotations/{qid}/submit");
        await PostAsync(manager, $"/api/v1/quotations/{qid}/approve", new { note = "OK" });
        var cid = (await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), installments = new[] { new { name = "Đợt 1", percent = 100m, isDeploymentTrigger = true } }
        }, HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/contracts/{cid}/submit");
        await PostAsync(manager, $"/api/v1/contracts/{cid}/approve");
        await ExpectAsync(await StageAsync(admin, opp, "LOST", reason: "Khách dừng dự án"), HttpStatusCode.OK);

        var sign = await manager.PostAsJsonAsync($"/api/v1/contracts/{cid}/sign", new { signedAt = DateTime.UtcNow, signedByCustomer = "A", signedByCompany = "B" });
        await ExpectAsync(sign, HttpStatusCode.UnprocessableEntity, "opportunity_lost");
        (await GetAsync(manager, $"/api/v1/contracts/{cid}")).GetProperty("status").GetString().Should().Be("PENDING_SIGNATURE");
    }
}

public class ReviewFixesQuotationGroupTests : IClassFixture<SalesConfiguredApiFactory>
{
    private readonly SalesConfiguredApiFactory _f;
    private readonly SalesTestKit _kit;
    public ReviewFixesQuotationGroupTests(SalesConfiguredApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    [Fact]
    public async Task A_contracted_quotation_cannot_be_revised_until_its_contract_is_cancelled()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty Một Hợp Đồng", "kt@mothopdong.vn", staffId);
        var licence = await _kit.ProductIdAsync("XFLOW-PLATFORM");
        var installments = new[] { new { name = "Đợt 1", percent = 100m, isDeploymentTrigger = true } };
        var q1 = (await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, null, licenceProductId: licence), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/quotations/{q1}/submit");
        await PostAsync(manager, $"/api/v1/quotations/{q1}/approve", new { note = "OK" });
        var c1 = (await PostAsync(staff, "/api/v1/contracts/from-quotation", new { quotationId = q1, startDate = VietnamTime.Today(DateTime.UtcNow), installments },
            HttpStatusCode.Created)).GetProperty("id").GetInt64();

        var refused = await PostAsync(staff, $"/api/v1/quotations/{q1}/new-version", null, HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().Should().Be("quotation_already_contracted");

        await PostAsync(staff, $"/api/v1/contracts/{c1}/status", new { status = "CANCELLED", reason = "Khách đổi phạm vi" });
        var q2 = (await PostAsync(staff, $"/api/v1/quotations/{q1}/new-version")).GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/quotations/{q2}/submit");
        await PostAsync(manager, $"/api/v1/quotations/{q2}/approve", new { note = "OK" });
        await PostAsync(staff, "/api/v1/contracts/from-quotation", new { quotationId = q2, startDate = VietnamTime.Today(DateTime.UtcNow), installments }, HttpStatusCode.Created);
        await PostAsync(staff, $"/api/v1/quotations/{q2}/new-version", null, HttpStatusCode.UnprocessableEntity);
    }
}

public class ReviewFixesInstallmentTests : IClassFixture<SalesConfiguredApiFactory>
{
    private readonly SalesConfiguredApiFactory _f;
    private readonly SalesTestKit _kit;
    public ReviewFixesInstallmentTests(SalesConfiguredApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    [Fact]
    public void Split_never_produces_an_installment_of_zero_or_less()
    {
        XFlow.Crm.Core.Sales.QuotationCalculator.SplitByPercent(2m, new[] { 50m, 50m }).Should().Equal(1m, 1m);
        foreach (var (total, percents) in new[] { (1m, new[] { 50m, 50m }), (2m, new[] { 30m, 30m, 40m }), (0m, new[] { 100m }) })
            FluentActions.Invoking(() => XFlow.Crm.Core.Sales.QuotationCalculator.SplitByPercent(total, percents))
                .Should().Throw<XFlow.Crm.Core.Common.BusinessRuleException>().Which.Code.Should().Be("installment_amount_not_positive");
    }

    [Fact]
    public async Task A_contract_schedule_that_would_contain_an_empty_installment_is_refused()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var customerId = await _kit.InsertCustomerAsync("Công ty Giá Rất Nhỏ", "kt@gianho.vn", staffId);
        var licence = await _kit.ProductIdAsync("XFLOW-PLATFORM");
        var qid = (await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, null, licencePrice: 1m, implPrice: 1m, licenceProductId: licence),
            HttpStatusCode.Created)).GetProperty("id").GetInt64();
        (await PostAsync(staff, $"/api/v1/quotations/{qid}/submit")).GetProperty("status").GetString().Should().Be("APPROVED");
        var three = new[] { 30m, 30m, 40m }.Select((p, i) => new { name = $"Đợt {i + 1}", percent = p, isDeploymentTrigger = i == 0 }).ToArray();
        var refused = await PostAsync(staff, "/api/v1/contracts/from-quotation", new { quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), installments = three },
            HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().Should().Be("installment_amount_not_positive");
        await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), installments = new[] { new { name = "Một đợt", percent = 100m, isDeploymentTrigger = true } }
        }, HttpStatusCode.Created);
    }
}

/// <summary>R09: phones stored before the trunk-zero fix are re-normalised by migration 0220.</summary>
public class ReviewFixesPhoneMigrationTests : IClassFixture<XFlow.Crm.Tests.Infrastructure.CrmApiFactory>
{
    private readonly XFlow.Crm.Tests.Infrastructure.CrmApiFactory _f;
    public ReviewFixesPhoneMigrationTests(XFlow.Crm.Tests.Infrastructure.CrmApiFactory f) => _f = f;

    [Fact]
    public async Task Migration_0220_repairs_phones_stored_with_the_trunk_zero_and_new_leads_match_old_ones()
    {
        await using var c = await _f.OpenAsync();
        var broken = await c.ExecuteScalarAsync<long>(
            "INSERT INTO crm.Leads (FullName, Phone, NormalizedPhone) OUTPUT INSERTED.Id VALUES (N'Lê Văn Cũ', '+84 0912 345 678', '00912345678')");
        var unparsed = await c.ExecuteScalarAsync<long>(
            "INSERT INTO crm.Leads (FullName, Phone, NormalizedPhone) OUTPUT INSERTED.Id VALUES (N'Lê Văn Rỗng', '84 0912-345-679', NULL)");
        var customer = await c.ExecuteScalarAsync<long>(
            "INSERT INTO crm.Customers (Name, NormalizedName, Phone, NormalizedPhone) OUTPUT INSERTED.Id VALUES (N'Công ty Số Cũ', N'CONG TY SO CU', '0084 0243 826 1234', NULL)");
        var untouched = await c.ExecuteScalarAsync<long>(
            "INSERT INTO crm.Leads (FullName, Phone, NormalizedPhone) OUTPUT INSERTED.Id VALUES (N'Ngoại quốc', '+65 6123 4567', '+6561234567')");

        var asm = typeof(XFlow.Crm.Infrastructure.Data.DatabaseMigrator).Assembly;
        var name = asm.GetManifestResourceNames().Single(n => n.EndsWith("0220_Phone_Trunk_Zero_Renormalise.sql"));
        using (var reader = new StreamReader(asm.GetManifestResourceStream(name)!))
            foreach (var batch in (await reader.ReadToEndAsync()).Split("\nGO", StringSplitOptions.RemoveEmptyEntries).Where(b => b.Trim().Length > 0))
                await c.ExecuteAsync(batch);

        (await c.ExecuteScalarAsync<string>("SELECT NormalizedPhone FROM crm.Leads WHERE Id=@broken", new { broken })).Should().Be("0912345678");
        (await c.ExecuteScalarAsync<string>("SELECT NormalizedPhone FROM crm.Leads WHERE Id=@unparsed", new { unparsed })).Should().Be("0912345679");
        (await c.ExecuteScalarAsync<string>("SELECT NormalizedPhone FROM crm.Customers WHERE Id=@customer", new { customer })).Should().Be("02438261234");
        (await c.ExecuteScalarAsync<string>("SELECT NormalizedPhone FROM crm.Leads WHERE Id=@untouched", new { untouched })).Should().Be("+6561234567");
    }
}
