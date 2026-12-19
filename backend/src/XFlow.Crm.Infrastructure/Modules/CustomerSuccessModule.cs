using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Ai.Tools;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.CustomerSuccess;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>Customer 360, installed base and customer success (health score, churn risk, upsell).</summary>
public static class CustomerSuccessModule
{
    public static IServiceCollection AddCustomerSuccessModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration.GetSection("CustomerSuccess").Get<CustomerSuccessOptions>() ?? new CustomerSuccessOptions());
        services.AddScoped<CustomerHealthService>();
        services.AddScoped<ProductUsageService>();
        services.AddScoped<Customer360Service>();
        services.AddScoped<UpsellService>();
        services.AddScoped<IDomainEventHandler, InstalledBaseSyncHandler>();
        services.AddScoped<IAgentTool, CustomerHealthTool>();

        services.AddActorOverride();
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<CustomerHealthWorker>();
        return services;
    }
}
