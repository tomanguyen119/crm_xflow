using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Tests.Security;

/// <summary>Messaging:AllowPrivateSmtpHosts (SMTP to any address) is refused at startup outside Development / Testing.</summary>
public class LegacySmtpSwitchTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static Task StartAsync(string environment, bool legacySwitch)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:AllowPrivateSmtpHosts"] = legacySwitch ? "true" : "false"
        }).Build();
        var allowlist = PrivateNetworkAllowlist.Create(Array.Empty<(string?, IEnumerable<string>?)>()).Allowlist!;
        return new NetworkAllowlistStartupLog(allowlist, cfg, new Env(environment), NullLogger<NetworkAllowlistStartupLog>.Instance)
            .StartAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task The_switch_stops_the_api_outside_development(string environment)
    {
        var start = () => StartAsync(environment, true);
        (await start.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("Network__PrivateAllowlist");
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    [InlineData("Production", false)]
    public async Task Development_tests_and_installs_without_the_switch_start_normally(string environment, bool legacySwitch) =>
        await StartAsync(environment, legacySwitch);
}
