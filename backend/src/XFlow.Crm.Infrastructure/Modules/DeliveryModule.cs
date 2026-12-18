using XFlow.Crm.Core.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>Customer delivery: deployment projects (WBS/Gantt/approvals), customer portal and support desk (tickets/SLA/CR/KB).</summary>
public static class DeliveryModule
{
    public static IServiceCollection AddDeliveryModule(this IServiceCollection services, IConfiguration configuration)
    {
        var opt = configuration.GetSection("Delivery").Get<DeliveryOptions>() ?? new DeliveryOptions();
        services.AddSingleton(opt);
        services.AddSingleton(sp => new SlaCalculator(sp.GetRequiredService<IHolidayCalendar>()));
        services.AddScoped<ProjectService>();
        services.AddScoped<IProjectHolidayNotifier>(sp => sp.GetRequiredService<ProjectService>());
        services.AddScoped<SupportService>();
        services.AddScoped<PortalService>();
        services.AddScoped<DeliveryDashboardService>();
        services.AddScoped<PortalProjectOverviewService>();
        services.AddScoped<IDomainEventHandler, DeploymentReadyHandler>();
        services.AddScoped<IDomainEventHandler, DeploymentConditionHandler>();
        services.AddScoped<SlaHolidayRecalculator>();
        services.AddScoped<ISlaHolidayRecalculator>(sp => sp.GetRequiredService<SlaHolidayRecalculator>());
        services.AddScoped<IDomainEventHandler, SlaRecalculationHandler>();

        // attachments: customers may upload project data and ticket evidence through the portal (virus-scanned by FileService)
        // project files follow project access (ALL scope, PM or member) – the same rule as ProjectService
        services.AddSingleton(new FileEntityDefinition("PROJECT", "prj.Projects", ProjectPermissions.View, ProjectPermissions.Manage,
            null, "e.CustomerId", CustomerCanUpload: true, StaffAccess: u => ProjectService.StaffAccessFilter(u, "e")));
        // tickets are visible to all support-capable staff by design (tickets.view, no data scope): their files follow the ticket
        services.AddSingleton(new FileEntityDefinition("TICKET", "sup.Tickets", SupportPermissions.TicketsView, SupportPermissions.TicketsManage,
            null, "e.CustomerId", CustomerCanUpload: true));

        services.AddActorOverride();
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<SlaScanWorker>();
        return services;
    }
}
