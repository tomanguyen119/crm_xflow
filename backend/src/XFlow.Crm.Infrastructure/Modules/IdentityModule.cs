using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Identity module. Owned by the Identity module team; other modules must not edit this file.</summary>
public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        return services;
    }
}
