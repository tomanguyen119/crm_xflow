using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Email;

/// <summary>
/// The application's <see cref="IEmailProvider"/>: resolves the sender (explicit From, else the default sending domain) and hands the
/// message to the provider chosen for that sending domain (SMTP / SendGrid / SES / Mailgun). Senders without a registered domain use SMTP.
/// </summary>
public sealed class EmailProviderRouter : IEmailProvider
{
    private readonly SmtpEmailProvider _smtp;
    private readonly IEnumerable<IEmailApiProvider> _apis;
    private readonly SendingDomainStore _domains;
    private readonly ILogger<EmailProviderRouter> _log;

    public EmailProviderRouter(SmtpEmailProvider smtp, IEnumerable<IEmailApiProvider> apis, SendingDomainStore domains, ILogger<EmailProviderRouter> log)
    { _smtp = smtp; _apis = apis; _domains = domains; _log = log; }

    public async Task<ProviderSendResult> SendAsync(EmailEnvelope email, CancellationToken ct = default)
    {
        var route = await _domains.ResolveAsync(email.FromEmail, ct);
        var routed = email with
        {
            FromEmail = route.FromEmail ?? email.FromEmail,
            FromName = email.FromName ?? route.FromName,
            ReplyTo = email.ReplyTo ?? route.ReplyTo,
        };
        if (route.Provider == EmailProviders.Smtp) return await _smtp.SendAsync(routed, ct);
        var api = _apis.FirstOrDefault(a => a.Code == route.Provider)
                  ?? throw new ProviderNotConfiguredException($"Email provider {route.Provider} is not available");
        _log.LogDebug("Email to {To} routed to {Provider} as {From}", email.To, route.Provider, routed.FromEmail);
        return await api.SendAsync(routed, ct);
    }
}
