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
    /// <summary>Customer of a project comment, only when the customer may see the comment (public, general or on a customer-visible task).</summary>
    private const string ProjectCommentCustomerSql = @"(SELECT pc.CustomerId FROM prj.Projects pc WHERE pc.Id = e.ProjectId AND pc.IsDeleted = 0 AND e.IsInternal = 0
  AND (e.TaskId IS NULL OR EXISTS (SELECT 1 FROM prj.ProjectTasks tk WHERE tk.Id = e.TaskId AND tk.IsDeleted = 0 AND tk.IsCustomerVisible = 1)))";

    public static IServiceCollection AddDeliveryModule(this IServiceCollection services, IConfiguration configuration)
    {
        var opt = configuration.GetSection("Delivery").Get<DeliveryOptions>() ?? new DeliveryOptions();
        services.AddSingleton(opt);
        services.AddSingleton(sp => new SlaCalculator(sp.GetRequiredService<IHolidayCalendar>()));
        services.AddScoped<ProjectService>();
        services.AddScoped<ProjectDocumentService>();
        services.AddScoped<IProjectHolidayNotifier>(sp => sp.GetRequiredService<ProjectService>());
        services.AddScoped<SupportService>();
        services.AddScoped<SupportSlaService>();
        services.AddScoped<BugService>();
        services.AddScoped<PortalService>();
        services.AddScoped<ProjectMeetingService>();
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
            null, "e.CustomerId", CustomerCanUpload: true, StaffAccess: u => ProjectService.StaffAccessFilter(u, "e"),
            FileAccess: u => ProjectDocumentService.DocumentAccessFilter(u, "f")));
        // meeting minutes follow the meeting's project access; portal users only for customer-visible meetings of their company
        services.AddSingleton(new FileEntityDefinition(ProjectMeetingService.EntityType, "prj.ProjectMeetings", ProjectPermissions.View, ProjectPermissions.Manage,
            null, "(SELECT p.CustomerId FROM prj.Projects p WHERE p.Id = e.ProjectId AND p.IsDeleted = 0 AND e.IsCustomerVisible = 1)",
            StaffAccess: u => { var (sql, prm) = ProjectService.StaffAccessFilter(u, "p"); return ($"EXISTS (SELECT 1 FROM prj.Projects p WHERE p.Id = e.ProjectId AND p.IsDeleted = 0 AND {sql})", prm); }));
        // tickets are visible to all support-capable staff by design (tickets.view, no data scope): their files follow the ticket
        services.AddSingleton(new FileEntityDefinition("TICKET", "sup.Tickets", SupportPermissions.TicketsView, SupportPermissions.TicketsManage,
            null, "e.CustomerId", CustomerCanUpload: true));

        // comment attachments (images/video/documents in project discussions and ticket conversations) follow their comment:
        //  - staff: the parent's access rule (project access / tickets.view); only the comment's author may attach or remove files
        //  - customers: only comments of their own company's project/ticket that they can see (public, on a customer-visible task)
        //  - internal comments' files are never customer-visible; infected uploads are refused
        services.AddSingleton(new FileEntityDefinition("PROJECT_COMMENT", "prj.ProjectComments", ProjectPermissions.View, ProjectPermissions.View,
            null, ProjectCommentCustomerSql, CustomerCanUpload: true,
            StaffAccess: u =>
            {
                var (sql, p) = ProjectService.StaffAccessFilter(u, "pc");
                return ($"EXISTS (SELECT 1 FROM prj.Projects pc WHERE pc.Id = e.ProjectId AND pc.IsDeleted = 0 AND {sql})", p);
            },
            AuthorSql: "e.AuthorUserId", CustomerVisibleSql: "e.IsInternal = 0", RejectInfected: true));
        services.AddSingleton(new FileEntityDefinition("TICKET_COMMENT", "sup.TicketComments", SupportPermissions.TicketsView, SupportPermissions.TicketsView,
            null, "(SELECT tc.CustomerId FROM sup.Tickets tc WHERE tc.Id = e.TicketId AND tc.IsDeleted = 0 AND e.IsInternal = 0)", CustomerCanUpload: true,
            StaffAccess: _ => ("EXISTS (SELECT 1 FROM sup.Tickets tc WHERE tc.Id = e.TicketId AND tc.IsDeleted = 0)", new Dapper.DynamicParameters()),
            AuthorSql: "e.AuthorUserId", CustomerVisibleSql: "e.IsInternal = 0", RejectInfected: true));

        services.AddActorOverride();
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<SlaScanWorker>();
        return services;
    }
}
