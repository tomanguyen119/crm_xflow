using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Discovery;

internal static class ConnectorApi
{
    private static int _kw = 100;
    public static int NextN() => Interlocked.Increment(ref _kw);

    public static async Task<JsonElement> Ok(HttpResponseMessage res, HttpStatusCode code = HttpStatusCode.OK)
    {
        res.StatusCode.Should().Be(code, await res.Content.ReadAsStringAsync());
        return res.Content.Headers.ContentLength == 0 ? default : await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    public static async Task<JsonElement> ConfigureAsync(HttpClient c, string code, bool active, Dictionary<string, string?>? config = null,
        Dictionary<string, string?>? secrets = null, int rateLimit = 0, int dailyQuota = 0) =>
        await Ok(await c.PutAsJsonAsync($"/api/v1/discovery/sources/{code}",
            new { isActive = active, config, secrets, rateLimitPerMinute = rateLimit, dailyQuota }));

    public static async Task<JsonElement> SourceAsync(HttpClient c, string code) =>
        (await Ok(await c.GetAsync("/api/v1/discovery/sources"))).EnumerateArray().Single(s => s.GetProperty("code").GetString() == code);

    public static async Task<long> CampaignAsync(HttpClient c, string[] sources, string keyword, bool enrich = true)
    {
        var created = await Ok(await c.PostAsJsonAsync("/api/v1/discovery/campaigns", new Dictionary<string, object?>
        {
            ["name"] = "Nhà thầu " + keyword, ["productLine"] = "CONBASE", ["sourceCodes"] = sources, ["enrichWebsite"] = enrich,
            ["industries"] = new[] { "Xây dựng" }, ["provinces"] = new[] { "Hà Nội" }, ["keywords"] = new[] { keyword },
            ["targetCount"] = 100, ["dailyLimit"] = 100, ["requireReview"] = true,
        }), HttpStatusCode.Created);
        return created.GetProperty("id").GetInt64();
    }

    public static async Task<List<JsonElement>> ResultsAsync(HttpClient c, long campaignId) =>
        (await Ok(await c.GetAsync($"/api/v1/discovery/results?campaignId={campaignId}&pageSize=100"))).GetProperty("items").EnumerateArray().ToList();

    public static Dictionary<string, string?> D(params (string K, string? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
}

public class DiscoveryConnectorsApiTests : IClassFixture<ConnectorsApiFactory>
{
    private const string GoogleKey = "AIzaSearchKey-998877";
    private readonly ConnectorsApiFactory _f;
    public DiscoveryConnectorsApiTests(ConnectorsApiFactory f) => _f = f;

    private async Task<HttpClient> AdminAsync() => (await _f.LoginAsAsync("ADMIN")).Client;

    private static Task<JsonElement> ConfigureSearchAsync(HttpClient c, string key = GoogleKey) =>
        ConnectorApi.ConfigureAsync(c, "SEARCH_ENGINE", true, ConnectorApi.D(("provider", "GOOGLE_CSE"), ("searchEngineId", "cx-123"), ("costPerRequest", "5")),
            ConnectorApi.D(("apiKey", key)));

    [Fact]
    public async Task New_sources_are_listed_and_unconfigured_ones_cannot_be_activated()
    {
        var admin = await AdminAsync();
        var sources = (await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources"))).EnumerateArray().ToList();
        var codes = sources.Select(s => s.GetProperty("code").GetString()).ToList();
        codes.Should().Contain(new[] { "BUSINESS_REGISTRY", "SEARCH_ENGINE", "FILE_IMPORT" });

        var file = sources.Single(s => s.GetProperty("code").GetString() == "FILE_IMPORT");
        file.GetProperty("isConfigured").GetBoolean().Should().BeTrue();
        file.GetProperty("role").GetString().Should().Be("IMPORT");
        file.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()).Should().Contain("IMPORT");

        // no key -> activation rejected, test reports the configuration problem without calling the provider
        var before = _f.Web.Count("www.googleapis.com");
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE discovery.Sources SET IsActive = 0, SecretsEnc = NULL WHERE Code = 'SEARCH_ENGINE'");
        (await admin.PutAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE", new { isActive = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var test = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE/test", new { input = "xây dựng" }));
        test.GetProperty("success").GetBoolean().Should().BeFalse();
        test.GetProperty("message").GetString().Should().Contain("apiKey");
        _f.Web.Count("www.googleapis.com").Should().Be(before);

        // a campaign using the unconfigured source fails clearly
        var id = await ConnectorApi.CampaignAsync(admin, new[] { "SEARCH_ENGINE" }, "kw-" + ConnectorApi.NextN());
        var res = await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null);
        res.StatusCode.Should().Be((HttpStatusCode)422);
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("source_not_configured");
    }

    [Fact]
    public async Task Test_connection_makes_a_real_call_and_reports_the_provider_error()
    {
        var admin = await AdminAsync();
        await ConfigureSearchAsync(admin);

        var n = ConnectorApi.NextN();
        var ok = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE/test", new { input = $"kw-{n} Hà Nội" }));
        ok.GetProperty("success").GetBoolean().Should().BeTrue();
        var sample = ok.GetProperty("sample").EnumerateArray().ToList();
        sample.Should().ContainSingle("facebook / masothue results are dropped and the two kt-N.vn URLs are one company");
        sample[0].GetProperty("website").GetString().Should().Be($"https://kt-{n}.vn/");
        sample[0].GetProperty("name").GetString().Should().Be($"Công ty TNHH Kim Thành {n}");
        var call = _f.Web.Requests.Last(r => r.RequestUri!.Host == "www.googleapis.com");
        call.RequestUri!.Query.Should().Contain("cx=cx-123").And.Contain("key=");

        // unsaved edit with a wrong key: real call, provider message returned, nothing stored
        var bad = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE/test",
            new { input = "kw-1", secrets = new Dictionary<string, string?> { ["apiKey"] = "bad-key" } }));
        bad.GetProperty("success").GetBoolean().Should().BeFalse();
        bad.GetProperty("httpStatus").GetInt32().Should().Be(400);
        bad.GetProperty("message").GetString().Should().Contain("API key not valid");
        (await ConnectorApi.SourceAsync(admin, "SEARCH_ENGINE")).GetProperty("secrets").GetProperty("apiKey").GetString().Should().Be("********8877");

