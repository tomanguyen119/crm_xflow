using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Workspace;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>
/// DI registration for the user workspace & administration module: notification centre and preferences, sign-in sessions,
/// global search, calendar reminders, lead-scoring rules and data retention.
/// </summary>
public static class WorkspaceModule
{
    public static IServiceCollection AddWorkspaceModule(this IServiceCollection services, IConfiguration configuration)
    {
        var opt = configuration.GetSection("Workspace").Get<WorkspaceOptions>() ?? new WorkspaceOptions();
        services.AddSingleton(opt);
        services.AddMemoryCache();
        services.AddScoped<WorkspaceSettingsStore>();
        services.AddScoped<ReminderSettingsService>();
        services.AddScoped<NotificationCenterService>();
        services.AddScoped<IDomainEventHandler, NotificationEmailHandler>();
        services.AddSingleton<SessionStateCache>();
        services.AddScoped<SessionService>();
        services.AddScoped<GlobalSearchService>();
        services.AddSingleton<LeadScoringConfigProvider>();
        services.AddSingleton<ILeadScoringConfigProvider>(sp => sp.GetRequiredService<LeadScoringConfigProvider>());
        services.AddScoped<LeadScoringSettingsService>();
        services.AddScoped<DataRetentionService>();
        services.AddScoped<WorkspaceReminderScanner>();

        // access tokens of revoked sessions (logout, "sign out other devices", admin revoke) stop working
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, SessionTokenValidator.Attach);

        if (configuration.GetValue("Workers:Enabled", true))
        {
            services.AddHostedService<WorkspaceReminderWorker>();
            services.AddHostedService<DataRetentionWorker>();
        }
        return services;
    }
}
