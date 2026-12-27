using System.Net;
using System.Text.Json;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Integration;

public class InboundApiTests : IClassFixture<IntegrationApiFactory>, IAsyncLifetime
{
    private readonly IntegrationApiFactory _f;
    private AppCredentials _app = null!;
    public InboundApiTests(IntegrationApiFactory f) => _f = f;

    public async Task InitializeAsync() => _app ??= await _f.ProvisionAsync("xflow");
    public Task DisposeAsync() => Task.CompletedTask;

    private static string RandomPhone() => "09" + Random.Shared.Next(10_000_000, 99_999_999);

    private static object DemoPayload(string email, string? phone = "") => new
    {
        fullName = "Nguyễn Văn An",
        phone = phone == "" ? RandomPhone() : phone,
        email,
        companyName = "Công ty TNHH Minh Phát",
        taxCode = "0101234567",
        companySize = "51-200",
        employeeCount = 120,
        province = "Hà Nội",
        needs = "Tự động hóa quy trình phê duyệt",
        message = "Xin lịch demo tuần sau",
        landingPage = "https://xflow.vn/dang-ky-demo",
        utm = new { source = "google", medium = "cpc", campaign = "xflow-q4" },
        marketingConsent = true,
        consentText = "Tôi đồng ý nhận thông tin sản phẩm từ xFlow AI",
        externalRef = "web-" + Guid.NewGuid().ToString("N")[..8],
    };

    [Fact]
    public async Task Ping_with_valid_signature_returns_application()
    {
        var res = await _f.CreateClient().SendAsync(_app, HttpMethod.Get, "/api/integration/v1/ping", null);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        (await res.JsonAsync()).GetProperty("application").GetString().Should().Be("xflow");
    }

    [Fact]
    public async Task Valid_signed_demo_request_creates_lead_and_returns_201_without_internal_fields()
    {
        var email = $"an.{Guid.NewGuid():N}@minhphat.vn";
        var res = await _f.CreateClient().PostSignedAsync(_app, "/api/integration/v1/demo-requests", DemoPayload(email));
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var json = await res.JsonAsync();
        json.GetProperty("status").GetString().Should().Be("accepted");
        json.GetProperty("duplicate").GetBoolean().Should().BeFalse();
        var leadCode = json.GetProperty("leadCode").GetString();
        leadCode.Should().StartWith("LD");
        json.TryGetProperty("ownerUserId", out _).Should().BeFalse();
        json.TryGetProperty("score", out _).Should().BeFalse();

        await using var c = await _f.OpenAsync();
        var lead = await c.QuerySingleAsync("SELECT * FROM crm.Leads WHERE Code=@leadCode", new { leadCode });
        ((string)lead.RequestType).Should().Be("DEMO");
        ((string)lead.SourceChannel).Should().Be("WEBSITE");
        ((string)lead.SourceWebsite).Should().Be("xflow");
        ((long)lead.SourceApplicationId).Should().Be(_app.Id);
        ((string)lead.ProductLine).Should().Be("XFLOW");          // defaulted from the application
        ((string)lead.UtmSource).Should().Be("google");
        ((bool)lead.MarketingConsent).Should().BeTrue();

        var log = await c.QuerySingleAsync("SELECT * FROM intg.IntegrationRequests WHERE Id=@id", new { id = json.GetProperty("requestId").GetInt64() });
        ((string)log.Status).Should().Be("PROCESSED");
        ((int)log.HttpStatus).Should().Be(201);
        ((string)log.Endpoint).Should().Be("demo-requests");
        ((string)log.ResultEntityType).Should().Be("LEAD");
        ((string)log.PayloadJson).Should().Contain("consentText");
    }

