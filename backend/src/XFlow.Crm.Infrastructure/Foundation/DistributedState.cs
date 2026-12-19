using System.Collections.Concurrent;
using Dapper;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Foundation;

/// <summary>Result of a counter reservation: acquired, or rejected with the time until the current window ends.</summary>
public readonly record struct RateLimitDecision(bool Acquired, TimeSpan RetryAfter, int Count);

/// <summary>
/// Fixed-window counters shared by every API instance (integration per-application limit, discovery source per-minute limit).
/// Reservations are atomic in every implementation, so N instances together never exceed the limit.
/// </summary>
public interface IRateLimitCounterStore
{
    /// <summary>Name of the backend ("Memory", "SqlServer", "Redis") — shown in logs and /health.</summary>
    string Provider { get; }

    /// <summary>Atomically adds <paramref name="permits"/> to the window of <paramref name="key"/> when the total stays within <paramref name="limit"/>.</summary>
    Task<RateLimitDecision> TryAcquireAsync(string key, int permits, int limit, TimeSpan window, CancellationToken ct = default);
}

/// <summary>Configuration section <c>DistributedState</c>.</summary>
public sealed class DistributedStateOptions
{
    public const string Memory = "Memory", SqlServer = "SqlServer", Redis = "Redis";

    /// <summary>Memory (single instance, default), SqlServer (shared SQL tables) or Redis. When empty and Redis:Configuration is set, Redis is used.</summary>
    public string? Provider { get; set; }

    public static string Resolve(IConfiguration cfg)
    {
        var p = cfg["DistributedState:Provider"];
        if (string.IsNullOrWhiteSpace(p)) return string.IsNullOrWhiteSpace(cfg["Redis:Configuration"]) ? Memory : Redis;
        foreach (var known in new[] { Memory, SqlServer, Redis })
            if (string.Equals(p.Trim(), known, StringComparison.OrdinalIgnoreCase)) return known;
        throw new InvalidOperationException($"DistributedState:Provider '{p}' is not supported (Memory, SqlServer or Redis).");
    }
}

internal static class FixedWindow
{
    public static (long Index, DateTime Start, TimeSpan Remaining) Of(DateTime utcNow, TimeSpan window)
    {
        var w = Math.Max(1, (long)window.TotalMilliseconds);
        var nowMs = utcNow.Ticks / TimeSpan.TicksPerMillisecond;
        var index = nowMs / w;
        var start = new DateTime(index * w * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        return (index, start, TimeSpan.FromMilliseconds((index + 1) * w - nowMs));
    }
}

/// <summary>In-process counters: correct for a single API instance (development, tests).</summary>
public sealed class MemoryRateLimitCounterStore : IRateLimitCounterStore
{
    private readonly ConcurrentDictionary<string, (long Window, int Count)> _counters = new();
    private readonly IClock _clock;
    private long _calls;
    public MemoryRateLimitCounterStore(IClock clock) => _clock = clock;
    public string Provider => DistributedStateOptions.Memory;

    public Task<RateLimitDecision> TryAcquireAsync(string key, int permits, int limit, TimeSpan window, CancellationToken ct = default)
    {
        var (index, _, remaining) = FixedWindow.Of(_clock.UtcNow, window);
        var k = $"{key}|{(long)window.TotalMilliseconds}";
        RateLimitDecision decision = default;
        _counters.AddOrUpdate(k,
            _ =>
            {
                decision = permits <= limit ? new(true, TimeSpan.Zero, permits) : new(false, remaining, 0);
                return (index, decision.Acquired ? permits : 0);
            },
            (_, cur) =>
            {
                var count = cur.Window == index ? cur.Count : 0;
                decision = count + permits <= limit ? new(true, TimeSpan.Zero, count + permits) : new(false, remaining, count);
                return (index, decision.Acquired ? count + permits : count);
            });
        if (Interlocked.Increment(ref _calls) % 1000 == 0)
            foreach (var stale in _counters.Where(x => x.Value.Window < index - 1).Select(x => x.Key).ToList()) _counters.TryRemove(stale, out _);
        return Task.FromResult(decision);
    }
}

/// <summary>Counters in core.RateLimitCounters (one row per key and window; MERGE WITH HOLDLOCK makes the reservation atomic).</summary>
public sealed class SqlServerRateLimitCounterStore : IRateLimitCounterStore
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ILogger<SqlServerRateLimitCounterStore> _log;
    private long _nextCleanupTicks;
    public SqlServerRateLimitCounterStore(IDbConnectionFactory db, IClock clock, ILogger<SqlServerRateLimitCounterStore> log) { _db = db; _clock = clock; _log = log; }
    public string Provider => DistributedStateOptions.SqlServer;

