using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>
/// Lead intake enrichment (assignment rules, enrichment log, duplicate merge) and nurture sequences. Depends on the Marketing module
/// (CampaignTrackingKey, PublicUrlResolver, MarketingOptions) and the Automation/Messaging module (IMessageDispatcher), so register it after them.
/// </summary>
public static class LeadNurtureModule
{
    public static IServiceCollection AddLeadNurtureModule(this IServiceCollection services, IConfiguration configuration)
    {
        var opt = configuration.GetSection("Nurture").Get<NurtureOptions>() ?? new NurtureOptions();
        if (opt.MaxPerPass < 1 || opt.MaxAutoEnrollPerPass < 1) throw new InvalidOperationException("Nurture:MaxPerPass and Nurture:MaxAutoEnrollPerPass must be >= 1");
        services.AddSingleton(opt);
        services.AddScoped<LeadAssignmentRuleService>();
        services.AddScoped<LeadMergeService>();
        services.AddSingleton<NurtureTrackingKey>();
        services.AddScoped<NurtureService>();
        services.AddScoped<NurtureEngine>();
        services.AddScoped<NurtureTrackingService>();
        services.AddScoped<IDomainEventHandler, NurtureEventHandler>();
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<NurtureWorker>();
        return services;
    }
}
