using System.Net;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Tests.Integration;

namespace XFlow.Crm.Tests.Security;

/// <summary>Multi-instance state: shared fixed-window counters (SQL Server / memory), IDistributedCache, provider selection.</summary>
public class DistributedStateTests : IClassFixture<DistributedStateTests.Factory>
{
    public sealed class Factory : IntegrationApiFactory
    {
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
        {
            ["Integration:TrustForwardedHeaders"] = "true",
            ["DistributedState:Provider"] = "SqlServer",
        };
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow { get; set; } = new(2026, 12, 19, 3, 0, 10, DateTimeKind.Utc);
    }

    private readonly Factory _f;
    public DistributedStateTests(Factory f) => _f = f;

    private SqlServerRateLimitCounterStore SqlStore(IClock clock) =>
        new(_f.Services.GetRequiredService<IDbConnectionFactory>(), clock, NullLogger<SqlServerRateLimitCounterStore>.Instance);

    [Fact]
    public void Provider_is_chosen_from_configuration()
    {
        static string Resolve(params (string Key, string Value)[] kv) =>
            DistributedStateOptions.Resolve(new ConfigurationBuilder().AddInMemoryCollection(kv.ToDictionary(x => x.Key, x => (string?)x.Value)).Build());
        Resolve().Should().Be("Memory");
        Resolve(("Redis:Configuration", "redis:6379")).Should().Be("Redis");
        Resolve(("DistributedState:Provider", "sqlserver")).Should().Be("SqlServer");
        Resolve(("DistributedState:Provider", "Memory"), ("Redis:Configuration", "redis:6379")).Should().Be("Memory");
        FluentActions.Invoking(() => Resolve(("DistributedState:Provider", "Memcached"))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Two_instances_sharing_SQL_Server_never_exceed_the_limit_together()
    {
        var clock = new FixedClock();
        var instanceA = SqlStore(clock);
        var instanceB = SqlStore(clock);
        var key = "test:" + Guid.NewGuid().ToString("N");

        // 40 concurrent reservations from two "instances" against a limit of 10 → exactly 10 succeed
        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(i =>
            (i % 2 == 0 ? instanceA : instanceB).TryAcquireAsync(key, 1, 10, TimeSpan.FromMinutes(1))));
        results.Count(r => r.Acquired).Should().Be(10);
        var rejected = results.First(r => !r.Acquired);
        rejected.RetryAfter.Should().BeGreaterThan(TimeSpan.Zero).And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(50));

        // next window starts from zero again
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        (await instanceA.TryAcquireAsync(key, 3, 10, TimeSpan.FromMinutes(1))).Should().Match<RateLimitDecision>(d => d.Acquired && d.Count == 3);
        (await instanceB.TryAcquireAsync(key, 8, 10, TimeSpan.FromMinutes(1))).Acquired.Should().BeFalse("3 + 8 would exceed 10");
        (await instanceB.TryAcquireAsync(key, 7, 10, TimeSpan.FromMinutes(1))).Should().Match<RateLimitDecision>(d => d.Acquired && d.Count == 10);
    }

    [Fact]
    public async Task Memory_store_applies_the_same_fixed_window_rules()
    {
        var clock = new FixedClock();
        var store = new MemoryRateLimitCounterStore(clock);
        (await store.TryAcquireAsync("k", 2, 3, TimeSpan.FromMinutes(1))).Acquired.Should().BeTrue();
        (await store.TryAcquireAsync("k", 2, 3, TimeSpan.FromMinutes(1))).Acquired.Should().BeFalse();
        (await store.TryAcquireAsync("k", 1, 3, TimeSpan.FromMinutes(1))).Should().Match<RateLimitDecision>(d => d.Acquired && d.Count == 3);
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        (await store.TryAcquireAsync("k", 3, 3, TimeSpan.FromMinutes(1))).Acquired.Should().BeTrue();
    }

    [Fact]
    public async Task Integration_app_rate_limit_is_kept_in_the_shared_store()
    {
        _f.Services.GetRequiredService<IRateLimitCounterStore>().Should().BeOfType<SqlServerRateLimitCounterStore>();
        var app = await _f.ProvisionAsync("hronline");
        await _f.ExecAsync("UPDATE intg.IntegrationApplications SET RateLimitPerMinute = 2 WHERE Id=@id", new { id = app.Id });
        var client = _f.CreateClient();
        if (DateTime.UtcNow.Second >= 55) await Task.Delay(TimeSpan.FromSeconds(6)); // stay inside one fixed window
        // a second API instance sharing the database counts against the same window
        var other = SqlStore(new SystemClockAdapter());
        (await other.TryAcquireAsync($"intg:app:{app.Id}", 1, 2, TimeSpan.FromMinutes(1))).Acquired.Should().BeTrue();

        (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var limited = await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.Should().NotBeNull();
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM core.RateLimitCounters WHERE CounterKey = @k", new { k = $"intg:app:{app.Id}" })).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Distributed_cache_uses_the_SQL_Server_table()
    {
        var cache = _f.Services.GetRequiredService<IDistributedCache>();
        cache.Should().BeOfType<SqlServerCache>();
        await cache.SetStringAsync("test:key", "giá trị", new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
        (await cache.GetStringAsync("test:key")).Should().Be("giá trị");
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM core.DistributedCache WHERE Id = 'test:key'")).Should().Be(1);
    }

    [Fact]
    public async Task Health_reports_the_checks()
    {
        var res = await _f.CreateClient().GetAsync("/health");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("status").GetString().Should().Be("Healthy");
        body.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Should().Contain("file-scanning");
    }

    private sealed class SystemClockAdapter : IClock { public DateTime UtcNow => DateTime.UtcNow; }
}
