using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Email;

/// <summary>Email platform services (registered by the automation/messaging module).</summary>
public static class EmailPlatformModule
{
    public static IServiceCollection AddEmailPlatform(this IServiceCollection services, IConfiguration configuration)
    {
        var opt = configuration.GetSection("Email").Get<EmailPlatformOptions>() ?? new EmailPlatformOptions();
        if (opt.WebhookToleranceMinutes is < 1 or > 1440) throw new InvalidOperationException("Email:WebhookToleranceMinutes must be 1..1440");
        services.AddSingleton(opt);
        services.AddScoped<SmtpEmailProvider>();
        services.AddScoped<IEmailApiProvider, SendGridEmailProvider>();
        services.AddScoped<IEmailApiProvider, SesEmailProvider>();
        services.AddScoped<IEmailApiProvider, MailgunEmailProvider>();
        services.AddScoped<SendingDomainStore>();
        // the application's IEmailProvider routes each message to the provider of its sending domain (SMTP when none is registered)
        services.TryAddScoped<IEmailProvider, EmailProviderRouter>();
        services.TryAddSingleton<IDnsLookup, DnsClientLookup>();
        services.TryAddSingleton<ISnsCertificateSource, HttpSnsCertificateSource>();
        services.AddScoped<SendingDomainService>();
        services.AddScoped<SuppressionService>();
        services.AddScoped<EmailWebhookService>();
        services.AddScoped<EmailAiComposer>();
        services.AddScoped<EmailTemplateTester>();
        // provider API base URLs are administrator-configurable: connect-time public-address guard, no redirects
        services.AddHttpClient(EmailProviders.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Messaging));
        return services;
    }
}
