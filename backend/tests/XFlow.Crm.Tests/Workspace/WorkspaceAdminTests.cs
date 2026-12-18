using System.Net;
using System.Net.Http.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Tests.Identity;

namespace XFlow.Crm.Tests.Workspace;

public class GlobalSearchTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public GlobalSearchTests(IdentityApiFactory f) => _f = f;

    [Fact]
    public async Task Search_groups_follow_permissions_and_data_scope()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (otherId, _) = await _f.LoginAsAsync("SALES_STAFF");
        var token = "Zq" + Guid.NewGuid().ToString("N")[..8];
        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync(@"INSERT INTO crm.Leads (FullName, CompanyName, RequestType, SourceChannel, Status, OwnerUserId)
VALUES (@n1, N'Công ty A', 'CONTACT', 'MANUAL', 'NEW', @staffId), (@n2, N'Công ty B', 'CONTACT', 'MANUAL', 'NEW', @otherId)",
                new { n1 = $"Lead {token} của tôi", n2 = $"Lead {token} của người khác", staffId, otherId });
            await c.ExecuteAsync("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId) VALUES (@n, UPPER(@n), @staffId)", new { n = $"Khách {token}", staffId });
            await c.ExecuteAsync("INSERT INTO crm.Products (Code, Name, ProductLine, Category, LicenseModel) VALUES (@code, @n, 'XFLOW', 'SOFTWARE', 'SUBSCRIPTION')",
                new { code = "P-" + token, n = $"Sản phẩm {token}" });
        }

        var r = await staff.GetAsync($"/api/v1/search?q={token}").ShouldBe(HttpStatusCode.OK);
        var groups = r.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("key").GetString()!);
        groups["leads"].GetProperty("total").GetInt32().Should().Be(1, "only the user's own lead is in scope");
        groups["leads"].GetProperty("items")[0].GetProperty("link").GetString().Should().StartWith("/leads/");
        groups["customers"].GetProperty("total").GetInt32().Should().Be(1);
        groups["products"].GetProperty("total").GetInt32().Should().Be(1);
        groups.Should().NotContainKey("projects", "sales staff has no projects.view");
        groups.Should().NotContainKey("tickets");

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var all = await admin.GetAsync($"/api/v1/search?q={token}&groups=leads,projects").ShouldBe(HttpStatusCode.OK);
        var adminGroups = all.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("key").GetString()!);
        adminGroups.Keys.Should().BeEquivalentTo("leads", "projects");
        adminGroups["leads"].GetProperty("total").GetInt32().Should().Be(2);

        await staff.GetAsync("/api/v1/search?q=a").ShouldBe(HttpStatusCode.BadRequest);
        await staff.GetAsync($"/api/v1/search?q={token}&groups=nope").ShouldBe(HttpStatusCode.BadRequest);
        var customerId = await _f.CreateCustomerAsync();
        var portalId = await _f.CreateUserAsync(IdentityTestSupport.Email("portal"), roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER", customerId: customerId);
        await (await _f.ClientForAsync(portalId)).GetAsync($"/api/v1/search?q={token}").ShouldBe(HttpStatusCode.Forbidden);
        await _f.CreateClient().GetAsync($"/api/v1/search?q={token}").ShouldBe(HttpStatusCode.Unauthorized);
    }
}

