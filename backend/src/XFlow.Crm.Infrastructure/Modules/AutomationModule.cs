using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Automation module. Owned by the Automation module team; other modules must not edit this file.</summary>
public static class AutomationModule
{
    public static IServiceCollection AddAutomationModule(this IServiceCollection services, IConfiguration configuration)
    {
        return services;
    }
}
