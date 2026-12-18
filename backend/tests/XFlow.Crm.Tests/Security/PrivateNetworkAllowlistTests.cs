using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Security;

/// <summary>Network:PrivateAllowlist — purpose-scoped exceptions to the public-only SSRF guard for on-premise installs.</summary>
public class PrivateNetworkAllowlistTests
{
    private static PrivateNetworkAllowlist Build(params (string Target, string[]? Purposes)[] entries)
    {
        var (list, errors) = PrivateNetworkAllowlist.Create(entries.Select(e => ((string?)e.Target, (IEnumerable<string>?)e.Purposes)));
        errors.Should().BeEmpty();
        return list!;
    }

    private static IReadOnlyList<string> Errors(params (string? Target, string[]? Purposes)[] entries) =>
        PrivateNetworkAllowlist.Create(entries.Select(e => (e.Target, (IEnumerable<string>?)e.Purposes))).Errors;

    private static PublicNetworkGuard.Resolver Dns(params string[] ips) => (_, _) => Task.FromResult(ips.Select(IPAddress.Parse).ToArray());

    [Fact]
    public void Each_purpose_is_allowed_only_when_the_entry_lists_it()
    {
        var list = Build(("10.0.5.0/24", new[] { "INTEGRATION_CALLBACK", "ai" }));
        var ip = IPAddress.Parse("10.0.5.77");
        foreach (var purpose in NetworkPurposes.Allowlistable)
            list.IsAllowed("callback.example.vn", ip, purpose).Should().Be(purpose is NetworkPurposes.IntegrationCallback or NetworkPurposes.Ai, purpose);
        list.IsAllowed("x", ip, NetworkPurposes.Discovery).Should().BeFalse("discovery crawls the public web only");
        list.IsAllowed("x", IPAddress.Parse("10.0.6.1"), NetworkPurposes.Ai).Should().BeFalse("outside the CIDR");
        list.IsAllowed("x", IPAddress.Parse("::ffff:10.0.5.9"), NetworkPurposes.Ai).Should().BeTrue("IPv4-mapped form of a listed address");

        var all = Build(("192.168.10.20", null));
        foreach (var purpose in NetworkPurposes.Allowlistable)
            all.IsAllowed("relay", IPAddress.Parse("192.168.10.20"), purpose).Should().BeTrue($"an entry without purposes covers {purpose}");
        all.IsAllowed("relay", IPAddress.Parse("192.168.10.21"), NetworkPurposes.Smtp).Should().BeFalse("a single IP is a /32");
        all.IsAllowed("relay", IPAddress.Parse("192.168.10.20"), NetworkPurposes.Discovery).Should().BeFalse();
    }

    [Fact]
    public async Task Host_entries_match_the_requested_name_exactly_and_cidr_entries_the_resolved_address()
    {
        var list = Build(("erp.internal.local", new[] { "WEBHOOK" }), ("10.0.5.0/24", new[] { "AI" }));

        (await PublicNetworkGuard.ResolveAllowedAsync("erp.internal.local", NetworkPurposes.Webhook, list, default, Dns("10.20.0.4"))).Should().ContainSingle();
        (await PublicNetworkGuard.ResolveAllowedAsync("ERP.Internal.Local.", NetworkPurposes.Webhook, list, default, Dns("10.20.0.4"))).Should().ContainSingle();
        (await PublicNetworkGuard.ResolveAllowedAsync("erp.internal.local", NetworkPurposes.Messaging, list, default, Dns("10.20.0.4")))
            .Should().BeNull("the host is listed for WEBHOOK only");
        (await PublicNetworkGuard.ResolveAllowedAsync("api.erp.internal.local", NetworkPurposes.Webhook, list, default, Dns("10.20.0.4")))
            .Should().BeNull("host entries are exact, not suffixes");
        (await PublicNetworkGuard.ResolveAllowedAsync("llm.example.vn", NetworkPurposes.Ai, list, default, Dns("10.0.5.30"))).Should().ContainSingle();
        (await PublicNetworkGuard.ResolveAllowedAsync("10.0.5.31", NetworkPurposes.Ai, list, default)).Should().ContainSingle();
        (await PublicNetworkGuard.ResolveAllowedAsync("llm.example.vn", NetworkPurposes.Ai, list, default, Dns("8.8.8.8", "10.0.5.30")))
            .Should().HaveCount(2, "public plus allowlisted private");
        (await PublicNetworkGuard.ResolveAllowedAsync("public.example.vn", NetworkPurposes.Webhook, list, default, Dns("8.8.8.8"))).Should().ContainSingle();
    }

    [Fact]
    public async Task Dns_answer_with_a_private_address_for_a_host_that_is_not_listed_is_still_blocked()
    {
        var list = Build(("erp.internal.local", new[] { "WEBHOOK" }), ("10.0.5.0/24", new[] { "AI" }));
        (await PublicNetworkGuard.ResolveAllowedAsync("evil.example.com", NetworkPurposes.Webhook, list, default, Dns("10.20.0.4"))).Should().BeNull();
        (await PublicNetworkGuard.ResolveAllowedAsync("evil.example.com", NetworkPurposes.Webhook, list, default, Dns("10.0.5.30")))
            .Should().BeNull("the CIDR is allowlisted for AI, not WEBHOOK");
        (await PublicNetworkGuard.ResolveAllowedAsync("evil.example.com", NetworkPurposes.Ai, list, default, Dns("8.8.8.8", "192.168.1.1")))
            .Should().BeNull("one non-allowed address refuses the whole host");
        (await PublicNetworkGuard.ResolveAllowedAsync("printer.local", NetworkPurposes.Webhook, list, default, Dns("10.20.0.4")))
            .Should().BeNull("reserved names are resolved only when listed");
        (await PublicNetworkGuard.ResolvePublicAsync("erp.internal.local", default)).Should().BeNull("the public-only guard ignores the allowlist");
    }

