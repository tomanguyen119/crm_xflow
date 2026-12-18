using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using ClosedXML.Excel;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Crm;

public class LeadsApiTests : IClassFixture<CrmFactory>
{
    private readonly CrmFactory _f;
    public LeadsApiTests(CrmFactory f) => _f = f;
    private static string Phone() => "09" + Random.Shared.Next(10000000, 99999999);
    private static string U() => Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task Manual_lead_crud_with_scope_isolation_between_two_sales_staff()
    {
        var (s1Id, s1) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, s2) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, mgr) = await _f.LoginAsAsync("SALES_MANAGER");

        var created = await s1.PostJson("/api/v1/leads", new
        {
            fullName = "Hoàng Lan", phone = Phone(), companyName = "Cty Lan " + U(), productLine = "HRONLINE", needs = "chấm công, tính lương",
            ownerUserId = 999999 // ignored: SALES_STAFF cannot assign, so the creator owns the lead
        }, 201);
        var id = created.Id("leadId");
        created.Id("ownerUserId").Should().Be(s1Id);

        var lead = await s1.GetJson($"/api/v1/leads/{id}");
        lead.Str("sourceChannel").Should().Be("MANUAL");
        lead.GetProperty("scoreReasons").GetArrayLength().Should().Be(8);
        lead.GetProperty("scoreReasons")[0].TryGetProperty("explanation", out _).Should().BeTrue();

        // isolation: s2 cannot see, list, update or change s1's lead
        (await s2.GetAsync($"/api/v1/leads/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var s2List = await s2.GetJson("/api/v1/leads?pageSize=200");
        s2List.GetProperty("items").EnumerateArray().Should().NotContain(e => e.Id("id") == id);
        (await s2.PostAsJsonAsync($"/api/v1/leads/{id}/status", new { status = "CONTACTED" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var s1List = await s1.GetJson("/api/v1/leads?pageSize=200");
        s1List.GetProperty("items").EnumerateArray().Should().OnlyContain(e => e.Id("ownerUserId") == s1Id);
        (await mgr.GetJson($"/api/v1/leads/{id}")).Id("id").Should().Be(id);
        // permissions: SALES_STAFF cannot delete / assign / import
        (await s1.DeleteAsync($"/api/v1/leads/{id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s1.PostAsJsonAsync($"/api/v1/leads/{id}/assign", new { ownerUserId = s1Id })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // update with rowVersion → rescored; stale rowVersion → 409
        var rv = lead.Str("rowVersion");
        var upd = await s1.PutJson($"/api/v1/leads/{id}", new
        {
            fullName = "Hoàng Thị Lan", phone = lead.Str("phone"), email = $"lan@lan{U()}.vn", companyName = lead.Str("companyName"),
            productLine = "HRONLINE", employeeCount = 300, budget = 200_000_000, needs = "chấm công, tính lương, bảo hiểm", jobTitle = "Giám đốc",
            marketingConsent = true, rowVersion = rv
        });
        upd.GetProperty("score").GetInt32().Should().BeGreaterThan(lead.GetProperty("score").GetInt32());
        (await s1.PutAsJsonAsync($"/api/v1/leads/{id}", new { fullName = "X", phone = Phone(), rowVersion = rv })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // status transitions
        (await s1.PostAsJsonAsync($"/api/v1/leads/{id}/status", new { status = "UNQUALIFIED" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s1.PostAsJsonAsync($"/api/v1/leads/{id}/status", new { status = "CONVERTED" })).StatusCode.Should().Be((HttpStatusCode)422);
        var st = await s1.PostJson($"/api/v1/leads/{id}/status", new { status = "CONTACTED" });
        st.Str("status").Should().Be("CONTACTED");
        (await s1.PostAsJsonAsync($"/api/v1/leads/{id}/status", new { status = "NEW" })).StatusCode.Should().Be((HttpStatusCode)422);
        var unq = await s1.PostJson($"/api/v1/leads/{id}/status", new { status = "UNQUALIFIED", reason = "Chưa có ngân sách" });
        unq.Str("unqualifiedReason").Should().Be("Chưa có ngân sách");
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='lead.status_changed' AND EntityId=@id", new { id })).Should().Be(2);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Tasks WHERE SourceKey=@k", new { k = $"lead-intake:{id}" })).Should().Be("CANCELLED");

        // rescore
        (await s1.PostJson($"/api/v1/leads/{id}/rescore", new { })).GetProperty("scoreReasons").GetArrayLength().Should().Be(8);

        // manager reassigns → lead.assigned + notification; s1 loses access
        var (s3Id, s3) = await _f.LoginAsAsync("SALES_STAFF");
        (await mgr.PostJson($"/api/v1/leads/{id}/assign", new { ownerUserId = s3Id })).Id("ownerUserId").Should().Be(s3Id);
        (await s1.GetAsync($"/api/v1/leads/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s3.GetJson($"/api/v1/leads/{id}")).Id("id").Should().Be(id);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='lead.assigned' AND EntityId=@id", new { id })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@s3Id AND Type='LEAD_ASSIGNED'", new { s3Id })).Should().Be(1);

        // soft delete by manager
        (await mgr.DeleteAsync($"/api/v1/leads/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await mgr.GetAsync($"/api/v1/leads/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_filters_and_duplicates_endpoint()
    {
        var (_, mgr) = await _f.LoginAsAsync("SALES_MANAGER");
        var phone = Phone();
        var a = await _f.IntakeAsync(new() { FullName = "Filter A", Phone = phone, ProductLine = "CONBASE", RequestType = "DEMO", SourceChannel = "WEBSITE", SourceWebsite = "conbase.vn" });
        var b = await _f.IntakeAsync(new() { FullName = "Filter B", Phone = phone, ProductLine = "HRONLINE", RequestType = "TRIAL", SourceChannel = "WEBSITE", SourceWebsite = "hronline.vn" });

        var list = await mgr.GetJson("/api/v1/leads?sourceWebsite=conbase.vn&requestType=DEMO&productLine=CONBASE&pageSize=200");
        list.GetProperty("items").EnumerateArray().Should().Contain(e => e.Id("id") == a.LeadId).And.NotContain(e => e.Id("id") == b.LeadId);
        var dupList = await mgr.GetJson("/api/v1/leads?status=DUPLICATE&pageSize=200");
        dupList.GetProperty("items").EnumerateArray().Should().Contain(e => e.Id("id") == b.LeadId);
        var search = await mgr.GetJson($"/api/v1/leads?search={Uri.EscapeDataString("+84" + phone[1..])}");
        search.GetProperty("total").GetInt32().Should().Be(2);

        var dups = await mgr.GetJson($"/api/v1/leads/{a.LeadId}/duplicates");
        dups.EnumerateArray().Select(e => e.Id("id")).Should().Equal(b.LeadId);
        var detail = await mgr.GetJson($"/api/v1/leads/{b.LeadId}");
        detail.Id("duplicateOfLeadId").Should().Be(a.LeadId);
        detail.Str("duplicateOfLeadCode").Should().Be(a.LeadCode);
    }

    [Fact]
    public async Task Convert_creates_customer_contact_and_opportunity_and_publishes_events()
    {
        var (sId, s) = await _f.LoginAsAsync("SALES_STAFF");
        var u = U();
        var created = await s.PostJson("/api/v1/leads", new
        {
            fullName = "Bùi Quang", email = $"quang@landco{u}.vn", phone = Phone(), companyName = $"Công ty CP Địa ốc {u}", taxCode = "0" + Random.Shared.NextInt64(100000000, 999999999),
            province = "Hà Nội", website = $"https://www.landco{u}.vn", productLine = "LANDCORE", requestType = "PRICING", budget = 500_000_000
        }, 201);
        var id = created.Id("leadId");
        var conv = await s.PostJson($"/api/v1/leads/{id}/convert", new { createOpportunity = true, opportunityName = "LandCore cho " + u });
        var customerId = conv.Id("customerId");
        var oppId = conv.Id("opportunityId");

        var lead = await s.GetJson($"/api/v1/leads/{id}");
        lead.Str("status").Should().Be("CONVERTED");
        lead.Id("convertedOpportunityId").Should().Be(oppId);
        var cust = await s.GetJson($"/api/v1/customers/{customerId}");
        cust.Str("websiteDomain").Should().Be($"landco{u}.vn");
        cust.Id("ownerUserId").Should().Be(sId);
        cust.GetProperty("contacts").EnumerateArray().Should().ContainSingle(c => c.GetProperty("isPrimary").GetBoolean());
        cust.GetProperty("opportunities")[0].GetProperty("estimatedValue").GetDecimal().Should().Be(500_000_000m);
        cust.GetProperty("leads").EnumerateArray().Should().Contain(l => l.Id("id") == id);
        var opp = await s.GetJson($"/api/v1/opportunities/{oppId}");
        opp.Str("stage").Should().Be("NEW");
        opp.GetProperty("probability").GetInt32().Should().Be(5);
        opp.Id("leadId").Should().Be(id);
        opp.GetProperty("stageHistory").GetArrayLength().Should().Be(1);

        await using var c = await _f.OpenAsync();
        var events = (await c.QueryAsync<string>("SELECT EventType FROM wf.DomainEvents WHERE (EntityType='LEAD' AND EntityId=@id) OR (EntityType='CUSTOMER' AND EntityId=@customerId) OR (EntityType='OPPORTUNITY' AND EntityId=@oppId)",
            new { id, customerId, oppId })).ToList();
        events.Should().Contain(new[] { "lead.created", "lead.converted", "customer.created", "opportunity.created" });
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Tasks WHERE SourceKey=@k", new { k = $"lead-intake:{id}" })).Should().Be("DONE");

        (await s.PostAsJsonAsync($"/api/v1/leads/{id}/convert", new { createOpportunity = false })).StatusCode.Should().Be((HttpStatusCode)422);
        (await s.PutAsJsonAsync($"/api/v1/leads/{id}", new { fullName = "x", phone = Phone(), rowVersion = lead.Str("rowVersion") })).StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Fact]
    public async Task Import_csv_and_xlsx_report_created_duplicates_and_row_errors()
    {
        var (_, mgr) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var p1 = Phone();
        var csv = $"Họ và tên,Số điện thoại,Email,Sản phẩm,Website nguồn\r\nImport Một,{p1},,HRONLINE,hronline.vn\r\nImport Trùng,\"+84 {p1[1..]}\",,,\r\nImport Lỗi,,khong-phai-email,,\r\n";
        var res = await Upload(mgr, Encoding.UTF8.GetBytes(csv), "leads.csv");
        res.GetProperty("created").GetInt32().Should().Be(1);
        res.GetProperty("duplicates").GetInt32().Should().Be(1);
        var errors = res.GetProperty("errors");
        errors.GetArrayLength().Should().Be(1);
        errors[0].GetProperty("row").GetInt32().Should().Be(4);

        await using var c = await _f.OpenAsync();
        var imported = await c.QuerySingleAsync("SELECT SourceChannel, RequestType, ProductLine, SourceWebsite FROM crm.Leads WHERE NormalizedPhone=@p1 AND Status <> 'DUPLICATE'", new { p1 });
        ((string)imported.SourceChannel).Should().Be("IMPORT");
        ((string)imported.ProductLine).Should().Be("HRONLINE");

        // xlsx built from the official template
        var template = await mgr.GetAsync("/api/v1/leads/import-template");
        template.StatusCode.Should().Be(HttpStatusCode.OK);
        template.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        using var wb = new XLWorkbook(new MemoryStream(await template.Content.ReadAsByteArrayAsync()));
        var ws = wb.Worksheet(1);
        ws.Cell(1, 1).GetString().Should().Be("Họ và tên");
        ws.Cell(2, 1).Value = "Excel Một";
        ws.Cell(2, 2).Value = Phone();
        ws.Cell(2, 5).Value = "Công ty Excel " + U();
        ws.Cell(3, 1).Value = "Excel Hai";
        ws.Cell(3, 3).Value = $"hai@excel{U()}.vn";
        ws.Cell(3, 13).Value = "CONBASE";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var xres = await Upload(mgr, ms.ToArray(), "leads.xlsx");
        xres.GetProperty("created").GetInt32().Should().Be(2);
        xres.GetProperty("errors").GetArrayLength().Should().Be(0);

        (await Upload(mgr, Encoding.UTF8.GetBytes("a,b\r\n1,2"), "x.csv", 400)).GetProperty("code").GetString().Should().Be("validation_failed");
        (await Upload(mgr, new byte[] { 1, 2, 3 }, "x.pdf", 400)).ValueKind.Should().NotBe(System.Text.Json.JsonValueKind.Undefined);
        (await staff.GetAsync("/api/v1/leads/import-template")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<System.Text.Json.JsonElement> Upload(HttpClient c, byte[] bytes, string name, int expected = 200)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        return await (await c.PostAsync("/api/v1/leads/import", form)).Json(expected);
    }
}
