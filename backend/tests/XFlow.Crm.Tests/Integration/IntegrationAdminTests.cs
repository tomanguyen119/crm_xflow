using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace XFlow.Crm.Tests.Integration;

public class IntegrationAdminTests : IClassFixture<IntegrationApiFactory>
{
    private readonly IntegrationApiFactory _f;
    public IntegrationAdminTests(IntegrationApiFactory f) => _f = f;

    private static object UpdateBody(JsonElement app, Action<Dictionary<string, object?>>? change = null)
    {
        var d = new Dictionary<string, object?>
        {
            ["name"] = app.GetProperty("name").GetString(),
            ["website"] = app.GetProperty("website").GetString(),
            ["productLine"] = app.GetProperty("productLine").GetString(),
            ["requireSignature"] = true,
            ["ipAllowlist"] = null,
            ["rateLimitPerMinute"] = 60,
            ["callbackUrl"] = null,
            ["syncEnabled"] = false,
            ["syncEvents"] = null,
            ["isActive"] = true,
            ["rowVersion"] = app.GetProperty("rowVersion").GetString(),
        };
        change?.Invoke(d);
        return d;
    }

    [Fact]
    public async Task Applications_are_listed_without_secrets()
    {
        await _f.ProvisionAsync("xflow");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var res = await admin.GetAsync("/api/v1/integration/applications");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await res.Content.ReadAsStringAsync();
        raw.Should().NotContainAny("apiKeyHash", "hmacSecret", "HmacSecretEnc", "callbackSecretEnc", "xfk_");
        var apps = JsonDocument.Parse(raw).RootElement.EnumerateArray().ToList();
        apps.Select(a => a.GetProperty("code").GetString()).Should().BeEquivalentTo("conbase", "hronline", "landcore", "xflow");
        apps.Single(a => a.GetProperty("code").GetString() == "xflow").GetProperty("hasApiKey").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Rotating_the_key_invalidates_the_previous_key()
    {
        var first = await _f.ProvisionAsync("hronline");
        var client = _f.CreateClient();
        (await client.SendAsync(first, HttpMethod.Get, "/api/integration/v1/ping", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await _f.ProvisionAsync("hronline");
        second.ApiKey.Should().StartWith("xfk_").And.NotBe(first.ApiKey);
        (await client.SendAsync(first, HttpMethod.Get, "/api/integration/v1/ping", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(second, HttpMethod.Get, "/api/integration/v1/ping", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var stored = await _f.ScalarAsync<string>("SELECT HmacSecretEnc FROM intg.IntegrationApplications WHERE Id=@id", new { id = second.Id });
        stored.Should().NotContain(second.HmacSecret);
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='ROTATE_API_KEY' AND EntityId=@id", new { id = second.Id }))
            .Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Update_validates_callback_url_ip_allowlist_and_rate_limit()
    {
        var id = await _f.AppIdAsync("conbase");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var app = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/integration/applications/{id}");

        var bad = await admin.PutAsJsonAsync($"/api/v1/integration/applications/{id}", UpdateBody(app, d =>
        {
            d["callbackUrl"] = "http://conbase.vn/callback";
            d["ipAllowlist"] = "10.0.0.0/99, not-an-ip";
            d["rateLimitPerMinute"] = 0;
            d["syncEvents"] = new[] { "lead.deleted" };
        }));
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (var f in new[] { "callbackUrl", "ipAllowlist", "rateLimitPerMinute", "syncEvents" })
            errors.TryGetProperty(f, out _).Should().BeTrue(f);

        var ok = await admin.PutAsJsonAsync($"/api/v1/integration/applications/{id}", UpdateBody(app, d =>
        {
            d["callbackUrl"] = "https://conbase.vn/api/crm-callback";
            d["ipAllowlist"] = "203.0.113.0/24, 2001:db8::/32";
            d["rateLimitPerMinute"] = 600;
            d["syncEnabled"] = true;
            d["syncEvents"] = new[] { "lead.status_changed", "contract.signed" };
        }));
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = await ok.Content.ReadFromJsonAsync<JsonElement>();
        updated.GetProperty("rateLimitPerMinute").GetInt32().Should().Be(600);
        updated.GetProperty("syncEvents").EnumerateArray().Select(e => e.GetString()).Should().Equal("lead.status_changed", "contract.signed");

        // stale rowVersion → 409
        var stale = await admin.PutAsJsonAsync($"/api/v1/integration/applications/{id}", UpdateBody(app));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Admin_endpoints_require_integration_manage_permission()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync("/api/v1/integration/applications")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var id = await _f.AppIdAsync("xflow");
        (await sales.PostAsync($"/api/v1/integration/applications/{id}/rotate-key", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _f.CreateClient().GetAsync("/api/v1/integration/requests")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Request_logs_and_webhook_events_are_queryable()
    {
        var app = await _f.ProvisionAsync("landcore");
        var client = _f.CreateClient();
        (await client.PostSignedAsync(app, "/api/integration/v1/webhook/events",
            new { eventId = "evt-" + Guid.NewGuid().ToString("N"), eventType = "customer.updated", data = new { email = "nobody@landcore.vn" } }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var list = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/integration/requests?applicationId={app.Id}&status=PROCESSED&page=1&pageSize=10");
        list.GetProperty("total").GetInt32().Should().BeGreaterThan(0);
        var first = list.GetProperty("items")[0];
        first.GetProperty("applicationCode").GetString().Should().Be("landcore");
        var detail = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/integration/requests/{first.GetProperty("id").GetInt64()}");
        detail.GetProperty("payloadJson").GetString().Should().Contain("customer.updated");

        var events = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/integration/webhook-events?applicationId={app.Id}&eventType=customer.updated");
        events.GetProperty("total").GetInt32().Should().Be(1);
        events.GetProperty("items")[0].GetProperty("status").GetString().Should().Be("PROCESSED");
        (await admin.GetAsync("/api/v1/integration/requests/999999999")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
