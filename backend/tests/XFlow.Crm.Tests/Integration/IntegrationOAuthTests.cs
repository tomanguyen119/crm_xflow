using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Integration;
using XFlow.Crm.Tests.Sales;

namespace XFlow.Crm.Tests.Integration;

/// <summary>OAuth2 client credentials for the public integration API, and the customer account sync events.</summary>
public class IntegrationOAuthTests : IClassFixture<IntegrationApiFactory>
{
    private readonly IntegrationApiFactory _f;
    private readonly SalesTestKit _kit;
    public IntegrationOAuthTests(IntegrationApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<AppCredentials> RegisterAsync(string[] scopes, bool requireSignature = false)
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var code = "oauth-" + Guid.NewGuid().ToString("N")[..8];
        var body = await SalesTestKit.ReadAsync(await admin.PostAsJsonAsync("/api/v1/integration/applications", new
        {
            code, name = "Đối tác " + code, website = "https://partner.example.vn", productLine = "HRONLINE", scopes, rateLimitPerMinute = 600
        }, Json), HttpStatusCode.Created);
        var creds = body.GetProperty("credentials");
        var app = new AppCredentials(body.GetProperty("application").GetProperty("id").GetInt64(), code, creds.GetProperty("apiKey").GetString()!,
            creds.GetProperty("hmacSecret").GetString()!);
        await _f.ExecAsync("UPDATE intg.IntegrationApplications SET RequireSignature=@requireSignature WHERE Id=@id", new { requireSignature, id = app.Id });
        return app;
    }

    private static string ClientId(AppCredentials app) => RequestSigning.PrefixOf(app.ApiKey)!;

    private static FormUrlEncodedContent Form(params (string, string)[] values) =>
        new(values.Select(v => new KeyValuePair<string, string>(v.Item1, v.Item2)));

