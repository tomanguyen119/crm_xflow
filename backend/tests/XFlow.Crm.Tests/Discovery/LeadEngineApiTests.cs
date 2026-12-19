using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Discovery.Connectors;
using XFlow.Crm.Tests.Crm;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Discovery;

/// <summary>Answers AI web research prompts with a JSON research object citing the page URL of the prompt (or a queued raw answer).</summary>
public sealed class ResearchAiStub : IAiTextGenerator
{
    public ConcurrentQueue<AiTextRequest> Requests { get; } = new();
    public ConcurrentQueue<string> Answers { get; } = new();

    public Task<AiTextResult> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
    {
        Requests.Enqueue(request);
        if (!Answers.TryDequeue(out var answer))
        {
            var url = System.Text.RegularExpressions.Regex.Match(request.Prompt, @"Page URL: (\S+)").Groups[1].Value;
            answer = JsonSerializer.Serialize(new
            {
                products = new[] { new { value = "Thi công nhà xưởng", sourceUrl = url }, new { value = "Phần mềm lạ", sourceUrl = "https://other.example/x" } },
                industry = new { value = "Xây dựng công nghiệp", sourceUrl = url },
                companySize = (object?)null,
                needs = new[] { new { value = "Quản lý dự án thi công", sourceUrl = url } },
                fit = new { level = "HIGH", explanation = "Nhà thầu xây dựng, liên hệ 0901234567, phù hợp ConBase.", sourceUrl = url },
                pitch = "Chào anh/chị, ConBase giúp quản lý công trình nhà xưởng."
            });
        }
        return Task.FromResult(new AiTextResult("```json\n" + answer + "\n```", "stub-research-model", 900, 200));
    }
}

/// <summary>Connector stubs (<see cref="ConnectorWeb"/>) + a licensed JSON feed (feed.test) + scripted AI research.</summary>
public sealed class LeadEngineFactory : CrmApiFactory
{
    public const string FeedKey = "feed-secret-778899";
    public ConnectorWeb Web { get; } = new();
    public ResearchAiStub Ai { get; } = new();

    public LeadEngineFactory() => Web.Extra = Feed;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            foreach (var name in new[] { WebsiteAnalyzerConnector.HttpClientName, BusinessRegistryConnector.HttpClientName, SearchEngineConnector.HttpClientName,
                         JsonFeedConnector.HttpClientName })
                s.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new ConnectorStubHandler(Web));
            s.RemoveAll<IDiscoveryNetworkGuard>();
            s.AddSingleton<IDiscoveryNetworkGuard, AllowAll>();
            s.RemoveAll<IAiTextGenerator>();
            s.AddSingleton<IAiTextGenerator>(Ai);
        });
    }

    /// <summary>feed.test/v1/companies?q=..&amp;page=..&amp;size=..: X-Api-Key required; page 1 has 2 companies, page 2 has 1.</summary>
    private static HttpResponseMessage? Feed(HttpRequestMessage req)
    {
        if (req.RequestUri!.Host != "feed.test") return null;
        if (!req.Headers.TryGetValues("X-Api-Key", out var keys) || keys.Single() != FeedKey)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"error\":\"invalid key\"}", Encoding.UTF8, "application/json") };
        var q = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
        var page = int.Parse(q["page"] ?? "1");
        var tag = q["q"] ?? "";
        string Item(int i) => $"{{\"companyName\":\"Công ty CP Tuyển dụng {tag} {i}\",\"mst\":\"04012{i:00}{tag.Length:000}\",\"city\":\"Đà Nẵng\",\"jobUrl\":\"https://feed.test/jobs/{i}\"}}";
        var items = page == 1 ? $"{Item(1)},{Item(2)}" : page == 2 ? Item(3) : "";
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{{\"result\":{{\"items\":[{items}]}}}}", Encoding.UTF8, "application/json") };
    }

    public async Task DispatchAllAsync()
    {
        for (var i = 0; i < 20; i++)
        {
            await using var scope = ActorScope.Create(Services, ActorScope.Automation);
            if (await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync() == 0) return;
        }
    }

    public async Task<long> IntakeAsync(LeadIntakeCommand cmd)
    {
        await using var scope = ActorScope.Create(Services, ActorScope.Automation);
        return (await scope.ServiceProvider.GetRequiredService<ILeadIntakeService>().IntakeAsync(cmd)).LeadId;
    }

    private sealed class AllowAll : IDiscoveryNetworkGuard
    {
        public Task EnsurePublicHostAsync(string host, CancellationToken ct) => Task.CompletedTask;
    }
}

