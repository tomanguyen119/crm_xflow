using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Infrastructure.Discovery;

namespace XFlow.Crm.Tests.Discovery;

public class DiscoveryApiTests : IClassFixture<DiscoveryApiFactory>
{
    private const string ApiKey = "AIzaTestKey-0123456789";
    private readonly DiscoveryApiFactory _f;
    public DiscoveryApiTests(DiscoveryApiFactory f) => _f = f;

    private static int _keyword;
    private static string NextKeyword() => $"xd-test-{Interlocked.Increment(ref _keyword)}";

    private async Task<HttpClient> AdminAsync() => (await _f.LoginAsAsync("ADMIN")).Client;

    private async Task ConfigurePlacesAsync(HttpClient admin)
    {
        var res = await admin.PutAsJsonAsync("/api/v1/discovery/sources/GOOGLE_PLACES",
            new { isActive = true, secrets = new Dictionary<string, string?> { ["apiKey"] = ApiKey }, config = new Dictionary<string, string?> { ["costPerRequest"] = "32.5" } });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage res, HttpStatusCode code = HttpStatusCode.OK)
    {
        res.StatusCode.Should().Be(code, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<long> CreateCampaignAsync(HttpClient c, string keyword, object? overrides = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = "Nhà thầu xây dựng Hà Nội " + keyword, ["productLine"] = "CONBASE", ["sourceCodes"] = new[] { "GOOGLE_PLACES" },
            ["industries"] = new[] { "Xây dựng" }, ["provinces"] = new[] { "Hà Nội" }, ["keywords"] = new[] { keyword },
            ["targetCount"] = 100, ["dailyLimit"] = 100, ["budget"] = 1000, ["costPerRequest"] = null, ["requireReview"] = true,
        };
        if (overrides is not null)
            foreach (var p in overrides.GetType().GetProperties()) body[p.Name] = p.GetValue(overrides);
        var created = await Ok(await c.PostAsJsonAsync("/api/v1/discovery/campaigns", body), HttpStatusCode.Created);
        created.GetProperty("status").GetString().Should().Be("DRAFT");
        return created.GetProperty("id").GetInt64();
    }

    private async Task<List<JsonElement>> ResultsAsync(HttpClient c, long campaignId)
    {
        var page = await Ok(await c.GetAsync($"/api/v1/discovery/results?campaignId={campaignId}&pageSize=100"));
        return page.GetProperty("items").EnumerateArray().ToList();
    }

    private async Task EnsureExistingCustomerAsync()
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync(@"IF NOT EXISTS (SELECT 1 FROM crm.Customers WHERE NormalizedPhone = '02839998888')
INSERT INTO crm.Customers (Name, NormalizedName, Phone, NormalizedPhone) VALUES (N'Gamma cũ', N'gamma cu', '028 3999 8888', '02839998888')");
    }

    [Fact]
    public async Task Run_fails_clearly_when_source_is_not_configured()
    {
        var admin = await AdminAsync();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE discovery.Sources SET IsActive = 0, SecretsEnc = NULL WHERE Code = 'GOOGLE_PLACES'");
        var keyword = NextKeyword();
        var id = await CreateCampaignAsync(admin, keyword);

        var res = await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null);
        res.StatusCode.Should().Be((HttpStatusCode)422);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().Should().Be("source_not_configured");
        problem.GetProperty("title").GetString().Should().Contain("source not configured").And.Contain("GOOGLE_PLACES");

        var detail = await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"));
        detail.GetProperty("recentRuns")[0].GetProperty("status").GetString().Should().Be("FAILED");
        detail.GetProperty("recentRuns")[0].GetProperty("stopReason").GetString().Should().Be("SOURCE_NOT_CONFIGURED");
        detail.GetProperty("campaign").GetProperty("status").GetString().Should().Be("PAUSED");
        _f.Web.Requests.Should().NotContain(r => r.Request.RequestUri!.Host == "places.googleapis.com" && r.Body!.Contains(keyword));

        // activating without an API key is rejected
        (await admin.PutAsJsonAsync("/api/v1/discovery/sources/GOOGLE_PLACES", new { isActive = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Source_secrets_are_encrypted_and_masked()
    {
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var sources = await Ok(await admin.GetAsync("/api/v1/discovery/sources"));
        var places = sources.EnumerateArray().Single(s => s.GetProperty("code").GetString() == "GOOGLE_PLACES");
        places.GetProperty("isConfigured").GetBoolean().Should().BeTrue();
        places.GetProperty("secrets").GetProperty("apiKey").GetString().Should().Be("********6789");
        places.GetRawText().Should().NotContain(ApiKey);
        places.GetProperty("config").GetProperty("costPerRequest").GetString().Should().Be("32.5");

        await using var c = await _f.OpenAsync();
        var stored = await c.ExecuteScalarAsync<string>("SELECT SecretsEnc FROM discovery.Sources WHERE Code = 'GOOGLE_PLACES'");
        stored.Should().NotBeNullOrEmpty().And.NotContain(ApiKey);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE NewValues LIKE '%' + @k + '%'", new { k = ApiKey })).Should().Be(0);
    }

    [Fact]
    public async Task Run_collects_enriches_dedupes_scores_and_accounts_cost()
    {
        await EnsureExistingCustomerAsync();
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var keyword = NextKeyword();
        var id = await CreateCampaignAsync(admin, keyword);
        var n = _f.Web.DatasetFor(keyword);

        var run = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("status").GetString().Should().Be("COMPLETED");
        run.GetProperty("stopReason").GetString().Should().Be("QUERIES_EXHAUSTED");
        run.GetProperty("requestCount").GetInt32().Should().Be(2);
        run.GetProperty("cost").GetDecimal().Should().Be(65m);
        run.GetProperty("foundCount").GetInt32().Should().Be(3);
        run.GetProperty("newCount").GetInt32().Should().Be(2);
        run.GetProperty("duplicateCount").GetInt32().Should().Be(1);

        // Places request shape: API key header, field mask, keyword x province query, paging
        var placesCalls = _f.Web.Requests.Where(r => r.Request.RequestUri!.Host == "places.googleapis.com" && r.Body!.Contains(keyword)).ToList();
        placesCalls.Should().HaveCount(2);
        placesCalls[0].Request.Headers.GetValues("X-Goog-Api-Key").Single().Should().Be(ApiKey);
        placesCalls[0].Request.Headers.GetValues("X-Goog-FieldMask").Single().Should().Contain("places.websiteUri").And.Contain("nextPageToken");
        using (var first = JsonDocument.Parse(placesCalls[0].Body!))
        {
            first.RootElement.GetProperty("textQuery").GetString().Should().Be($"{keyword} Hà Nội");
            first.RootElement.GetProperty("regionCode").GetString().Should().Be("VN");
            first.RootElement.TryGetProperty("pageToken", out _).Should().BeFalse();
        }
        using (var second = JsonDocument.Parse(placesCalls[1].Body!))
            second.RootElement.GetProperty("pageToken").GetString().Should().Be($"page2-{n}");

        var results = await ResultsAsync(admin, id);
        results.Should().HaveCount(3);
        var acme = results.Single(r => r.GetProperty("externalId").GetString() == $"ChIJ-acme-{n}");
        acme.GetProperty("status").GetString().Should().Be("NEW");
        acme.GetProperty("websiteVerified").GetBoolean().Should().BeTrue();
        acme.GetProperty("email").GetString().Should().Be($"info@acme-{n}.vn");
        acme.GetProperty("emailSourceUrl").GetString().Should().Be($"https://acme-{n}.vn/");
        acme.GetProperty("phone").GetString().Should().Be($"024 3123 4{n:000}");
        acme.GetProperty("phoneSourceUrl").GetString().Should().Be($"https://maps.google.com/?cid=ChIJ-acme-{n}");
        acme.GetProperty("taxCode").GetString().Should().Be($"01012345{n:00}");
        acme.GetProperty("province").GetString().Should().Be("Hà Nội");
        acme.GetProperty("industryGuess").GetString().Should().Be("Xây dựng");
        acme.GetProperty("industrySource").GetString().Should().Be("PLACE_TYPE");
        acme.GetProperty("websiteTitle").GetString().Should().Be($"Acme {n} - Nhà thầu xây dựng");
        acme.GetProperty("confidence").GetDecimal().Should().Be(1.0m);
        acme.GetProperty("fitReasons").EnumerateArray().Select(r => r.GetProperty("criterion").GetString()).Should().Contain(new[] { "industry_fit", "campaign_industry", "website_check" });
        acme.GetProperty("suggestedPitch").GetString().Should().Contain("ConBase").And.Contain($"Acme {n}");
        acme.GetProperty("fitScore").GetInt32().Should().BeInRange(40, 100);

        var beta = results.Single(r => r.GetProperty("externalId").GetString() == $"ChIJ-beta-{n}");
        beta.GetProperty("email").ValueKind.Should().Be(JsonValueKind.Null); // never invented
        beta.GetProperty("websiteVerified").GetBoolean().Should().BeFalse();
        acme.GetProperty("fitScore").GetInt32().Should().BeGreaterThan(beta.GetProperty("fitScore").GetInt32());

        var gamma = results.Single(r => r.GetProperty("externalId").GetString() == $"ChIJ-gamma-{n}");
        gamma.GetProperty("status").GetString().Should().Be("DUPLICATE");
        gamma.GetProperty("duplicateEntityType").GetString().Should().Be("CUSTOMER");
        gamma.GetProperty("duplicateReason").GetString().Should().Contain("điện thoại");
        // robots.txt disallows our user agent on gamma: only robots.txt was requested
        _f.Web.RequestsTo($"gamma-{n}.vn").Select(r => r.RequestUri!.AbsolutePath).Should().BeEquivalentTo(new[] { "/robots.txt" });
        _f.Web.RequestsTo($"acme-{n}.vn").Should().OnlyContain(r => r.Headers.UserAgent.ToString() == "xFlowCRM-Discovery/1.0");

        var detail = await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"));
        var stats = detail.GetProperty("stats");
        stats.GetProperty("found").GetInt32().Should().Be(3);
        stats.GetProperty("valid").GetInt32().Should().Be(2);
        stats.GetProperty("duplicates").GetInt32().Should().Be(1);
        stats.GetProperty("verified").GetInt32().Should().Be(1);
        stats.GetProperty("cost").GetDecimal().Should().Be(65m);
        stats.GetProperty("requests").GetInt32().Should().Be(2);
        stats.GetProperty("bySource")[0].GetProperty("key").GetString().Should().Be("GOOGLE_PLACES");
        stats.GetProperty("byProvince")[0].GetProperty("found").GetInt32().Should().Be(3);
        detail.GetProperty("campaign").GetProperty("status").GetString().Should().Be("COMPLETED");

        // a second campaign finding the same companies marks them as duplicates of the first campaign's results
        var again = await CreateCampaignAsync(admin, keyword + "-again");
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE discovery.Campaigns SET KeywordsJson = @k WHERE Id = @again", new { k = $"[\"{keyword}\"]", again });
        await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{again}/run", null));
        (await ResultsAsync(admin, again)).Should().OnlyContain(r => r.GetProperty("status").GetString() == "DUPLICATE");
    }

    [Fact]
    public async Task Budget_limits_the_number_of_billable_requests()
    {
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var id = await CreateCampaignAsync(admin, NextKeyword(), new { budget = 50m, costPerRequest = 30m });
        var run = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("requestCount").GetInt32().Should().Be(1);
        run.GetProperty("cost").GetDecimal().Should().Be(30m);
        run.GetProperty("stopReason").GetString().Should().Be("BUDGET_EXHAUSTED");
        var detail = await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"));
        detail.GetProperty("campaign").GetProperty("status").GetString().Should().Be("PAUSED");
        detail.GetProperty("campaign").GetProperty("costSpent").GetDecimal().Should().Be(30m);
        (await ResultsAsync(admin, id)).Should().HaveCount(2);

        // running again does not spend beyond the budget
        var again = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        again.GetProperty("requestCount").GetInt32().Should().Be(0);
        again.GetProperty("stopReason").GetString().Should().Be("BUDGET_EXHAUSTED");
    }

    [Fact]
    public async Task Daily_limit_and_target_count_stop_the_run()
    {
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var keyword = NextKeyword();
        var id = await CreateCampaignAsync(admin, keyword, new { dailyLimit = 1 });
        var run = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("stopReason").GetString().Should().Be("DAILY_LIMIT");
        run.GetProperty("foundCount").GetInt32().Should().Be(1);
        (await ResultsAsync(admin, id)).Should().HaveCount(1);
        var detail = await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"));
        detail.GetProperty("campaign").GetProperty("status").GetString().Should().Be("RUNNING");

        var second = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        second.GetProperty("stopReason").GetString().Should().Be("DAILY_LIMIT");
        second.GetProperty("requestCount").GetInt32().Should().Be(0);

        // next day (simulated by moving collected time back): the partially processed page is fetched again and the run resumes
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE discovery.Results SET CollectedAt = DATEADD(DAY, -2, CollectedAt) WHERE CampaignId = @id", new { id });
        var third = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        third.GetProperty("foundCount").GetInt32().Should().Be(1);
        third.GetProperty("skippedCount").GetInt32().Should().Be(1);
        (await ResultsAsync(admin, id)).Select(r => r.GetProperty("externalId").GetString()).Should().OnlyHaveUniqueItems().And.HaveCount(2);

        var target = await CreateCampaignAsync(admin, NextKeyword(), new { targetCount = 1 });
        var t = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{target}/run", null));
        t.GetProperty("stopReason").GetString().Should().Be("TARGET_REACHED");
        (await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{target}"))).GetProperty("campaign").GetProperty("status").GetString().Should().Be("COMPLETED");
        (await admin.PostAsync($"/api/v1/discovery/campaigns/{target}/run", null)).StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Fact]
    public async Task Approve_creates_lead_through_intake_and_reject_requires_reason()
    {
        await EnsureExistingCustomerAsync();
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var keyword = NextKeyword();
        var id = await CreateCampaignAsync(admin, keyword);
        await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        var n = _f.Web.DatasetFor(keyword);
        var results = await ResultsAsync(admin, id);
        var acme = results.Single(r => r.GetProperty("externalId").GetString() == $"ChIJ-acme-{n}").GetProperty("id").GetInt64();
        var beta = results.Single(r => r.GetProperty("externalId").GetString() == $"ChIJ-beta-{n}").GetProperty("id").GetInt64();
        var gamma = results.Single(r => r.GetProperty("externalId").GetString() == $"ChIJ-gamma-{n}").GetProperty("id").GetInt64();
        var campaignCode = (await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"))).GetProperty("campaign").GetProperty("code").GetString();
        var owner = await _f.CreateUserAsync($"owner-{Guid.NewGuid():N}@test.local", roles: new[] { "SALES_STAFF" });

        var approved = await Ok(await admin.PostAsJsonAsync($"/api/v1/discovery/results/{acme}/approve", new { ownerUserId = owner }));
        approved.GetProperty("status").GetString().Should().Be("IMPORTED");
        var leadId = approved.GetProperty("leadId").GetInt64();
        var cmd = _f.Intake.Commands.Single(c => c.ExternalRef == $"discovery-result:{acme}");
        cmd.SourceChannel.Should().Be("DISCOVERY");
        cmd.RequestType.Should().Be("DISCOVERY");
        cmd.UtmCampaign.Should().Be(campaignCode);
        cmd.OwnerUserId.Should().Be(owner);
        cmd.Email.Should().Be($"info@acme-{n}.vn");
        cmd.ProductLine.Should().Be("CONBASE");

        var detail = await Ok(await admin.GetAsync($"/api/v1/discovery/results/{acme}"));
        detail.GetProperty("status").GetString().Should().Be("IMPORTED");
        detail.GetProperty("leadId").GetInt64().Should().Be(leadId);
        detail.GetProperty("raw").GetProperty("id").GetString().Should().Be($"ChIJ-acme-{n}");

        (await admin.PostAsync($"/api/v1/discovery/results/{acme}/approve", null)).StatusCode.Should().Be((HttpStatusCode)422);
        (await admin.PostAsync($"/api/v1/discovery/results/{gamma}/approve", null)).StatusCode.Should().Be((HttpStatusCode)422);
        (await admin.PostAsJsonAsync($"/api/v1/discovery/results/{beta}/reject", new { reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // intake failure keeps the result APPROVED with the error; a retry succeeds
        _f.Intake.Fail = true;
        try { (await admin.PostAsync($"/api/v1/discovery/results/{beta}/approve", null)).StatusCode.Should().Be((HttpStatusCode)422); }
        finally { _f.Intake.Fail = false; }
        var failed = await Ok(await admin.GetAsync($"/api/v1/discovery/results/{beta}"));
        failed.GetProperty("status").GetString().Should().Be("APPROVED");
        failed.GetProperty("importError").GetString().Should().Contain("intake unavailable");
        (await Ok(await admin.PostAsync($"/api/v1/discovery/results/{beta}/approve", null))).GetProperty("status").GetString().Should().Be("IMPORTED");

        var rejected = await Ok(await admin.PostAsJsonAsync($"/api/v1/discovery/results/{gamma}/reject", new { reason = "Đã là khách hàng" }));
        rejected.GetProperty("status").GetString().Should().Be("REJECTED");

        var stats = (await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"))).GetProperty("stats");
        stats.GetProperty("imported").GetInt32().Should().Be(2);
        stats.GetProperty("approved").GetInt32().Should().Be(2);
        stats.GetProperty("rejected").GetInt32().Should().Be(1);
        stats.GetProperty("leadsCreated").GetInt32().Should().Be(2);

        // conversion: an opportunity created from the imported lead is counted
        await using (var c = await _f.OpenAsync())
        {
            var cust = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'Acme', N'acme')");
            await c.ExecuteAsync("INSERT INTO crm.Opportunities (Name, CustomerId, LeadId, Stage, EstimatedValue) VALUES (N'Acme ERP', @cust, @leadId, 'WON', 250000000)", new { cust, leadId });
        }
        stats = (await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"))).GetProperty("stats");
        stats.GetProperty("opportunitiesCreated").GetInt32().Should().Be(1);
        stats.GetProperty("opportunitiesWon").GetInt32().Should().Be(1);
        stats.GetProperty("wonValue").GetDecimal().Should().Be(250_000_000m);
    }

    [Fact]
    public async Task Auto_import_when_review_is_not_required()
    {
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var id = await CreateCampaignAsync(admin, NextKeyword(), new { requireReview = false, autoImportMinScore = 0 });
        var run = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("importedCount").GetInt32().Should().Be(run.GetProperty("newCount").GetInt32());
        var results = await ResultsAsync(admin, id);
        results.Where(r => r.GetProperty("status").GetString() != "DUPLICATE")
            .Should().OnlyContain(r => r.GetProperty("status").GetString() == "IMPORTED" && r.GetProperty("leadId").ValueKind == JsonValueKind.Number);
    }

    [Fact]
    public async Task Provider_errors_are_recorded_on_the_run()
    {
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var id = await CreateCampaignAsync(admin, NextKeyword());
        _f.Web.PlacesError = HttpStatusCode.Forbidden;
        JsonElement run;
        try { run = await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null)); }
        finally { _f.Web.PlacesError = null; }
        run.GetProperty("status").GetString().Should().Be("FAILED");
        run.GetProperty("message").GetString().Should().Contain("API key not valid");
        (await ResultsAsync(admin, id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Campaign_validation_update_pause_and_permissions()
    {
        var admin = await AdminAsync();
        var bad = await admin.PostAsJsonAsync("/api/v1/discovery/campaigns", new
        {
            name = "", productLine = "NOPE", sourceCodes = new[] { "UNKNOWN" }, targetCount = 0, dailyLimit = 0,
            scheduleType = "CRON", scheduleCron = "not a cron"
        });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (var f in new[] { "name", "productLine", "sourceCodes", "targetCount", "dailyLimit", "scheduleCron", "keywords" })
            errors.TryGetProperty(f, out _).Should().BeTrue(f);

        var id = await CreateCampaignAsync(admin, NextKeyword(), new { scheduleType = "INTERVAL", scheduleIntervalMinutes = 60 });
        var current = (await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"))).GetProperty("campaign");
        var update = new
        {
            name = "Renamed", productLine = "CONBASE", sourceCodes = new[] { "GOOGLE_PLACES" }, keywords = new[] { "nhà thầu" }, provinces = new[] { "Hà Nội" },
            targetCount = 10, dailyLimit = 5, scheduleType = "CRON", scheduleCron = "0 8 * * 1-5", requireReview = true,
            rowVersion = current.GetProperty("rowVersion").GetString()
        };
        var updated = await Ok(await admin.PutAsJsonAsync($"/api/v1/discovery/campaigns/{id}", update));
        updated.GetProperty("name").GetString().Should().Be("Renamed");
        updated.GetProperty("scheduleCron").GetString().Should().Be("0 8 * * 1-5");
        (await admin.PutAsJsonAsync($"/api/v1/discovery/campaigns/{id}", update)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/pause", null))).GetProperty("status").GetString().Should().Be("PAUSED");
        (await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/pause", null)).StatusCode.Should().Be((HttpStatusCode)422);

        var list = await Ok(await admin.GetAsync("/api/v1/discovery/campaigns?search=Renamed"));
        list.GetProperty("total").GetInt32().Should().Be(1);

        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync("/api/v1/discovery/campaigns")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, mkt) = await _f.LoginAsAsync("MARKETING_STAFF");   // view only
        (await mkt.GetAsync("/api/v1/discovery/campaigns")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await mkt.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await mkt.GetAsync("/api/v1/discovery/sources")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Scheduled_worker_runs_due_campaigns()
    {
        var admin = await AdminAsync();
        await ConfigurePlacesAsync(admin);
        var id = await CreateCampaignAsync(admin, NextKeyword(), new { scheduleType = "INTERVAL", scheduleIntervalMinutes = 30, dailyLimit = 1 });
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE discovery.Campaigns SET Status = 'RUNNING', NextRunAt = DATEADD(MINUTE, -1, SYSUTCDATETIME()) WHERE Id = @id", new { id });

        var worker = ActivatorUtilities.CreateInstance<DiscoveryWorker>(_f.Services);
        await worker.TickAsync(CancellationToken.None);

        var detail = await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"));
        detail.GetProperty("recentRuns")[0].GetProperty("triggerType").GetString().Should().Be("SCHEDULE");
        var next = detail.GetProperty("campaign").GetProperty("nextRunAt").GetDateTime();
        next.Should().BeAfter(DateTime.UtcNow.AddMinutes(25)).And.BeBefore(DateTime.UtcNow.AddMinutes(31));
    }
}
