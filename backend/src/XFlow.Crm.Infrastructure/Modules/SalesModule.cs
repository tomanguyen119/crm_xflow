using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Sales module. Owned by the Sales module team; other modules must not edit this file.</summary>
public static class SalesModule
{
    public static IServiceCollection AddSalesModule(this IServiceCollection services, IConfiguration configuration)
    {
        return services;
    }
}
