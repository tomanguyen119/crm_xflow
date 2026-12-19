using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Email;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Automation module. Owned by the Automation module team; other modules must not edit this file.</summary>
public static class AutomationModule
{
    public static IServiceCollection AddAutomationModule(this IServiceCollection services, IConfiguration configuration)
    {
        // background scopes run as the AUTOMATION / SYSTEM actor
        services.AddActorOverride();
        // events published by module services inside a workflow action carry the execution's causation depth
        services.AddCausationOverride();

        var automation = configuration.GetSection("Automation").Get<AutomationOptions>() ?? new AutomationOptions();
        var messaging = configuration.GetSection("Messaging").Get<MessagingOptions>() ?? new MessagingOptions();
        services.AddSingleton(automation);
        services.AddSingleton(messaging);
        services.AddSingleton<UnsubscribeKey>();

        // messaging
        services.AddScoped<IProviderSettingsStore, ProviderSettingsStore>();
        services.AddEmailPlatform(configuration); // IEmailProvider = sending-domain router over SMTP / SendGrid / SES / Mailgun
        services.TryAddScoped<IZaloProvider, ZaloZnsProvider>();
        // SMS: adapters (eSMS.vn, SpeedSMS) behind the router that picks the active one (messaging.sms.routing)
        services.AddScoped<EsmsSmsProvider>();
        services.AddScoped<ISmsProviderAdapter>(sp => sp.GetRequiredService<EsmsSmsProvider>());
        services.AddScoped<ISmsProviderAdapter, SpeedSmsProvider>();
        services.TryAddScoped<ISmsProvider, SmsProviderRouter>();
        services.AddScoped<SmsRoutingService>();
        services.AddScoped<MessageService>();
        services.AddScoped<IMessageDispatcher>(sp => sp.GetRequiredService<MessageService>());
        services.AddScoped<IMessageService>(sp => sp.GetRequiredService<MessageService>());
        services.AddScoped<MessagingAdminService>();
        // provider endpoints are administrator-configurable: connect-time public-address guard, no redirects
        services.AddHttpClient(ZaloZnsProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Messaging));
        services.AddHttpClient(EsmsSmsProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Messaging));
        services.AddHttpClient(SpeedSmsProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Messaging));

        // automation engine
        services.AddSingleton<EntityContextLoader>();
        services.AddScoped<IWorkflowEngine, WorkflowEngine>();
        services.AddScoped<IEventDispatcher, EventDispatcher>();
        services.AddScoped<IDomainEventHandler, AutomationEventHandler>();
        services.AddScoped<IScheduledScanner, ScheduledScanner>();
        services.AddScoped<WorkflowAdminService>();
        services.AddScoped<WorkflowActionRunner>();
        services.AddScoped<CampaignNodeRunner>();
        services.AddScoped<CampaignNodeAdminService>();
        services.AddScoped<WorkflowReminderDispatcher>();
        services.TryAddScoped<IAiTextGenerator, AnthropicTextGenerator>();
        services.AddHttpClient(AnthropicTextGenerator.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(10))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Ai)); // baseUrl is configurable: SSRF guard
        services.AddHttpClient(WorkflowEngine.WebhookHttpClient, c => c.Timeout = TimeSpan.FromSeconds(90))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Webhook));

        if (configuration.GetValue("Workers:Enabled", true))
        {
            services.AddHostedService<AutomationDispatchWorker>();
            services.AddHostedService<AutomationSchedulerWorker>();
        }
        return services;
    }

    /// <summary>Shared SSRF address policy (<see cref="NetworkAddressPolicy"/>), kept for callers of the automation module.</summary>
    public static bool IsPublic(IPAddress ip) => NetworkAddressPolicy.IsPublic(ip);
}
