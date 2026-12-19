using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Net.Http.Headers;
using XFlow.Crm.Tests.Identity;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Security;

/// <summary>Refresh token in an HttpOnly / Secure / SameSite=Strict cookie scoped to /api/v1/auth, with double-submit CSRF.</summary>
public class RefreshCookieTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public RefreshCookieTests(IdentityApiFactory f) => _f = f;

    private HttpClient Client() => _f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private sealed record Session(string Refresh, string Csrf, JsonElement Body, IList<SetCookieHeaderValue> Cookies);

    private static Session Read(HttpResponseMessage res, JsonElement body)
    {
        var cookies = SetCookieHeaderValue.ParseList(res.Headers.GetValues(HeaderNames.SetCookie).ToList());
        var rt = cookies.Single(c => c.Name == "xflow_rt");
        var csrf = cookies.Single(c => c.Name == "xflow_csrf");
        return new Session(rt.Value.ToString(), csrf.Value.ToString(), body, cookies);
    }

    private async Task<Session> LoginAsync()
    {
        var email = $"cookie-{Guid.NewGuid():N}@test.local";
        await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var res = await Client().PostAsJsonAsync("/api/v1/auth/login", new { email, password = IdentityTestSupport.Password });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return Read(res, await res.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static HttpRequestMessage CookieRequest(string path, Session s, string? csrfHeader)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { }) };
        req.Headers.Add("Cookie", $"xflow_rt={s.Refresh}; xflow_csrf={s.Csrf}");
        if (csrfHeader is not null) req.Headers.Add("X-CSRF-Token", csrfHeader);
        return req;
    }

    [Fact]
    public async Task Login_sets_hardened_cookies_and_returns_the_csrf_token()
    {
        var s = await LoginAsync();
        var rt = s.Cookies.Single(c => c.Name == "xflow_rt");
        rt.HttpOnly.Should().BeTrue();
        rt.Secure.Should().BeTrue();
        rt.SameSite.Should().Be(Microsoft.Net.Http.Headers.SameSiteMode.Strict);
        rt.Path.ToString().Should().Be("/api/v1/auth");
        rt.Expires.Should().BeAfter(DateTimeOffset.UtcNow.AddDays(1));
        var csrf = s.Cookies.Single(c => c.Name == "xflow_csrf");
        csrf.HttpOnly.Should().BeFalse("the SPA echoes it in X-CSRF-Token");
        csrf.SameSite.Should().Be(Microsoft.Net.Http.Headers.SameSiteMode.Strict);
        s.Body.GetProperty("csrfToken").GetString().Should().Be(s.Csrf);
        s.Body.GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();
        // deprecated body copy still returned for one release
        s.Body.GetProperty("refreshToken").GetString().Should().Be(s.Refresh);
    }

    [Fact]
    public async Task Cookie_refresh_requires_a_matching_csrf_header_and_rotates()
    {
        var s = await LoginAsync();
        var client = Client();

        var noHeader = await client.SendAsync(CookieRequest("/api/v1/auth/refresh", s, null));
        noHeader.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await noHeader.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("csrf_failed");
        (await client.SendAsync(CookieRequest("/api/v1/auth/refresh", s, "forged-value"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var ok = await client.SendAsync(CookieRequest("/api/v1/auth/refresh", s, s.Csrf));
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        var next = Read(ok, await ok.Content.ReadFromJsonAsync<JsonElement>());
        next.Refresh.Should().NotBe(s.Refresh);
        next.Body.GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();

        // the rotated-away cookie is a reuse: refused (and the family revoked)
        (await client.SendAsync(CookieRequest("/api/v1/auth/refresh", s, s.Csrf))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(CookieRequest("/api/v1/auth/refresh", next, next.Csrf))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cookie_logout_revokes_and_clears_the_cookies()
    {
        var s = await LoginAsync();
        var client = Client();
        (await client.SendAsync(CookieRequest("/api/v1/auth/logout", s, null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var res = await client.SendAsync(CookieRequest("/api/v1/auth/logout", s, s.Csrf));
        res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var cleared = SetCookieHeaderValue.ParseList(res.Headers.GetValues(HeaderNames.SetCookie).ToList());
        cleared.Single(c => c.Name == "xflow_rt").Expires.Should().BeBefore(DateTimeOffset.UtcNow);
        (await client.SendAsync(CookieRequest("/api/v1/auth/refresh", s, s.Csrf))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Body_token_still_works_without_csrf_for_one_release()
    {
        var s = await LoginAsync();
        var res = await Client().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = s.Refresh });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        // no token at all → 401
        (await Client().PostAsJsonAsync("/api/v1/auth/refresh", new { })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
