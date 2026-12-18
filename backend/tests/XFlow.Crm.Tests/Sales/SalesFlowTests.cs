using XFlow.Crm.Core.Common;
using System.Net;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Sales;

public class SalesFlowTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    private readonly SalesTestKit _kit;
    public SalesFlowTests(CrmApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    [Fact]
    public async Task Full_flow_quotation_to_deployment_ready_exactly_once()
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var (_, accountant2) = await _f.LoginAsAsync("ACCOUNTANT");

        var customerId = await _kit.InsertCustomerAsync(ownerUserId: staffId);
        var oppId = await _kit.InsertOpportunityAsync(customerId, staffId, "DEMO");
        var licence = await _kit.ProductIdAsync("XFLOW-PLATFORM");
        var impl = await _kit.ProductIdAsync("SVC-IMPLEMENTATION");

        // catalog: maintenance rate + price list (prices entered by an authorised user)
        var product = await GetAsync(admin, $"/api/v1/products/{licence}");
        await PutAsync(admin, $"/api/v1/products/{licence}", new
        {
            code = "XFLOW-PLATFORM", name = "xFlow AI Platform", productLine = "XFLOW", licenseModel = "PERPETUAL",
            defaultMaintenanceRatePercent = 20m, features = new[] { "Workflow", "AI Agent" }, rowVersion = product.GetProperty("rowVersion").GetString()
        });
        var pl = await PostAsync(admin, "/api/v1/price-lists", new { code = "PL-FLOW-1", name = "Bảng giá 2026", effectiveFrom = VietnamTime.Today(DateTime.UtcNow).AddDays(-1) }, HttpStatusCode.Created);
        var plId = pl.GetProperty("id").GetInt64();
        await PutAsync(admin, $"/api/v1/price-lists/{plId}/items", new object[]
        {
            new { productId = licence, itemType = "LICENSE", unit = "bộ", unitPrice = 500_000_000m },
            new { productId = impl, itemType = "IMPLEMENTATION", unit = "gói", unitPrice = 120_000_000m },
        });

        // quotation priced from the active price list
        var q = await PostAsync(staff, "/api/v1/quotations", new
        {
            customerId, opportunityId = oppId, title = "Báo giá xFlow AI - Thép Việt Đức", headerDiscountPercent = 5m,
            validUntil = VietnamTime.Today(DateTime.UtcNow).AddDays(30),
            items = new object[]
            {
                new { productId = licence, itemType = "LICENSE", phase = "Giai đoạn 1", quantity = 1m, discountPercent = 0m, vatPercent = 0m },
                new { productId = impl, itemType = "IMPLEMENTATION", phase = "Giai đoạn 1", quantity = 1m, discountPercent = 10m, vatPercent = 8m },
            }
        }, HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        q.GetProperty("status").GetString().Should().Be("DRAFT");
        q.GetProperty("totalAmount").GetDecimal().Should().Be(585_808_000m);
        q.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal().Should().Be(500_000_000m);
        q.GetProperty("items")[0].GetProperty("unit").GetString().Should().Be("bộ");

        await PostAsync(staff, $"/api/v1/quotations/{qid}/submit");
        await PostAsync(staff, $"/api/v1/quotations/{qid}/approve", new { note = "x" }, HttpStatusCode.Forbidden); // no permission
        await PostAsync(staff, $"/api/v1/quotations/{qid}/send", null, HttpStatusCode.UnprocessableEntity);          // not approved yet
        (await PostAsync(manager, $"/api/v1/quotations/{qid}/approve", new { note = "Đồng ý" })).GetProperty("status").GetString().Should().Be("APPROVED");
        (await PostAsync(staff, $"/api/v1/quotations/{qid}/send")).GetProperty("status").GetString().Should().Be("SENT");
        (await _kit.EventCountAsync("quotation.sent", "QUOTATION", qid)).Should().Be(1);
        (await _kit.LastEventPayloadAsync("quotation.sent", "QUOTATION", qid)).Should().Contain("ketoan@thepvietduc.vn");

        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<string>("SELECT Stage FROM crm.Opportunities WHERE Id=@oppId", new { oppId })).Should().Be("QUOTE_SENT");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.OpportunityStageHistory WHERE OpportunityId=@oppId AND FromStage='DEMO' AND ToStage='QUOTE_SENT'", new { oppId })).Should().Be(1);
        }
        (await PostAsync(staff, $"/api/v1/quotations/{qid}/accept")).GetProperty("status").GetString().Should().Be("ACCEPTED");

        // contract
        await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId = qid, startDate = new DateTime(2026, 1, 15), installments = new[] { new { name = "Đợt 1", percent = 60m, isDeploymentTrigger = true } }
        }, HttpStatusCode.BadRequest); // must add up to 100
        var contract = await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId = qid, startDate = new DateTime(2026, 1, 15), warrantyMonths = 12, maintenanceMonths = 12,
            installments = new[]
            {
                new { name = "Tạm ứng khi ký", percent = 30m, isDeploymentTrigger = true },
                new { name = "Bàn giao", percent = 40m, isDeploymentTrigger = true },
                new { name = "Nghiệm thu", percent = 30m, isDeploymentTrigger = false },
            }
        }, HttpStatusCode.Created);
        var cid = contract.GetProperty("id").GetInt64();
        contract.GetProperty("totalAmount").GetDecimal().Should().Be(585_808_000m);
        contract.GetProperty("customerId").GetInt64().Should().Be(customerId);
        contract.GetProperty("opportunityId").GetInt64().Should().Be(oppId);
        contract.GetProperty("items").GetArrayLength().Should().Be(2);
        contract.GetProperty("warrantyEndDate").GetDateTime().Should().Be(new DateTime(2027, 1, 14));
        contract.GetProperty("maintenanceEndDate").GetDateTime().Should().Be(new DateTime(2028, 1, 14));
        var schedules = contract.GetProperty("paymentSchedules").EnumerateArray().ToList();
        schedules.Select(s => s.GetProperty("amount").GetDecimal()).Should().Equal(175_742_400m, 234_323_200m, 175_742_400m);
        (await _kit.EventCountAsync("contract.created", "CONTRACT", cid)).Should().Be(1);
        await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), installments = new[] { new { name = "Một lần", percent = 100m, isDeploymentTrigger = true } }
        }, HttpStatusCode.Conflict); // one active contract per quotation

        await PostAsync(staff, $"/api/v1/contracts/{cid}/submit");
        await PostAsync(staff, $"/api/v1/contracts/{cid}/approve", null, HttpStatusCode.Forbidden);
        (await PostAsync(manager, $"/api/v1/contracts/{cid}/approve")).GetProperty("status").GetString().Should().Be("PENDING_SIGNATURE");
        await PostAsync(staff, $"/api/v1/contracts/{cid}/sign", new { signedAt = DateTime.UtcNow, signedByCustomer = "A", signedByCompany = "B" }, HttpStatusCode.Forbidden);
        var signed = await PostAsync(manager, $"/api/v1/contracts/{cid}/sign",
            new { signedAt = DateTime.UtcNow, signedByCustomer = "Nguyễn Văn An", signedByCompany = "Trần Thị Bích" });
        signed.GetProperty("status").GetString().Should().Be("SIGNED");
        signed.GetProperty("signedAt").ValueKind.Should().Be(JsonValueKind.String);
        (await _kit.EventCountAsync("contract.signed", "CONTRACT", cid)).Should().Be(1);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<string>("SELECT Stage FROM crm.Opportunities WHERE Id=@oppId", new { oppId })).Should().Be("WON");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.OpportunityStageHistory WHERE OpportunityId=@oppId AND ToStage='WON'", new { oppId })).Should().Be(1);
            (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Customers WHERE Id=@customerId", new { customerId })).Should().Be("ACTIVE");
        }
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", cid)).Should().Be(0);

        var s1 = schedules[0].GetProperty("id").GetInt64(); var s2 = schedules[1].GetProperty("id").GetInt64(); var s3 = schedules[2].GetProperty("id").GetInt64();

        // installment 1: recorded by manager, manager cannot confirm (no permission), accountant confirms
        var p1 = await PostAsync(manager, "/api/v1/payments", new { contractId = cid, paymentScheduleId = s1, amount = 175_742_400m, paidAt = DateTime.UtcNow, method = "BANK_TRANSFER", referenceNo = "FT2601" }, HttpStatusCode.Created);
        var p1Id = p1.GetProperty("id").GetInt64();
        p1.GetProperty("status").GetString().Should().Be("PENDING_CONFIRMATION");
        await PostAsync(manager, $"/api/v1/payments/{p1Id}/confirm", null, HttpStatusCode.Forbidden);
        (await PostAsync(accountant, $"/api/v1/payments/{p1Id}/confirm")).GetProperty("status").GetString().Should().Be("CONFIRMED");
        await PostAsync(accountant2, $"/api/v1/payments/{p1Id}/confirm", null, HttpStatusCode.UnprocessableEntity); // already confirmed
        var payload = await _kit.LastEventPayloadAsync("payment.confirmed", "PAYMENT", p1Id);
        var evt = JsonDocument.Parse(payload!).RootElement;
        evt.GetProperty("customer").GetProperty("email").GetString().Should().Be("ketoan@thepvietduc.vn");
        evt.GetProperty("installmentName").GetString().Should().Be("Tạm ứng khi ký");
        evt.GetProperty("schedule").GetProperty("status").GetString().Should().Be("PAID");
        evt.GetProperty("contract").GetProperty("code").GetString().Should().Be(contract.GetProperty("code").GetString());
        evt.GetProperty("payment").GetProperty("amount").GetDecimal().Should().Be(175_742_400m);
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", cid)).Should().Be(0);

        // installment 2 in two parts; separation of duties: recorder cannot confirm own payment
        var p2 = await PostAsync(accountant, "/api/v1/payments", new { contractId = cid, paymentScheduleId = s2, amount = 100_000_000m, paidAt = DateTime.UtcNow }, HttpStatusCode.Created);
        var p2Id = p2.GetProperty("id").GetInt64();
        var sod = await PostAsync(accountant, $"/api/v1/payments/{p2Id}/confirm", null, HttpStatusCode.Forbidden);
        sod.GetProperty("code").GetString().Should().Be("separation_of_duties");
        await PostAsync(accountant2, $"/api/v1/payments/{p2Id}/confirm");
        var afterPartial = await GetAsync(accountant, $"/api/v1/contracts/{cid}");
        afterPartial.GetProperty("paymentSchedules")[1].GetProperty("status").GetString().Should().Be("PARTIAL");
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", cid)).Should().Be(0);

        // over-payment rejected (also counting the pending one)
        var over = await PostAsync(manager, "/api/v1/payments", new { contractId = cid, paymentScheduleId = s2, amount = 134_323_201m, paidAt = DateTime.UtcNow }, HttpStatusCode.UnprocessableEntity);
        over.GetProperty("code").GetString().Should().Be("overpayment");
        var p3 = await PostAsync(manager, "/api/v1/payments", new { contractId = cid, paymentScheduleId = s2, amount = 134_323_200m, paidAt = DateTime.UtcNow }, HttpStatusCode.Created);
        await PostAsync(manager, "/api/v1/payments", new { contractId = cid, paymentScheduleId = s2, amount = 1m, paidAt = DateTime.UtcNow }, HttpStatusCode.UnprocessableEntity);
        await PostAsync(accountant, $"/api/v1/payments/{p3.GetProperty("id").GetInt64()}/confirm");
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", cid)).Should().Be(1);

        // installment 3 (not a trigger) + moving to IN_PROGRESS never publishes again
        var p4 = await PostAsync(manager, "/api/v1/payments", new { contractId = cid, paymentScheduleId = s3, amount = 175_742_400m, paidAt = DateTime.UtcNow }, HttpStatusCode.Created);
        await PostAsync(accountant, $"/api/v1/payments/{p4.GetProperty("id").GetInt64()}/confirm");
        await PostAsync(staff, $"/api/v1/contracts/{cid}/status", new { status = "IN_PROGRESS" });
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", cid)).Should().Be(1);
        (await _kit.EventCountAsync("payment.confirmed", "PAYMENT", p1Id)).Should().Be(1);

        var final = await GetAsync(accountant, $"/api/v1/contracts/{cid}");
        final.GetProperty("paidAmount").GetDecimal().Should().Be(585_808_000m);
        final.GetProperty("deploymentReadyAt").ValueKind.Should().Be(JsonValueKind.String);
        final.GetProperty("payments").GetArrayLength().Should().Be(4);

        var rec = await GetAsync(accountant, $"/api/v1/receivables?customerId={customerId}");
        rec.GetProperty("totals").GetProperty("receivable").GetDecimal().Should().Be(585_808_000m);
        rec.GetProperty("totals").GetProperty("paid").GetDecimal().Should().Be(585_808_000m);
        rec.GetProperty("totals").GetProperty("remaining").GetDecimal().Should().Be(0m);
        rec.GetProperty("items").GetArrayLength().Should().Be(3);

        // renewal quotation: maintenance = licence net (475,000,000) x 20% x 12/12
        var renewal = await PostAsync(staff, $"/api/v1/contracts/{cid}/renewal-quotation", new { months = 12 });
        renewal.GetProperty("quotationType").GetString().Should().Be("RENEWAL");
        renewal.GetProperty("sourceContractId").GetInt64().Should().Be(cid);
        var line = renewal.GetProperty("items").EnumerateArray().Single();
        line.GetProperty("itemType").GetString().Should().Be("MAINTENANCE");
        line.GetProperty("unitPrice").GetDecimal().Should().Be(95_000_000m);
        _ = adminId;
    }

    [Fact]
    public async Task Creator_cannot_approve_own_quotation_or_contract()
    {
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, manager2) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty CP Địa ốc Hưng Thịnh");
        var q = await PostAsync(manager, "/api/v1/quotations", QuotationBody(customerId, null), HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        await PostAsync(manager, $"/api/v1/quotations/{qid}/submit");
        var res = await PostAsync(manager, $"/api/v1/quotations/{qid}/approve", new { note = "tự duyệt" }, HttpStatusCode.Forbidden);
        res.GetProperty("code").GetString().Should().Be("separation_of_duties");
        await PostAsync(manager, $"/api/v1/quotations/{qid}/reject", new { note = "tự từ chối" }, HttpStatusCode.Forbidden);
        await PostAsync(manager2, $"/api/v1/quotations/{qid}/reject", new { }, HttpStatusCode.BadRequest); // note required
        await PostAsync(manager2, $"/api/v1/quotations/{qid}/approve", new { note = "OK" });

        var contract = await PostAsync(manager, "/api/v1/contracts/from-quotation", new
        {
            quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), installments = new[] { new { name = "Một lần", percent = 100m, isDeploymentTrigger = true } }
        }, HttpStatusCode.Created);
        var cid = contract.GetProperty("id").GetInt64();
        await PostAsync(manager, $"/api/v1/contracts/{cid}/sign", new { signedAt = DateTime.UtcNow, signedByCustomer = "A", signedByCompany = "B" }, HttpStatusCode.UnprocessableEntity);
        await PostAsync(manager, $"/api/v1/contracts/{cid}/submit");
        await PostAsync(manager, $"/api/v1/contracts/{cid}/approve", null, HttpStatusCode.Forbidden);
        (await PostAsync(manager2, $"/api/v1/contracts/{cid}/approve")).GetProperty("status").GetString().Should().Be("PENDING_SIGNATURE");
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", cid)).Should().Be(0);
    }

    [Fact]
    public async Task Edit_only_in_draft_or_rejected_with_rowversion_and_new_version_supersedes()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Xây dựng Hòa Bình Xanh", ownerUserId: staffId);
        var q = await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, null), HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        var rv1 = q.GetProperty("rowVersion").GetString();

        await PostAsync(staff, $"/api/v1/quotations/{qid}/submit");
        await PostAsync(manager, $"/api/v1/quotations/{qid}/reject", new { note = "Giảm giá triển khai" });
        var rejected = await GetAsync(staff, $"/api/v1/quotations/{qid}");
        rejected.GetProperty("status").GetString().Should().Be("REJECTED");

        // stale rowVersion -> 409
        var body = (Dictionary<string, object?>)ToDict(QuotationBody(customerId, null, implPrice: 100_000_000m));
        body["rowVersion"] = rv1;
        await PutAsync(staff, $"/api/v1/quotations/{qid}", body, HttpStatusCode.Conflict);
        body["rowVersion"] = rejected.GetProperty("rowVersion").GetString();
        var edited = await PutAsync(staff, $"/api/v1/quotations/{qid}", body);
        edited.GetProperty("status").GetString().Should().Be("DRAFT");
        edited.GetProperty("items")[1].GetProperty("unitPrice").GetDecimal().Should().Be(100_000_000m);

        await PostAsync(staff, $"/api/v1/quotations/{qid}/submit");
        await PostAsync(manager, $"/api/v1/quotations/{qid}/approve", new { note = "OK" });
        var approved = await GetAsync(staff, $"/api/v1/quotations/{qid}");
        body["rowVersion"] = approved.GetProperty("rowVersion").GetString();
        (await PutAsync(staff, $"/api/v1/quotations/{qid}", body, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("quotation_not_editable");

        var v2 = await PostAsync(staff, $"/api/v1/quotations/{qid}/new-version");
        v2.GetProperty("versionNo").GetInt32().Should().Be(2);
        v2.GetProperty("status").GetString().Should().Be("DRAFT");
        v2.GetProperty("quotationGroupId").GetInt64().Should().Be(qid);
        v2.GetProperty("items").GetArrayLength().Should().Be(2);
        v2.GetProperty("totalAmount").GetDecimal().Should().Be(edited.GetProperty("totalAmount").GetDecimal());
        var old = await GetAsync(staff, $"/api/v1/quotations/{qid}");
        old.GetProperty("status").GetString().Should().Be("SUPERSEDED");
        old.GetProperty("versions").GetArrayLength().Should().Be(2);
        await PostAsync(staff, $"/api/v1/quotations/{qid}/new-version", null, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Quotation_pdf_renders_vietnamese()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var customerId = await _kit.InsertCustomerAsync("Công ty Cổ phần Đầu tư Phát triển Đô thị Ánh Dương", ownerUserId: staffId);
        var q = await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, null, title: "Báo giá phần mềm quản trị nhân sự HrOnline – chấm công, tính lương, BHXH"), HttpStatusCode.Created);
        var res = await staff.GetAsync($"/api/v1/quotations/{q.GetProperty("id").GetInt64()}/pdf");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        System.Text.Encoding.ASCII.GetString(bytes, 0, 5).Should().Be("%PDF-");
        System.Text.Encoding.Latin1.GetString(bytes).Should().Contain("DejaVu");
        bytes.Length.Should().BeGreaterThan(5_000);
        (await staff.GetAsync($"/api/v1/quotations/{q.GetProperty("id").GetInt64()}/pdf?lang=en")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Data_scope_limits_staff_to_own_quotations_and_accountant_sees_all()
    {
        var (staff1Id, staff1) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, staff2) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Phạm vi Dữ liệu", ownerUserId: staff1Id);
        var q = await PostAsync(staff1, "/api/v1/quotations", QuotationBody(customerId, null), HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        await GetAsync(staff2, $"/api/v1/quotations/{qid}", HttpStatusCode.NotFound);
        (await GetAsync(staff2, $"/api/v1/quotations?customerId={customerId}")).GetProperty("total").GetInt32().Should().Be(0);
        (await GetAsync(staff1, $"/api/v1/quotations?customerId={customerId}")).GetProperty("total").GetInt32().Should().Be(1);
        (await GetAsync(accountant, $"/api/v1/quotations?customerId={customerId}")).GetProperty("total").GetInt32().Should().Be(1);
        await PostAsync(staff2, $"/api/v1/quotations/{qid}/submit", null, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Quotation_relations_must_be_in_the_callers_data_scope()
    {
        var (staff1Id, staff1) = await _f.LoginAsAsync("SALES_STAFF");
        var (staff2Id, staff2) = await _f.LoginAsAsync("SALES_STAFF");
        var foreign = await _kit.InsertCustomerAsync("Công ty TNHH Khách Của Người Khác", ownerUserId: staff1Id);
        var res = await PostAsync(staff2, "/api/v1/quotations", QuotationBody(foreign, null), HttpStatusCode.NotFound);
        res.GetProperty("code").GetString().Should().Be("not_found");

        // own customer, but an opportunity owned by a colleague (OWN scope) cannot be referenced
        var own = await _kit.InsertCustomerAsync("Công ty TNHH Khách Của Tôi", ownerUserId: staff2Id);
        var colleaguesOpp = await _kit.InsertOpportunityAsync(own, staff1Id);
        var bad = await PostAsync(staff2, "/api/v1/quotations", QuotationBody(own, colleaguesOpp), HttpStatusCode.BadRequest);
        bad.GetProperty("errors").TryGetProperty("opportunityId", out _).Should().BeTrue();
        var mine = await _kit.InsertOpportunityAsync(own, staff2Id);
        await PostAsync(staff2, "/api/v1/quotations", QuotationBody(own, mine), HttpStatusCode.Created);

        // ALL-scope users are not restricted
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await PostAsync(admin, "/api/v1/quotations", QuotationBody(foreign, null), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Quotation_validation_and_missing_price()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Kiểm Thử", ownerUserId: staffId);
        var landcore = await _kit.ProductIdAsync("LANDCORE");
        var res = await PostAsync(staff, "/api/v1/quotations", new
        {
            customerId, title = "Báo giá LandCore",
            items = new object[] { new { productId = landcore, itemType = "LICENSE", quantity = 1m, vatPercent = 0m } }
        }, HttpStatusCode.BadRequest);
        res.GetProperty("errors").GetRawText().Should().Contain("items[0].unitPrice");
        await PostAsync(staff, "/api/v1/quotations", new { customerId, title = "X", items = Array.Empty<object>() }, HttpStatusCode.BadRequest);
        await PostAsync(staff, "/api/v1/quotations", new
        {
            customerId = 999_999, title = "X", items = new object[] { new { itemType = "OTHER", description = "x", quantity = 1m, unit = "gói", unitPrice = 1m, vatPercent = 10m } }
        }, HttpStatusCode.NotFound); // unknown and out-of-scope customers are answered alike
    }

    [Fact]
    public async Task Catalog_crud_and_price_lookup()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        await PostAsync(staff, "/api/v1/products", new { code = "X", name = "X", productLine = "CUSTOM" }, HttpStatusCode.Forbidden);
        var p = await PostAsync(admin, "/api/v1/products", new
        {
            code = "conbase-ent", name = "ConBase Enterprise", productLine = "CONBASE", features = new { modules = new[] { "Dự toán", "Vật tư" } },
            maintenancePolicy = "Bảo trì 20%/năm", defaultMaintenanceRatePercent = 18m
        }, HttpStatusCode.Created);
        var pid = p.GetProperty("id").GetInt64();
        p.GetProperty("code").GetString().Should().Be("CONBASE-ENT");
        p.GetProperty("licenseModel").GetString().Should().Be("PERPETUAL");
        p.GetProperty("features").GetProperty("modules").GetArrayLength().Should().Be(2);
        var m = await PostAsync(admin, $"/api/v1/products/{pid}/modules", new { code = "EST", name = "Dự toán" });
        var mid = m.GetProperty("id").GetInt64();
        (await GetAsync(staff, $"/api/v1/products/{pid}")).GetProperty("modules").GetArrayLength().Should().Be(1);
        (await GetAsync(staff, "/api/v1/products?productLine=CONBASE")).GetProperty("total").GetInt32().Should().BeGreaterThan(1);

        var oldList = await PostAsync(admin, "/api/v1/price-lists", new { code = "PL-CB-2025", name = "2025", effectiveFrom = new DateTime(2025, 1, 1), effectiveTo = new DateTime(2025, 12, 31) }, HttpStatusCode.Created);
        await PutAsync(admin, $"/api/v1/price-lists/{oldList.GetProperty("id").GetInt64()}/items", new object[] { new { productId = pid, moduleId = mid, itemType = "LICENSE", unit = "bộ", unitPrice = 90_000_000m } });
        var newList = await PostAsync(admin, "/api/v1/price-lists", new { code = "PL-CB-2026", name = "2026", effectiveFrom = new DateTime(2026, 1, 1) }, HttpStatusCode.Created);
        await PutAsync(admin, $"/api/v1/price-lists/{newList.GetProperty("id").GetInt64()}/items", new object[]
        {
            new { productId = pid, moduleId = mid, itemType = "LICENSE", unit = "bộ", unitPrice = 100_000_000m },
            new { productId = pid, itemType = "TRAINING", unit = "buổi", unitPrice = 5_000_000m },
        });
        await PutAsync(admin, $"/api/v1/price-lists/{newList.GetProperty("id").GetInt64()}/items", new object[]
        {
            new { productId = pid, itemType = "TRAINING", unit = "buổi", unitPrice = 1m },
            new { productId = pid, itemType = "TRAINING", unit = "buổi", unitPrice = 2m },
        }, HttpStatusCode.BadRequest);

        (await GetAsync(staff, $"/api/v1/price-lists/lookup?productId={pid}&moduleId={mid}&itemType=LICENSE&date=2026-06-01")).GetProperty("unitPrice").GetDecimal().Should().Be(100_000_000m);
        (await GetAsync(staff, $"/api/v1/price-lists/lookup?productId={pid}&moduleId={mid}&itemType=LICENSE&date=2025-06-01")).GetProperty("unitPrice").GetDecimal().Should().Be(90_000_000m);
        await GetAsync(staff, $"/api/v1/price-lists/lookup?productId={pid}&itemType=LICENSE&date=2026-06-01", HttpStatusCode.NotFound);
        (await GetAsync(staff, $"/api/v1/price-lists/{newList.GetProperty("id").GetInt64()}")).GetProperty("items").GetArrayLength().Should().Be(2);

        var current = await GetAsync(admin, $"/api/v1/products/{pid}");
        await PutAsync(admin, $"/api/v1/products/{pid}", new { code = "CONBASE-ENT", name = "ConBase Ent", productLine = "CONBASE", rowVersion = "AAAAAAAAAAA=" }, HttpStatusCode.Conflict);
        (await PutAsync(admin, $"/api/v1/products/{pid}", new { code = "CONBASE-ENT", name = "ConBase Ent", productLine = "CONBASE", rowVersion = current.GetProperty("rowVersion").GetString() }))
            .GetProperty("name").GetString().Should().Be("ConBase Ent");
        (await admin.DeleteAsync($"/api/v1/product-modules/{mid}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.DeleteAsync($"/api/v1/products/{pid}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await GetAsync(staff, $"/api/v1/products/{pid}", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Cancel_requires_reason_and_rejects_pending_payments_flow_guards()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Hủy Hợp Đồng", ownerUserId: staffId);
        var (cid, _, _, scheduleIds) = await _kit.SignedContractAsync(staff, manager, customerId);
        await PostAsync(manager, "/api/v1/payments", new { contractId = cid, paymentScheduleId = scheduleIds[0], amount = 1_000_000m, paidAt = DateTime.UtcNow }, HttpStatusCode.Created);
        await PostAsync(staff, $"/api/v1/contracts/{cid}/status", new { status = "CANCELLED" }, HttpStatusCode.BadRequest);
        await PostAsync(staff, $"/api/v1/contracts/{cid}/status", new { status = "SIGNED" }, HttpStatusCode.BadRequest);
        var cancelled = await PostAsync(staff, $"/api/v1/contracts/{cid}/status", new { status = "CANCELLED", reason = "Khách hàng dừng dự án" });
        cancelled.GetProperty("status").GetString().Should().Be("CANCELLED");
        cancelled.GetProperty("cancelReason").GetString().Should().Be("Khách hàng dừng dự án");
        cancelled.GetProperty("payments")[0].GetProperty("status").GetString().Should().Be("REJECTED");
        (await _kit.EventCountAsync("contract.status_changed", "CONTRACT", cid)).Should().BeGreaterThan(3);
        await PostAsync(manager, "/api/v1/payments", new { contractId = cid, paymentScheduleId = scheduleIds[1], amount = 1m, paidAt = DateTime.UtcNow }, HttpStatusCode.UnprocessableEntity);
        (await GetAsync(staff, "/api/v1/contracts/esign/status")).GetProperty("configured").GetBoolean().Should().BeFalse();
    }

    private static IDictionary<string, object?> ToDict(object o) =>
        JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(o, Json), Json)!;
}
