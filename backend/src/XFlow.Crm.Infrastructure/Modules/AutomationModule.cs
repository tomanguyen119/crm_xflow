using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Automation module. Owned by the Automation module team; other modules must not edit this file.</summary>
public static class AutomationModule
{
    public static IServiceCollection AddAutomationModule(this IServiceCollection services, IConfiguration configuration)
    {
        // background scopes run as the AUTOMATION / SYSTEM actor
        services.AddActorOverride();

        var automation = configuration.GetSection("Automation").Get<AutomationOptions>() ?? new AutomationOptions();
        var messaging = configuration.GetSection("Messaging").Get<MessagingOptions>() ?? new MessagingOptions();
        services.AddSingleton(automation);
        services.AddSingleton(messaging);
        services.AddSingleton<UnsubscribeKey>();

        // messaging
        services.AddScoped<IProviderSettingsStore, ProviderSettingsStore>();
        services.TryAddScoped<IEmailProvider, SmtpEmailProvider>();
        services.TryAddScoped<IZaloProvider, ZaloZnsProvider>();
        services.TryAddScoped<ISmsProvider, EsmsSmsProvider>();
        services.AddScoped<MessageService>();
        services.AddScoped<IMessageDispatcher>(sp => sp.GetRequiredService<MessageService>());
        services.AddScoped<IMessageService>(sp => sp.GetRequiredService<MessageService>());
        services.AddScoped<MessagingAdminService>();
        services.AddHttpClient(ZaloZnsProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(EsmsSmsProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));

        // automation engine
        services.AddSingleton<EntityContextLoader>();
        services.AddScoped<IWorkflowEngine, WorkflowEngine>();
        services.AddScoped<IEventDispatcher, EventDispatcher>();
        services.AddScoped<IDomainEventHandler, AutomationEventHandler>();
        services.AddScoped<IScheduledScanner, ScheduledScanner>();
        services.AddScoped<WorkflowAdminService>();
        services.TryAddScoped<IAiTextGenerator, AnthropicTextGenerator>();
        services.AddHttpClient(AnthropicTextGenerator.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(10));
        services.AddHttpClient(WorkflowEngine.WebhookHttpClient, c => c.Timeout = TimeSpan.FromSeconds(90))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = PublicOnlyConnectAsync,
            });

        if (configuration.GetValue("Workers:Enabled", true))
        {
            services.AddHostedService<AutomationDispatchWorker>();
            services.AddHostedService<AutomationSchedulerWorker>();
        }
        return services;
    }

    /// <summary>SSRF guard for workflow webhooks: only connect to public IP addresses.</summary>
    private static async ValueTask<Stream> PublicOnlyConnectAsync(SocketsHttpConnectionContext ctx, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
        var target = addresses.FirstOrDefault(IsPublic)
                     ?? throw new HttpRequestException($"Webhook host '{ctx.DnsEndPoint.Host}' does not resolve to a public address");
        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(target, ctx.DnsEndPoint.Port), ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC);
        var b = ip.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                 || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224);
    }
}
