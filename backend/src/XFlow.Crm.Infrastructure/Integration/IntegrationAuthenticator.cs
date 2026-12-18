using System.Net;
using System.Threading.RateLimiting;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Per-application fixed-window rate limiter (RateLimitPerMinute). Partition key = (application id, limit).</summary>
public sealed class IntegrationRateLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<(long AppId, int Limit)> _limiter = PartitionedRateLimiter.Create<(long AppId, int Limit), (long, int)>(
        key => RateLimitPartition.GetFixedWindowLimiter(key, k => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, k.Item2),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));

    /// <summary>Returns null when permitted, otherwise the Retry-After delay.</summary>
    public TimeSpan? TryAcquire(long appId, int limitPerMinute)
    {
        using var lease = _limiter.AttemptAcquire((appId, limitPerMinute));
        if (lease.IsAcquired) return null;
        return lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? retry : TimeSpan.FromSeconds(60);
    }

    public void Dispose() => _limiter.Dispose();
}

public sealed record AuthOutcome(bool Success, int StatusCode, string Code, string Message, IntegrationApplication? App = null,
    TimeSpan? RetryAfter = null, IPAddress? ClientIp = null)
{
    public static AuthOutcome Ok(IntegrationApplication app, IPAddress? ip) => new(true, 200, "ok", "ok", app, null, ip);
}

/// <summary>
/// Authenticates public integration API calls: HTTPS, X-Api-Key (prefix lookup + constant-time hash compare), active app,
/// IP allowlist, per-app rate limit and HMAC request signature over the raw body (RequestSigning).
/// </summary>
public sealed class IntegrationAuthenticator
{
    public const string ApiKeyHeader = "X-Api-Key", TimestampHeader = "X-Timestamp", SignatureHeader = "X-Signature";

    private readonly IDbConnectionFactory _db;
    private readonly ISecretProtector _protector;
    private readonly IntegrationRateLimiter _limiter;
    private readonly IClock _clock;
    private readonly IHostEnvironment _env;
    private readonly IntegrationOptions _opt;
    private readonly ILogger<IntegrationAuthenticator> _log;

    public IntegrationAuthenticator(IDbConnectionFactory db, ISecretProtector protector, IntegrationRateLimiter limiter, IClock clock,
        IHostEnvironment env, IOptions<IntegrationOptions> opt, ILogger<IntegrationAuthenticator> log)
    {
        _db = db; _protector = protector; _limiter = limiter; _clock = clock; _env = env; _opt = opt.Value; _log = log;
    }

    public IPAddress? ResolveClientIp(HttpContext ctx)
    {
        if (_opt.TrustForwardedHeaders)
        {
            // The trusted proxy appends the real client address as the LAST entry; earlier entries are client-controlled.
            var xff = ctx.Request.Headers["X-Forwarded-For"].ToString();
            var last = xff.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (last is not null && IPAddress.TryParse(last, out var fwd)) return fwd;
        }
        return ctx.Connection.RemoteIpAddress;
    }

