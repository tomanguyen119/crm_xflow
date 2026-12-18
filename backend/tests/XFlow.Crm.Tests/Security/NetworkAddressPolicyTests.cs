using System.Net;
using FluentAssertions;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Discovery.Connectors;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Modules;

namespace XFlow.Crm.Tests.Security;

public class NetworkAddressPolicyTests
{
    [Theory]
    // IPv4 special-purpose ranges
    [InlineData("0.0.0.0")] [InlineData("0.1.2.3")] [InlineData("10.0.0.1")] [InlineData("100.64.0.1")] [InlineData("100.127.255.254")]
    [InlineData("127.0.0.1")] [InlineData("169.254.169.254")] [InlineData("172.16.0.1")] [InlineData("172.31.255.255")]
    [InlineData("192.0.0.8")] [InlineData("192.0.2.1")] [InlineData("192.88.99.1")] [InlineData("192.168.1.1")] [InlineData("198.18.0.1")]
    [InlineData("198.19.255.1")] [InlineData("198.51.100.7")] [InlineData("203.0.113.9")] [InlineData("224.0.0.1")] [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    // IPv6 special-purpose ranges
    [InlineData("::")] [InlineData("::1")] [InlineData("fe80::1")] [InlineData("fec0::1")] [InlineData("fc00::1")] [InlineData("fd12:3456::1")]
    [InlineData("ff02::1")] [InlineData("100::1")] [InlineData("2001:db8::1")] [InlineData("3fff::1")] [InlineData("2001:2::1")] [InlineData("2001:10::1")]
    // IPv4 embedded in IPv6
    [InlineData("::ffff:127.0.0.1")] [InlineData("::ffff:10.0.0.1")] [InlineData("::ffff:169.254.169.254")]
    [InlineData("::127.0.0.1")] [InlineData("::8.8.8.8")]                                   // IPv4-compatible (deprecated) – always refused
    [InlineData("64:ff9b::127.0.0.1")] [InlineData("64:ff9b::a9fe:a9fe")] [InlineData("64:ff9b::10.1.1.1")] // NAT64 to an internal address
    [InlineData("64:ff9b:1::8.8.8.8")]                                                      // local-use NAT64 – refused
    [InlineData("2002:7f00:1::1")] [InlineData("2002:a00:1::1")] [InlineData("2002:a9fe:a9fe::1")] // 6to4 with internal IPv4
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")] [InlineData("2001::1")]            // Teredo – refused
    [InlineData("::ffff:0:a00:1")]                                                          // SIIT translated
    public void Non_public_addresses_are_refused(string ip) =>
        NetworkAddressPolicy.IsPublic(IPAddress.Parse(ip)).Should().BeFalse(ip);

    [Theory]
    [InlineData("8.8.8.8")] [InlineData("1.1.1.1")] [InlineData("113.160.1.1")] [InlineData("172.32.0.1")] [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")] [InlineData("2001:4860:4860::8888")] [InlineData("2402:800::1")]
    [InlineData("::ffff:8.8.8.8")] [InlineData("64:ff9b::8.8.8.8")] [InlineData("2002:808:808::1")]
    public void Public_addresses_are_allowed(string ip) =>
        NetworkAddressPolicy.IsPublic(IPAddress.Parse(ip)).Should().BeTrue(ip);

    [Fact]
    public void All_guards_share_the_same_policy()
    {
        foreach (var ip in new[] { "64:ff9b::7f00:1", "2002:7f00:1::1", "::127.0.0.1", "2001::1", "8.8.8.8", "::ffff:8.8.8.8" })
        {
            var a = IPAddress.Parse(ip);
            DnsNetworkGuard.IsPublic(a).Should().Be(NetworkAddressPolicy.IsPublic(a), ip);
            AutomationModule.IsPublic(a).Should().Be(NetworkAddressPolicy.IsPublic(a), ip);
        }
    }

    [Theory]
    [InlineData("localhost")] [InlineData("api.localhost")] [InlineData("printer.local")] [InlineData("db.internal")] [InlineData("nas.home.arpa")]
    [InlineData("127.0.0.1")] [InlineData("169.254.169.254")] [InlineData("::1")] [InlineData("64:ff9b::7f00:1")]
    public async Task Resolver_refuses_internal_hosts(string host) =>
        (await PublicNetworkGuard.ResolvePublicAsync(host, default)).Should().BeNull(host);

    [Fact]
    public async Task Resolver_accepts_public_literals() =>
        (await PublicNetworkGuard.ResolvePublicAsync("8.8.8.8", default)).Should().ContainSingle();
}