/// <summary>
/// The lead engine gaps: inbound company check (registry + website), campaign criteria (region, business type, target websites, software
/// needs), AI web research, engagement re-scoring, DiscoveryCampaignId on imported leads and licensed JSON feeds.
/// </summary>
public class LeadEngineApiTests : IClassFixture<LeadEngineFactory>
{
    private readonly LeadEngineFactory _f;
    public LeadEngineApiTests(LeadEngineFactory f) => _f = f;

    private async Task<HttpClient> AdminAsync() => (await _f.LoginAsAsync("ADMIN")).Client;
    private static string U() => Guid.NewGuid().ToString("N")[..8];

    private static Task<JsonElement> RegistryAsync(HttpClient c, bool active = true) =>
        ConnectorApi.ConfigureAsync(c, "BUSINESS_REGISTRY", active, ConnectorApi.D(("provider", "VIETQR"), ("baseUrl", "https://api.vietqr.io/v2"), ("verifyTaxCodes", "true")));

    private async Task<List<JsonElement>> EnrichmentAsync(HttpClient c, long leadId) =>
        (await c.GetJson($"/api/v1/leads/{leadId}/enrichment")).EnumerateArray().ToList();

    // ------------------------------------------------------------------ licensed JSON feeds

    [Fact]
    public async Task Json_feed_sources_search_a_licensed_feed_with_auth_mapping_and_pagination()
    {
        var admin = await AdminAsync();
        var sources = (await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources"))).EnumerateArray().ToList();
        var feeds = sources.Where(s => DiscoverySourceCodes.Feeds.Contains(s.GetProperty("code").GetString())).ToList();
        feeds.Should().HaveCount(4);
        feeds.Should().OnlyContain(s => !s.GetProperty("isActive").GetBoolean() && !s.GetProperty("isConfigured").GetBoolean());
        sources.Select(s => s.GetProperty("code").GetString()).Should().NotContain(c => c!.Contains("FACEBOOK") || c.Contains("LINKEDIN"));

        // without URL the source cannot be activated
        (await admin.PutAsJsonAsync("/api/v1/discovery/sources/RECRUITMENT_FEED", new { isActive = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var config = ConnectorApi.D(("url", "https://feed.test/v1/companies?q={query}&page={page}&size={pageSize}"), ("itemsPath", "result.items"),
            ("fieldName", "companyName"), ("fieldTaxCode", "mst"), ("fieldProvince", "city"), ("fieldUrl", "jobUrl"), ("authHeader", "X-Api-Key"),
            ("pageSize", "2"), ("maxPagesPerQuery", "3"), ("paginationMode", "PAGE"), ("firstPage", "1"));
        // auth header configured without key: reported, no request
        var noKey = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/RECRUITMENT_FEED/test", new { input = "ketoan", config }));
        noKey.GetProperty("success").GetBoolean().Should().BeFalse();
        noKey.GetProperty("message").GetString().Should().Contain("apiKey");
        _f.Web.Count("feed.test").Should().Be(0);

        var wrong = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/RECRUITMENT_FEED/test",
            new { input = "ketoan", config, secrets = ConnectorApi.D(("apiKey", "nope")) }));
        wrong.GetProperty("success").GetBoolean().Should().BeFalse();
        wrong.GetProperty("httpStatus").GetInt32().Should().Be(401);

        await ConnectorApi.ConfigureAsync(admin, "RECRUITMENT_FEED", true, config, ConnectorApi.D(("apiKey", LeadEngineFactory.FeedKey)));
        var ok = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/RECRUITMENT_FEED/test", new { input = "ketoan" }));
        ok.GetProperty("success").GetBoolean().Should().BeTrue(ok.ToString());
        ok.GetProperty("sample").GetArrayLength().Should().Be(2);
        ok.GetProperty("sample")[0].GetProperty("province").GetString().Should().Be("Đà Nẵng");

        var tag = "kw" + U();
        var created = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/campaigns", new Dictionary<string, object?>
        {
            ["name"] = "Tuyển dụng " + tag, ["productLine"] = "HRONLINE", ["sourceCodes"] = new[] { "RECRUITMENT_FEED" }, ["enrichWebsite"] = false,
            ["keywords"] = new[] { tag }, ["targetCount"] = 50, ["dailyLimit"] = 50, ["requireReview"] = true,
        }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        var run = await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("status").GetString().Should().Be("COMPLETED", run.ToString());
        run.GetProperty("requestCount").GetInt32().Should().Be(2, "page 1 is full (2 = pageSize), page 2 is not");

        var results = await ConnectorApi.ResultsAsync(admin, id);
        results.Should().HaveCount(3);
        results.Should().OnlyContain(r => r.GetProperty("sourceCode").GetString() == "RECRUITMENT_FEED");
        results.Select(r => r.GetProperty("sourceUrl").GetString()).Should().Contain("https://feed.test/jobs/3");
        results.Should().OnlyContain(r => r.GetProperty("phone").ValueKind == JsonValueKind.Null, "the feed publishes no phone");

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM discovery.SourceRequestLogs WHERE ISNULL(ErrorMessage,'') + ISNULL(RequestText,'') LIKE '%' + @k + '%'",
            new { k = LeadEngineFactory.FeedKey })).Should().Be(0);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE ISNULL(NewValues,'') LIKE '%' + @k + '%'", new { k = LeadEngineFactory.FeedKey })).Should().Be(0);
    }

