using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Configuration section <c>Integration:OAuth</c>.</summary>
public sealed class IntegrationOAuthOptions
{
    /// <summary>Lifetime of client-credentials access tokens (minutes, 1..60).</summary>
    public int TokenMinutes { get; set; } = 15;
    /// <summary>Failed token requests allowed per client IP and minute before 429.</summary>
    public int FailedAttemptsPerMinute { get; set; } = 20;
}

/// <summary>Successful token response (RFC 6749 §5.1).</summary>
public sealed record OAuthTokenResponse(string access_token, string token_type, int expires_in, string scope);

/// <summary>Error of the token endpoint (RFC 6749 §5.2): invalid_request, invalid_client, unsupported_grant_type, invalid_scope.</summary>
public sealed class OAuthException : Exception
{
    public OAuthException(int status, string error, string description, TimeSpan? retryAfter = null) : base(description)
    {
        Status = status; Error = error; RetryAfter = retryAfter;
    }
    public int Status { get; }
    public string Error { get; }
    public TimeSpan? RetryAfter { get; }
}

/// <summary>Claims of a validated integration access token.</summary>
public sealed record IntegrationTokenPrincipal(Guid TokenId, long ApplicationId, long ApiKeyId, IReadOnlyList<string> Scopes);

public sealed class OAuthTokenInfoDto
{
    public Guid TokenId { get; set; }
    public string KeyPrefix { get; set; } = "";
    public string ScopesCsv { get; set; } = "";
    public DateTime IssuedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string? ClientIp { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }
}

/// <summary>What the admin screen shows about OAuth2 client credentials for an application.</summary>
public sealed record IntegrationOAuthInfo(string TokenPath, string GrantType, int TokenMinutes, bool SignatureRequired,
    IReadOnlyList<string> Scopes, IReadOnlyList<OAuthClientDto> Clients, int ActiveTokens, IReadOnlyList<OAuthTokenInfoDto> RecentTokens);

public sealed record OAuthClientDto(long KeyId, string ClientId, string Status, DateTime? ExpiresAt);

/// <summary>
/// OAuth2 client credentials (RFC 6749 §4.4) as an alternative to sending the API key on every call: client_id = the key prefix,
/// client_secret = the full API key. Tokens are short-lived JWTs (HS256 with a key derived from Jwt:SigningKey, audience
/// "xflow-integration" so they can never be used as staff tokens), bound to the application, the API key they were issued from and
/// the granted scopes. Each token is recorded in intg.IntegrationOAuthTokens; a revoked key or token stops working at once.
/// </summary>
public sealed class IntegrationOAuthService
{
    public const string Audience = "xflow-integration", Issuer = "xflow-crm-integration", TokenPath = "/api/integration/v1/oauth/token";
    public const string ClaimApp = "app_id", ClaimKey = "key_id", ClaimScope = "scope";

    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly IntegrationOAuthOptions _opt;
    private readonly IRateLimitCounterStore _counters;
    private readonly IntegrationRateLimiter _limiter;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<IntegrationOAuthService> _log;
    private readonly SymmetricSecurityKey _key;

    public IntegrationOAuthService(IDbConnectionFactory db, IClock clock, IntegrationOAuthOptions opt, IRateLimitCounterStore counters,
        IntegrationRateLimiter limiter, IAuditWriter audit, ICurrentUser user, IConfiguration cfg, ILogger<IntegrationOAuthService> log)
    {
        _db = db; _clock = clock; _opt = opt; _counters = counters; _limiter = limiter; _audit = audit; _user = user; _log = log;
        _key = DeriveKey(cfg["Jwt:SigningKey"] ?? "");
    }

