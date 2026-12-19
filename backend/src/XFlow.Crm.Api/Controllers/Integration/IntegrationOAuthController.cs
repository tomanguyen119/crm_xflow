using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Modules;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Api.Controllers.Integration;

/// <summary>
/// OAuth2 client-credentials token endpoint of the public integration API (RFC 6749 §4.4). client_id = API key prefix,
/// client_secret = the full API key; sent in the form body or as HTTP Basic credentials. Errors follow RFC 6749 §5.2.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/integration/v1/oauth")]
[Tags(IntegrationOpenApi.PublicTag)]
public sealed class IntegrationOAuthController : ControllerBase
{
    private const int MaxBodyBytes = 8 * 1024;
    private readonly IntegrationOAuthService _oauth;
    private readonly IntegrationAuthenticator _auth;
    public IntegrationOAuthController(IntegrationOAuthService oauth, IntegrationAuthenticator auth) { _oauth = oauth; _auth = auth; }

    /// <summary>Issues a short-lived bearer token. Body: grant_type=client_credentials&amp;client_id=…&amp;client_secret=…[&amp;scope=a b].</summary>
    [HttpPost("token")]
    [Consumes("application/x-www-form-urlencoded", "application/json")]
    [Produces("application/json")]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Token(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        if (!_auth.HttpsSatisfied(HttpContext)) return Error(400, "invalid_request", "HTTPS is required.");

        string? grantType = null, clientId = null, clientSecret = null, scope = null;
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(ct);
            grantType = form["grant_type"]; clientId = form["client_id"]; clientSecret = form["client_secret"]; scope = form["scope"];
        }
        else
        {
            try
            {
                using var doc = await JsonDocument.ParseAsync(Request.Body, cancellationToken: ct);
                string? Get(string n) => doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(n, out var v)
                    && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                grantType = Get("grant_type"); clientId = Get("client_id"); clientSecret = Get("client_secret"); scope = Get("scope");
            }
            catch (JsonException) { return Error(400, "invalid_request", "The body must be form-encoded or a JSON object."); }
        }

        // HTTP Basic client authentication (RFC 6749 §2.3.1)
        var authz = Request.Headers.Authorization.ToString();
        if (authz.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var raw = Encoding.UTF8.GetString(Convert.FromBase64String(authz[6..].Trim()));
                var i = raw.IndexOf(':');
                if (i > 0) { clientId = Uri.UnescapeDataString(raw[..i]); clientSecret = Uri.UnescapeDataString(raw[(i + 1)..]); }
            }
            catch (FormatException) { return Error(400, "invalid_request", "Malformed Basic authorization header."); }
        }

        try
        {
            return Ok(await _oauth.IssueAsync(grantType, clientId, clientSecret, scope, _auth.ResolveClientIp(HttpContext), ct));
        }
        catch (OAuthException ex)
        {
            if (ex.RetryAfter is { } retry) Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds)).ToString();
            if (ex.Status == 401) Response.Headers.WWWAuthenticate = "Basic realm=\"xflow-integration\"";
            return Error(ex.Status, ex.Error, ex.Message);
        }
    }

    private ObjectResult Error(int status, string error, string description) =>
        new(new { error, error_description = description, traceId = HttpContext.TraceIdentifier }) { StatusCode = status };
}

/// <summary>Admin view of OAuth2 client credentials of an integration application, and token revocation.</summary>
[ApiController]
[Route("api/v1/integration/applications/{id:long}/oauth")]
[HasPermission(Permissions.IntegrationManage)]
[Tags(IntegrationOpenApi.AdminTag)]
public sealed class IntegrationOAuthAdminController : ControllerBase
{
    private readonly IntegrationOAuthService _oauth;
    public IntegrationOAuthAdminController(IntegrationOAuthService oauth) => _oauth = oauth;

    [HttpGet]
    public Task<IntegrationOAuthInfo> Get(long id, CancellationToken ct) => _oauth.GetInfoAsync(id, ct);

    public sealed record RevokeTokensRequest(string? Reason);

    /// <summary>Revokes every unexpired access token of the application.</summary>
    [HttpPost("revoke-tokens")]
    public async Task<IActionResult> Revoke(long id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RevokeTokensRequest? body,
        CancellationToken ct) => Ok(new { revoked = await _oauth.RevokeTokensAsync(id, body?.Reason, ct) });
}
