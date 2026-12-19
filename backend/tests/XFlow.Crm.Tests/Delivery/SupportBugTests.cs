using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>
/// Migration 1130 through the HTTP API: development bugs (ticket → bug conversion, link to an existing bug, workflow, linked tickets informed
/// on FIXED / VERIFIED, permissions) and SLA policies by product (contract > product > package > product line > type).
/// </summary>
public class SupportBugTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public SupportBugTests(CrmApiFactory f) => _f = f;

    private static string U() => Guid.NewGuid().ToString("N")[..8];

    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    private async Task<long> ProductAsync(string line = "HRONLINE")
    {
        await using var c = await _f.OpenAsync();
        var code = "BUGTEST-" + U().ToUpperInvariant();
        return await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Products (Code, Name, ProductLine, Category, LicenseModel) OUTPUT INSERTED.Id
VALUES (@code, N'Phân hệ tính lương', @line, 'SOFTWARE', 'PERPETUAL')", new { code, line });
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.GetAsync(url), e);
    private static async Task<JsonElement> Post(HttpClient c, string url, object? body, HttpStatusCode e = HttpStatusCode.OK) =>
        await Json(await c.PostAsJsonAsync(url, body ?? new { }), e);

    private static async Task<string> ErrorCode(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("code").GetString()!;
    }

    private static async Task<long> TicketAsync(HttpClient staff, long customerId, string type, long? productId = null, string priority = "HIGH")
    {
        var created = await Post(staff, "/api/v1/tickets", new
        {
            customerId, productId, softwareVersion = "5.2.1", ticketType = type, title = $"Lỗi {type} {U()}", description = "Bảng lương tính sai phụ cấp ăn trưa",
            impact = priority, priority
        }, HttpStatusCode.Created);
        return created.GetProperty("ticket").GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Ticket_converts_to_a_bug_links_more_tickets_and_fixed_bug_informs_open_tickets()
    {
        var (supportId, support) = await _f.LoginAsAsync("SUPPORT");
        var (devId, dev) = await _f.LoginAsAsync("DEVELOPER");
        var customer = await CustomerAsync("Công ty Lỗi Lương " + U());
        var productId = await ProductAsync();
        var first = await TicketAsync(support, customer, "BUG", productId);
        var second = await TicketAsync(support, customer, "BUSINESS_ERROR", productId);
        var feature = await TicketAsync(support, customer, "FEATURE_REQUEST", productId);
        await Post(support, $"/api/v1/tickets/{first}/assign", new { assigneeUserId = supportId });

        // only defects become bugs; view-only roles cannot convert
        var (_, consultant) = await _f.LoginAsAsync("CONSULTANT");
        (await ErrorCode(await support.PostAsJsonAsync($"/api/v1/tickets/{feature}/bug", new { }))).Should().Be("ticket_not_a_defect");
        await Post(consultant, $"/api/v1/tickets/{first}/bug", new { }, HttpStatusCode.Forbidden);
        await Post(support, $"/api/v1/tickets/{first}/bug", new { severity = "SEVERE" }, HttpStatusCode.BadRequest);
        var bugId = (await Post(support, $"/api/v1/tickets/{first}/bug",
            new { stepsToReproduce = "1. Mở bảng lương\n2. Tính lương tháng 5", assigneeUserId = devId, note = "Lỗi tái hiện được" }, HttpStatusCode.Created))
            .GetProperty("id").GetInt64();
        (await ErrorCode(await support.PostAsJsonAsync($"/api/v1/tickets/{first}/bug", new { }))).Should().Be("ticket_already_linked");

        var bug = await Get(dev, $"/api/v1/bugs/{bugId}");
        bug.GetProperty("code").GetString().Should().StartWith("BUG");
        bug.GetProperty("status").GetString().Should().Be("NEW");
        bug.GetProperty("severity").GetString().Should().Be("HIGH", "defaults to the ticket impact");
        bug.GetProperty("productId").GetInt64().Should().Be(productId);
        bug.GetProperty("affectedVersion").GetString().Should().Be("5.2.1");
        bug.GetProperty("assigneeUserId").GetInt64().Should().Be(devId);
        bug.GetProperty("tickets").EnumerateArray().Single().GetProperty("ticketId").GetInt64().Should().Be(first);
        (await Get(support, $"/api/v1/tickets/{first}/conversions")).EnumerateArray()
            .Should().Contain(x => x.GetProperty("targetType").GetString() == "BUG" && x.GetProperty("targetId").GetInt64() == bugId);

        // link a second defect ticket; feature requests cannot be linked
        (await ErrorCode(await dev.PostAsJsonAsync($"/api/v1/bugs/{bugId}/tickets", new { ticketId = feature }))).Should().Be("ticket_not_a_defect");
        await Post(dev, $"/api/v1/bugs/{bugId}/tickets", new { ticketId = second });
        await Post(dev, $"/api/v1/bugs/{bugId}/tickets", new { ticketId = second });   // idempotent
        (await Get(support, $"/api/v1/tickets/{second}/bugs")).EnumerateArray().Single().GetProperty("bugStatus").GetString().Should().Be("NEW");

        // workflow: invalid jump, FIXED needs a fix version
        (await ErrorCode(await dev.PostAsJsonAsync($"/api/v1/bugs/{bugId}/status", new { status = "VERIFIED" }))).Should().Be("invalid_status_transition");
        await Post(dev, $"/api/v1/bugs/{bugId}/status", new { status = "CONFIRMED" });
        await Post(dev, $"/api/v1/bugs/{bugId}/status", new { status = "IN_PROGRESS" });
        await Post(dev, $"/api/v1/bugs/{bugId}/status", new { status = "FIXED" }, HttpStatusCode.BadRequest);
        var fixedBug = await Post(dev, $"/api/v1/bugs/{bugId}/status", new { status = "FIXED", fixVersion = "5.2.2" });
        fixedBug.GetProperty("status").GetString().Should().Be("FIXED");
        fixedBug.GetProperty("fixVersion").GetString().Should().Be("5.2.2");
        fixedBug.GetProperty("nextStatuses").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo("VERIFIED", "IN_PROGRESS");

        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sup.TicketComments WHERE TicketId IN @ids AND IsInternal=1 AND Body LIKE N'%5.2.2%'",
                new { ids = new[] { first, second } })).Should().Be(2, "every linked open ticket gets an internal comment");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@supportId AND Type='TICKET_BUG_FIXED' AND EntityId=@first",
                new { supportId, first })).Should().Be(1, "the ticket assignee is notified");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='BUG' AND EntityId=@bugId AND Action='STATUS'", new { bugId }))
                .Should().Be(3);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='bug.status_changed' AND EntityId=@bugId", new { bugId })).Should().Be(3);
        }
        (await Get(support, $"/api/v1/tickets/{first}/bugs")).EnumerateArray().Single().GetProperty("bugStatus").GetString().Should().Be("FIXED");

        // reopening a fixed bug needs a note; a closed bug accepts no new ticket
        await Post(dev, $"/api/v1/bugs/{bugId}/status", new { status = "IN_PROGRESS" }, HttpStatusCode.BadRequest);
        await Post(dev, $"/api/v1/bugs/{bugId}/status", new { status = "VERIFIED" });
        await Post(dev, $"/api/v1/bugs/{bugId}/status", new { status = "CLOSED" });
        var third = await TicketAsync(support, customer, "BUG", productId);
        (await ErrorCode(await dev.PostAsJsonAsync($"/api/v1/bugs/{bugId}/tickets", new { ticketId = third }))).Should().Be("bug_closed");

        // unlink
        (await dev.DeleteAsync($"/api/v1/bugs/{bugId}/tickets/{second}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await dev.DeleteAsync($"/api/v1/bugs/{bugId}/tickets/{second}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Get(support, $"/api/v1/tickets/{second}/bugs")).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Bugs_are_internal_and_need_bug_permissions_and_duplicates_move_their_tickets()
    {
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, salesStaff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, consultant) = await _f.LoginAsAsync("CONSULTANT");
        var customer = await CustomerAsync("Công ty Trùng Lỗi " + U());
        var portalId = await _f.CreateUserAsync($"kh-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER", customerId: customer);
        var portal = await _f.ClientForAsync(portalId);

        var body = new { title = "Xuất Excel lỗi font", description = "File xuất bị lỗi font tiếng Việt", severity = "MEDIUM" };
        await Post(support, "/api/v1/bugs", new { title = "", description = "x", severity = "LOW" }, HttpStatusCode.BadRequest);
        var original = (await Post(support, "/api/v1/bugs", body, HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var copy = (await Post(support, "/api/v1/bugs", body, HttpStatusCode.Created)).GetProperty("id").GetInt64();

        (await salesStaff.GetAsync("/api/v1/bugs")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await portal.GetAsync($"/api/v1/bugs/{original}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Get(consultant, "/api/v1/bugs?pageSize=200")).GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(original);
        (await consultant.PostAsJsonAsync("/api/v1/bugs", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "consultants only view bugs");
        (await Get(support, "/api/v1/bugs/999999999", HttpStatusCode.NotFound)).ValueKind.Should().NotBe(JsonValueKind.Undefined);

        var ticket = await TicketAsync(support, customer, "BUG");
        await Post(support, $"/api/v1/bugs/{copy}/tickets", new { ticketId = ticket });
        await Post(support, $"/api/v1/bugs/{copy}/status", new { status = "DUPLICATE" }, HttpStatusCode.BadRequest);
        await Post(support, $"/api/v1/bugs/{copy}/status", new { status = "DUPLICATE", duplicateOfBugId = copy }, HttpStatusCode.BadRequest);
        var dup = await Post(support, $"/api/v1/bugs/{copy}/status", new { status = "DUPLICATE", duplicateOfBugId = original });
        dup.GetProperty("duplicateOfBugId").GetInt64().Should().Be(original);
        (await Get(support, $"/api/v1/bugs/{original}")).GetProperty("tickets").EnumerateArray().Select(t => t.GetProperty("ticketId").GetInt64())
            .Should().Contain(ticket, "the tickets of a duplicate follow the original bug");

        // list filters
        var open = await Get(support, $"/api/v1/bugs?openOnly=true&search={Uri.EscapeDataString("Xuất Excel")}&pageSize=200");
        open.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(original).And.NotContain(copy);
    }

    [Fact]
    public async Task Sla_policy_by_product_wins_over_package_line_and_type_but_not_over_the_contract()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var customer = await CustomerAsync("Công ty SLA Sản Phẩm " + U());
        var productId = await ProductAsync("HRONLINE");
        var otherLine = await ProductAsync("XFLOW");
        long contractId;
        await using (var c = await _f.OpenAsync())
            contractId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, TotalAmount)
OUTPUT INSERTED.Id VALUES (@customer, N'Hỗ trợ HrOnline', 'SIGNED', SYSUTCDATETIME(), 1000000)", new { customer });

        object Policy(string name, int minutes, long? product = null, string? line = null, long? contract = null) => new
        {
            name, ticketType = "INTEGRATION", priority = "LOW", firstResponseMinutes = minutes, resolutionMinutes = minutes * 10, businessHoursOnly = false,
            warningPercent = 80, isActive = true, productId = product, productLine = line, contractId = contract
        };
        await Post(admin, "/api/v1/sla-policies", Policy("Sai dòng sản phẩm", 60, otherLine, "HRONLINE"), HttpStatusCode.BadRequest);
        await Post(admin, "/api/v1/sla-policies", Policy("Sản phẩm không tồn tại", 60, 999_999_999), HttpStatusCode.BadRequest);
        var lineId = (await Post(admin, "/api/v1/sla-policies", Policy("Dòng HrOnline " + U(), 300, line: "HRONLINE"))).GetProperty("id").GetInt64();
        var productPolicy = (await Post(admin, "/api/v1/sla-policies", Policy("Phân hệ lương " + U(), 45, productId, "HRONLINE"))).GetProperty("id").GetInt64();
        (await Get(admin, "/api/v1/sla-policies")).EnumerateArray().Single(p => p.GetProperty("id").GetInt64() == productPolicy)
            .GetProperty("productId").GetInt64().Should().Be(productId);

        // updates carry the policy's rowVersion (missing → 400, stale → 409) and keep / change the product
        var listed = (await Get(admin, "/api/v1/sla-policies")).EnumerateArray().Single(p => p.GetProperty("id").GetInt64() == productPolicy);
        var rv = listed.GetProperty("rowVersion").GetString();
        object Update(string? rowVersion) => new
        {
            name = listed.GetProperty("name").GetString(), ticketType = "INTEGRATION", priority = "LOW", firstResponseMinutes = 45, resolutionMinutes = 450,
            businessHoursOnly = false, warningPercent = 80, isActive = true, productId, productLine = "HRONLINE", rowVersion
        };
        await Json(await admin.PutAsJsonAsync($"/api/v1/sla-policies/{productPolicy}", Update(null)), HttpStatusCode.BadRequest);
        await Json(await admin.PutAsJsonAsync($"/api/v1/sla-policies/{productPolicy}", Update(rv)), HttpStatusCode.OK);
        await Json(await admin.PutAsJsonAsync($"/api/v1/sla-policies/{productPolicy}", Update(rv)), HttpStatusCode.Conflict);
        (await Get(admin, "/api/v1/sla-policies")).EnumerateArray().Single(p => p.GetProperty("id").GetInt64() == productPolicy)
            .GetProperty("productId").GetInt64().Should().Be(productId);

        var t1 = await TicketAsync(support, customer, "INTEGRATION", productId, "LOW");
        (await Get(support, $"/api/v1/tickets/{t1}")).GetProperty("ticket").GetProperty("slaPolicyId").GetInt64().Should().Be(productPolicy, "product beats product line");
        var t2 = await TicketAsync(support, customer, "INTEGRATION", null, "LOW");
        var noProduct = (await Get(support, $"/api/v1/tickets/{t2}")).GetProperty("ticket").GetProperty("slaPolicyId");
        (noProduct.ValueKind == JsonValueKind.Null || noProduct.GetInt64() != productPolicy).Should().BeTrue("a product policy only applies to that product");

        var contractPolicy = (await Post(admin, "/api/v1/sla-policies", Policy("Hợp đồng riêng " + U(), 20, contract: contractId))).GetProperty("id").GetInt64();
        var t3 = await Post(support, "/api/v1/tickets", new
        {
            customerId = customer, contractId, productId, ticketType = "INTEGRATION", title = "Đồng bộ chấm công", description = "Không đồng bộ được", impact = "LOW", priority = "LOW"
        }, HttpStatusCode.Created);
        t3.GetProperty("ticket").GetProperty("slaPolicyId").GetInt64().Should().Be(contractPolicy, "the contract policy beats the product policy");
        lineId.Should().BeGreaterThan(0);
    }
}
