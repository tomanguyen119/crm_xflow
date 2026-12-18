using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Infrastructure.Workspace;

/// <summary>
/// A sign-in session = one refresh-token family (sec.RefreshTokens.FamilyId): created at login, rotated on every refresh, revoked on
/// logout / password change / admin action. Access tokens issued for a session carry its id in the "sid" claim.
/// </summary>
public sealed class SessionDto
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>Last token issue (login or refresh) of the session.</summary>
    public DateTime LastUsedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? FirstIpAddress { get; set; }
    public bool IsCurrent { get; set; }
}

public static class SessionClaims
{
    public const string SessionId = "sid";
}

/// <summary>Lists and revokes sign-in sessions (own sessions for everyone; any user's sessions with users.manage).</summary>
public sealed class SessionService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly SessionStateCache _cache;
    private readonly ILogger<SessionService> _log;

    public SessionService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, SessionStateCache cache, ILogger<SessionService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _cache = cache; _log = log; }

    private long Me => _user.UserId ?? throw new ForbiddenException();

    public async Task<IReadOnlyList<SessionDto>> ListAsync(long userId, Guid? currentSessionId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        if (userId != Me && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT CAST(COUNT(*) AS BIT) FROM sec.Users WHERE Id=@userId AND IsDeleted=0", new { userId }, cancellationToken: ct)))
            throw new NotFoundException("User", userId);
        var rows = (await conn.QueryAsync<SessionDto>(new CommandDefinition(@"
SELECT f.FamilyId AS Id, f.CreatedAt, last.CreatedAt AS LastUsedAt, last.ExpiresAt, last.CreatedByIp AS IpAddress, last.UserAgent,
       first.CreatedByIp AS FirstIpAddress
FROM (SELECT FamilyId, MIN(CreatedAt) AS CreatedAt FROM sec.RefreshTokens WHERE UserId=@userId GROUP BY FamilyId) f
CROSS APPLY (SELECT TOP 1 t.CreatedAt, t.ExpiresAt, t.CreatedByIp, t.UserAgent FROM sec.RefreshTokens t
             WHERE t.UserId=@userId AND t.FamilyId=f.FamilyId AND t.RevokedAt IS NULL AND t.ExpiresAt > @now ORDER BY t.CreatedAt DESC, t.Id DESC) last
OUTER APPLY (SELECT TOP 1 t.CreatedByIp FROM sec.RefreshTokens t WHERE t.UserId=@userId AND t.FamilyId=f.FamilyId ORDER BY t.Id) first
ORDER BY last.CreatedAt DESC", new { userId, now = _clock.UtcNow }, cancellationToken: ct))).ToList();
        foreach (var r in rows) r.IsCurrent = userId == Me && currentSessionId == r.Id;
        return rows;
    }

    /// <summary>Revokes one session of <paramref name="userId"/>. 404 when it is not an active session of that user.</summary>
    public async Task RevokeAsync(long userId, Guid sessionId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.RefreshTokens SET RevokedAt=@now, RevokedReason=@reason WHERE UserId=@userId AND FamilyId=@sessionId AND RevokedAt IS NULL",
            new { userId, sessionId, now = _clock.UtcNow, reason = userId == Me ? "SESSION_REVOKED" : "ADMIN_REVOKED" }, tx, cancellationToken: ct));
        if (n == 0) throw new NotFoundException("Session", sessionId);
        await _audit.WriteAsync(conn, tx, userId == Me ? "auth.session_revoked" : "auth.session_revoked_by_admin", "USER", userId, null,
            new { sessionId, revokedTokens = n }, ct);
        await tx.CommitAsync(ct);
        _cache.Invalidate(sessionId);
        _log.LogInformation("Session {SessionId} of user {UserId} revoked by {ActorId}", sessionId, userId, Me);
    }

    /// <summary>Revokes all active sessions of <paramref name="userId"/> except <paramref name="keep"/> (the caller's current session).</summary>
    public async Task<int> RevokeAllAsync(long userId, Guid? keep, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (userId != Me && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT CAST(COUNT(*) AS BIT) FROM sec.Users WHERE Id=@userId AND IsDeleted=0", new { userId }, tx, cancellationToken: ct)))
            throw new NotFoundException("User", userId);
        var families = (await conn.QueryAsync<Guid>(new CommandDefinition(@"
UPDATE sec.RefreshTokens SET RevokedAt=@now, RevokedReason=@reason
OUTPUT INSERTED.FamilyId
WHERE UserId=@userId AND RevokedAt IS NULL AND (@keep IS NULL OR FamilyId <> @keep)",
            new { userId, keep, now = _clock.UtcNow, reason = userId == Me ? "SESSION_REVOKED" : "ADMIN_REVOKED" }, tx, cancellationToken: ct))).Distinct().ToList();
        await _audit.WriteAsync(conn, tx, userId == Me ? "auth.sessions_revoked" : "auth.sessions_revoked_by_admin", "USER", userId, null,
            new { sessions = families.Count, keptSessionId = keep }, ct);
        await tx.CommitAsync(ct);
        foreach (var f in families) _cache.Invalidate(f);
        _log.LogInformation("{Count} session(s) of user {UserId} revoked by {ActorId}", families.Count, userId, Me);
        return families.Count;
    }
}

/// <summary>Caches whether a session (refresh-token family) still has an unrevoked token, so access tokens of revoked sessions stop working.</summary>
public sealed class SessionStateCache
{
    private readonly IMemoryCache _cache;
    private readonly IDbConnectionFactory _db;
    private readonly TimeSpan _ttl;

    public SessionStateCache(IMemoryCache cache, IDbConnectionFactory db, IdentitySecurityOptions opt)
    { _cache = cache; _db = db; _ttl = TimeSpan.FromSeconds(Math.Max(1, opt.StampCacheSeconds)); }

    private static string Key(Guid id) => $"workspace:session:{id:N}";

    public async Task<bool> IsActiveAsync(long userId, Guid sessionId, CancellationToken ct)
    {
        if (_cache.TryGetValue(Key(sessionId), out bool active)) return active;
        await using var conn = await _db.OpenAsync(ct);
        active = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM sec.RefreshTokens WHERE UserId=@userId AND FamilyId=@sessionId AND RevokedAt IS NULL) THEN 1 ELSE 0 END AS BIT)",
            new { userId, sessionId }, cancellationToken: ct));
        _cache.Set(Key(sessionId), active, _ttl);
        return active;
    }

    public void Invalidate(Guid sessionId) => _cache.Remove(Key(sessionId));
}

