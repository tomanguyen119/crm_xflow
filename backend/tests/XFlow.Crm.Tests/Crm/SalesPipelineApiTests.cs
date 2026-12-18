using System.Net;
using System.Net.Http.Json;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Crm;

public class SalesPipelineApiTests : IClassFixture<CrmFactory>
{
    private readonly CrmFactory _f;
    public SalesPipelineApiTests(CrmFactory f) => _f = f;
    private static string U() => Guid.NewGuid().ToString("N")[..8];
    private static string Tax() => Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();

    [Fact]
    public async Task Customer_dedupe_360_and_contacts_single_primary()
    {
        var (_, s1) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, s2) = await _f.LoginAsAsync("SALES_STAFF");
        var u = U();
        var tax = Tax();
        var cust = await s1.PostJson("/api/v1/customers", new { name = $"Công ty TNHH Minh Phát {u}", taxCode = tax, province = "Đà Nẵng", website = $"minhphat{u}.com.vn" }, 201);
        var id = cust.Id();
        cust.Str("code").Should().StartWith("KH");

        async Task Dup(object body, string matchedOn)
        {
            var r = await (await s2.PostAsJsonAsync("/api/v1/customers", body)).Json(409);
            r.Id("existingCustomerId").Should().Be(id);
            r.Str("matchedOn").Should().Be(matchedOn);
        }
        await Dup(new { name = "Khác hẳn", taxCode = tax }, "taxCode");
        await Dup(new { name = $"Minh Phát {u} Co., Ltd", province = "Đà Nẵng" }, "name");
        await Dup(new { name = "Tên khác", website = $"https://www.minhphat{u}.com.vn/lien-he" }, "websiteDomain");
        (await s2.PostAsJsonAsync("/api/v1/customers", new { name = $"Minh Phát {u}", province = "Hà Nội" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await s2.PostAsJsonAsync("/api/v1/customers", new { name = "Bad", taxCode = "12AB" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // scope isolation on customers and their contacts
        (await s2.GetAsync($"/api/v1/customers/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s2.PostAsJsonAsync("/api/v1/contacts", new { customerId = id, fullName = "X" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var c1 = await s1.PostJson("/api/v1/contacts", new { customerId = id, fullName = "Ngô Tuấn", phone = "0905.123.456", email = "Tuan@MinhPhat.vn" }, 201);
        c1.GetProperty("isPrimary").GetBoolean().Should().BeTrue();      // first contact becomes primary
        c1.Str("normalizedPhone").Should().Be("0905123456");
        c1.Str("email").Should().Be("tuan@minhphat.vn");
        var c2 = await s1.PostJson("/api/v1/contacts", new { customerId = id, fullName = "Lý Hà", isPrimary = true, contactRole = "DECISION_MAKER" }, 201);
        c2.GetProperty("isPrimary").GetBoolean().Should().BeTrue();
        var contacts = await s1.GetJson($"/api/v1/contacts?customerId={id}");
        contacts.GetProperty("items").EnumerateArray().Count(c => c.GetProperty("isPrimary").GetBoolean()).Should().Be(1);
        (await s1.PostAsJsonAsync("/api/v1/contacts", new { customerId = id, fullName = "Bad", phone = "12" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await s1.PostJson("/api/v1/activities", new { entityType = "CUSTOMER", entityId = id, activityType = "MEETING", subject = "Gặp khảo sát" }, 201);
        var detail = await s1.GetJson($"/api/v1/customers/{id}");
        detail.GetProperty("contacts").GetArrayLength().Should().Be(2);
        detail.GetProperty("recentActivities")[0].Str("subject").Should().Be("Gặp khảo sát");
        detail.GetProperty("contracts").GetArrayLength().Should().Be(0);

        // update requires rowVersion
        var upd = await s1.PutJson($"/api/v1/customers/{id}", new { name = detail.Str("name"), taxCode = tax, industry = "Xây dựng", province = "Đà Nẵng", rowVersion = detail.Str("rowVersion") });
        upd.Str("industry").Should().Be("Xây dựng");
        (await s1.PutAsJsonAsync($"/api/v1/customers/{id}", new { name = "x", rowVersion = detail.Str("rowVersion") })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Pipeline_stage_changes_history_and_events()
    {
        var (_, s) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        var cust = await s.PostJson("/api/v1/customers", new { name = "Pipeline Co " + U() }, 201);
        var cid = cust.Id();
        var o1 = await s.PostJson("/api/v1/opportunities", new { name = "HrOnline 300 NV", customerId = cid, estimatedValue = 100_000_000 }, 201);
        var o2 = await s.PostJson("/api/v1/opportunities", new { name = "ConBase", customerId = cid, estimatedValue = 300_000_000, stage = "DEMO" }, 201);
        o2.GetProperty("probability").GetInt32().Should().Be(45);
        (await s.PostAsJsonAsync("/api/v1/opportunities", new { name = "Bad", customerId = cid, stage = "WON" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await s.PostAsJsonAsync($"/api/v1/opportunities/{o1.Id()}/stage", new { stage = "WON" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.PostAsJsonAsync($"/api/v1/opportunities/{o1.Id()}/stage", new { stage = "NOPE" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var q = await s.PostJson($"/api/v1/opportunities/{o1.Id()}/stage", new { stage = "QUOTING", note = "Đã chốt phạm vi" });
        q.GetProperty("probability").GetInt32().Should().Be(55);
        var won = await s.PostJson($"/api/v1/opportunities/{o1.Id()}/stage", new { stage = "WON", winLossReason = "Giá tốt, triển khai nhanh" });
        won.Str("winLossReason").Should().Be("Giá tốt, triển khai nhanh");
        won.GetProperty("closedAt").ValueKind.Should().NotBe(System.Text.Json.JsonValueKind.Null);
        won.GetProperty("stageHistory").EnumerateArray().Select(h => h.Str("toStage")).Should().Equal("NEW", "QUOTING", "WON");
        var lost = await s.PostJson($"/api/v1/opportunities/{o2.Id()}/stage", new { stage = "LOST", winLossReason = "Chọn đối thủ" });
        lost.GetProperty("probability").GetInt32().Should().Be(0);
        (await s.GetJson($"/api/v1/customers/{cid}")).Str("status").Should().Be("ACTIVE");

        var o3 = await s.PostJson("/api/v1/opportunities", new { name = "xFlow AI", customerId = cid, estimatedValue = 200_000_000, stage = "NEGOTIATION" }, 201);
        var pipeline = await s.GetJson($"/api/v1/opportunities/pipeline?customerId={cid}");
        pipeline.GetArrayLength().Should().Be(12);
        pipeline[0].Str("stage").Should().Be("NEW");
        var neg = pipeline.EnumerateArray().Single(p => p.Str("stage") == "NEGOTIATION");
        neg.GetProperty("count").GetInt32().Should().Be(1);
        neg.GetProperty("totalValue").GetDecimal().Should().Be(200_000_000m);
        neg.GetProperty("weightedValue").GetDecimal().Should().Be(140_000_000m);
        neg.GetProperty("items")[0].Id().Should().Be(o3.Id());
        pipeline.EnumerateArray().Single(p => p.Str("stage") == "WON").GetProperty("totalValue").GetDecimal().Should().Be(100_000_000m);
        (await other.GetJson($"/api/v1/opportunities/pipeline?customerId={cid}")).EnumerateArray().Sum(p => p.GetProperty("count").GetInt32()).Should().Be(0);
        (await other.GetAsync($"/api/v1/opportunities/{o3.Id()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var c = await _f.OpenAsync();
        var events = (await c.QueryAsync<string>("SELECT EventType FROM wf.DomainEvents WHERE EntityType='OPPORTUNITY' AND EntityId IN @ids",
            new { ids = new[] { o1.Id(), o2.Id() } })).ToList();
        events.Count(e => e == "opportunity.stage_changed").Should().Be(3);
        events.Should().Contain("opportunity.won").And.Contain("opportunity.lost").And.Contain("opportunity.created");

        // activity on an opportunity bumps LastActivityAt
        var before = await c.ExecuteScalarAsync<DateTime?>("SELECT LastActivityAt FROM crm.Opportunities WHERE Id=@id", new { id = o3.Id() });
        await s.PostJson("/api/v1/activities", new { entityType = "OPPORTUNITY", entityId = o3.Id(), activityType = "CALL", subject = "Gọi đàm phán", activityAt = DateTime.UtcNow.AddMinutes(5) }, 201);
        (await c.ExecuteScalarAsync<DateTime?>("SELECT LastActivityAt FROM crm.Opportunities WHERE Id=@id", new { id = o3.Id() })).Should().BeAfter(before!.Value);
        var acts = await s.GetJson($"/api/v1/activities?entityType=OPPORTUNITY&entityId={o3.Id()}");
        acts.GetProperty("total").GetInt32().Should().Be(1);
        (await other.GetJson($"/api/v1/activities?entityType=OPPORTUNITY&entityId={o3.Id()}")).GetProperty("total").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Tasks_my_overdue_complete()
    {
        var (meId, me) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        var overdue = await me.PostJson("/api/v1/tasks", new { title = "Gửi báo giá", dueAt = DateTime.UtcNow.AddHours(-2), priority = "HIGH" }, 201);
        var future = await me.PostJson("/api/v1/tasks", new { title = "Gọi lại", dueAt = DateTime.UtcNow.AddDays(1) }, 201);
        overdue.Id("assigneeUserId").Should().Be(meId);
        overdue.GetProperty("isOverdue").GetBoolean().Should().BeTrue();

        var mine = await me.GetJson("/api/v1/tasks?assignee=me");
        mine.GetProperty("total").GetInt32().Should().Be(2);
        var od = await me.GetJson("/api/v1/tasks?assignee=me&overdue=true");
        od.GetProperty("items").EnumerateArray().Select(t => t.Id()).Should().Equal(overdue.Id());
        (await other.GetAsync($"/api/v1/tasks/{overdue.Id()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var done = await me.PostJson($"/api/v1/tasks/{overdue.Id()}/complete", new { });
        done.Str("status").Should().Be("DONE");
        done.GetProperty("completedAt").ValueKind.Should().NotBe(System.Text.Json.JsonValueKind.Null);
        (await me.GetJson("/api/v1/tasks?assignee=me&overdue=true")).GetProperty("total").GetInt32().Should().Be(0);
        var inProgress = await me.PostJson($"/api/v1/tasks/{future.Id()}/status", new { status = "IN_PROGRESS" });
        inProgress.Str("status").Should().Be("IN_PROGRESS");
        (await me.PostAsJsonAsync($"/api/v1/tasks/{future.Id()}/status", new { status = "BOGUS" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var upd = await me.PutJson($"/api/v1/tasks/{future.Id()}", new { title = "Gọi lại lần 2", priority = "LOW", rowVersion = inProgress.Str("rowVersion") });
        upd.Str("title").Should().Be("Gọi lại lần 2");
        (await me.PutAsJsonAsync($"/api/v1/tasks/{future.Id()}", new { title = "x", rowVersion = future.Str("rowVersion") })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
