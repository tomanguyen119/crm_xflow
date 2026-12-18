using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Renewals;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for renewal management (service terms, renewal cases, reminder cycle, renewal outcome handler).
/// The time-based part (IRenewalScanner) is driven by the automation ScheduledScanner.</summary>
public static class RenewalsModule
{
    public static IServiceCollection AddRenewalsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<RenewalEngine>();
        services.AddScoped<IRenewalScanner, RenewalScanner>();
        services.AddScoped<IRenewalSettingsService, RenewalSettingsService>();
        services.AddScoped<IServiceTermService, ServiceTermService>();
        services.AddScoped<IRenewalService, RenewalService>();
        services.AddScoped<IDomainEventHandler, RenewalOutcomeHandler>();
        return services;
    }
}
