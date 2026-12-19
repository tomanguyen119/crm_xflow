using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Modules;

namespace XFlow.Crm.Api.Controllers.Identity;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly AuthService _auth;
    private readonly IJwtTokenService _tokens;
    private readonly ICurrentUser _user;
    private readonly RefreshCookieOptions _cookie;
    private readonly IdentitySecurityOptions _identity;
    private readonly ILogger<AuthController> _log;

    public AuthController(AuthService auth, IJwtTokenService tokens, ICurrentUser user, RefreshCookieOptions cookie, IdentitySecurityOptions identity,
        ILogger<AuthController> log)
    {
        _auth = auth; _tokens = tokens; _user = user; _cookie = cookie; _identity = identity; _log = log;
    }

    private string? UserAgent => Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null;
    private long Me => _user.UserId ?? throw new UnauthorizedAccessException();

    private ObjectResult Unauthorized401(string code, string title)
    {
        var problem = new ProblemDetails { Status = 401, Title = title, Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = HttpContext.TraceIdentifier;
        return new ObjectResult(problem) { StatusCode = 401, ContentTypes = { "application/problem+json" } };
    }

    private async Task<LoginResponse> BuildAsync(long userId, string refreshToken, Guid? sessionId, CancellationToken ct)
    {
        var token = await _tokens.IssueAsync(userId, sessionId, ct);
        var user = await _auth.GetUserAsync(userId, ct);
        var csrf = RefreshTokenCookies.Issue(Response, refreshToken, DateTime.UtcNow.AddDays(_identity.RefreshTokenDays), _cookie);
        return new LoginResponse(token.Token, token.ExpiresAt, _cookie.ReturnTokenInBody ? refreshToken : null, user, csrf);
    }

    private ObjectResult CsrfFailed()
    {
        _log.LogWarning("Refresh-cookie request {Path} rejected: missing or invalid {Header} header", Request.Path.Value, RefreshTokenCookies.CsrfHeader);
        var problem = new ProblemDetails { Status = 403, Title = "Thiếu hoặc sai mã CSRF / Missing or invalid CSRF token.", Instance = Request.Path };
        problem.Extensions["code"] = "csrf_failed";
        problem.Extensions["traceId"] = HttpContext.TraceIdentifier;
        return new ObjectResult(problem) { StatusCode = 403, ContentTypes = { "application/problem+json" } };
    }

    /// <summary>Email + password (+ TOTP code when 2FA is enabled). Failures always return the same generic 401.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(IdentityModule.LoginRateLimitPolicy)]
    public async Task<IActionResult> Login([FromBody] LoginRequest req, CancellationToken ct)
    {
        var result = await _auth.LoginAsync(req, UserAgent, ct);
        return result.Outcome switch
        {
            LoginOutcome.RequiresTwoFactor => Ok(new TwoFactorRequiredResponse()),
            LoginOutcome.Success => Ok(await BuildAsync(result.UserId, result.RefreshToken!, result.SessionId, ct)),
            _ => Unauthorized401("invalid_credentials", "Email hoặc mật khẩu không đúng / Invalid e-mail or password.")
        };
    }

    /// <summary>
    /// Rotates the refresh token. Browsers send no body: the HttpOnly xflow_rt cookie is used and the X-CSRF-Token header must match
    /// the xflow_csrf cookie. A refresh token in the body is still accepted (deprecated, one release).
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> Refresh([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshRequest? req, CancellationToken ct)
    {
        var (source, refreshToken) = RefreshTokenCookies.Resolve(Request, req?.RefreshToken);
        if (source == RefreshTokenCookies.Source.CsrfFailed) return CsrfFailed();
        try
        {
            var r = await _auth.RefreshAsync(refreshToken, UserAgent, ct);
            return Ok(await BuildAsync(r.UserId, r.RefreshToken, r.SessionId, ct));
        }
        catch (UnauthorizedAccessException)
        {
            if (source == RefreshTokenCookies.Source.Cookie) RefreshTokenCookies.Clear(Response, _cookie);
            return Unauthorized401("invalid_refresh_token", "Phiên đăng nhập đã hết hạn / Session expired, please sign in again.");
        }
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshRequest? req, CancellationToken ct)
    {
        var (source, refreshToken) = RefreshTokenCookies.Resolve(Request, req?.RefreshToken);
        if (source == RefreshTokenCookies.Source.CsrfFailed) return CsrfFailed();
        await _auth.LogoutAsync(refreshToken, ct);
        RefreshTokenCookies.Clear(Response, _cookie);
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    public Task<AuthUserDto> GetMe(CancellationToken ct) => _auth.GetUserAsync(Me, ct);

    /// <summary>Changes the password, revokes all sessions and returns a fresh token pair for the current client.</summary>
    [HttpPost("change-password")]
    [Authorize]
    [EnableRateLimiting(IdentityModule.LoginRateLimitPolicy)]
    public async Task<LoginResponse> ChangePassword([FromBody] ChangePasswordRequest req, CancellationToken ct)
    {
        var r = await _auth.ChangePasswordAsync(Me, req, UserAgent, ct);
        return await BuildAsync(r.UserId, r.RefreshToken, r.SessionId, ct);
    }

    [HttpPut("me/language")]
    [Authorize]
    public async Task<IActionResult> SetLanguage([FromBody] LanguageRequest req, CancellationToken ct)
    {
        await _auth.SetLanguageAsync(Me, req.Language, ct);
        return NoContent();
    }

    [HttpPost("2fa/setup")]
    [Authorize]
    public Task<TwoFactorSetupResponse> SetupTwoFactor(CancellationToken ct) => _auth.SetupTwoFactorAsync(Me, ct);

    [HttpPost("2fa/enable")]
    [Authorize]
    [EnableRateLimiting(IdentityModule.LoginRateLimitPolicy)]
    public async Task<IActionResult> EnableTwoFactor([FromBody] TwoFactorCodeRequest req, CancellationToken ct)
    {
        await _auth.EnableTwoFactorAsync(Me, req.Code, ct);
        return NoContent();
    }

    [HttpPost("2fa/disable")]
    [Authorize]
    [EnableRateLimiting(IdentityModule.LoginRateLimitPolicy)]
    public async Task<IActionResult> DisableTwoFactor([FromBody] TwoFactorCodeRequest req, CancellationToken ct)
    {
        await _auth.DisableTwoFactorAsync(Me, req.Code, ct);
        return NoContent();
    }
}
