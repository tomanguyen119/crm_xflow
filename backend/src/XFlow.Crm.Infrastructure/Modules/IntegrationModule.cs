using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Integration module. Owned by the Integration module team; other modules must not edit this file.</summary>
public static class IntegrationModule
{
    public static IServiceCollection AddIntegrationModule(this IServiceCollection services, IConfiguration configuration)
    {
        return services;
    }
}
