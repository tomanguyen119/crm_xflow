using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Integration module. Owned by the Integration module team; other modules must not edit this file.</summary>
public static class IntegrationModule
{
    public static IServiceCollection AddIntegrationModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<IntegrationOptions>(configuration.GetSection("Integration"));
        var timeout = configuration.GetValue("Integration:CallbackTimeoutSeconds", 10);

        services.AddSingleton<IntegrationRateLimiter>();
        services.AddSingleton(configuration.GetSection("Integration:OAuth").Get<IntegrationOAuthOptions>() ?? new IntegrationOAuthOptions());
        services.AddScoped<IntegrationOAuthService>();
        services.AddScoped<IntegrationAuthenticator>();
        services.AddScoped<IntegrationRequestLog>();
        services.AddScoped<IntegrationInboundService>();
        services.AddScoped<IntegrationAdminService>();
        services.AddScoped<SyncDeliveryService>();
        services.AddScoped<IDomainEventHandler, IntegrationSyncHandler>();
        services.AddHttpClient(SyncDeliveryService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(Math.Clamp(timeout, 1, 60)))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.IntegrationCallback)); // admin-configurable: SSRF guard
        services.AddHostedService<SyncDeliveryWorker>();
        services.AddScoped<TrialService>();
        services.AddScoped<LicenseActivationService>();
        services.AddHostedService<IntegrationExtrasWorker>();
        return services;
    }
}