        var logs = await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources/SEARCH_ENGINE/logs?errorsOnly=true"));
        var err = logs.GetProperty("items").EnumerateArray().First();
        err.GetProperty("operation").GetString().Should().Be("TEST");
        err.GetProperty("httpStatus").GetInt32().Should().Be(400);
        err.GetProperty("errorMessage").GetString().Should().Contain("API key not valid");

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM discovery.SourceRequestLogs WHERE ISNULL(ErrorMessage,'') + ISNULL(RequestText,'') LIKE '%' + @k + '%'",
            new { k = GoogleKey })).Should().Be(0);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE NewValues LIKE '%' + @k + '%'", new { k = GoogleKey })).Should().Be(0);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action = 'discovery.source.tested'")).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Search_engine_campaign_finds_websites_analyses_them_and_verifies_tax_code_in_registry()
    {
        var admin = await AdminAsync();
        await ConfigureSearchAsync(admin);
        await ConnectorApi.ConfigureAsync(admin, "BUSINESS_REGISTRY", true, ConnectorApi.D(("provider", "VIETQR"), ("baseUrl", "https://api.vietqr.io/v2"),
            ("verifyTaxCodes", "true")));
        var n = ConnectorApi.NextN();
        var id = await ConnectorApi.CampaignAsync(admin, new[] { "SEARCH_ENGINE" }, $"kw-{n}", enrich: false);

        var run = await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("status").GetString().Should().Be("COMPLETED");
        run.GetProperty("requestCount").GetInt32().Should().Be(1);
        run.GetProperty("cost").GetDecimal().Should().Be(5m);

        var r = (await ConnectorApi.ResultsAsync(admin, id)).Should().ContainSingle().Subject;
        r.GetProperty("sourceCode").GetString().Should().Be("SEARCH_ENGINE");
        r.GetProperty("website").GetString().Should().Be($"https://kt-{n}.vn/");
        r.GetProperty("sourceUrl").GetString().Should().Be($"https://kt-{n}.vn/gioi-thieu");
        r.GetProperty("websiteVerified").GetBoolean().Should().BeTrue("search results are always checked on the homepage");
        r.GetProperty("taxCode").GetString().Should().Be($"0312345{n:000}");
        r.GetProperty("email").GetString().Should().Be($"lienhe@kt-{n}.vn");
        r.GetProperty("registryVerified").GetBoolean().Should().BeTrue();
        r.GetProperty("registryName").GetString().Should().StartWith("CÔNG TY TNHH KIM THÀNH");
        r.GetProperty("address").GetString().Should().Contain("Nguyễn Huệ");

        var stats = await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources/SEARCH_ENGINE/stats?days=7"));
        stats.GetProperty("usedToday").GetInt32().Should().BeGreaterThan(0);
        stats.GetProperty("results").GetInt32().Should().BeGreaterThan(0);
        var logs = await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources/SEARCH_ENGINE/logs?pageSize=50"));
        logs.GetProperty("items").EnumerateArray().Should().Contain(l => l.GetProperty("operation").GetString() == "SEARCH"
            && l.GetProperty("campaignId").GetInt64() == id && l.GetProperty("resultCount").GetInt32() == 1);
        var regLogs = await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources/BUSINESS_REGISTRY/logs?pageSize=50"));
        regLogs.GetProperty("items").EnumerateArray().Should().Contain(l => l.GetProperty("operation").GetString() == "LOOKUP"
            && l.GetProperty("requestText").GetString() == $"0312345{n:000}");
        var webLogs = await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources/WEBSITE_ANALYZER/logs"));
        webLogs.GetProperty("items").EnumerateArray().Should().Contain(l => l.GetProperty("operation").GetString() == "ENRICH");
    }

    [Fact]
    public async Task Registry_lookup_test_and_generic_provider_search_campaign()
    {
        var admin = await AdminAsync();
        await ConnectorApi.ConfigureAsync(admin, "BUSINESS_REGISTRY", true, ConnectorApi.D(("provider", "VIETQR"), ("baseUrl", "https://api.vietqr.io/v2")));
        var found = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/BUSINESS_REGISTRY/test", new { input = "0312345678" }));
        found.GetProperty("success").GetBoolean().Should().BeTrue();
        found.GetProperty("sample")[0].GetProperty("taxCode").GetString().Should().Be("0312345678");
        found.GetProperty("sample")[0].GetProperty("address").GetString().Should().Contain("Nguyễn Huệ");
        var missing = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/BUSINESS_REGISTRY/test", new { input = "0100000000" }));
        missing.GetProperty("success").GetBoolean().Should().BeTrue();
        missing.GetProperty("sample").GetArrayLength().Should().Be(0);
        missing.GetProperty("message").GetString().Should().Contain("Không tìm thấy");
        (await admin.PostAsJsonAsync("/api/v1/discovery/sources/BUSINESS_REGISTRY/test", new { input = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // VietQR only supports lookups: a campaign using it as search source is reported as not configured
        var n = ConnectorApi.NextN();
        var src = await ConnectorApi.SourceAsync(admin, "BUSINESS_REGISTRY");
        src.GetProperty("searchIssue").GetString().Should().Contain("searchPath");
        var id = await ConnectorApi.CampaignAsync(admin, new[] { "BUSINESS_REGISTRY" }, $"kw-{n}", enrich: false);
        var res = await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null);
        res.StatusCode.Should().Be((HttpStatusCode)422);
        (await res.Content.ReadAsStringAsync()).Should().Contain("searchPath");

        // generic paid API: wrong key -> provider's 401 message
        var generic = ConnectorApi.D(("provider", "GENERIC"), ("baseUrl", "https://registry.test/api"), ("searchPath", "/companies?q={query}&page={page}&size={pageSize}"),
            ("lookupPath", "/companies/{taxCode}"), ("itemsPath", "data.items"), ("itemPath", "data"), ("apiKeyHeader", "X-Api-Key"), ("fieldEmployees", "employees"));
        await ConnectorApi.ConfigureAsync(admin, "BUSINESS_REGISTRY", true, generic, ConnectorApi.D(("apiKey", "wrong")));
        var unauthorized = await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/BUSINESS_REGISTRY/test", new { input = "0109876001" }));
        unauthorized.GetProperty("success").GetBoolean().Should().BeFalse();
        unauthorized.GetProperty("httpStatus").GetInt32().Should().Be(401);
        unauthorized.GetProperty("message").GetString().Should().Contain("Invalid API key");

        await ConnectorApi.ConfigureAsync(admin, "BUSINESS_REGISTRY", true, null, ConnectorApi.D(("apiKey", "reg-key")));
        (await ConnectorApi.SourceAsync(admin, "BUSINESS_REGISTRY")).GetProperty("capabilities").EnumerateArray().Select(x => x.GetString())
            .Should().Contain(new[] { "SEARCH", "LOOKUP", "TEST" });
        var run = await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("status").GetString().Should().Be("COMPLETED", run.GetProperty("message").ToString());
        var results = await ConnectorApi.ResultsAsync(admin, id);
        results.Should().HaveCount(2);
        var first = results.Single(r => r.GetProperty("taxCode").GetString() == $"0109876{n:000}");
        first.GetProperty("sourceCode").GetString().Should().Be("BUSINESS_REGISTRY");
        first.GetProperty("industryGuess").GetString().Should().Be("Xây dựng");
        first.GetProperty("industrySource").GetString().Should().Be("SOURCE_DATA");
        first.GetProperty("registryVerified").GetBoolean().Should().BeTrue();
        first.GetProperty("sourceUrl").GetString().Should().Be($"https://registry.test/c/0109876{n:000}");
        _f.Web.Requests.Should().Contain(r => r.RequestUri!.Host == "registry.test" && r.RequestUri.Query.Contains("page=1"));
    }

    [Fact]
    public async Task Source_operations_require_manage_permission()
    {
        var (_, viewer) = await _f.LoginAsAsync("MARKETING_STAFF"); // discovery.view only
        (await viewer.PostAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE/test", new { input = "x" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.GetAsync("/api/v1/discovery/sources/SEARCH_ENGINE/stats")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.GetAsync("/api/v1/discovery/sources/SEARCH_ENGINE/logs")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync("/api/v1/discovery/sources/SEARCH_ENGINE/stats")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var admin = await AdminAsync();
        (await admin.GetAsync("/api/v1/discovery/sources/NOPE/stats")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.PostAsJsonAsync("/api/v1/discovery/sources/FILE_IMPORT/test", new { })).StatusCode.Should().Be((HttpStatusCode)422);
        (await admin.PutAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE", new { dailyQuota = -1 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}

/// <summary>Quota and rate limit enforcement (own database so other tests' requests do not count).</summary>
public class DiscoveryConnectorQuotaTests : IClassFixture<ConnectorsApiFactory>
{
    private readonly ConnectorsApiFactory _f;
    public DiscoveryConnectorQuotaTests(ConnectorsApiFactory f) => _f = f;

    [Fact]
    public async Task Daily_quota_stops_the_campaign_until_the_next_day_and_blocks_tests()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await ConnectorApi.ConfigureAsync(admin, "SEARCH_ENGINE", true, ConnectorApi.D(("provider", "GOOGLE_CSE"), ("searchEngineId", "cx-1")),
            ConnectorApi.D(("apiKey", "AIzaQuotaKey-1234")), dailyQuota: 1);
        (await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE/test", new { input = "kw-1" })))
            .GetProperty("success").GetBoolean().Should().BeTrue();

        var src = await ConnectorApi.SourceAsync(admin, "SEARCH_ENGINE");
        src.GetProperty("dailyQuota").GetInt32().Should().Be(1);
        src.GetProperty("usedToday").GetInt32().Should().Be(1);

        var blocked = await admin.PostAsJsonAsync("/api/v1/discovery/sources/SEARCH_ENGINE/test", new { input = "kw-1" });
        blocked.StatusCode.Should().Be((HttpStatusCode)422);
        (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("source_quota_exceeded");

        var calls = _f.Web.Count("www.googleapis.com");
        var id = await ConnectorApi.CampaignAsync(admin, new[] { "SEARCH_ENGINE" }, "kw-" + ConnectorApi.NextN());
        var run = await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run.GetProperty("status").GetString().Should().Be("COMPLETED");
        run.GetProperty("stopReason").GetString().Should().Be("SOURCE_QUOTA");
        run.GetProperty("message").GetString().Should().Contain("1 yêu cầu/ngày");
        _f.Web.Count("www.googleapis.com").Should().Be(calls);
        var detail = await ConnectorApi.Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"));
        detail.GetProperty("campaign").GetProperty("status").GetString().Should().Be("RUNNING");

        // raising the quota lets the campaign continue
        await ConnectorApi.ConfigureAsync(admin, "SEARCH_ENGINE", true, dailyQuota: 0);
        var run2 = await ConnectorApi.Ok(await admin.PostAsync($"/api/v1/discovery/campaigns/{id}/run", null));
        run2.GetProperty("stopReason").GetString().Should().Be("QUERIES_EXHAUSTED");
        (await ConnectorApi.ResultsAsync(admin, id)).Should().HaveCount(1);
    }

    [Fact]
    public async Task Rate_limit_per_minute_is_enforced()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await ConnectorApi.ConfigureAsync(admin, "BUSINESS_REGISTRY", true, ConnectorApi.D(("provider", "VIETQR"), ("baseUrl", "https://api.vietqr.io/v2")), rateLimit: 1);
        // The limit uses fixed clock-minute windows and a caller waits up to MaxRateLimitWait for the next one: make both calls
        // land well inside the same minute, otherwise the second one is (correctly) served in the next window.
        var intoMinute = TimeSpan.FromTicks(DateTime.UtcNow.Ticks % TimeSpan.TicksPerMinute);
        if (intoMinute > TimeSpan.FromSeconds(40)) await Task.Delay(TimeSpan.FromMinutes(1) - intoMinute + TimeSpan.FromMilliseconds(200));
        (await ConnectorApi.Ok(await admin.PostAsJsonAsync("/api/v1/discovery/sources/BUSINESS_REGISTRY/test", new { input = "0312345001" })))
            .GetProperty("success").GetBoolean().Should().BeTrue();
        var res = await admin.PostAsJsonAsync("/api/v1/discovery/sources/BUSINESS_REGISTRY/test", new { input = "0312345002" });
        res.StatusCode.Should().Be((HttpStatusCode)422);
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("source_rate_limited");
        (await ConnectorApi.SourceAsync(admin, "BUSINESS_REGISTRY")).GetProperty("rateLimitPerMinute").GetInt32().Should().Be(1);
    }
}