    // ------------------------------------------------------------------ campaign criteria

    [Fact]
    public async Task Campaign_criteria_are_validated_stored_and_require_discovery_manage()
    {
        var admin = await AdminAsync();
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        object Body(object? regions = null, object? types = null, object? sites = null, object? sources = null) => new Dictionary<string, object?>
        {
            ["name"] = "Tiêu chí " + U(), ["productLine"] = "XFLOW", ["sourceCodes"] = sources ?? new[] { "SEARCH_ENGINE" }, ["keywords"] = new[] { "logistics" },
            ["regions"] = regions, ["businessTypes"] = types, ["targetWebsites"] = sites, ["softwareNeeds"] = new[] { "quản lý kho", "CRM" },
            ["targetCount"] = 10, ["dailyLimit"] = 10, ["aiResearch"] = true,
        };

        async Task<JsonElement> Invalid(object body)
        {
            var res = await admin.PostAsJsonAsync("/api/v1/discovery/campaigns", body);
            res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        }
        (await Invalid(Body(regions: new[] { "WEST" }))).TryGetProperty("regions", out _).Should().BeTrue();
        (await Invalid(Body(types: new[] { "LLC" }))).TryGetProperty("businessTypes", out _).Should().BeTrue();
        (await Invalid(Body(sites: new[] { "https://www.facebook.com/acme" }))).TryGetProperty("targetWebsites", out _).Should().BeTrue();
        (await Invalid(Body(sources: Array.Empty<string>()))).TryGetProperty("sourceCodes", out _).Should().BeTrue("keywords need a search source");

        (await staff.PostAsJsonAsync("/api/v1/discovery/campaigns", Body())).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var created = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/campaigns",
            Body(regions: new[] { "south", "CENTRAL" }, types: new[] { "TNHH", "CO_PHAN" }, sites: new[] { "https://www.acme-logistics.vn/gioi-thieu" })), HttpStatusCode.Created);
        created.GetProperty("regions").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo("SOUTH", "CENTRAL");
        created.GetProperty("businessTypes").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo("TNHH", "CO_PHAN");
        created.GetProperty("targetWebsites").EnumerateArray().Select(x => x.GetString()).Should().Equal("acme-logistics.vn");
        created.GetProperty("softwareNeeds").GetArrayLength().Should().Be(2);
        created.GetProperty("aiResearch").GetBoolean().Should().BeTrue();

        // staff can read it (discovery.view)
        var detail = await staff.GetJson($"/api/v1/discovery/campaigns/{created.Id()}");
        detail.GetProperty("campaign").GetProperty("regions").GetArrayLength().Should().Be(2);
        detail.GetProperty("stats").TryGetProperty("leadsConverted", out _).Should().BeTrue();

        // a campaign of target websites only needs no search source
        (await admin.PostAsJsonAsync("/api/v1/discovery/campaigns", new Dictionary<string, object?>
        {
            ["name"] = "Website " + U(), ["productLine"] = "XFLOW", ["targetWebsites"] = new[] { "acme-logistics.vn" }, ["targetCount"] = 5, ["dailyLimit"] = 5,
        })).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Target_websites_business_types_needs_and_ai_research_drive_the_run_and_imported_leads_keep_the_campaign()
    {
        var admin = await AdminAsync();
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        await ConnectorApi.ConfigureAsync(admin, "WEBSITE_ANALYZER", true);
        await RegistryAsync(admin);
        await using (var c = await _f.OpenAsync()) await c.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='ai'");
        var n = ConnectorApi.NextN();
        var m = ConnectorApi.NextN();

        async Task<long> CampaignAsync(string[] types) => (await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/campaigns", new Dictionary<string, object?>
        {
            ["name"] = "Nhà xưởng " + U(), ["productLine"] = "CONBASE", ["targetWebsites"] = new[] { $"kt-{n}.vn", $"https://www.kt-{m}.vn/lien-he" },
            ["businessTypes"] = types, ["softwareNeeds"] = new[] { "nhà xưởng", "kế toán" }, ["aiResearch"] = true,
            ["targetCount"] = 10, ["dailyLimit"] = 10, ["requireReview"] = true,
        }), HttpStatusCode.Created)).Id();

        // CO_PHAN only: the registered names are "CÔNG TY TNHH ..." -> both websites are skipped
        var other = await CampaignAsync(new[] { "CO_PHAN" });
        (await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{other}/run", null))).GetProperty("status").GetString().Should().Be("COMPLETED");
        (await ConnectorApi.ResultsAsync(admin, other)).Should().BeEmpty();

        var id = await CampaignAsync(new[] { "TNHH" });
        var run = await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("status").GetString().Should().Be("COMPLETED", run.ToString());
        var results = await ConnectorApi.ResultsAsync(admin, id);
        results.Should().HaveCount(2);
        var r = results.Single(x => x.GetProperty("website").GetString() == $"https://kt-{n}.vn/");
        r.GetProperty("sourceCode").GetString().Should().Be("WEBSITE_ANALYZER");
        r.GetProperty("companyName").GetString().Should().Be($"Kim Thành {n} - Nhà thầu xây dựng", "a target website is named by its page title");
        r.GetProperty("taxCode").GetString().Should().Be($"0312345{n:000}");
        r.GetProperty("businessType").GetString().Should().Be("TNHH");
        r.GetProperty("matchedNeeds").EnumerateArray().Select(x => x.GetString()).Should().Equal("nhà xưởng");
        r.GetProperty("fitReasons").EnumerateArray().Should().Contain(x => x.GetProperty("criterion").GetString() == "campaign_software_need");
        // AI not configured: the rule-based result stays and says so
        r.GetProperty("aiResearchStatus").GetString().Should().Be("NOT_CONFIGURED");
        r.GetProperty("aiResearchNote").GetString().Should().Contain("AI chưa được cấu hình");
        r.GetProperty("aiResearch").ValueKind.Should().Be(JsonValueKind.Null);
        _f.Ai.Requests.Should().BeEmpty();

        // research again once AI is configured (discovery.manage only)
        var resultId = r.Id();
        (await staff.PostAsync($"/api/v1/discovery/results/{resultId}/research", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync("/api/v1/messaging/providers/ai", new Dictionary<string, string?> { ["apiKey"] = "sk-ant-test" })).EnsureSuccessStatusCode();
        var researched = await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/results/{resultId}/research", null));
        researched.GetProperty("aiResearchStatus").GetString().Should().Be("DONE");
        researched.GetProperty("aiResearchModel").GetString().Should().Be("stub-research-model");
        var ai = researched.GetProperty("aiResearch");
        ai.GetProperty("fitLevel").GetString().Should().Be("HIGH");
        ai.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("value").GetString()).Should().Equal(new[] { "Thi công nhà xưởng" },
            "a fact citing another URL is dropped");
        ai.GetProperty("products")[0].GetProperty("sourceUrl").GetString().Should().Be($"https://kt-{n}.vn/");
        ai.GetProperty("fitExplanation").GetString().Should().NotContain("0901234567", "contact data is never taken from the model");
        ai.GetProperty("companySize").ValueKind.Should().Be(JsonValueKind.Null);
        _f.Ai.Requests.Last().Prompt.Should().Contain("Thi công nhà xưởng").And.Contain($"https://kt-{n}.vn/");

        // an answer without a valid citation is rejected
        _f.Ai.Answers.Enqueue("{\"products\":[],\"fit\":{\"level\":\"HIGH\",\"explanation\":\"x\",\"sourceUrl\":\"https://elsewhere.vn/\"}}");
        (await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/results/{resultId}/research", null)))
            .GetProperty("aiResearchStatus").GetString().Should().Be("INVALID_ANSWER");
        (await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/results/{resultId}/research", null)))
            .GetProperty("aiResearchStatus").GetString().Should().Be("DONE");

        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ai.UsageLedger WHERE Source='DISCOVERY_RESEARCH' AND RefType='DISCOVERY_RESULT' AND RefId=@resultId", new { resultId }))
                .Should().Be(3);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='discovery.result.ai_research' AND EntityId=@resultId", new { resultId }))
                .Should().BeGreaterThanOrEqualTo(3);
        }

        // import: the lead keeps the campaign, the needs carry the cited research, campaign stats count it
        var approved = await ConnectorApi.Ok(await admin.PostAsJsonAsync($"/api/v1/discovery/results/{resultId}/approve", new { }));
        var leadId = approved.GetProperty("leadId").GetInt64();
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<long?>("SELECT DiscoveryCampaignId FROM crm.Leads WHERE Id=@leadId", new { leadId })).Should().Be(id);
            (await c.ExecuteScalarAsync<string>("SELECT Needs FROM crm.Leads WHERE Id=@leadId", new { leadId })).Should().Contain("mức phù hợp HIGH");
            await c.ExecuteAsync("UPDATE crm.Leads SET Status='CONVERTED' WHERE Id=@leadId", new { leadId });
        }
        var stats = (await admin.GetJson($"/api/v1/discovery/campaigns/{id}")).GetProperty("stats");
        stats.GetProperty("leadsCreated").GetInt32().Should().Be(1);
        stats.GetProperty("leadsConverted").GetInt32().Should().Be(1);
        stats.GetProperty("leadConversionRate").GetDecimal().Should().Be(100m);
        await using (var c = await _f.OpenAsync()) await c.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='ai'");
    }

    // ------------------------------------------------------------------ inbound lead: company check (steps 3-4)

    [Fact]
    public async Task Website_and_import_leads_are_checked_against_registry_and_website_after_commit()
    {
        var admin = await AdminAsync();
        await ConnectorApi.ConfigureAsync(admin, "WEBSITE_ANALYZER", true);
        await RegistryAsync(admin);
        var n = ConnectorApi.NextN();

        var leadId = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Trần Bình", Email = $"binh@kt-{n}.vn", CompanyName = $"Công ty TNHH Kim Thành {n}", Phone = $"09{n:00000000}",
            ProductLine = "CONBASE", RequestType = "DEMO", SourceChannel = "WEBSITE"
        });
        var manualId = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Lê Thủ Công", Phone = $"08{n:00000000}", CompanyName = "Thủ công " + U(), Website = $"https://kt-{n}.vn", SourceChannel = "MANUAL"
        });
        var before = _f.Web.Count("api.vietqr.io");
        await _f.DispatchAllAsync();

        var log = await EnrichmentAsync(admin, leadId);
        var web = log.Single(e => e.Str("step") == "WEBSITE_ANALYSIS" && e.Str("oldValue") == "ANALYSED");
        web.Str("detail").Should().Contain($"MST công bố trên website: 0312345{n:000}");
        var reg = log.Single(e => e.Str("step") == "REGISTRY_CHECK" && e.Str("oldValue") == "VERIFIED");
        reg.Str("newValue").Should().StartWith("CÔNG TY TNHH KIM THÀNH");
        reg.Str("detail").Should().Contain("Nguyễn Huệ");
        log.Should().Contain(e => e.Str("oldValue") == "FILLED" && e.Str("field") == "taxCode");
        log.Should().Contain(e => e.Str("oldValue") == "FILLED" && e.Str("field") == "address");
        var lead = await admin.GetJson($"/api/v1/leads/{leadId}");
        lead.Str("taxCode").Should().Be($"0312345{n:000}");
        lead.Str("address").Should().Contain("Nguyễn Huệ");
        _f.Web.Count("api.vietqr.io").Should().Be(before + 1);
        (await EnrichmentAsync(admin, manualId)).Should().NotContain(e => e.Str("step") == "REGISTRY_CHECK" || e.Str("step") == "WEBSITE_ANALYSIS");
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='lead.company_checked' AND EntityId=@leadId", new { leadId })).Should().Be(1);
            // idempotent: a redelivered lead.created does not check again
            await c.ExecuteAsync(@"
DELETE r FROM wf.DomainEventHandlerRuns r JOIN wf.DomainEvents e ON e.Id = r.DomainEventId
WHERE e.EventType = 'lead.created' AND e.EntityId = @leadId AND r.HandlerName = 'leads.company_check';
UPDATE wf.DomainEvents SET Status = 'PENDING', ProcessedAt = NULL, LockedUntil = NULL WHERE EventType = 'lead.created' AND EntityId = @leadId", new { leadId });
        }
        await _f.DispatchAllAsync();
        _f.Web.Count("api.vietqr.io").Should().Be(before + 1);

        // register not configured / website analyser over quota: explicit skipped lines, nothing invented
        await RegistryAsync(admin, active: false);
        await ConnectorApi.ConfigureAsync(admin, "WEBSITE_ANALYZER", true, dailyQuota: 1);
        var m = ConnectorApi.NextN();
        var importId = await _f.IntakeAsync(new LeadIntakeCommand
        {
            FullName = "Phạm Nhập", Phone = $"07{m:00000000}", CompanyName = "Nhập khẩu " + U(), TaxCode = $"0312345{m:000}", Website = $"https://kt-{m}.vn",
            ProductLine = "XFLOW", SourceChannel = "IMPORT", RequestType = "IMPORT"
        });
        await _f.DispatchAllAsync();
        var imported = await EnrichmentAsync(admin, importId);
        imported.Single(e => e.Str("step") == "REGISTRY_CHECK").Str("detail").Should().StartWith("skipped: not configured");
        imported.Single(e => e.Str("step") == "WEBSITE_ANALYSIS").Str("detail").Should().StartWith("skipped: quota");
        (await admin.GetJson($"/api/v1/leads/{importId}")).GetProperty("address").ValueKind.Should().Be(JsonValueKind.Null);

        // manual re-run: leads.update + data scope
        await ConnectorApi.ConfigureAsync(admin, "WEBSITE_ANALYZER", true, dailyQuota: 0);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.PostAsync($"/api/v1/leads/{importId}/company-check", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (_, viewer) = await _f.LoginAsAsync("EXECUTIVE");
        (await viewer.PostAsync($"/api/v1/leads/{importId}/company-check", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var rerun = await admin.PostJson($"/api/v1/leads/{importId}/company-check", new { });
        rerun.GetProperty("lines").EnumerateArray().Should().Contain(l => l.Str("step") == "WEBSITE_ANALYSIS" && l.Str("outcome") == "ANALYSED");
        rerun.GetProperty("lines").EnumerateArray().Should().Contain(l => l.Str("step") == "REGISTRY_CHECK" && l.Str("outcome") == "SKIPPED");
    }

    // ------------------------------------------------------------------ engagement re-scoring

    [Fact]
    public async Task Logged_interactions_rescore_the_lead_with_an_explanation()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        var created = await sales.PostJson("/api/v1/leads", new
        {
            fullName = "Ngô Tương Tác", phone = $"09{Random.Shared.Next(10000000, 99999999)}", companyName = "Cty Tương tác " + U(), productLine = "HRONLINE"
        }, 201);
        var id = created.Id("leadId");
        var before = await sales.GetJson($"/api/v1/leads/{id}");
        var score0 = before.GetProperty("score").GetInt32();
        Engagement(before).GetProperty("points").GetInt32().Should().Be(0);

        await sales.PostJson("/api/v1/activities", new { entityType = "LEAD", entityId = id, activityType = "CALL", subject = "Gọi tư vấn" }, 201);
        await sales.PostJson("/api/v1/activities", new { entityType = "LEAD", entityId = id, activityType = "NOTE", subject = "Ghi chú nội bộ" }, 201);
        await _f.DispatchAllAsync();

        var after = await sales.GetJson($"/api/v1/leads/{id}");
        Engagement(after).GetProperty("points").GetInt32().Should().BeGreaterThan(0);
        Engagement(after).Str("explanation").Should().Contain("Tương tác");
        after.GetProperty("score").GetInt32().Should().BeGreaterThan(score0);
        var log = (await EnrichmentAsync(sales, id)).Where(e => e.Str("step") == LeadEngineSteps.EngagementRescore).ToList();
        log.Should().ContainSingle("the NOTE is not an interaction");
        log[0].Str("oldValue").Should().Be(score0.ToString());
        log[0].Str("detail").Should().Contain("activity.logged");
    }

    private static JsonElement Engagement(JsonElement lead) =>
        lead.GetProperty("scoreReasons").EnumerateArray().Single(r => r.Str("criterion") == "engagement");
}