    [Fact]
    public async Task Flat_utm_fields_and_explicit_product_line_are_accepted()
    {
        var res = await _f.CreateClient().PostSignedAsync(_app, "/api/integration/v1/pricing-requests", new
        {
            fullName = "Trần Thị Bình", phone = "+84 987 654 321", productLine = "hronline", utmSource = "facebook", utmCampaign = "hr-2027"
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var code = (await res.JsonAsync()).GetProperty("leadCode").GetString();
        await using var c = await _f.OpenAsync();
        var lead = await c.QuerySingleAsync("SELECT ProductLine, UtmSource, UtmCampaign, RequestType FROM crm.Leads WHERE Code=@code", new { code });
        ((string)lead.ProductLine).Should().Be("HRONLINE");
        ((string)lead.UtmSource).Should().Be("facebook");
        ((string)lead.RequestType).Should().Be("PRICING");
    }

    [Fact]
    public async Task Tags_from_the_website_are_put_on_the_lead_normalized_and_deduplicated()
    {
        var res = await _f.CreateClient().PostSignedAsync(_app, "/api/integration/v1/leads", new
        {
            fullName = "Lê Văn Cường", email = $"cuong.{Guid.NewGuid():N}@example.vn", tags = new[] { "Web-Doi-Tac", "web-doi-tac", "  dang ky   doi tac " }
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var code = (await res.JsonAsync()).GetProperty("leadCode").GetString();
        var tags = (await (await _f.OpenAsync()).QueryAsync<string>(@"
SELECT t.Tag FROM mkt.EntityTags t JOIN crm.Leads l ON l.Id = t.EntityId AND t.EntityType = 'LEAD' WHERE l.Code = @code ORDER BY t.Tag", new { code })).ToList();
        tags.Should().Equal("dang ky doi tac", "web-doi-tac");
    }

    [Fact]
    public async Task Invalid_or_too_many_tags_are_rejected_with_400()
    {
        var client = _f.CreateClient();
        var bad = await client.PostSignedAsync(_app, "/api/integration/v1/leads", new { email = $"t.{Guid.NewGuid():N}@example.vn", tags = new[] { "ok", "<script>" } });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bad.Content.ReadAsStringAsync()).Should().Contain("tags");

        var many = await client.PostSignedAsync(_app, "/api/integration/v1/leads",
            new { email = $"t.{Guid.NewGuid():N}@example.vn", tags = Enumerable.Range(1, 11).Select(i => $"tag-{i}").ToArray() });
        many.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Same_idempotency_key_and_body_replays_original_response()
    {
        var client = _f.CreateClient();
        var payload = DemoPayload($"replay.{Guid.NewGuid():N}@example.vn");
        var key = "form-" + Guid.NewGuid().ToString("N");
        var first = await client.PostSignedAsync(_app, "/api/integration/v1/leads", payload, key);
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        var firstJson = await first.JsonAsync();

        var second = await client.PostSignedAsync(_app, "/api/integration/v1/leads", payload, key);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondJson = await second.JsonAsync();
        secondJson.GetProperty("idempotentReplay").GetBoolean().Should().BeTrue();
        secondJson.GetProperty("leadCode").GetString().Should().Be(firstJson.GetProperty("leadCode").GetString());
        secondJson.GetProperty("requestId").GetInt64().Should().Be(firstJson.GetProperty("requestId").GetInt64());

        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Leads WHERE Code=@c", new { c = firstJson.GetProperty("leadCode").GetString() })).Should().Be(1);
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationRequests WHERE ClientIdempotencyKey=@key", new { key })).Should().Be(1);
    }

    [Fact]
    public async Task Same_idempotency_key_with_different_body_returns_409()
    {
        var client = _f.CreateClient();
        var key = "form-" + Guid.NewGuid().ToString("N");
        (await client.PostSignedAsync(_app, "/api/integration/v1/contact-requests", DemoPayload($"a.{Guid.NewGuid():N}@example.vn"), key))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var res = await client.PostSignedAsync(_app, "/api/integration/v1/contact-requests", DemoPayload($"b.{Guid.NewGuid():N}@example.vn"), key);
        res.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Duplicate_contact_is_reported_as_duplicate()
    {
        var client = _f.CreateClient();
        var email = $"dup.{Guid.NewGuid():N}@example.vn";
        (await client.PostSignedAsync(_app, "/api/integration/v1/leads", DemoPayload(email, null))).StatusCode.Should().Be(HttpStatusCode.Created);
        var res = await client.PostSignedAsync(_app, "/api/integration/v1/trial-requests", DemoPayload(email, null));
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        (await res.JsonAsync()).GetProperty("duplicate").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Invalid_payload_returns_400_with_field_errors_and_key_stays_reusable()
    {
        var client = _f.CreateClient();
        var key = "form-" + Guid.NewGuid().ToString("N");
        var res = await client.PostSignedAsync(_app, "/api/integration/v1/leads",
            new { fullName = "Không có liên hệ", taxCode = "12", companySize = "huge", email = "not-an-email" }, key);
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await res.JsonAsync()).GetProperty("errors");
        errors.TryGetProperty("email", out _).Should().BeTrue();
        errors.TryGetProperty("taxCode", out _).Should().BeTrue();
        errors.TryGetProperty("companySize", out _).Should().BeTrue();
        (await _f.ScalarAsync<string>("SELECT TOP 1 Status FROM intg.IntegrationRequests WHERE ClientIdempotencyKey=@key ORDER BY Id DESC", new { key }))
            .Should().Be("REJECTED");

        var fixedRes = await client.PostSignedAsync(_app, "/api/integration/v1/leads", new { fullName = "Đã sửa", phone = "0901234567" }, key);
        fixedRes.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Missing_phone_and_email_or_missing_idempotency_key_returns_400()
    {
        var client = _f.CreateClient();
        var res = await client.PostSignedAsync(_app, "/api/integration/v1/leads", new { fullName = "Ẩn danh" });
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await res.JsonAsync()).GetProperty("errors").TryGetProperty("phone", out _).Should().BeTrue();

        var noKey = await client.SendAsync(_app, HttpMethod.Post, "/api/integration/v1/leads", "{\"phone\":\"0901234567\"}");
        noKey.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await noKey.JsonAsync()).GetProperty("errors").TryGetProperty("Idempotency-Key", out _).Should().BeTrue();

        var malformed = await client.SendAsync(_app, HttpMethod.Post, "/api/integration/v1/leads", "{not json", "k-" + Guid.NewGuid().ToString("N"));
        malformed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Invalid_api_key_returns_401()
    {
        var client = _f.CreateClient();
        var wrongKey = _app.ApiKey[..^4] + "abcd";
        var res = await client.SendAsync(_app, HttpMethod.Post, "/api/integration/v1/leads", "{\"phone\":\"0901234567\"}", "k1", apiKeyOverride: wrongKey);
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await client.SendAsync(_app, HttpMethod.Get, "/api/integration/v1/ping", null, apiKeyOverride: "garbage"))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Bad_signature_returns_401_and_is_logged_as_rejected()
    {
        var key = "sig-" + Guid.NewGuid().ToString("N");
        var res = await _f.CreateClient().SendAsync(_app, HttpMethod.Post, "/api/integration/v1/leads", "{\"phone\":\"0901234567\"}", key,
            secretOverride: "not-the-secret");
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await res.JsonAsync()).GetProperty("code").GetString().Should().Be("invalid_signature");
        await using var c = await _f.OpenAsync();
        var row = await c.QuerySingleAsync("SELECT Status, HttpStatus, ErrorMessage FROM intg.IntegrationRequests WHERE ClientIdempotencyKey=@key", new { key });
        ((string)row.Status).Should().Be("REJECTED");
        ((int)row.HttpStatus).Should().Be(401);
    }

    [Fact]
    public async Task Body_tampering_after_signing_is_rejected()
    {
        var ts = SignedRequests.Now();
        var sig = XFlow.Crm.Core.Security.RequestSigning.Sign(_app.HmacSecret, ts, "POST", "/api/integration/v1/leads",
            System.Text.Encoding.UTF8.GetBytes("{\"phone\":\"0901234567\"}"));
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/integration/v1/leads")
        {
            Content = new StringContent("{\"phone\":\"0901234568\"}", System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-Api-Key", _app.ApiKey);
        req.Headers.Add("X-Timestamp", ts);
        req.Headers.Add("X-Signature", sig);
        req.Headers.Add("Idempotency-Key", "tamper-1");
        (await _f.CreateClient().SendAsync(req)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Expired_timestamp_returns_401()
    {
        var old = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds().ToString();
        var res = await _f.CreateClient().SendAsync(_app, HttpMethod.Post, "/api/integration/v1/leads", "{\"phone\":\"0901234567\"}",
            "exp-" + Guid.NewGuid().ToString("N"), timestamp: old);
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await res.JsonAsync()).GetProperty("code").GetString().Should().Be("timestamp_expired");
    }

    [Fact]
    public async Task Secrets_in_payload_are_stripped_from_the_request_log()
    {
        var key = "strip-" + Guid.NewGuid().ToString("N");
        var res = await _f.CreateClient().PostSignedAsync(_app, "/api/integration/v1/leads",
            new { phone = "0907654321", password = "hunter2", extra = new { accessToken = "abc" } }, key);
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var payload = await _f.ScalarAsync<string>("SELECT PayloadJson FROM intg.IntegrationRequests WHERE ClientIdempotencyKey=@key", new { key });
        payload.Should().NotContain("hunter2").And.NotContain("abc").And.Contain("***");
    }
}
