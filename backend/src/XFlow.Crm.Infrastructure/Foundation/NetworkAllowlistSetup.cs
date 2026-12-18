using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Security;

namespace XFlow.Crm.Infrastructure.Foundation;

/// <summary>
/// <c>Network</c> configuration section. <c>Network:PrivateAllowlist</c> lists the private destinations an on-premise install
/// may reach, each an exact host name or a CIDR, optionally restricted to purposes:
/// <code>"Network": { "PrivateAllowlist": [ { "target": "10.0.5.0/24", "purposes": ["INTEGRATION_CALLBACK","AI"] },
///                                          { "target": "erp.internal.local", "purposes": ["WEBHOOK"] } ] }</code>
/// Environment variables: <c>Network__PrivateAllowlist__0__target=10.0.5.0/24</c>, <c>Network__PrivateAllowlist__0__purposes__0=AI</c>.
/// </summary>
public sealed class NetworkOptions
{
    public List<PrivateAllowlistEntryOptions> PrivateAllowlist { get; set; } = new();

    internal (PrivateNetworkAllowlist? Allowlist, IReadOnlyList<string> Errors) Build() =>
        Core.Security.PrivateNetworkAllowlist.Create(PrivateAllowlist.Select(e => (e.Target, (IEnumerable<string>?)e.Purposes)));
}

public sealed class PrivateAllowlistEntryOptions
{
    /// <summary>Exact host name (e.g. erp.company.local) or CIDR / single IP (e.g. 10.0.5.0/24, 10.0.5.20, fd12:3456::/64).</summary>
    public string? Target { get; set; }
    /// <summary>INTEGRATION_CALLBACK, AI, WEBHOOK, MESSAGING, SMTP. Empty = all of them. DISCOVERY is refused.</summary>
    public List<string>? Purposes { get; set; }
}

/// <summary>Startup validation (ValidateOnStart): the API refuses to start with an invalid or dangerous allowlist entry.</summary>
public sealed class NetworkOptionsValidator : IValidateOptions<NetworkOptions>
{
    public ValidateOptionsResult Validate(string? name, NetworkOptions options)
    {
        var (_, errors) = options.Build();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Logs the effective allowlist once at startup (targets and purposes only: there is nothing secret in it).</summary>
public sealed class NetworkAllowlistStartupLog : IHostedService
{
    private readonly PrivateNetworkAllowlist _allowlist;
    private readonly IConfiguration _cfg;
    private readonly IHostEnvironment _env;
    private readonly ILogger<NetworkAllowlistStartupLog> _log;
    public NetworkAllowlistStartupLog(PrivateNetworkAllowlist allowlist, IConfiguration cfg, IHostEnvironment env, ILogger<NetworkAllowlistStartupLog> log)
    { _allowlist = allowlist; _cfg = cfg; _env = env; _log = log; }

    /// <summary>The legacy switch (SMTP to any address, loopback included) is only honoured on developer machines and in tests.</summary>
    public static bool LegacySmtpSwitchAllowed(IHostEnvironment env) => env.IsDevelopment() || env.IsEnvironment("Testing");

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_allowlist.Entries.Count == 0)
            _log.LogInformation("Network:PrivateAllowlist is empty: outbound integrations, AI, webhooks, messaging and SMTP reach public addresses only");
        else
            _log.LogInformation("Network:PrivateAllowlist effective entries ({Count}): {Entries}. Loopback, link-local and metadata addresses stay blocked",
                _allowlist.Entries.Count, string.Join("; ", _allowlist.Entries.Select(e => e.ToString())));
        if (_cfg.GetValue("Messaging:AllowPrivateSmtpHosts", false))
        {
            if (!LegacySmtpSwitchAllowed(_env))
                throw new InvalidOperationException(
                    "Messaging:AllowPrivateSmtpHosts=true is no longer supported outside Development: it let SMTP connect to any address, " +
                    "including loopback and cloud metadata. Remove it and allowlist the on-premise relay instead, e.g. " +
                    "Network__PrivateAllowlist__0__target=10.0.5.25 and Network__PrivateAllowlist__0__purposes__0=SMTP (DEPLOYMENT_GUIDE.md §1.1).");
            _log.LogWarning("Messaging:AllowPrivateSmtpHosts=true ({Environment} only): SMTP may connect to any address", _env.EnvironmentName);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static class NetworkAllowlistSetup
{
    /// <summary>Binds and validates Network:PrivateAllowlist (at startup) and registers the <see cref="PrivateNetworkAllowlist"/> singleton.</summary>
    public static IServiceCollection AddPrivateNetworkAllowlist(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NetworkOptions>().Bind(configuration.GetSection("Network")).ValidateOnStart();
        services.AddSingleton<IValidateOptions<NetworkOptions>, NetworkOptionsValidator>();
        services.AddSingleton(sp =>
        {
            var (allowlist, errors) = sp.GetRequiredService<IOptions<NetworkOptions>>().Value.Build();
            return allowlist ?? throw new OptionsValidationException("Network", typeof(NetworkOptions), errors);
        });
        services.AddHostedService<NetworkAllowlistStartupLog>();
        return services;
    }
}