    private bool IsHttps(HttpContext ctx) =>
        ctx.Request.IsHttps ||
        (_opt.TrustForwardedHeaders && string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].ToString().Split(',')[^1].Trim(), "https", StringComparison.OrdinalIgnoreCase));

    public async Task<AuthOutcome> AuthenticateAsync(HttpContext ctx, byte[] body, CancellationToken ct)
    {
        var ip = ResolveClientIp(ctx);
        var relaxHttps = _env.IsDevelopment() || _env.IsEnvironment("Testing") || !_opt.RequireHttps;
        if (!relaxHttps && !IsHttps(ctx))
            return new AuthOutcome(false, 403, "https_required", "HTTPS is required.", ClientIp: ip);

        var apiKey = ctx.Request.Headers[ApiKeyHeader].ToString().Trim();
        var prefix = RequestSigning.PrefixOf(apiKey);
        if (prefix is null)
            return new AuthOutcome(false, 401, "invalid_api_key", "Missing or malformed X-Api-Key.", ClientIp: ip);

        // Keys live in intg.IntegrationApiKeys: several can be valid during a rotation overlap.
        IntegrationApplication? app = null;
        IntegrationApiKeyRow? key;
        await using (var conn = await _db.OpenAsync(ct))
        {
            key = await conn.QuerySingleOrDefaultAsync<IntegrationApiKeyRow>(new CommandDefinition(
                "SELECT Id, ApplicationId, KeyHash, HmacSecretEnc, Status, ExpiresAt, LastUsedAt FROM intg.IntegrationApiKeys WHERE KeyPrefix = @prefix",
                new { prefix }, cancellationToken: ct));
            if (key is not null)
                app = await conn.QuerySingleOrDefaultAsync<IntegrationApplication>(new CommandDefinition(
                    "SELECT * FROM intg.IntegrationApplications WHERE Id = @id", new { id = key.ApplicationId }, cancellationToken: ct));
        }

        var providedHash = RequestSigning.Sha256Hex(apiKey);
        if (key is null || app is null || !RequestSigning.FixedTimeEquals(key.KeyHash.Trim(), providedHash))
            return new AuthOutcome(false, 401, "invalid_api_key", "Invalid API key.", app, ClientIp: ip);
        var now = _clock.UtcNow;
        if (key.Status != IntegrationApiKeyStatuses.Active)
            return new AuthOutcome(false, 401, "api_key_revoked", "This API key has been revoked.", app, ClientIp: ip);
        if (key.ExpiresAt is { } exp && exp <= now)
            return new AuthOutcome(false, 401, "api_key_expired", "This API key expired after a key rotation; use the new key.", app, ClientIp: ip);
        if (!app.IsActive)
            return new AuthOutcome(false, 401, "application_inactive", "This integration application is disabled.", app, ClientIp: ip);

        if (!IpAllowlist.Parse(app.IpAllowlist).IsAllowed(ip))
        {
            _log.LogWarning("Integration {App}: request from {Ip} rejected by IP allowlist", app.Code, ip);
            return new AuthOutcome(false, 403, "ip_not_allowed", "Source IP address is not allowed.", app, ClientIp: ip);
        }

        var endpoint = EndpointOf(ctx);
        if (IntegrationScopes.RequiredFor(endpoint) is { } scope && !IntegrationScopes.Parse(app.ScopesCsv).Contains(scope))
        {
            _log.LogWarning("Integration {App}: {Endpoint} rejected, scope {Scope} not granted", app.Code, endpoint, scope);
            return new AuthOutcome(false, 403, "insufficient_scope", $"The application is not granted the '{scope}' scope.", app, ClientIp: ip);
        }

        var retryAfter = _limiter.TryAcquire(app.Id, app.RateLimitPerMinute);
        if (retryAfter is not null)
            return new AuthOutcome(false, 429, "rate_limited", "Rate limit exceeded.", app, retryAfter, ip);

        var signature = ctx.Request.Headers[SignatureHeader].ToString();
        if (app.RequireSignature || !string.IsNullOrEmpty(signature))
        {
            var timestamp = ctx.Request.Headers[TimestampHeader].ToString().Trim();
            if (!long.TryParse(timestamp, out var ts))
                return new AuthOutcome(false, 401, "invalid_timestamp", "Missing or malformed X-Timestamp (unix seconds).", app, ClientIp: ip);
            var nowOffset = new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc));
            if (Math.Abs(nowOffset.ToUnixTimeSeconds() - ts) > RequestSigning.AllowedClockSkewSeconds)
                return new AuthOutcome(false, 401, "timestamp_expired", $"X-Timestamp is outside the allowed window of ±{RequestSigning.AllowedClockSkewSeconds}s.", app, ClientIp: ip);
            var secret = _protector.Unprotect(key.HmacSecretEnc);
            var path = ctx.Request.PathBase.Add(ctx.Request.Path).Value ?? "/";
            if (!RequestSigning.Verify(secret, timestamp, ctx.Request.Method, path, body, signature, nowOffset))
                return new AuthOutcome(false, 401, "invalid_signature", "Invalid X-Signature.", app, ClientIp: ip);
        }

        // last-used tracking (at most once a minute per key to keep the hot path cheap)
        if (key.LastUsedAt is null || key.LastUsedAt < now.AddMinutes(-1))
        {
            await using var conn = await _db.OpenAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE intg.IntegrationApiKeys SET LastUsedAt = @now, LastUsedIp = @ip WHERE Id = @id",
                new { now, ip = ip?.ToString(), id = key.Id }, cancellationToken: ct));
        }
        return AuthOutcome.Ok(app, ip);
    }

    /// <summary>Public endpoint relative to /api/integration/v1 (e.g. "trial-requests").</summary>
    public static string EndpointOf(HttpContext ctx)
    {
        const string basePath = "/api/integration/v1/";
        var p = ctx.Request.Path.Value ?? "";
        return p.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) ? p[basePath.Length..].Trim('/').ToLowerInvariant() : p.Trim('/').ToLowerInvariant();
    }
}

public sealed class IntegrationApiKeyRow
{
    public long Id { get; set; }
    public long ApplicationId { get; set; }
    public string KeyHash { get; set; } = "";
    public string HmacSecretEnc { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime? ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}

public static class IntegrationApiKeyStatuses
{
    public const string Active = "ACTIVE", Revoked = "REVOKED";
}