    public async Task<RateLimitDecision> TryAcquireAsync(string key, int permits, int limit, TimeSpan window, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var (_, start, remaining) = FixedWindow.Of(now, window);
        var k = key.Length > 200 ? key[..200] : key;
        await using var conn = await _db.OpenAsync(ct);
        var count = await conn.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(@"
DECLARE @out TABLE ([Count] INT);
MERGE core.RateLimitCounters WITH (HOLDLOCK) AS t
USING (SELECT @k AS CounterKey, @start AS WindowStart) AS s ON t.CounterKey = s.CounterKey AND t.WindowStart = s.WindowStart
WHEN MATCHED AND t.[Count] + @permits <= @limit THEN UPDATE SET [Count] = t.[Count] + @permits
WHEN NOT MATCHED AND @permits <= @limit THEN INSERT (CounterKey, WindowStart, [Count], ExpiresAt) VALUES (@k, @start, @permits, @expires)
OUTPUT INSERTED.[Count] INTO @out;
SELECT [Count] FROM @out;",
            new { k, start, permits, limit, expires = start.Add(window).AddMinutes(1) }, cancellationToken: ct));

        if (now.Ticks >= Interlocked.Read(ref _nextCleanupTicks))
        {
            Interlocked.Exchange(ref _nextCleanupTicks, now.AddMinutes(5).Ticks);
            var removed = await conn.ExecuteAsync(new CommandDefinition(
                "DELETE TOP (5000) FROM core.RateLimitCounters WHERE ExpiresAt < @now", new { now }, cancellationToken: ct));
            if (removed > 0) _log.LogDebug("Removed {Count} expired rate-limit counters", removed);
        }
        return count is { } c ? new RateLimitDecision(true, TimeSpan.Zero, c) : new RateLimitDecision(false, remaining, limit);
    }
}

/// <summary>Counters in Redis (INCRBY + PEXPIRE in one Lua script, rolled back when over the limit).</summary>
public sealed class RedisRateLimitCounterStore : IRateLimitCounterStore
{
    private const string Script = @"
local v = redis.call('INCRBY', KEYS[1], ARGV[1])
if v == tonumber(ARGV[1]) then redis.call('PEXPIRE', KEYS[1], ARGV[3]) end
if v > tonumber(ARGV[2]) then redis.call('DECRBY', KEYS[1], ARGV[1]) return -1 end
return v";
    private readonly IConnectionMultiplexer _redis;
    private readonly IClock _clock;
    public RedisRateLimitCounterStore(IConnectionMultiplexer redis, IClock clock) { _redis = redis; _clock = clock; }
    public string Provider => DistributedStateOptions.Redis;

    public async Task<RateLimitDecision> TryAcquireAsync(string key, int permits, int limit, TimeSpan window, CancellationToken ct = default)
    {
        var (index, _, remaining) = FixedWindow.Of(_clock.UtcNow, window);
        var redisKey = $"xflow:rl:{key}:{(long)window.TotalMilliseconds}:{index}";
        var result = (long)await _redis.GetDatabase().ScriptEvaluateAsync(Script, new RedisKey[] { redisKey },
            new RedisValue[] { permits, limit, (long)window.TotalMilliseconds + 60_000 });
        return result < 0 ? new RateLimitDecision(false, remaining, limit) : new RateLimitDecision(true, TimeSpan.Zero, (int)result);
    }
}

public static class DistributedStateSetup
{
    /// <summary>SQL Server distributed cache table (created by migration 1160).</summary>
    public const string CacheSchema = "core", CacheTable = "DistributedCache";

    /// <summary>
    /// Registers <see cref="IRateLimitCounterStore"/> and <see cref="IDistributedCache"/> on the configured backend:
    /// Memory (default, single instance), SqlServer (core.RateLimitCounters + core.DistributedCache) or Redis (Redis:Configuration).
    /// </summary>
    public static IServiceCollection AddDistributedState(this IServiceCollection services, IConfiguration cfg, string connectionString)
    {
        var provider = DistributedStateOptions.Resolve(cfg);
        services.AddSingleton(new DistributedStateOptions { Provider = provider });
        switch (provider)
        {
            case DistributedStateOptions.SqlServer:
                services.AddDistributedSqlServerCache(o =>
                {
                    o.ConnectionString = connectionString; o.SchemaName = CacheSchema; o.TableName = CacheTable;
                    o.ExpiredItemsDeletionInterval = TimeSpan.FromMinutes(30);
                });
                services.AddSingleton<IRateLimitCounterStore, SqlServerRateLimitCounterStore>();
                break;
            case DistributedStateOptions.Redis:
                var redisCfg = cfg["Redis:Configuration"];
                if (string.IsNullOrWhiteSpace(redisCfg))
                    throw new InvalidOperationException("DistributedState:Provider=Redis requires Redis:Configuration (e.g. redis:6379,password=...,ssl=true).");
                var instance = cfg["Redis:InstanceName"] ?? "xflow:";
                // one multiplexer shared by the counters and the distributed cache (connected on first use)
                var shared = new Lazy<IConnectionMultiplexer>(() => ConnectionMultiplexer.Connect(redisCfg));
                services.AddSingleton(_ => shared.Value);
                services.AddStackExchangeRedisCache(o =>
                {
                    o.InstanceName = instance;
                    o.ConnectionMultiplexerFactory = () => Task.FromResult(shared.Value);
                });
                services.AddSingleton<IRateLimitCounterStore, RedisRateLimitCounterStore>();
                break;
            default:
                services.AddDistributedMemoryCache();
                services.AddSingleton<IRateLimitCounterStore, MemoryRateLimitCounterStore>();
                break;
        }
        return services;
    }
}
