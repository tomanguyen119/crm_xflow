using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Messaging.ZaloSms;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>
/// DI registration for the Zalo OA &amp; SMS package: OA connection (OAuth + token refresh worker), ZNS templates, provider callbacks
/// (delivery reports, inbound replies), OTP, monthly SMS budget and customer reminders. Must be registered after the automation module.
/// </summary>
public static class ZaloSmsModule
{
    public static IServiceCollection AddZaloSmsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration.GetSection("ZaloSms").Get<ZaloSmsOptions>() ?? new ZaloSmsOptions());
        services.AddSingleton<ZaloSmsKeys>();
        services.AddScoped<ZaloOaService>();
        services.AddScoped<IZaloAccessTokenSource>(sp => sp.GetRequiredService<ZaloOaService>());
        services.AddScoped<ZnsTemplateValidator>();
        services.AddScoped<ZnsTemplateService>();
        services.AddScoped<SmsBudgetService>();
        services.AddScoped<ISmsBudgetGuard>(sp => sp.GetRequiredService<SmsBudgetService>());
        services.AddScoped<MessagingCallbackService>();
        services.AddScoped<OtpService>();
        services.AddScoped<CustomerReminderService>();
        services.AddScoped<ZaloNoticeWorkflowService>();
        // OAuth / template endpoints are administrator-configurable: connect-time public-address guard, no redirects
        services.AddHttpClient(ZaloOaService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Messaging));
        services.AddHttpClient(ZnsTemplateService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Messaging));
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<ZaloOaTokenWorker>();
        return services;
    }
}
