using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>Caches each user's current security stamp / active flag (short TTL) so every request does not hit the database.</summary>
public sealed class UserSecurityStampCache
{
    private readonly IMemoryCache _cache;
    private readonly IDbConnectionFactory _db;
    private readonly TimeSpan _ttl;

    public UserSecurityStampCache(IMemoryCache cache, IDbConnectionFactory db, IdentitySecurityOptions opt)
    {
        _cache = cache; _db = db; _ttl = TimeSpan.FromSeconds(Math.Max(1, opt.StampCacheSeconds));
    }

    private static string Key(long userId) => $"identity:stamp:{userId}";

    public sealed record StampState(Guid SecurityStamp, bool IsActive);

    public async Task<StampState?> GetAsync(long userId, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(Key(userId), out StampState? cached)) return cached;
        await using var conn = await _db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(Guid SecurityStamp, bool IsActive)?>(new CommandDefinition(
            "SELECT SecurityStamp, IsActive FROM sec.Users WHERE Id=@userId AND IsDeleted=0", new { userId }, cancellationToken: ct));
        var state = row is null ? null : new StampState(row.Value.SecurityStamp, row.Value.IsActive);
        _cache.Set(Key(userId), state, _ttl);
        return state;
    }

    /// <summary>Call after changing a user's stamp/active flag so the change takes effect immediately on this node.</summary>
    public void Invalidate(long userId) => _cache.Remove(Key(userId));
    public void Invalidate(IEnumerable<long> userIds) { foreach (var id in userIds) Invalidate(id); }
}

/// <summary>Rejects access tokens whose "stamp" claim no longer matches sec.Users.SecurityStamp, or whose user is inactive/deleted.</summary>
public sealed class JwtSecurityStampValidator
{
    public const string StampClaim = "stamp";
    private readonly UserSecurityStampCache _cache;
    private readonly ILogger<JwtSecurityStampValidator> _log;

    public JwtSecurityStampValidator(UserSecurityStampCache cache, ILogger<JwtSecurityStampValidator> log) { _cache = cache; _log = log; }

    public async Task ValidateAsync(TokenValidatedContext ctx)
    {
        var principal = ctx.Principal;
        var sub = principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var stamp = principal?.FindFirst(StampClaim)?.Value;
        if (!long.TryParse(sub, out var userId) || !Guid.TryParse(stamp, out var tokenStamp))
        {
            ctx.Fail("Token is missing subject or security stamp.");
            return;
        }
        var state = await _cache.GetAsync(userId, ctx.HttpContext.RequestAborted);
        if (state is null || !state.IsActive || state.SecurityStamp != tokenStamp)
        {
            _log.LogInformation("Rejected access token for user {UserId}: {Reason}", userId,
                state is null ? "user not found" : !state.IsActive ? "user inactive" : "security stamp changed");
            ctx.Fail("Token has been revoked.");
        }
    }

    /// <summary>Hooks the validator into the JWT bearer events (chained after any existing OnTokenValidated handler).</summary>
    public static void Attach(JwtBearerOptions options)
    {
        var events = options.Events ?? new JwtBearerEvents();
        var previous = events.OnTokenValidated;
        events.OnTokenValidated = async ctx =>
        {
            if (previous is not null) await previous(ctx);
            if (ctx.Result is { Failure: not null }) return;
            var validator = ctx.HttpContext.RequestServices.GetRequiredService<JwtSecurityStampValidator>();
            await validator.ValidateAsync(ctx);
        };
        options.Events = events;
    }
}