/// <summary>Rejects access tokens whose "sid" session was revoked (logout, "sign out other devices", admin revoke). Tokens without sid are unaffected.</summary>
public static class SessionTokenValidator
{
    public static void Attach(JwtBearerOptions options)
    {
        var events = options.Events ?? new JwtBearerEvents();
        var previous = events.OnTokenValidated;
        events.OnTokenValidated = async ctx =>
        {
            if (previous is not null) await previous(ctx);
            if (ctx.Result is { Failure: not null }) return;
            var principal = ctx.Principal;
            var sid = principal?.FindFirst(SessionClaims.SessionId)?.Value;
            if (sid is null) return;
            var sub = principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!Guid.TryParse(sid, out var sessionId) || !long.TryParse(sub, out var userId)) { ctx.Fail("Invalid session claim."); return; }
            var cache = ctx.HttpContext.RequestServices.GetRequiredService<SessionStateCache>();
            if (!await cache.IsActiveAsync(userId, sessionId, ctx.HttpContext.RequestAborted))
            {
                ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("XFlow.Crm.Workspace.Sessions")
                    .LogInformation("Rejected access token of user {UserId}: session {SessionId} revoked", userId, sessionId);
                ctx.Fail("Session has been revoked.");
            }
        };
        options.Events = events;
    }
}