    private async Task<(HttpStatusCode Status, JsonElement Body)> TokenAsync(HttpContent content, AuthenticationHeaderValue? basic = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/integration/v1/oauth/token") { Content = content };
        if (basic is not null) req.Headers.Authorization = basic;
        var res = await _f.CreateClient().SendAsync(req);
        res.Headers.CacheControl!.NoStore.Should().BeTrue();
        return (res.StatusCode, await res.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static HttpRequestMessage Bearer(HttpMethod method, string path, string token, string? json = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return req;
    }

    [Fact]
    public async Task Client_credentials_issue_a_scoped_token_usable_instead_of_the_api_key()
    {
        var app = await RegisterAsync(new[] { "lead.write", "customer.read" });
        var (status, body) = await TokenAsync(Form(("grant_type", "client_credentials"), ("client_id", ClientId(app)), ("client_secret", app.ApiKey)));
        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("token_type").GetString().Should().Be("Bearer");
        body.GetProperty("expires_in").GetInt32().Should().Be(15 * 60);
        body.GetProperty("scope").GetString()!.Split(' ').Should().BeEquivalentTo("lead.write", "customer.read");
        var token = body.GetProperty("access_token").GetString()!;

        var client = _f.CreateClient();
        var ping = await client.SendAsync(Bearer(HttpMethod.Get, "/api/integration/v1/ping", token));
        ping.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ping.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("application").GetString().Should().Be(app.Code);
        var leadReq = Bearer(HttpMethod.Post, "/api/integration/v1/leads", token,
            JsonSerializer.Serialize(new { fullName = "Lê Văn OAuth", email = $"oauth-{Guid.NewGuid():N}@abc.vn", phone = "0912345678" }, Json));
        leadReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var lead = await client.SendAsync(leadReq);
        lead.StatusCode.Should().Be(HttpStatusCode.Created, await lead.Content.ReadAsStringAsync());

        // the token is not a staff token
        var staff = _f.CreateClient();
        staff.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await staff.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        // and a staff token is not an integration token
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var staffToken = admin.DefaultRequestHeaders.Authorization!.Parameter!;
        (await client.SendAsync(Bearer(HttpMethod.Get, "/api/integration/v1/ping", staffToken))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationOAuthTokens WHERE ApplicationId=@id", new { id = app.Id })).Should().Be(1);
    }

    [Fact]
    public async Task Requested_scopes_narrow_the_token_and_must_be_granted()
    {
        var app = await RegisterAsync(new[] { "lead.write", "trial.write" });
        var basic = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ClientId(app)}:{app.ApiKey}")));
        var (bad, err) = await TokenAsync(Form(("grant_type", "client_credentials"), ("scope", "lead.write license.activate")), basic);
        bad.Should().Be(HttpStatusCode.BadRequest);
        err.GetProperty("error").GetString().Should().Be("invalid_scope");

        var (ok, body) = await TokenAsync(Form(("grant_type", "client_credentials"), ("scope", "lead.write")), basic);
        ok.Should().Be(HttpStatusCode.OK);
        var token = body.GetProperty("access_token").GetString()!;
        var trial = await _f.CreateClient().SendAsync(Bearer(HttpMethod.Post, "/api/integration/v1/trial-requests", token,
            JsonSerializer.Serialize(new { fullName = "Thử", email = "t@abc.vn" }, Json)));
        trial.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await trial.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("insufficient_scope");
    }

    [Fact]
    public async Task Invalid_requests_follow_rfc6749_errors()
    {
        var app = await RegisterAsync(new[] { "lead.write" });
        (await TokenAsync(Form(("grant_type", "password"), ("client_id", ClientId(app)), ("client_secret", app.ApiKey)))).Body
            .GetProperty("error").GetString().Should().Be("unsupported_grant_type");
        var (status, body) = await TokenAsync(Form(("grant_type", "client_credentials"), ("client_id", ClientId(app)), ("client_secret", app.ApiKey + "x")));
        status.Should().Be(HttpStatusCode.Unauthorized);
        body.GetProperty("error").GetString().Should().Be("invalid_client");
        (await TokenAsync(Form(("grant_type", "client_credentials"), ("client_id", "wrongid1"), ("client_secret", app.ApiKey)))).Status
            .Should().Be(HttpStatusCode.Unauthorized);
        (await TokenAsync(JsonContent.Create(new { grant_type = "client_credentials", client_id = ClientId(app), client_secret = app.ApiKey }))).Status
            .Should().Be(HttpStatusCode.OK, "a JSON body is accepted too");
        (await _f.CreateClient().SendAsync(Bearer(HttpMethod.Get, "/api/integration/v1/ping", "not.a.jwt"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Signature_rule_still_applies_and_revocation_is_immediate()
    {
        var app = await RegisterAsync(new[] { "lead.write" }, requireSignature: true);
        var token = (await TokenAsync(Form(("grant_type", "client_credentials"), ("client_id", ClientId(app)), ("client_secret", app.ApiKey)))).Body
            .GetProperty("access_token").GetString()!;
        var client = _f.CreateClient();
        var unsigned = await client.SendAsync(Bearer(HttpMethod.Get, "/api/integration/v1/ping", token));
        unsigned.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await unsigned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("invalid_timestamp");

        HttpRequestMessage Signed()
        {
            var ts = SignedRequests.Now();
            var req = Bearer(HttpMethod.Get, "/api/integration/v1/ping", token);
            req.Headers.Add("X-Timestamp", ts);
            req.Headers.Add("X-Signature", RequestSigning.Sign(app.HmacSecret, ts, "GET", "/api/integration/v1/ping", Array.Empty<byte>()));
            return req;
        }
        (await client.SendAsync(Signed())).StatusCode.Should().Be(HttpStatusCode.OK);

        // admin screen: OAuth details; non-admins are refused
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var info = await SalesTestKit.GetAsync(admin, $"/api/v1/integration/applications/{app.Id}/oauth");
        info.GetProperty("tokenPath").GetString().Should().Be("/api/integration/v1/oauth/token");
        info.GetProperty("signatureRequired").GetBoolean().Should().BeTrue();
        info.GetProperty("activeTokens").GetInt32().Should().Be(1);
        info.GetProperty("clients").EnumerateArray().Single().GetProperty("clientId").GetString().Should().Be(ClientId(app));
        info.GetProperty("recentTokens").EnumerateArray().Single().GetProperty("lastUsedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync($"/api/v1/integration/applications/{app.Id}/oauth")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.PostAsync($"/api/v1/integration/applications/{app.Id}/oauth/revoke-tokens", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // revoke all tokens → refused at once; the audit trail records it
        (await SalesTestKit.PostAsync(admin, $"/api/v1/integration/applications/{app.Id}/oauth/revoke-tokens", new { reason = "Nghi lộ token" }))
            .GetProperty("revoked").GetInt32().Should().Be(1);
        var revoked = await client.SendAsync(Signed());
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await revoked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("invalid_token");
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='REVOKE_OAUTH_TOKENS' AND EntityId=@id", new { id = app.Id })).Should().Be(1);

        // revoking the API key also kills tokens issued from it
        var token2 = (await TokenAsync(Form(("grant_type", "client_credentials"), ("client_id", ClientId(app)), ("client_secret", app.ApiKey)))).Body
            .GetProperty("access_token").GetString()!;
        token = token2;
        (await client.SendAsync(Signed())).StatusCode.Should().Be(HttpStatusCode.OK);
        var keyId = await _f.ScalarAsync<long>("SELECT TOP 1 Id FROM intg.IntegrationApiKeys WHERE ApplicationId=@id", new { id = app.Id });
        (await admin.PostAsJsonAsync($"/api/v1/integration/applications/{app.Id}/keys/{keyId}/revoke", new { reason = "rotation" })).EnsureSuccessStatusCode();
        (await client.SendAsync(Signed())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await TokenAsync(Form(("grant_type", "client_credentials"), ("client_id", ClientId(app)), ("client_secret", app.ApiKey)))).Status
            .Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Customer_portal_account_events_reach_subscribed_websites_without_personal_data()
    {
        var app = await RegisterAsync(new[] { "lead.write" });
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var sub = await SalesTestKit.PostAsync(admin, $"/api/v1/integration/applications/{app.Id}/subscriptions",
            new { name = "Tài khoản", url = "https://partner.example.vn/hooks/accounts", eventTypes = new[] { "customer.account_provisioned", "customer.account_status_changed" } });
        var subId = sub.GetProperty("subscription").GetProperty("id").GetInt64();

        // the customer registered through this website
        var leadRes = await _f.CreateClient().PostSignedAsync(app, "/api/integration/v1/leads",
            new { fullName = "Phạm Thị Cổng", email = $"portal-{Guid.NewGuid():N}@abc.vn", phone = "0909123456", externalRef = "web-acc-77" });
        leadRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var customerId = await _kit.InsertCustomerAsync("Công ty Cổng " + Guid.NewGuid().ToString("N")[..6]);
        await _f.ExecAsync("UPDATE crm.Leads SET CustomerId=@customerId WHERE SourceApplicationId=@app", new { customerId, app = app.Id });

        var email = $"khach-{Guid.NewGuid():N}@abc.vn";
        var user = await SalesTestKit.PostAsync(admin, "/api/v1/users", new
        {
            email, fullName = "Khách Cổng", password = "P@ssw0rd!2026", userType = "CUSTOMER", customerId, roleCodes = new[] { "CUSTOMER_ADMIN" }
        }, HttpStatusCode.Created);
        var userId = user.GetProperty("id").GetInt64();
        (await admin.PutAsJsonAsync($"/api/v1/users/{userId}/active", new { isActive = false })).EnsureSuccessStatusCode();

        await RunSyncHandlerAsync(userId);
        var logs = (await QueryLogsAsync(subId, userId)).ToList();
        logs.Select(l => l.Status).Should().Equal("PENDING", "PENDING");
        var provisioned = JsonDocument.Parse(logs[0].PayloadJson).RootElement;
        provisioned.GetProperty("event").GetString().Should().Be("customer.account_provisioned");
        provisioned.GetProperty("status").GetString().Should().Be("account_provisioned");
        provisioned.GetProperty("externalRef").GetString().Should().Be("web-acc-77");
        provisioned.GetProperty("data").GetProperty("accountRef").GetString().Should().Be($"PA-{userId}");
        var disabled = JsonDocument.Parse(logs[1].PayloadJson).RootElement;
        disabled.GetProperty("status").GetString().Should().Be("account_disabled");
        foreach (var l in logs) l.PayloadJson.Should().NotContain(email).And.NotContain("Khách Cổng").And.NotContain("password");

        // staff accounts never produce account events
        await SalesTestKit.PostAsync(admin, "/api/v1/users", new
        {
            email = $"nv-{Guid.NewGuid():N}@xflow.vn", fullName = "Nhân viên", password = "P@ssw0rd!2026", userType = "STAFF", roleCodes = new[] { "SALES_STAFF" }
        }, HttpStatusCode.Created);
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType LIKE 'customer.account%' AND EntityId <> @userId", new { userId }))
            .Should().Be(0);
    }

    private sealed record LogRow(string Status, string PayloadJson);

    private async Task<IEnumerable<LogRow>> QueryLogsAsync(long subId, long userId)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryAsync<LogRow>("SELECT Status, PayloadJson FROM intg.IntegrationSyncLogs WHERE SubscriptionId=@subId AND EntityId=@userId ORDER BY Id",
            new { subId, userId });
    }

    private async Task RunSyncHandlerAsync(long userId)
    {
        await using var c = await _f.OpenAsync();
        var rows = (await c.QueryAsync(@"SELECT Id, EventType, EntityType, EntityId, PayloadJson, ActorUserId, OriginApplicationId, OccurredAt
FROM wf.DomainEvents WHERE EventType LIKE 'customer.account%' AND EntityId = @userId ORDER BY Id", new { userId })).ToList();
        rows.Should().HaveCount(2);
        using var scope = _f.Services.CreateScope();
        var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().Single(h => h.Name == IntegrationSyncHandler.HandlerName);
        foreach (var r in rows)
            await handler.HandleAsync(new DomainEventEnvelope((long)r.Id, (string)r.EventType, (string)r.EntityType, (long)r.EntityId, (string?)r.PayloadJson,
                (long?)r.ActorUserId, (long?)r.OriginApplicationId, null, 0, (DateTime)r.OccurredAt), CancellationToken.None);
    }
}