    /// <summary>Separate signing key: HMAC-SHA256(Jwt:SigningKey, "xflow-integration-oauth").</summary>
    private static SymmetricSecurityKey DeriveKey(string signingKey) =>
        new(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes("xflow-integration-oauth")));

    private int Minutes => Math.Clamp(_opt.TokenMinutes, 1, 60);

    private async Task FailAsync(IPAddress? ip, int status, string error, string description, CancellationToken ct)
    {
        _log.LogWarning("OAuth token request from {Ip} rejected: {Error} ({Description})", ip, error, description);
        var d = await _counters.TryAcquireAsync($"intg:oauth:fail:{ip}", 1, Math.Max(1, _opt.FailedAttemptsPerMinute), TimeSpan.FromMinutes(1), ct);
        if (!d.Acquired) throw new OAuthException(429, "slow_down", "Too many failed token requests; retry later.", d.RetryAfter);
        throw new OAuthException(status, error, description);
    }

    /// <summary>Issues a token for grant_type=client_credentials. Throws <see cref="OAuthException"/> on any failure.</summary>
    public async Task<OAuthTokenResponse> IssueAsync(string? grantType, string? clientId, string? clientSecret, string? scope, IPAddress? ip,
        CancellationToken ct = default)
    {
        // block clients that keep failing before doing any work
        // (0 permits against limit-1: "acquired" only while fewer than the allowed failures were recorded in this window)
        var blocked = await _counters.TryAcquireAsync($"intg:oauth:fail:{ip}", 0, Math.Max(0, _opt.FailedAttemptsPerMinute - 1), TimeSpan.FromMinutes(1), ct);
        if (!blocked.Acquired) throw new OAuthException(429, "slow_down", "Too many failed token requests; retry later.", blocked.RetryAfter);

        if (string.IsNullOrWhiteSpace(grantType)) await FailAsync(ip, 400, "invalid_request", "grant_type is required.", ct);
        if (grantType != "client_credentials") await FailAsync(ip, 400, "unsupported_grant_type", "Only grant_type=client_credentials is supported.", ct);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            await FailAsync(ip, 401, "invalid_client", "client_id and client_secret are required.", ct);
        var prefix = RequestSigning.PrefixOf(clientSecret);
        if (prefix is null || !string.Equals(prefix, clientId!.Trim(), StringComparison.Ordinal))
            await FailAsync(ip, 401, "invalid_client", "Invalid client credentials.", ct);

        IntegrationApiKeyRow? key;
        IntegrationApplication? app = null;
        await using (var conn = await _db.OpenAsync(ct))
        {
            key = await conn.QuerySingleOrDefaultAsync<IntegrationApiKeyRow>(new CommandDefinition(
                "SELECT Id, ApplicationId, KeyHash, HmacSecretEnc, Status, ExpiresAt, LastUsedAt FROM intg.IntegrationApiKeys WHERE KeyPrefix = @prefix",
                new { prefix }, cancellationToken: ct));
            if (key is not null)
                app = await conn.QuerySingleOrDefaultAsync<IntegrationApplication>(new CommandDefinition(
                    "SELECT * FROM intg.IntegrationApplications WHERE Id = @id", new { id = key.ApplicationId }, cancellationToken: ct));
        }
        var now = _clock.UtcNow;
        if (key is null || app is null || !RequestSigning.FixedTimeEquals(key.KeyHash.Trim(), RequestSigning.Sha256Hex(clientSecret!))
            || key.Status != IntegrationApiKeyStatuses.Active || (key.ExpiresAt is { } exp && exp <= now) || !app.IsActive)
            await FailAsync(ip, 401, "invalid_client", "Invalid client credentials.", ct);
        if (!IpAllowlist.Parse(app!.IpAllowlist).IsAllowed(ip))
            await FailAsync(ip, 401, "invalid_client", "Source IP address is not allowed for this client.", ct);

        var granted = IntegrationScopes.Parse(app.ScopesCsv);
        var requested = string.IsNullOrWhiteSpace(scope)
            ? granted
            : scope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        var notGranted = requested.Except(granted).ToList();
        if (notGranted.Count > 0) await FailAsync(ip, 400, "invalid_scope", $"Scopes not granted to this client: {string.Join(" ", notGranted)}.", ct);

        // the token endpoint counts toward the application's rate limit
        if (await _limiter.TryAcquireAsync(app.Id, app.RateLimitPerMinute, ct) is { } retry)
            throw new OAuthException(429, "slow_down", "Rate limit exceeded.", retry);

        var tokenId = Guid.NewGuid();
        var expires = now.AddMinutes(Minutes);
        var scopes = string.Join(' ', requested);
        var jwt = new JwtSecurityToken(Issuer, Audience, new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub, app.Code), new Claim(JwtRegisteredClaimNames.Jti, tokenId.ToString()),
                new Claim(ClaimApp, app.Id.ToString()), new Claim(ClaimKey, key!.Id.ToString()), new Claim(ClaimScope, scopes)
            },
            notBefore: now, expires: expires, signingCredentials: new SigningCredentials(_key, SecurityAlgorithms.HmacSha256));
        var token = new JwtSecurityTokenHandler().WriteToken(jwt);

        await using (var conn = await _db.OpenAsync(ct))
        {
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO intg.IntegrationOAuthTokens (TokenId, ApplicationId, ApiKeyId, ScopesCsv, IssuedAt, ExpiresAt, ClientIp)
VALUES (@tokenId, @appId, @keyId, @scopes, @now, @expires, @ip);
UPDATE intg.IntegrationApiKeys SET LastUsedAt = @now, LastUsedIp = @ip WHERE Id = @keyId;",
                new { tokenId, appId = app.Id, keyId = key.Id, scopes = string.Join(',', requested), now, expires, ip = ip?.ToString() }, cancellationToken: ct));
        }
        _log.LogInformation("OAuth token {TokenId} issued to integration {App} (key {Prefix}, scopes {Scopes}, ip {Ip})", tokenId, app.Code, prefix, scopes, ip);
        return new OAuthTokenResponse(token, "Bearer", Minutes * 60, scopes);
    }

    /// <summary>Validates a bearer token (signature, audience, lifetime, not revoked). Null when invalid.</summary>
    public async Task<IntegrationTokenPrincipal?> ValidateAsync(string token, CancellationToken ct = default)
    {
        ClaimsPrincipal principal;
        try
        {
            principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = Issuer, ValidAudience = Audience, IssuerSigningKey = _key,
                ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
                ClockSkew = TimeSpan.FromSeconds(30), ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
                LifetimeValidator = (nbf, exp, _, _) => exp is { } e && e > _clock.UtcNow.AddSeconds(-30) && (nbf is null || nbf <= _clock.UtcNow.AddSeconds(30))
            }, out _);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            _log.LogInformation("Integration bearer token rejected: {Reason}", ex.GetType().Name);
            return null;
        }
        if (!Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Jti), out var tokenId)
            || !long.TryParse(principal.FindFirstValue(ClaimApp), out var appId) || !long.TryParse(principal.FindFirstValue(ClaimKey), out var keyId))
            return null;

        await using var conn = await _db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(long ApplicationId, long ApiKeyId, DateTime? RevokedAt, DateTime? LastUsedAt)?>(new CommandDefinition(
            "SELECT ApplicationId, ApiKeyId, RevokedAt, LastUsedAt FROM intg.IntegrationOAuthTokens WHERE TokenId = @tokenId", new { tokenId }, cancellationToken: ct));
        if (row is not { } r || r.RevokedAt is not null || r.ApplicationId != appId || r.ApiKeyId != keyId) return null;
        var now = _clock.UtcNow;
        if (r.LastUsedAt is null || r.LastUsedAt < now.AddMinutes(-1))
            await conn.ExecuteAsync(new CommandDefinition("UPDATE intg.IntegrationOAuthTokens SET LastUsedAt = @now WHERE TokenId = @tokenId",
                new { now, tokenId }, cancellationToken: ct));
        var scopes = (principal.FindFirstValue(ClaimScope) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new IntegrationTokenPrincipal(tokenId, appId, keyId, scopes);
    }

    // ------------------------------------------------------------------ administration
    public async Task<IntegrationOAuthInfo> GetInfoAsync(long appId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var app = await conn.QuerySingleOrDefaultAsync<IntegrationApplication>(new CommandDefinition(
            "SELECT * FROM intg.IntegrationApplications WHERE Id = @appId", new { appId }, cancellationToken: ct)) ?? throw new NotFoundException("IntegrationApplication", appId);
        var now = _clock.UtcNow;
        var clients = (await conn.QueryAsync<(long Id, string KeyPrefix, string Status, DateTime? ExpiresAt)>(new CommandDefinition(
            "SELECT Id, KeyPrefix, Status, ExpiresAt FROM intg.IntegrationApiKeys WHERE ApplicationId = @appId ORDER BY Id DESC", new { appId }, cancellationToken: ct)))
            .Select(k => new OAuthClientDto(k.Id, k.KeyPrefix, k.Status == IntegrationApiKeyStatuses.Active && (k.ExpiresAt is null || k.ExpiresAt > now)
                ? (k.ExpiresAt is null ? "ACTIVE" : "EXPIRING") : k.Status == IntegrationApiKeyStatuses.Revoked ? "REVOKED" : "EXPIRED", k.ExpiresAt)).ToList();
        var active = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM intg.IntegrationOAuthTokens WHERE ApplicationId = @appId AND RevokedAt IS NULL AND ExpiresAt > @now",
            new { appId, now }, cancellationToken: ct));
        var recent = (await conn.QueryAsync<OAuthTokenInfoDto>(new CommandDefinition(@"
SELECT TOP 20 t.TokenId, k.KeyPrefix, t.ScopesCsv, t.IssuedAt, t.ExpiresAt, t.ClientIp, t.LastUsedAt, t.RevokedAt, t.RevokedReason
FROM intg.IntegrationOAuthTokens t JOIN intg.IntegrationApiKeys k ON k.Id = t.ApiKeyId
WHERE t.ApplicationId = @appId ORDER BY t.IssuedAt DESC, t.Id DESC", new { appId }, cancellationToken: ct))).ToList();
        return new IntegrationOAuthInfo(TokenPath, "client_credentials", Minutes, app.RequireSignature, IntegrationScopes.Parse(app.ScopesCsv),
            clients, active, recent);
    }

    /// <summary>Revokes every unexpired token of the application (e.g. after a suspected leak). Returns the number revoked.</summary>
    public async Task<int> RevokeTokensAsync(long appId, string? reason, CancellationToken ct = default)
    {
        var why = string.IsNullOrWhiteSpace(reason) ? "ADMIN_REVOKED" : reason.Trim();
        if (why.Length > 100) throw ValidationException.For("reason", "Tối đa 100 ký tự / max 100 characters.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var exists = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM intg.IntegrationApplications WHERE Id = @appId", new { appId }, tx, cancellationToken: ct));
        if (exists == 0) throw new NotFoundException("IntegrationApplication", appId);
        var now = _clock.UtcNow;
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationOAuthTokens SET RevokedAt = @now, RevokedReason = @why
WHERE ApplicationId = @appId AND RevokedAt IS NULL AND ExpiresAt > @now", new { appId, now, why }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "REVOKE_OAUTH_TOKENS", "INTEGRATION_APPLICATION", appId, null, new { revoked = n, reason = why }, ct);
        await tx.CommitAsync(ct);
        _log.LogWarning("{Count} OAuth tokens of integration application {AppId} revoked by user {UserId}: {Reason}", n, appId, _user.UserId, why);
        return n;
    }
}