public class LeadScoringSettingsTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public LeadScoringSettingsTests(IdentityApiFactory f) => _f = f;

    private static Dictionary<string, int> Weights(int industry = 15, int size = 15, int need = 15, int engagement = 10, int intent = 15, int budget = 10, int dm = 10, int ready = 10) =>
        new()
        {
            ["industry_fit"] = industry, ["company_size"] = size, ["software_need"] = need, ["engagement"] = engagement, ["request_intent"] = intent,
            ["budget"] = budget, ["decision_maker"] = dm, ["deployment_readiness"] = ready,
        };

    [Fact]
    public void Scorer_rescales_criteria_to_the_configured_weights()
    {
        var input = new LeadScoringInput { RequestType = "PRICING", Budget = 100_000_000m, HasDecisionMaker = true };
        var std = LeadScorer.Score(input);
        std.Should().BeEquivalentTo(LeadScorer.Score(input, LeadScoringConfig.Default));
        var cfg = new LeadScoringConfig { Weights = Weights(industry: 0, intent: 30), HotThreshold = 40, WarmThreshold = 20 };
        cfg.Validate().Should().BeEmpty();
        var custom = LeadScorer.Score(input, cfg);
        custom.Reasons.Single(r => r.Criterion == "request_intent").Points.Should().Be(30);
        custom.Reasons.Single(r => r.Criterion == "request_intent").MaxPoints.Should().Be(30);
        custom.Reasons.Single(r => r.Criterion == "industry_fit").Points.Should().Be(0);
        custom.Score.Should().BeInRange(0, 100);
        new LeadScoringConfig { Weights = Weights(industry: 20) }.Validate().Should().ContainKey("weights");
        new LeadScoringConfig { WarmThreshold = 80 }.Validate().Should().ContainKey("warmThreshold");
        new LeadScoringConfig { NeedKeywords = new[] { "Phần mềm  Kế toán" } }.Normalized().NeedKeywords.Should().Equal("phan mem ke toan");
    }

    [Fact]
    public async Task Admin_edits_rules_and_rescores_leads()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        await staff.GetAsync("/api/v1/settings/lead-scoring").ShouldBe(HttpStatusCode.Forbidden);
        await staff.PostAsync("/api/v1/settings/lead-scoring/rescore", null).ShouldBe(HttpStatusCode.Forbidden);

        var current = await admin.GetAsync("/api/v1/settings/lead-scoring").ShouldBe(HttpStatusCode.OK);
        current.GetProperty("isDefault").GetBoolean().Should().BeTrue();
        current.GetProperty("config").GetProperty("hotThreshold").GetInt32().Should().Be(70);
        current.GetProperty("config").GetProperty("weights").GetProperty("industry_fit").GetInt32().Should().Be(15);

        await admin.PutAsJsonAsync("/api/v1/settings/lead-scoring", new { weights = Weights(industry: 50) }).ShouldBe(HttpStatusCode.BadRequest);

        long leadId;
        await using (var c = await _f.OpenAsync())
            leadId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Leads (FullName, Phone, RequestType, SourceChannel, Status, Score, Grade)
OUTPUT INSERTED.Id VALUES (N'Nguyễn Văn Tâm', '0912000111', 'PRICING', 'MANUAL', 'NEW', 0, 'COLD')");

        // everything on request intent: a pricing request alone becomes HOT
        var saved = await admin.PutAsJsonAsync("/api/v1/settings/lead-scoring", new
        {
            weights = Weights(industry: 0, size: 0, need: 0, engagement: 0, intent: 100, budget: 0, dm: 0, ready: 0), hotThreshold = 60, warmThreshold = 30,
            qualifiedThreshold = 30, needKeywords = new[] { "Phần mềm" }, decisionTitles = new[] { "Giám đốc" },
            conBaseIndustryKeywords = new[] { "xây dựng" }, landCoreIndustryKeywords = new[] { "bất động sản" },
        }).ShouldBe(HttpStatusCode.OK);
        saved.GetProperty("isDefault").GetBoolean().Should().BeFalse();
        saved.GetProperty("config").GetProperty("needKeywords")[0].GetString().Should().Be("phan mem");

        var preview = await admin.PostAsJsonAsync("/api/v1/settings/lead-scoring/preview", new
        {
            config = new { weights = Weights(), hotThreshold = 70, warmThreshold = 45, qualifiedThreshold = 45 },
            input = new { requestType = "DEMO" },
        }).ShouldBe(HttpStatusCode.OK);
        preview.GetProperty("score").GetInt32().Should().BeGreaterThan(0);

        var rescore = await admin.PostAsync("/api/v1/settings/lead-scoring/rescore", null).ShouldBe(HttpStatusCode.OK);
        rescore.GetProperty("scanned").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        await using (var c = await _f.OpenAsync())
        {
            var lead = await c.QuerySingleAsync<(int Score, string Grade, string Qualification)>("SELECT Score, Grade, Qualification FROM crm.Leads WHERE Id=@leadId", new { leadId });
            lead.Score.Should().Be(100);
            lead.Grade.Should().Be("HOT");
            lead.Qualification.Should().Be("QUALIFIED");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action IN ('settings.lead_scoring_updated','leads.rescored_all')")).Should().Be(2);
        }

        var reset = await admin.PostAsync("/api/v1/settings/lead-scoring/reset", null).ShouldBe(HttpStatusCode.OK);
        reset.GetProperty("isDefault").GetBoolean().Should().BeTrue();
    }
}

