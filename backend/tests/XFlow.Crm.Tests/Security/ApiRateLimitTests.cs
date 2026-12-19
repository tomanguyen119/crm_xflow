using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Security;

/// <summary>Global API rate limiting (RateLimiting:Api) with deliberately small limits.</summary>
public class ApiRateLimitTests : IClassFixture<ApiRateLimitTests.Factory>
{
    public sealed class Factory : CrmApiFactory
    {
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
        {
            ["RateLimiting:Api:Enabled"] = "true",
            ["RateLimiting:Api:Authenticated:PermitLimit"] = "8",
            ["RateLimiting:Api:Authenticated:WindowSeconds"] = "300",
            ["RateLimiting:Api:Anonymous:PermitLimit"] = "1000",
            ["RateLimiting:Api:AiChat:PermitLimit"] = "1",
            ["RateLimiting:Api:AiChat:WindowSeconds"] = "300",
            ["RateLimiting:Api:Export:PermitLimit"] = "2",
            ["RateLimiting:Api:Export:WindowSeconds"] = "300",
            ["RateLimiting:Api:Upload:PermitLimit"] = "1",
            ["RateLimiting:Api:Upload:WindowSeconds"] = "300",
            ["RateLimiting:Api:PublicTracking:PermitLimit"] = "3",
            ["RateLimiting:Api:PublicTracking:WindowSeconds"] = "300",
            ["RateLimiting:Login:PermitLimit"] = "10000",
        };
    }

    private readonly Factory _f;
    public ApiRateLimitTests(Factory f) => _f = f;

    private static async Task ShouldBeRateLimitedAsync(HttpResponseMessage res, string category)
    {
        res.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        res.Headers.RetryAfter.Should().NotBeNull();
        int.Parse(res.Headers.GetValues("Retry-After").Single()).Should().BeGreaterThan(0);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().Should().Be("rate_limited");
        body.GetProperty("category").GetString().Should().Be(category);
        body.GetProperty("retryAfterSeconds").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Authenticated_calls_are_limited_per_user()
    {
        var (_, a) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, b) = await _f.LoginAsAsync("SALES_STAFF");
        for (var i = 0; i < 8; i++) (await a.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldBeRateLimitedAsync(await a.GetAsync("/api/v1/auth/me"), ApiRateLimiting.Authenticated);
        // another user has its own window; health and the integration API are not covered by the global limiter
        (await b.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await a.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await a.GetAsync("/api/integration/v1/ping")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Exports_have_a_stricter_limit()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        for (var i = 0; i < 2; i++)
            (await admin.GetAsync("/api/v1/reports/analytics/sales?format=xlsx")).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        await ShouldBeRateLimitedAsync(await admin.GetAsync("/api/v1/reports/analytics/sales?format=pdf"), ApiRateLimiting.Export);
        // non-export reads still pass
        (await admin.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Ai_chat_and_uploads_have_stricter_limits()
    {
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        (await staff.PostAsJsonAsync("/api/v1/ai/conversations/999999/messages", new { content = "xin chào" })).StatusCode
            .Should().NotBe(HttpStatusCode.TooManyRequests);
        await ShouldBeRateLimitedAsync(await staff.PostAsJsonAsync("/api/v1/ai/conversations/999999/messages/stream", new { content = "xin chào" }),
            ApiRateLimiting.AiChat);

        MultipartFormDataContent Upload()
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent("hello"u8.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            form.Add(file, "file", "a.txt");
            return form;
        }
        (await staff.PostAsync("/api/v1/files?entityType=LEAD&entityId=999999", Upload())).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        await ShouldBeRateLimitedAsync(await staff.PostAsync("/api/v1/files?entityType=LEAD&entityId=999999", Upload()), ApiRateLimiting.Upload);
    }

    [Fact]
    public async Task Public_tracking_endpoints_are_limited_per_ip()
    {
        var anon = _f.CreateClient();
        for (var i = 0; i < 3; i++)
            (await anon.GetAsync($"/api/public/unsubscribe?token=bad-{i}")).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        await ShouldBeRateLimitedAsync(await anon.GetAsync("/api/public/unsubscribe?token=bad-x"), ApiRateLimiting.Public);
    }

    [Fact]
    public void Categories_are_derived_from_method_path_query_and_content_type()
    {
        static string? Category(string method, string url, string? contentType = null)
        {
            var ctx = new DefaultHttpContext();
            var uri = new Uri("http://localhost" + url);
            ctx.Request.Method = method;
            ctx.Request.Path = uri.AbsolutePath;
            ctx.Request.QueryString = new QueryString(uri.Query);
            if (contentType is not null) ctx.Request.ContentType = contentType;
            return ApiRateLimiting.StrictCategory(ctx.Request);
        }
        Category("POST", "/api/v1/ai/conversations/12/messages").Should().Be(ApiRateLimiting.AiChat);
        Category("POST", "/api/v1/ai/conversations/12/messages/stream").Should().Be(ApiRateLimiting.AiChat);
        Category("GET", "/api/v1/ai/conversations/12/messages").Should().BeNull();
        Category("GET", "/api/v1/reports/x?format=XLSX").Should().Be(ApiRateLimiting.Export);
        Category("GET", "/api/v1/leads/export").Should().Be(ApiRateLimiting.Export);
        Category("GET", "/api/v1/leads?format=json").Should().BeNull();
        Category("POST", "/api/v1/files", "multipart/form-data; boundary=x").Should().Be(ApiRateLimiting.Upload);
        Category("POST", "/api/v1/leads", "application/json").Should().BeNull();
        Category("GET", "/api/public/m/o/abc").Should().Be(ApiRateLimiting.Public);
        Category("POST", "/api/integration/v1/leads").Should().BeNull();
    }
}
