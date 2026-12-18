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

        IntegrationApplication? app;
        await using (var conn = await _db.OpenAsync(ct))
            app = await conn.QuerySingleOrDefaultAsync<IntegrationApplication>(new CommandDefinition(
                "SELECT * FROM intg.IntegrationApplications WHERE ApiKeyPrefix = @prefix", new { prefix }, cancellationToken: ct));

        var providedHash = RequestSigning.Sha256Hex(apiKey);
        if (app?.ApiKeyHash is null || !RequestSigning.FixedTimeEquals(app.ApiKeyHash.Trim(), providedHash))
            return new AuthOutcome(false, 401, "invalid_api_key", "Invalid API key.", app, ClientIp: ip);
        if (!app.IsActive)
            return new AuthOutcome(false, 401, "application_inactive", "This integration application is disabled.", app, ClientIp: ip);

        if (!IpAllowlist.Parse(app.IpAllowlist).IsAllowed(ip))
        {
            _log.LogWarning("Integration {App}: request from {Ip} rejected by IP allowlist", app.Code, ip);
            return new AuthOutcome(false, 403, "ip_not_allowed", "Source IP address is not allowed.", app, ClientIp: ip);
        }

        var retryAfter = _limiter.TryAcquire(app.Id, app.RateLimitPerMinute);
        if (retryAfter is not null)
            return new AuthOutcome(false, 429, "rate_limited", "Rate limit exceeded.", app, retryAfter, ip);

        var signature = ctx.Request.Headers[SignatureHeader].ToString();
        if (app.RequireSignature || !string.IsNullOrEmpty(signature))
        {
            if (string.IsNullOrEmpty(app.HmacSecretEnc))
                return new AuthOutcome(false, 401, "signature_not_configured", "No signing secret is configured for this application; rotate the key.", app, ClientIp: ip);
            var timestamp = ctx.Request.Headers[TimestampHeader].ToString().Trim();
            if (!long.TryParse(timestamp, out var ts))
                return new AuthOutcome(false, 401, "invalid_timestamp", "Missing or malformed X-Timestamp (unix seconds).", app, ClientIp: ip);
            var now = new DateTimeOffset(DateTime.SpecifyKind(_clock.UtcNow, DateTimeKind.Utc));
            if (Math.Abs(now.ToUnixTimeSeconds() - ts) > RequestSigning.AllowedClockSkewSeconds)
                return new AuthOutcome(false, 401, "timestamp_expired", $"X-Timestamp is outside the allowed window of ±{RequestSigning.AllowedClockSkewSeconds}s.", app, ClientIp: ip);
            var secret = _protector.Unprotect(app.HmacSecretEnc);
            var path = ctx.Request.PathBase.Add(ctx.Request.Path).Value ?? "/";
            if (!RequestSigning.Verify(secret, timestamp, ctx.Request.Method, path, body, signature, now))
                return new AuthOutcome(false, 401, "invalid_signature", "Invalid X-Signature.", app, ClientIp: ip);
        }

        return AuthOutcome.Ok(app, ip);
    }
}
