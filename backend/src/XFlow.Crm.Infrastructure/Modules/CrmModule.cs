using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Crm;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Crm module. Owned by the Crm module team; other modules must not edit this file.</summary>
public static class CrmModule
{
    public static IServiceCollection AddCrmModule(this IServiceCollection services, IConfiguration configuration)
    {
        // Cross-module contracts implemented by CRM
        services.AddScoped<ILeadIntakeService, LeadIntakeService>();
        services.AddScoped<ITaskWriter, TaskWriter>();

        // CRM services
        services.AddScoped<ILeadAssignmentService, LeadAssignmentService>();
        services.AddScoped<LeadService>();
        services.AddScoped<LeadImportService>();
        services.AddScoped<CustomerService>();
        services.AddScoped<CustomerAddressService>();
        services.AddScoped<ContactService>();
        services.AddScoped<OpportunityService>();
        services.AddScoped<ActivityService>();
        services.AddScoped<TaskService>();
        return services;
    }
}
