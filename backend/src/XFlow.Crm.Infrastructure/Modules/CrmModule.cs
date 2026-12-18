using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Crm module. Owned by the Crm module team; other modules must not edit this file.</summary>
public static class CrmModule
{
    public static IServiceCollection AddCrmModule(this IServiceCollection services, IConfiguration configuration)
    {
        return services;
    }
}
