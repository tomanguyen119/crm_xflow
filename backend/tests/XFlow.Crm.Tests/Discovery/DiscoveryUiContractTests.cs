using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Discovery;

/// <summary>
/// Pins the campaign form contract: the body the UI sends (frontend/src/pages/discovery/campaign-request.contract.json, which the
/// frontend test checks against buildCampaignBody) is posted unchanged to the real API, and every validation error key the server
/// returns is a field of the form, so the UI can show it on that field.
/// </summary>
public class DiscoveryUiContractTests : IClassFixture<DiscoveryApiFactory>
{
    private readonly DiscoveryApiFactory _f;
    public DiscoveryUiContractTests(DiscoveryApiFactory f) => _f = f;

    private static readonly Lazy<JsonObject> Contract = new(() =>
    {
        const string rel = "frontend/src/pages/discovery/campaign-request.contract.json";
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, rel);
            if (File.Exists(path)) return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        }
        throw new FileNotFoundException($"{rel} not found above {AppContext.BaseDirectory}");
    });

    private static JsonObject UiBody() => Contract.Value["body"]!.DeepClone().AsObject();
    private static HashSet<string> FormFields() => Contract.Value["formFields"]!.AsArray().Select(x => x!.GetValue<string>()).ToHashSet();
    private static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    /// <summary>JSON equality with numbers compared by value (DECIMAL columns come back as 2000000.00).</summary>
    private static bool Same(JsonElement a, JsonNode? b) => a.ValueKind switch
    {
        JsonValueKind.Null => b is null,
        JsonValueKind.Number => b is JsonValue v && v.TryGetValue<decimal>(out var d) && a.GetDecimal() == d,
        JsonValueKind.Array => b is JsonArray arr && arr.Count == a.GetArrayLength() && a.EnumerateArray().Select((x, i) => Same(x, arr[i])).All(x => x),
        JsonValueKind.String => b is JsonValue v && v.TryGetValue<string>(out var s) && s == a.GetString(),
        JsonValueKind.True or JsonValueKind.False => b is JsonValue v && v.TryGetValue<bool>(out var x) && x == a.GetBoolean(),
        _ => false,
    };

    private static async Task<JsonElement> Ok(HttpResponseMessage res, HttpStatusCode code = HttpStatusCode.OK)
    {
        res.StatusCode.Should().Be(code, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<Dictionary<string, string[]>> ValidationErrors(HttpResponseMessage res)
    {
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest, await res.Content.ReadAsStringAsync());
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        return problem.GetProperty("errors").Deserialize<Dictionary<string, string[]>>()!;
    }

    [Fact]
    public async Task Ui_body_creates_and_updates_a_campaign_and_round_trips_every_field()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var body = UiBody();

        var created = await Ok(await admin.PostAsync("/api/v1/discovery/campaigns", Json(body)), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        created.GetProperty("status").GetString().Should().Be("DRAFT");
        // every field the form sends comes back in CampaignDto under the same name and value (the edit form reloads from it)
        foreach (var field in FormFields())
        {
            created.TryGetProperty(field, out var value).Should().BeTrue($"CampaignDto must return '{field}'");
            Same(value, body[field]).Should().BeTrue($"'{field}' must round-trip: sent {body[field]?.ToJsonString() ?? "null"}, got {value.GetRawText()}");
        }

        // list columns and the dashboard the UI reads
        var list = await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns?search={Uri.EscapeDataString(created.GetProperty("code").GetString()!)}"));
        var item = list.GetProperty("items")[0];
        foreach (var p in new[] { "code", "totalFound", "targetCount", "totalDuplicates", "totalImported", "costSpent", "budget", "scheduleType", "nextRunAt", "lastRunAt", "sourceCodes" })
            item.TryGetProperty(p, out _).Should().BeTrue(p);

        var detail = await Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{id}"));
        detail.GetProperty("campaign").GetProperty("id").GetInt64().Should().Be(id);
        var stats = detail.GetProperty("stats");
        foreach (var p in new[] { "found", "valid", "duplicates", "verified", "potential", "pendingReview", "approved", "rejected", "imported", "averageFitScore",
                     "requests", "cost", "costPerValidCompany", "leadsCreated", "opportunitiesCreated", "opportunitiesWon", "wonValue", "leadToOpportunityRate",
                     "bySource", "byIndustry", "byProvince" })
            stats.TryGetProperty(p, out _).Should().BeTrue(p);
        detail.GetProperty("recentRuns").GetArrayLength().Should().Be(0);

        // edit: the same body with the row version from the DTO
        body["name"] = "Nhà thầu xây dựng Hà Nội (sửa)";
        body["scheduleType"] = "CRON";
        body["scheduleCron"] = "0 8 * * 1-5";
        body["scheduleIntervalMinutes"] = null;
        body["rowVersion"] = created.GetProperty("rowVersion").GetString();
        var updated = await Ok(await admin.PutAsync($"/api/v1/discovery/campaigns/{id}", Json(body)));
        updated.GetProperty("name").GetString().Should().Be("Nhà thầu xây dựng Hà Nội (sửa)");
        updated.GetProperty("scheduleCron").GetString().Should().Be("0 8 * * 1-5");
        updated.GetProperty("scheduleIntervalMinutes").ValueKind.Should().Be(JsonValueKind.Null);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType = 'DISCOVERY_CAMPAIGN' AND EntityId = @id", new { id })).Should().Be(2);
    }

    [Fact]
    public async Task Every_server_validation_error_names_a_form_field()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var body = UiBody();
        body["name"] = "";
        body["productLine"] = "NOT_A_LINE";
        body["sourceCodes"] = new JsonArray();
        body["keywords"] = new JsonArray();
        body["industries"] = new JsonArray();
        body["provinces"] = new JsonArray(Enumerable.Range(0, 51).Select(i => (JsonNode)JsonValue.Create($"P{i}")).ToArray());
        body["companySizeMin"] = 600;
        body["targetCount"] = 0;
        body["dailyLimit"] = 10_001;
        body["budget"] = -1;
        body["costPerRequest"] = -1;
        body["scheduleIntervalMinutes"] = 5;
        body["autoImportMinScore"] = 101;
        body["defaultOwnerUserId"] = 987_654_321;
        body["regions"] = new JsonArray("WEST");
        body["businessTypes"] = new JsonArray("LLC");
        body["targetWebsites"] = new JsonArray("https://www.facebook.com/acme");

        var errors = await ValidationErrors(await admin.PostAsync("/api/v1/discovery/campaigns", Json(body)));
        errors.Keys.Should().BeSubsetOf(FormFields());
        errors.Keys.Should().BeEquivalentTo("name", "productLine", "sourceCodes", "keywords", "provinces", "companySizeMin", "targetCount", "dailyLimit",
            "budget", "costPerRequest", "scheduleIntervalMinutes", "autoImportMinScore", "defaultOwnerUserId", "regions", "businessTypes", "targetWebsites");

        var cron = UiBody();
        cron["scheduleType"] = "CRON";
        cron["scheduleCron"] = "61 * * * *";
        cron["sourceCodes"] = new JsonArray("WEBSITE_ANALYZER"); // an enrichment source is not a search source
        var cronErrors = await ValidationErrors(await admin.PostAsync("/api/v1/discovery/campaigns", Json(cron)));
        cronErrors.Keys.Should().BeEquivalentTo("scheduleCron", "sourceCodes");
        cronErrors.Keys.Should().BeSubsetOf(FormFields());
    }

    [Fact]
    public async Task Only_discovery_managers_can_create_campaigns_and_read_sources_for_the_form()
    {
        var (_, mkt) = await _f.LoginAsAsync("MARKETING_STAFF"); // discovery.view only
        (await mkt.PostAsync("/api/v1/discovery/campaigns", Json(UiBody()))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await mkt.GetAsync("/api/v1/discovery/sources")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.PostAsync("/api/v1/discovery/campaigns", Json(UiBody()))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.GetAsync("/api/v1/discovery/campaigns/1")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var sources = await Ok(await admin.GetAsync("/api/v1/discovery/sources"));
        sources.EnumerateArray().Should().Contain(s => s.GetProperty("code").GetString() == "GOOGLE_PLACES" && s.GetProperty("role").GetString() == "SEARCH");
        (await admin.GetAsync("/api/v1/discovery/campaigns/987654321")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
