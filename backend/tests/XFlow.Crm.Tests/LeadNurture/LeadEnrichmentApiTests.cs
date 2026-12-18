using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Tests.Crm;

namespace XFlow.Crm.Tests.LeadNurture;

/// <summary>Intake enrichment log, configurable assignment rules and the lead merge, through the real API and intake service.</summary>
public class LeadEnrichmentApiTests : IClassFixture<CrmFactory>
{
    private readonly CrmFactory _f;
    public LeadEnrichmentApiTests(CrmFactory f) => _f = f;

    private static string Uniq() => Guid.NewGuid().ToString("N")[..8];
    private static string Phone() => "09" + Random.Shared.Next(10000000, 99999999);

    private static List<JsonElement> Steps(JsonElement log, string step) => log.EnumerateArray().Where(e => e.Str("step") == step).ToList();

    [Fact]
    public async Task Intake_logs_normalisation_free_mail_domain_customer_match_and_assignment()
    {
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var u = Uniq();
        var phone = Phone();
        var r = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Phạm Văn Dũng", Phone = "+84 " + phone[1..4] + " " + phone[4..], Email = $"Dung.{u}@Gmail.com", CompanyName = $"Công ty Cổ phần Gỗ {u}",
            Website = $"https://www.go{u}.vn/lien-he", RequestType = "CONTACT", SourceChannel = "WEBSITE", SourceWebsite = "xflow.vn", ProductLine = "XFLOW"
        });
        var log = await manager.GetJson($"/api/v1/leads/{r.LeadId}/enrichment");
        Steps(log, "NORMALIZE_PHONE").Single().Str("newValue").Should().Be(phone);
        Steps(log, "NORMALIZE_EMAIL").Single().Str("newValue").Should().Be($"dung.{u}@gmail.com");
        Steps(log, "FREE_MAIL_IGNORED").Single().Str("oldValue").Should().Be("gmail.com");
        Steps(log, "DERIVE_DOMAIN").Single().Str("newValue").Should().Be($"go{u}.vn");
        Steps(log, "NORMALIZE_COMPANY").Single().Str("newValue").Should().Be($"go {u}");
        Steps(log, "ASSIGNMENT").Should().ContainSingle();
        var lead = await manager.GetJson($"/api/v1/leads/{r.LeadId}");
        lead.Str("companyDomain").Should().Be($"go{u}.vn");

        // corporate e-mail domain → company domain → existing customer matched by domain
        await using var c = await _f.OpenAsync();
        var customerId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Customers (Name, NormalizedName, Status, WebsiteDomain) OUTPUT INSERTED.Id
