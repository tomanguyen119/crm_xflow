using System.Net;
using FluentAssertions;

namespace XFlow.Crm.Tests.Integration;

public class IntegrationSecurityTests : IClassFixture<IntegrationApiFactory>
{
    private readonly IntegrationApiFactory _f;
    public IntegrationSecurityTests(IntegrationApiFactory f) => _f = f;

    private static Dictionary<string, string> From(string ip) => new() { ["X-Forwarded-For"] = $"198.51.100.99, {ip}" };

    [Fact]
    public async Task Ip_allowlist_accepts_listed_ips_and_cidrs_and_rejects_others_with_403()
    {
        var app = await _f.ProvisionAsync("hronline");
        await _f.ExecAsync("UPDATE intg.IntegrationApplications SET IpAllowlist = '203.0.113.7, 10.20.0.0/16' WHERE Id=@id", new { id = app.Id });
        var client = _f.CreateClient();

        (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null, headers: From("203.0.113.7")))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null, headers: From("10.20.5.9")))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var key = "ip-" + Guid.NewGuid().ToString("N");
        var denied = await client.PostSignedAsync(app, "/api/integration/v1/leads", new { phone = "0901234567" }, key, From("203.0.113.8"));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await denied.JsonAsync()).GetProperty("code").GetString().Should().Be("ip_not_allowed");
        (await _f.ScalarAsync<string>("SELECT IpAddress FROM intg.IntegrationRequests WHERE ClientIdempotencyKey=@key", new { key }))
            .Should().Be("203.0.113.8");

        // The left-most (client-controlled) X-Forwarded-For entry must not be trusted
        (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null,
            headers: new Dictionary<string, string> { ["X-Forwarded-For"] = "203.0.113.7, 192.0.2.1" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Exceeding_rate_limit_returns_429_with_retry_after()
    {
        var app = await _f.ProvisionAsync("landcore");
        await _f.ExecAsync("UPDATE intg.IntegrationApplications SET RateLimitPerMinute = 3 WHERE Id=@id", new { id = app.Id });
        var client = _f.CreateClient();
        for (var i = 0; i < 3; i++)
            (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var limited = await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.Should().NotBeNull();
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationRequests WHERE ApplicationId=@id AND HttpStatus=429", new { id = app.Id }))
            .Should().Be(1);
    }

    [Fact]
    public async Task Inactive_application_is_rejected()
    {
        var app = await _f.ProvisionAsync("conbase");
        await _f.ExecAsync("UPDATE intg.IntegrationApplications SET IsActive = 0 WHERE Id=@id", new { id = app.Id });
        var res = await _f.CreateClient().SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null);
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await res.JsonAsync()).GetProperty("code").GetString().Should().Be("application_inactive");
        await _f.ExecAsync("UPDATE intg.IntegrationApplications SET IsActive = 1 WHERE Id=@id", new { id = app.Id });
    }

    [Fact]
    public async Task Unprovisioned_application_without_key_cannot_call()
    {
        var res = await _f.CreateClient().GetAsync("/api/integration/v1/ping");
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
