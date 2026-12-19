using System.Security.Cryptography;
using System.Text;

namespace XFlow.Crm.Api.Security;

/// <summary>Configuration section <c>Auth:RefreshCookie</c>.</summary>
public sealed class RefreshCookieOptions
{
    /// <summary>Secure flag of both cookies. Keep true (browsers accept Secure cookies on http://localhost).</summary>
    public bool Secure { get; set; } = true;
    /// <summary>
    /// Also return the refresh token in the JSON body (deprecated; kept for one release so older clients keep working).
    /// Set to false once every client uses the cookie.
    /// </summary>
    public bool ReturnTokenInBody { get; set; } = true;
}

/// <summary>
/// Refresh token transport for browsers: an HttpOnly, Secure, SameSite=Strict cookie scoped to /api/v1/auth (only the refresh and
/// logout calls ever carry it), plus a double-submit CSRF token: a readable cookie whose value the client must echo in the
/// X-CSRF-Token header when it relies on the refresh cookie. The access token stays in the client's memory.
/// </summary>
public static class RefreshTokenCookies
{
    public const string RefreshCookie = "xflow_rt", CsrfCookie = "xflow_csrf", CsrfHeader = "X-CSRF-Token", CookiePath = "/api/v1/auth";

    /// <summary>Writes the refresh + CSRF cookies; returns the CSRF token (also sent in the body for cross-origin SPAs).</summary>
    public static string Issue(HttpResponse res, string refreshToken, DateTime expiresUtc, RefreshCookieOptions o)
    {
        var csrf = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var expires = new DateTimeOffset(DateTime.SpecifyKind(expiresUtc, DateTimeKind.Utc));
        res.Cookies.Append(RefreshCookie, refreshToken, new CookieOptions
        {
            HttpOnly = true, Secure = o.Secure, SameSite = SameSiteMode.Strict, Path = CookiePath, Expires = expires, IsEssential = true
        });
        res.Cookies.Append(CsrfCookie, csrf, new CookieOptions
        {
            HttpOnly = false, Secure = o.Secure, SameSite = SameSiteMode.Strict, Path = "/", Expires = expires, IsEssential = true
        });
        return csrf;
    }

    public static void Clear(HttpResponse res, RefreshCookieOptions o)
    {
        res.Cookies.Delete(RefreshCookie, new CookieOptions { HttpOnly = true, Secure = o.Secure, SameSite = SameSiteMode.Strict, Path = CookiePath });
        res.Cookies.Delete(CsrfCookie, new CookieOptions { Secure = o.Secure, SameSite = SameSiteMode.Strict, Path = "/" });
    }

    /// <summary>Outcome of resolving the refresh token of a refresh/logout call.</summary>
    public enum Source { None, Body, Cookie, CsrfFailed }

    /// <summary>
    /// Body token first (legacy clients; not an ambient credential, so no CSRF risk), then the cookie — which is only accepted
    /// with a matching X-CSRF-Token header (double submit, constant-time comparison).
    /// </summary>
    public static (Source Source, string? Token) Resolve(HttpRequest req, string? bodyToken)
    {
        if (!string.IsNullOrWhiteSpace(bodyToken)) return (Source.Body, bodyToken);
        var cookie = req.Cookies[RefreshCookie];
        if (string.IsNullOrEmpty(cookie)) return (Source.None, null);
        var header = req.Headers[CsrfHeader].ToString();
        var expected = req.Cookies[CsrfCookie];
        if (string.IsNullOrEmpty(header) || string.IsNullOrEmpty(expected)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes(expected)))
            return (Source.CsrfFailed, null);
        return (Source.Cookie, cookie);
    }
}