VALUES (@n, UPPER(@n), 'ACTIVE', @d)", new { n = $"Thép {u}", d = $"thep{u}.vn" });
        var r2 = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Lê Thị Hoa", Email = $"hoa@thep{u}.vn", RequestType = "DEMO", SourceChannel = "WEBSITE", SourceWebsite = "hronline.vn"
        });
        r2.CustomerId.Should().Be(customerId);
        var log2 = await manager.GetJson($"/api/v1/leads/{r2.LeadId}/enrichment");
        Steps(log2, "DERIVE_DOMAIN").Single().Str("newValue").Should().Be($"thep{u}.vn");
        var match = Steps(log2, "MATCH_CUSTOMER").Single();
        match.Id("refEntityId").Should().Be(customerId);
        match.Str("refLabel").Should().Be($"Thép {u}");

        // a second lead of the same company (another person) is flagged as similar, not duplicate
        var r3 = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Ngô Văn Tài", Email = $"tai@thep{u}.vn", RequestType = "PRICING", SourceChannel = "WEBSITE", SourceWebsite = "hronline.vn"
        });
        r3.IsDuplicate.Should().BeFalse();
        Steps(await manager.GetJson($"/api/v1/leads/{r3.LeadId}/enrichment"), "SIMILAR_LEADS").Single().Str("newValue").Should().Contain(r2.LeadCode);
    }

    [Fact]
    public async Task Enrichment_log_follows_the_lead_data_scope()
    {
        var u = Uniq();
        var r = await _f.IntakeAsync(new LeadIntakeCommand { FullName = "Vũ Minh", Email = $"minh@vu{u}.vn", RequestType = "CONTACT", SourceChannel = "MANUAL" });
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        // a sales staff (own scope) who does not own the lead cannot read it
        if (r.OwnerUserId is not null)
        {
            (await staff.GetAsync($"/api/v1/leads/{r.LeadId}/enrichment")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
            (await staff.GetAsync($"/api/v1/leads/{r.LeadId}/merge-candidates")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        }
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        (await support.GetAsync($"/api/v1/leads/{r.LeadId}/enrichment")).StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Assignment_rule_round_robins_matching_leads_and_explains_it()
    {
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var a = await _f.CreateUserAsync($"rr-a-{Uniq()}@test.local", roles: new[] { "SALES_STAFF" }, fullName: "Sales A");
        var b = await _f.CreateUserAsync($"rr-b-{Uniq()}@test.local", roles: new[] { "SALES_STAFF" }, fullName: "Sales B");
        var site = $"site{Uniq()}.vn";

        // validation and authorization
        await manager.PostJson("/api/v1/lead-assignment-rules", new { name = "Thiếu người", memberUserIds = Array.Empty<long>() }, 400);
        await manager.PostJson("/api/v1/lead-assignment-rules", new { name = "Sai", productLines = new[] { "NOPE" }, memberUserIds = new[] { a } }, 400);
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        (await staff.GetAsync("/api/v1/lead-assignment-rules")).StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);

        var rule = await manager.PostJson("/api/v1/lead-assignment-rules", new
        {
            name = "Miền Trung " + site, priority = 1, productLines = new[] { "CONBASE" }, provinces = new[] { "Đà Nẵng" }, sourceChannels = new[] { "WEBSITE" },
            sourceWebsites = new[] { "https://" + site + "/form" }, method = "ROUND_ROBIN", memberUserIds = new[] { b, a }
        }, 201);
        var ruleId = rule.Id();
        rule.GetProperty("sourceWebsites")[0].GetString().Should().Be(site);

        // preview does not advance the pointer
        var preview = await manager.PostJson("/api/v1/lead-assignment-rules/test", new { productLine = "CONBASE", province = "TP. Đà Nẵng", sourceChannel = "WEBSITE", sourceWebsite = site });
        preview.GetProperty("matched").GetBoolean().Should().BeTrue();
        preview.Id("ownerUserId").Should().Be(Math.Min(a, b));
        (await manager.PostJson("/api/v1/lead-assignment-rules/test", new { productLine = "CONBASE", province = "Hà Nội", sourceChannel = "WEBSITE", sourceWebsite = site }))
            .GetProperty("matched").GetBoolean().Should().BeFalse();

        var owners = new List<long?>();
        for (var i = 0; i < 3; i++)
        {
            var r = await _f.IntakeAsync(new LeadIntakeCommand
            {
                FullName = $"Khách {i}", Email = $"k{i}.{Uniq()}@gmail.com", Province = "Thành phố Đà Nẵng", ProductLine = "CONBASE", RequestType = "DEMO",
                SourceChannel = "WEBSITE", SourceWebsite = site
            });
            owners.Add(r.OwnerUserId);
            if (i == 0)
            {
                var lead = await manager.GetJson($"/api/v1/leads/{r.LeadId}");
                lead.Id("assignmentRuleId").Should().Be(ruleId);
                var log = await manager.GetJson($"/api/v1/leads/{r.LeadId}/enrichment");
                var assignment = Steps(log, "ASSIGNMENT").Single();
                assignment.Str("oldValue").Should().Be("RULE");
                assignment.Str("refEntityType").Should().Be("RULE");
                assignment.Str("refLabel").Should().Be("Miền Trung " + site);
            }
        }
        var lo = Math.Min(a, b); var hi = Math.Max(a, b);
        owners.Should().Equal(lo, hi, lo);

        var saved = await manager.GetJson($"/api/v1/lead-assignment-rules/{ruleId}");
        saved.GetProperty("assignedCount").GetInt32().Should().Be(3);

        // switching to LEAST_LOADED gives the next lead to the member with fewer open leads (hi has 1, lo has 2)
        await manager.PutJson($"/api/v1/lead-assignment-rules/{ruleId}", new
        {
            name = saved.Str("name"), priority = 1, productLines = new[] { "CONBASE" }, provinces = new[] { "Đà Nẵng" }, sourceChannels = new[] { "WEBSITE" },
            sourceWebsites = new[] { site }, method = "LEAST_LOADED", memberUserIds = new[] { a, b }, rowVersion = saved.Str("rowVersion")
        });
        var r4 = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Khách 4", Email = $"k4.{Uniq()}@gmail.com", Province = "Đà Nẵng", ProductLine = "CONBASE", RequestType = "DEMO", SourceChannel = "WEBSITE", SourceWebsite = site
        });
        r4.OwnerUserId.Should().Be(hi);

        // a deleted rule no longer applies
        (await manager.DeleteAsync($"/api/v1/lead-assignment-rules/{ruleId}")).StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);
        var r5 = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Khách 5", Email = $"k5.{Uniq()}@gmail.com", Province = "Đà Nẵng", ProductLine = "CONBASE", RequestType = "DEMO", SourceChannel = "WEBSITE", SourceWebsite = site
        });
        var log5 = await manager.GetJson($"/api/v1/leads/{r5.LeadId}/enrichment");
        Steps(log5, "ASSIGNMENT").Single().Str("oldValue").Should().NotBe("RULE");
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='LEAD_ASSIGNMENT_RULE' AND EntityId=@ruleId", new { ruleId })).Should().Be(3);
    }

    [Fact]
    public async Task Merge_moves_history_fills_fields_and_marks_the_source_merged()
    {
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var u = Uniq();
        var target = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Nguyễn An", Email = $"an@thep{u}.vn", Phone = Phone(), CompanyName = $"Công ty TNHH Thép {u}", RequestType = "CONTACT", SourceChannel = "WEBSITE",
            SourceWebsite = "xflow.vn"
        });
        var source = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Nguyễn Văn An (Giám đốc)", Email = $"giamdoc@thep{u}.vn", Phone = Phone(), CompanyName = $"Thép {u} JSC", TaxCode = "01" + Random.Shared.Next(10000000, 99999999),
            Province = "Hải Phòng", RequestType = "DEMO", SourceChannel = "WEBSITE", SourceWebsite = "hronline.vn", MarketingConsent = true
        });
        source.IsDuplicate.Should().BeFalse();
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync(@"INSERT INTO crm.Activities (EntityType, EntityId, ActivityType, Subject, Content, ActivityAt) VALUES ('LEAD', @id, 'NOTE', N'Ghi chú', N'Khách hẹn gọi lại', SYSUTCDATETIME());
INSERT INTO mkt.EntityTags (EntityType, EntityId, Tag) VALUES ('LEAD', @id, @tag);", new { id = source.LeadId, tag = "vip" + u[..4] });

        var candidates = await manager.GetJson($"/api/v1/leads/{target.LeadId}/merge-candidates");
        var cand = candidates.EnumerateArray().Single(x => x.Id() == source.LeadId);
        cand.GetProperty("reasons").EnumerateArray().Select(x => x.GetString()).Should().Contain(new[] { "COMPANY_DOMAIN", "COMPANY_NAME" });
        cand.GetProperty("confidence").GetInt32().Should().Be(45);
        cand.GetProperty("mergeable").GetBoolean().Should().BeTrue();
        cand.GetProperty("fields").GetProperty("taxCode").GetString().Should().NotBeNull();

        // authorization and validation
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        (await staff.PostAsJsonAsync($"/api/v1/leads/{target.LeadId}/merge", new { sourceLeadId = source.LeadId })).StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);
        (await manager.PostJson($"/api/v1/leads/{target.LeadId}/merge", new { sourceLeadId = target.LeadId }, 422)).Str("code").Should().Be("lead_merge_self");
        await manager.PostJson($"/api/v1/leads/{target.LeadId}/merge", new { sourceLeadId = source.LeadId, takeFromSource = new[] { "nope" } }, 400);

        var result = await manager.PostJson($"/api/v1/leads/{target.LeadId}/merge", new { sourceLeadId = source.LeadId, takeFromSource = new[] { "fullName" } });
        result.GetProperty("activitiesMoved").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        result.GetProperty("tasksMoved").GetInt32().Should().Be(1);
        var updated = result.GetProperty("fieldsUpdated").EnumerateArray().Select(x => x.GetString()).ToList();
        updated.Should().Contain(new[] { "fullName", "taxCode", "province", "marketingConsent" });
        updated.Should().NotContain("email");

        var t = await manager.GetJson($"/api/v1/leads/{target.LeadId}");
        t.Str("fullName").Should().Be("Nguyễn Văn An (Giám đốc)");
        t.Str("email").Should().Be($"an@thep{u}.vn");
        t.Str("province").Should().Be("Hải Phòng");
        t.GetProperty("marketingConsent").GetBoolean().Should().BeTrue();
        var s = await manager.GetJson($"/api/v1/leads/{source.LeadId}");
        s.Str("status").Should().Be("DUPLICATE");
        s.Id("mergedIntoLeadId").Should().Be(target.LeadId);
        s.Id("duplicateOfLeadId").Should().Be(target.LeadId);

        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Activities WHERE EntityType='LEAD' AND EntityId=@id AND ActivityType='NOTE'", new { id = target.LeadId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Activities WHERE EntityType='LEAD' AND EntityId=@id", new { id = source.LeadId })).Should().Be(0);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM crm.Tasks WHERE SourceKey=@k", new { k = $"lead-intake:{source.LeadId}" })).Should().Be("CANCELLED");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.EntityTags WHERE EntityType='LEAD' AND EntityId=@id", new { id = target.LeadId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='lead.merged' AND EntityId=@id", new { id = target.LeadId })).Should().Be(1);
        Steps(await manager.GetJson($"/api/v1/leads/{target.LeadId}/enrichment"), "MERGE").Single().Id("refEntityId").Should().Be(source.LeadId);

        // the merged lead is no longer suggested and cannot be merged again
        (await manager.GetJson($"/api/v1/leads/{target.LeadId}/merge-candidates")).EnumerateArray().Select(x => x.Id("id")).Should().NotContain(source.LeadId);
        (await manager.PostJson($"/api/v1/leads/{target.LeadId}/merge", new { sourceLeadId = source.LeadId }, 422)).Str("code").Should().Be("lead_already_merged");
    }

    [Fact]
    public async Task Converted_lead_cannot_be_merged_away()
    {
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var u = Uniq();
        var a = await _f.IntakeAsync(new LeadIntakeCommand { FullName = "A", Email = $"a@co{u}.vn", RequestType = "CONTACT", SourceChannel = "MANUAL", CompanyName = $"Co {u}" });
        var b = await _f.IntakeAsync(new LeadIntakeCommand { FullName = "B", Email = $"b@co{u}.vn", RequestType = "CONTACT", SourceChannel = "MANUAL", CompanyName = $"Co {u}" });
        await manager.PostJson($"/api/v1/leads/{b.LeadId}/convert", new { createOpportunity = false });
        (await manager.PostJson($"/api/v1/leads/{a.LeadId}/merge", new { sourceLeadId = b.LeadId }, 422)).Str("code").Should().Be("lead_merge_converted");
        // the other direction is allowed
        await manager.PostJson($"/api/v1/leads/{b.LeadId}/merge", new { sourceLeadId = a.LeadId });
    }
}