    [Fact]
    public async Task Loopback_link_local_and_metadata_stay_blocked_even_for_a_listed_host()
    {
        var list = Build(("erp.internal.local", null), ("10.0.0.0/8", null), ("fd12:3456::/64", null));
        foreach (var ip in new[] { "127.0.0.1", "169.254.169.254", "169.254.10.1", "::1", "fe80::1", "fd00:ec2::254", "0.0.0.0", "::ffff:127.0.0.1",
                     "64:ff9b::a9fe:a9fe", "2002:a9fe:a9fe::1", "224.0.0.1" })
        {
            PrivateNetworkAllowlist.IsNeverAllowed(IPAddress.Parse(ip)).Should().BeTrue(ip);
            (await PublicNetworkGuard.ResolveAllowedAsync("erp.internal.local", NetworkPurposes.Webhook, list, default, Dns(ip))).Should().BeNull(ip);
        }
        list.IsAllowed("x", IPAddress.Parse("fd12:3456::10"), NetworkPurposes.Smtp).Should().BeTrue();
        list.IsAllowed("x", IPAddress.Parse("10.1.2.3"), NetworkPurposes.Messaging).Should().BeTrue();
    }

    [Theory]
    [InlineData("169.254.169.254", "metadata")] [InlineData("169.254.0.0/16", "link-local")] [InlineData("127.0.0.1", "loopback")]
    [InlineData("0.0.0.0/0", "everything")] [InlineData("fd00::/8", "contains fd00:ec2::254")] [InlineData("fd00:ec2::254", "metadata v6")]
    [InlineData("::1", "loopback v6")] [InlineData("fe80::/64", "link-local v6")] [InlineData("::ffff:0:0/96", "IPv4-mapped range")]
    [InlineData("localhost", "loopback name")] [InlineData("api.localhost", "loopback name")] [InlineData("*.corp.local", "wildcard")]
    [InlineData("http://erp.local", "url")] [InlineData("erp.local:8080", "port")] [InlineData("10.0.0.0/33", "bad prefix")] [InlineData("", "empty")]
    public void Dangerous_or_malformed_entries_are_rejected_at_startup(string target, string why) =>
        Errors((target, null)).Should().ContainSingle(why).Which.Should().StartWith("Network:PrivateAllowlist:0:");

    [Fact]
    public void Discovery_and_unknown_purposes_are_rejected_with_a_clear_message()
    {
        Errors(("10.0.5.0/24", new[] { "DISCOVERY" })).Should().ContainSingle().Which.Should().Contain("DISCOVERY cannot be allowlisted");
        Errors(("10.0.5.0/24", new[] { "FTP" })).Should().ContainSingle().Which.Should().Contain("unknown purpose 'FTP'");
        Errors(("10.0.0.0/8", null), ("erp.internal.local", new[] { "WEBHOOK", "SMTP" }), ("fd12:3456::/64", null), ("192.168.1.10", new[] { "MESSAGING" }))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Guarded_handler_names_the_allowlist_when_a_private_host_is_refused()
    {
        var list = Build(("10.0.5.0/24", new[] { "AI" }));
        using var client = new HttpClient(PublicNetworkGuard.CreateHandler(list, NetworkPurposes.Webhook));
        var act = () => client.GetAsync("http://10.0.5.1:81/");
        await act.Should().ThrowAsync<HttpRequestException>().WithMessage("*non-public*Network:PrivateAllowlist for WEBHOOK*");
    }

    [Fact]
    public async Task Startup_fails_with_a_clear_message_on_an_invalid_allowlist_and_binds_a_valid_one()
    {
        var bad = new AllowlistFactory(new Dictionary<string, string?>
        {
            ["Network:PrivateAllowlist:0:target"] = "169.254.169.254",
            ["Network:PrivateAllowlist:1:target"] = "10.0.5.0/24", ["Network:PrivateAllowlist:1:purposes:0"] = "DISCOVERY",
        });
        try
        {
            var act = () => bad.Server;
            act.Should().Throw<Exception>().Where(e => e.ToString().Contains("DISCOVERY cannot be allowlisted") && e.ToString().Contains("never-allowed"));
        }
        finally { await ((IAsyncLifetime)bad).DisposeAsync(); }

        var good = new AllowlistFactory(new Dictionary<string, string?>
        {
            ["Network:PrivateAllowlist:0:target"] = "10.0.5.0/24", ["Network:PrivateAllowlist:0:purposes:0"] = "INTEGRATION_CALLBACK",
            ["Network:PrivateAllowlist:0:purposes:1"] = "AI",
            ["Network:PrivateAllowlist:1:target"] = "erp.internal.local", ["Network:PrivateAllowlist:1:purposes:0"] = "WEBHOOK",
        });
        try
        {
            await good.InitializeAsync();
            var list = good.Services.GetRequiredService<PrivateNetworkAllowlist>();
            list.Entries.Should().HaveCount(2);
            list.IsAllowed("x", IPAddress.Parse("10.0.5.9"), NetworkPurposes.Ai).Should().BeTrue();
            list.HasHost("erp.internal.local", NetworkPurposes.Webhook).Should().BeTrue();
        }
        finally { await ((IAsyncLifetime)good).DisposeAsync(); }
    }

    private sealed class AllowlistFactory : CrmApiFactory
    {
        private readonly IDictionary<string, string?> _settings;
        public AllowlistFactory(IDictionary<string, string?> settings) => _settings = settings;
        protected override IDictionary<string, string?> ExtraSettings => _settings;
    }
}
