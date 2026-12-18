using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>
/// Marketing campaigns &amp; segments. Depends on the Automation/Messaging module (IMessageDispatcher, IProviderSettingsStore,
/// MessagingOptions), so it must be registered after AddAutomationModule.
/// </summary>
public static class MarketingModule
{
    public static IServiceCollection AddMarketingModule(this IServiceCollection services, IConfiguration configuration)
    {
        var opt = configuration.GetSection("Marketing").Get<MarketingOptions>() ?? new MarketingOptions();
        if (opt.ApprovalThreshold < 0) throw new InvalidOperationException("Marketing:ApprovalThreshold must be >= 0");
        if (opt.MaxAudience < 1) throw new InvalidOperationException("Marketing:MaxAudience must be >= 1");
        services.AddSingleton(opt);
        services.AddSingleton<CampaignTrackingKey>();
        services.AddScoped<PublicUrlResolver>();
        services.AddScoped<SegmentService>();
        services.AddScoped<CampaignService>();
        services.AddScoped<CampaignSender>();
        services.AddScoped<CampaignTrackingService>();
        services.AddScoped<MessageReplyService>();
        services.AddActorOverride();
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<CampaignSendWorker>();
        return services;
    }
}
