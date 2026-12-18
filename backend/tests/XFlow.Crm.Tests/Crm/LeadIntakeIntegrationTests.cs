using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;

namespace XFlow.Crm.Tests.Crm;

public class LeadIntakeIntegrationTests : IClassFixture<CrmFactory>
{
    private readonly CrmFactory _f;
    public LeadIntakeIntegrationTests(CrmFactory f) => _f = f;

    private static string Uniq() => Guid.NewGuid().ToString("N")[..8];
    private static string Phone() => "09" + Random.Shared.Next(10000000, 99999999);
    private static string Tax() => Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();

    [Fact]
    public async Task Website_lead_is_scored_assigned_tasked_notified_and_published()
    {
        var (managerId, _) = await _f.LoginAsAsync("SALES_MANAGER");
        var appId = await _f.AppIdAsync("hronline");
        var u = Uniq();
        var r = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Nguyễn Văn An", Phone = "+84 " + Phone()[1..], Email = $"an.{u}@cty{u}.vn", JobTitle = "Giám đốc nhân sự",
            CompanyName = $"Công ty TNHH Thép {u}", TaxCode = Tax(), CompanySize = "51-200", Needs = "Cần phần mềm chấm công, tính lương",
            RequestType = "DEMO", SourceChannel = "WEBSITE", SourceApplicationId = appId, SourceWebsite = "https://hronline.vn/dang-ky-demo",
            MarketingConsent = true, DefaultOwnerUserId = managerId
        });

        r.IsDuplicate.Should().BeFalse();
        r.Score.Should().BeGreaterThan(0);
        r.OwnerUserId.Should().NotBeNull();
        r.TaskId.Should().NotBeNull();

        await using var c = await _f.OpenAsync();
        var lead = await c.QuerySingleAsync("SELECT * FROM crm.Leads WHERE Id=@id", new { id = r.LeadId });
        ((string)lead.ProductLine).Should().Be("HRONLINE");            // resolved from the integration application
        ((long?)lead.ProductId).Should().NotBeNull();
        ((string)lead.SourceWebsite).Should().Be("hronline.vn");
        ((string)lead.NormalizedPhone).Should().StartWith("09");
        ((string)lead.Grade).Should().Be(r.Grade);
        ((string)lead.Priority).Should().Be("HIGH");                     // demo request
        JsonDocument.Parse((string)lead.ScoreReasonsJson).RootElement.GetArrayLength().Should().Be(8);

        var task = await c.QuerySingleAsync("SELECT * FROM crm.Tasks WHERE SourceKey=@k", new { k = $"lead-intake:{r.LeadId}" });
        ((long)task.Id).Should().Be(r.TaskId!.Value);
        ((long?)task.AssigneeUserId).Should().Be(r.OwnerUserId);
        ((DateTime)task.DueAt).Should().BeCloseTo(((DateTime)lead.CreatedAt).AddHours(4), TimeSpan.FromSeconds(5));

        var evt = await c.QuerySingleAsync("SELECT * FROM wf.DomainEvents WHERE EventType='lead.created' AND EntityId=@id", new { id = r.LeadId });
        ((long?)evt.OriginApplicationId).Should().Be(appId);
        var payload = JsonDocument.Parse((string)evt.PayloadJson).RootElement;
        payload.GetProperty("code").GetString().Should().Be(r.LeadCode);
        payload.GetProperty("sourceWebsite").GetString().Should().Be("hronline.vn");
        payload.GetProperty("isDuplicate").GetBoolean().Should().BeFalse();
        payload.GetProperty("sourceApplicationId").GetInt64().Should().Be(appId);
        payload.GetProperty("grade").GetString().Should().Be(r.Grade);

        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@o AND EntityType='LEAD' AND EntityId=@id",
            new { o = r.OwnerUserId, id = r.LeadId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='lead.created' AND EntityId=@id", new { id = r.LeadId })).Should().Be(1);
    }

    [Fact]
    public async Task Same_person_from_another_website_becomes_duplicate_of_original()
    {
        var phone = Phone();
        var u = Uniq();
        var first = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Trần Thị Bình", Phone = phone, Email = $"binh.{u}@gmail.com", RequestType = "CONTACT", SourceChannel = "WEBSITE",
            SourceWebsite = "xflow.vn", ProductLine = "XFLOW"
        });
        var second = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Trần Bình", Phone = "+84" + phone[1..], RequestType = "PRICING", SourceChannel = "WEBSITE", SourceWebsite = "landcore.vn",
            ProductLine = "LANDCORE"
        });

        second.IsDuplicate.Should().BeTrue();
        second.DuplicateOfLeadId.Should().Be(first.LeadId);
        second.OwnerUserId.Should().Be(first.OwnerUserId);
        second.TaskId.Should().BeNull();

        // a third registration still points at the original lead
        var third = await _f.IntakeAsync(new LeadIntakeCommand { Email = $"BINH.{u}@gmail.com ", SourceChannel = "WEBSITE", SourceWebsite = "conbase.vn" });
        third.DuplicateOfLeadId.Should().Be(first.LeadId);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Leads WHERE Id=@id", new { id = second.LeadId })).Should().Be("DUPLICATE");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE EntityType='LEAD' AND EntityId IN @ids",
            new { ids = new[] { first.LeadId, second.LeadId, third.LeadId } })).Should().Be(1);
        var subjects = (await c.QueryAsync<string>("SELECT Subject FROM crm.Activities WHERE EntityType='LEAD' AND EntityId=@id", new { id = first.LeadId })).ToList();
        subjects.Should().Contain("Khách đăng ký lại từ landcore.vn").And.Contain("Khách đăng ký lại từ conbase.vn");
        (await c.ExecuteScalarAsync<DateTime?>("SELECT LastActivityAt FROM crm.Leads WHERE Id=@id", new { id = first.LeadId })).Should().NotBeNull();
        var dupEvent = await c.ExecuteScalarAsync<string>("SELECT PayloadJson FROM wf.DomainEvents WHERE EventType='lead.created' AND EntityId=@id", new { id = second.LeadId });
        JsonDocument.Parse(dupEvent!).RootElement.GetProperty("isDuplicate").GetBoolean().Should().BeTrue();
        // engagement (prior registrations) contributes to the duplicate's score
        var reasons = await c.ExecuteScalarAsync<string>("SELECT ScoreReasonsJson FROM crm.Leads WHERE Id=@id", new { id = third.LeadId });
        JsonDocument.Parse(reasons!).RootElement.EnumerateArray().Single(e => e.GetProperty("criterion").GetString() == "engagement")
            .GetProperty("points").GetInt32().Should().Be(3); // 1 prior registration (by email) x 3
    }

    [Fact]
    public async Task Company_registering_from_several_websites_links_to_one_customer()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_MANAGER");
        var u = Uniq();
        var tax = Tax();
        var first = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Lê Minh", Email = $"minh@xaydung{u}.vn", CompanyName = $"CTCP Xây dựng {u}", TaxCode = tax, SourceChannel = "WEBSITE",
            SourceWebsite = "conbase.vn", RequestType = "DEMO"
        });
        var conv = await sales.PostJson($"/api/v1/leads/{first.LeadId}/convert", new { createOpportunity = false });
        var customerId = conv.Id("customerId");
        conv.GetProperty("customerCreated").GetBoolean().Should().BeTrue();

        // different person, same tax code, from HrOnline
        var byTax = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Phạm Hoa", Phone = Phone(), CompanyName = $"Xây dựng {u}", TaxCode = tax, SourceChannel = "WEBSITE", SourceWebsite = "hronline.vn"
        });
        // different person, corporate email domain matching the customer's website domain, from xFlow
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE crm.Customers SET WebsiteDomain=@d WHERE Id=@customerId", new { d = $"xaydung{u}.vn", customerId });
        var byDomain = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Đỗ Nam", Email = $"nam@xaydung{u}.vn", SourceChannel = "WEBSITE", SourceWebsite = "xflow.vn"
        });
        // the original contact registering again from LandCore with a new phone (email matches the contact)
        var byContact = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Lê Minh", Email = $"MINH@xaydung{u}.vn", Phone = Phone(), SourceChannel = "WEBSITE", SourceWebsite = "landcore.vn"
        });

        byTax.CustomerId.Should().Be(customerId);
        byDomain.CustomerId.Should().Be(customerId);
        byContact.CustomerId.Should().Be(customerId);
        await using var db = await _f.OpenAsync();
        (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Customers WHERE TaxCode=@tax", new { tax })).Should().Be(1);
        (await db.ExecuteScalarAsync<long?>("SELECT ContactId FROM crm.Leads WHERE Id=@id", new { id = byContact.LeadId })).Should().Be(conv.Id("contactId"));

        byTax.IsDuplicate.Should().BeTrue(); // same tax code within 180 days
        byDomain.IsDuplicate.Should().BeFalse();
        // converting the xFlow lead attaches it to the same customer instead of creating a second one
        var conv2 = await sales.PostJson($"/api/v1/leads/{byDomain.LeadId}/convert", new { createOpportunity = true, estimatedValue = 120_000_000 });
        conv2.Id("customerId").Should().Be(customerId);
        conv2.GetProperty("customerCreated").GetBoolean().Should().BeFalse();
        (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Customers WHERE TaxCode=@tax OR NormalizedName LIKE @n", new { tax, n = $"%{u}%" })).Should().Be(1);
    }

    [Fact]
    public async Task Round_robin_prefers_product_skill_and_balances_load()
    {
        await _f.DeactivateAllSalesUsersAsync();
        var a = await _f.CreateUserAsync($"a-{Uniq()}@test.local", roles: new[] { "SALES_STAFF" });
        var b = await _f.CreateUserAsync($"b-{Uniq()}@test.local", roles: new[] { "SALES_MANAGER" });
        var other = await _f.CreateUserAsync($"o-{Uniq()}@test.local", roles: new[] { "SALES_STAFF" });
        await _f.AddSkillAsync(a, "SALES_LANDCORE");
        await _f.AddSkillAsync(b, "SALES_LANDCORE");

        var owners = new List<long?>();
        for (var i = 0; i < 4; i++)
            owners.Add((await _f.IntakeAsync(new LeadIntakeCommand { Phone = Phone(), ProductLine = "LANDCORE", SourceChannel = "WEBSITE", SourceWebsite = "landcore.vn" })).OwnerUserId);
        owners.Should().OnlyContain(o => o == a || o == b);
        owners.Count(o => o == a).Should().Be(2);
        owners[0].Should().NotBe(owners[1]);

        // no one has the CONBASE skill → fallback to SALES_STAFF only, least loaded first
        var conbase = await _f.IntakeAsync(new LeadIntakeCommand { Phone = Phone(), ProductLine = "CONBASE", SourceChannel = "WEBSITE" });
        conbase.OwnerUserId.Should().Be(other);

        // explicit owner wins
        var explicitOwner = await _f.IntakeAsync(new LeadIntakeCommand { Phone = Phone(), ProductLine = "LANDCORE", OwnerUserId = other });
        explicitOwner.OwnerUserId.Should().Be(other);

        // nobody active → default owner → unassigned
        await _f.DeactivateAllSalesUsersAsync();
        var admin = await _f.CreateUserAsync($"adm-{Uniq()}@test.local", roles: new[] { "ADMIN" });
        (await _f.IntakeAsync(new LeadIntakeCommand { Phone = Phone(), DefaultOwnerUserId = admin })).OwnerUserId.Should().Be(admin);
        var none = await _f.IntakeAsync(new LeadIntakeCommand { Phone = Phone() });
        none.OwnerUserId.Should().BeNull();
        none.TaskId.Should().NotBeNull();
    }

    [Fact]
    public async Task Invalid_intake_is_rejected_and_task_writer_is_idempotent()
    {
        var act = () => _f.IntakeAsync(new LeadIntakeCommand { FullName = "No contact" });
        await act.Should().ThrowAsync<XFlow.Crm.Core.Common.ValidationException>();
        var bad = () => _f.IntakeAsync(new LeadIntakeCommand { Phone = Phone(), Email = "not-mail", TaxCode = "123" });
        (await bad.Should().ThrowAsync<XFlow.Crm.Core.Common.ValidationException>()).Which.Errors.Keys.Should().Contain(new[] { "email", "taxCode" });

        using var scope = _f.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<ITaskWriter>();
        await using var c = await _f.OpenAsync();
        var key = "test:" + Uniq();
        var id1 = await writer.CreateAsync(c, null, new CreateTaskCommand("Gọi lại", null, "CALL", null, null, null, DateTime.UtcNow.AddHours(1), "HIGH", key));
        var id2 = await writer.CreateAsync(c, null, new CreateTaskCommand("Gọi lại lần 2", null, "CALL", null, null, null, null, "LOW", key));
        id2.Should().Be(id1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Tasks WHERE SourceKey=@key", new { key })).Should().Be(1);
    }
}