public class DataRetentionTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public DataRetentionTests(IdentityApiFactory f) => _f = f;

    [Fact]
    public async Task Retention_preview_and_purge_remove_only_expired_rows_and_are_audited()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (userId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        await staff.GetAsync("/api/v1/settings/retention").ShouldBe(HttpStatusCode.Forbidden);
        await staff.PostAsync("/api/v1/settings/retention/purge", null).ShouldBe(HttpStatusCode.Forbidden);

        await admin.PutAsJsonAsync("/api/v1/settings/retention", new { auditLogDays = 30 }).ShouldBe(HttpStatusCode.BadRequest);
        await admin.PutAsJsonAsync("/api/v1/settings/retention", new { notificationDays = 5 }).ShouldBe(HttpStatusCode.BadRequest);

        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync(@"INSERT INTO core.Notifications (UserId, Type, Title, CreatedAt) VALUES
(@userId, 'LEAD_ASSIGNED', N'Cũ', DATEADD(DAY, -100, SYSUTCDATETIME())), (@userId, 'LEAD_ASSIGNED', N'Mới', SYSUTCDATETIME())", new { userId });
            await c.ExecuteAsync(@"INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, Status, CreatedAt, EntityType) VALUES
('EMAIL','TRANSACTIONAL','a@test.local','SENT', DATEADD(DAY, -100, SYSUTCDATETIME()), NULL),
('EMAIL','MARKETING','b@test.local','SENT', DATEADD(DAY, -100, SYSUTCDATETIME()), 'CAMPAIGN'),
('EMAIL','TRANSACTIONAL','c@test.local','QUEUED', DATEADD(DAY, -100, SYSUTCDATETIME()), NULL)");
        }
        var saved = await admin.PutAsJsonAsync("/api/v1/settings/retention", new { notificationDays = 90, messageLogDays = 90 }).ShouldBe(HttpStatusCode.OK);
        saved.GetProperty("value").GetProperty("notificationDays").GetInt32().Should().Be(90);

        var preview = await admin.PostAsync("/api/v1/settings/retention/preview", null).ShouldBe(HttpStatusCode.OK);
        preview.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        var counts = preview.GetProperty("targets").EnumerateArray().ToDictionary(t => t.GetProperty("table").GetString()!, t => t.GetProperty("rows").GetInt32());
        counts.Should().ContainKey("core.Notifications").WhoseValue.Should().Be(1);
        counts.Should().ContainKey("mkt.MessageDeliveryLogs").WhoseValue.Should().Be(1, "campaign and queued messages are kept");
        counts.Should().NotContainKey("core.AuditLogs", "audit retention is not configured");

        var purge = await admin.PostAsync("/api/v1/settings/retention/purge", null).ShouldBe(HttpStatusCode.OK);
        purge.GetProperty("total").GetInt32().Should().Be(2);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId", new { userId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE CreatedAt < DATEADD(DAY, -90, SYSUTCDATETIME())")).Should().Be(2);
            (await c.ExecuteScalarAsync<string>("SELECT TOP 1 NewValues FROM core.AuditLogs WHERE Action='retention.purged' ORDER BY Id DESC")).Should().Contain("\"total\":2");
        }
        (await admin.PostAsync("/api/v1/settings/retention/preview", null).ShouldBe(HttpStatusCode.OK))
            .GetProperty("targets").EnumerateArray().Sum(t => t.GetProperty("rows").GetInt32()).Should().Be(0);
    }
}
