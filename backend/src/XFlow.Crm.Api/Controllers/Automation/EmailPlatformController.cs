using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Email;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Api.Controllers.Automation;

public sealed class DesignRenderInput
{
    public JsonElement? Design { get; set; }
    public string? Language { get; set; }
}

/// <summary>Email platform: providers, sending domains, suppression list, delivery events, designer, AI content, template test send.</summary>
[ApiController]
[Route("api/v1/email")]
public sealed class EmailPlatformController : ControllerBase
{
    private readonly SendingDomainService _domains;
    private readonly SuppressionService _suppressions;
    private readonly EmailWebhookService _events;
    private readonly IProviderSettingsStore _settings;

    public EmailPlatformController(SendingDomainService domains, SuppressionService suppressions, EmailWebhookService events, IProviderSettingsStore settings)
    { _domains = domains; _suppressions = suppressions; _events = events; _settings = settings; }

    /// <summary>Email provider settings (SMTP + API providers), secrets masked. Save / test through /api/v1/messaging/providers/{channel}.</summary>
    [HttpGet("providers"), HasPermission(Permissions.MessagingManage)]
    public async Task<IReadOnlyList<object>> Providers(CancellationToken ct)
    {
        var list = new List<object>();
        foreach (var s in new[] { ProviderSchemas.Email }.Concat(ProviderSchemas.EmailApi)) list.Add(await _settings.GetMaskedAsync(s, ct));
        return list;
    }

    // ---------------------------------------------------------------- sending domains
    [HttpGet("domains"), HasPermission(Permissions.MessagingManage)]
    public Task<IReadOnlyList<SendingDomainItem>> Domains(CancellationToken ct) => _domains.ListAsync(ct);

    [HttpGet("domains/{id:long}"), HasPermission(Permissions.MessagingManage)]
    public Task<SendingDomainItem> Domain(long id, CancellationToken ct) => _domains.GetAsync(id, ct);

    [HttpPost("domains"), HasPermission(Permissions.MessagingManage)]
    public async Task<ActionResult<SendingDomainItem>> CreateDomain([FromBody] SendingDomainInput input, CancellationToken ct)
    {
        var d = await _domains.CreateAsync(input, ct);
        return CreatedAtAction(nameof(Domain), new { id = d.Id }, d);
    }

    [HttpPut("domains/{id:long}"), HasPermission(Permissions.MessagingManage)]
    public Task<SendingDomainItem> UpdateDomain(long id, [FromBody] SendingDomainInput input, CancellationToken ct) => _domains.UpdateAsync(id, input, ct);

    [HttpDelete("domains/{id:long}"), HasPermission(Permissions.MessagingManage)]
    public async Task<IActionResult> DeleteDomain(long id, CancellationToken ct)
    {
        await _domains.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("domains/{id:long}/default"), HasPermission(Permissions.MessagingManage)]
    public async Task<SendingDomainItem> SetDefault(long id, CancellationToken ct)
    {
        await _domains.SetDefaultAsync(id, ct);
        return await _domains.GetAsync(id, ct);
    }

    /// <summary>Creates / reads the domain at its API provider and stores the DNS records the provider requires.</summary>
    [HttpPost("domains/{id:long}/sync"), HasPermission(Permissions.MessagingManage)]
    public Task<SendingDomainItem> SyncDomain(long id, CancellationToken ct) => _domains.SyncProviderAsync(id, ct);

    /// <summary>Live DNS lookup of every record + provider validation; updates the domain status.</summary>
    [HttpPost("domains/{id:long}/check"), HasPermission(Permissions.MessagingManage)]
    public Task<SendingDomainItem> CheckDomain(long id, CancellationToken ct) => _domains.CheckAsync(id, ct);

    [HttpPost("domains/{id:long}/test-send"), HasPermission(Permissions.MessagingManage)]
    public Task<ProviderTestResult> TestDomain(long id, [FromBody] DomainTestSendInput input, CancellationToken ct) => _domains.TestSendAsync(id, input, ct);

    // ---------------------------------------------------------------- suppressions & bounces
    [HttpGet("suppressions"), HasPermission(Permissions.MessagingManage)]
    public Task<PagedResult<SuppressionItem>> Suppressions([FromQuery] PageRequest page, [FromQuery] string? reason, CancellationToken ct) =>
        _suppressions.ListAsync(page, reason, ct);

    [HttpPost("suppressions"), HasPermission(Permissions.MessagingManage)]
    public Task<SuppressionItem> AddSuppression([FromBody] SuppressionInput input, CancellationToken ct) => _suppressions.AddAsync(input, ct);

    /// <summary>Removes an address from the suppression list; the reason is mandatory and audited.</summary>
    [HttpPost("suppressions/{id:long}/remove"), HasPermission(Permissions.MessagingManage)]
    public async Task<IActionResult> RemoveSuppression(long id, [FromBody] SuppressionRemoveInput input, CancellationToken ct)
    {
        await _suppressions.RemoveAsync(id, input, ct);
        return NoContent();
    }

    [HttpGet("soft-bounces"), HasPermission(Permissions.MessagingManage)]
    public Task<IReadOnlyList<SoftBounceItem>> SoftBounces([FromQuery] string? search, CancellationToken ct) => _suppressions.SoftBouncesAsync(search, ct);

    [HttpGet("bounce-policy"), HasPermission(Permissions.MessagingManage)]
    public Task<BouncePolicy> BouncePolicy(CancellationToken ct) => _suppressions.GetPolicyAsync(ct);

    [HttpPut("bounce-policy"), HasPermission(Permissions.MessagingManage)]
    public Task<BouncePolicy> SaveBouncePolicy([FromBody] BouncePolicyInput input, CancellationToken ct) => _suppressions.SavePolicyAsync(input, ct);

    [HttpGet("events"), HasPermission(Permissions.MessagingManage)]
    public Task<PagedResult<EmailEventItem>> Events([FromQuery] PageRequest page, [FromQuery] string? provider, [FromQuery] string? eventType,
        [FromQuery] long? deliveryLogId, CancellationToken ct) => _events.ListEventsAsync(page, provider, eventType, deliveryLogId, ct);

    // ---------------------------------------------------------------- designer & AI
    [HttpGet("merge-fields"), HasPermission(Permissions.MessagingManage)]
    public IReadOnlyList<MergeField> MergeFields() => EmailDesigner.MergeFields;

    /// <summary>Validates a design and returns the generated responsive HTML and plain text (preview).</summary>
    [HttpPost("designer/render"), HasPermission(Permissions.MessagingManage)]
    public object Render([FromBody] DesignRenderInput input)
    {
        if (input.Design is not { ValueKind: JsonValueKind.Object } d) throw ValidationException.For("design", "Design is required");
        var r = EmailDesigner.Render(d, input.Language == "en" ? "en" : "vi");
        return new { html = r.Html, text = r.Text };
    }

    [HttpGet("ai/status"), HasPermission(Permissions.MessagingManage)]
    public Task<EmailAiStatus> AiStatus([FromServices] EmailAiComposer ai, CancellationToken ct) => ai.StatusAsync(ct);

    [HttpPost("ai/compose"), HasPermission(Permissions.MessagingManage)]
    public Task<EmailAiResult> AiCompose([FromServices] EmailAiComposer ai, [FromBody] EmailAiInput input, CancellationToken ct) => ai.ComposeAsync(input, ct);

    [HttpPost("templates/{id:long}/test-send"), HasPermission(Permissions.MessagingManage)]
    public Task<ProviderTestResult> TestTemplate(long id, [FromServices] EmailTemplateTester tester, [FromBody] TemplateTestSendInput input, CancellationToken ct) =>
        tester.SendAsync(id, input, ct);
}

/// <summary>Provider delivery webhooks (anonymous; authenticated by each provider's documented signature).</summary>
[ApiController]
[Route("api/public/email-events")]
[AllowAnonymous]
public sealed class EmailEventsWebhookController : ControllerBase
{
    private readonly EmailWebhookService _svc;
    private readonly EmailPlatformOptions _opt;
    private readonly ILogger<EmailEventsWebhookController> _log;
    public EmailEventsWebhookController(EmailWebhookService svc, EmailPlatformOptions opt, ILogger<EmailEventsWebhookController> log) { _svc = svc; _opt = opt; _log = log; }

    private async Task<byte[]?> ReadBodyAsync(CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await Request.Body.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > _opt.WebhookMaxBodyBytes) return null;
        }
        return ms.ToArray();
    }

    private async Task<IActionResult> HandleAsync(string provider, Func<byte[], Task<WebhookResult>> handle, CancellationToken ct)
    {
        var body = await ReadBodyAsync(ct);
        if (body is null) return StatusCode(StatusCodes.Status413PayloadTooLarge);
        try
        {
            return Ok(await handle(body));
        }
        catch (WebhookRejectedException ex)
        {
            _log.LogWarning("{Provider} email webhook rejected from {Ip}: {Reason}", provider, HttpContext.Connection.RemoteIpAddress, ex.Message);
            return Unauthorized(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            _log.LogWarning(ex, "{Provider} email webhook payload could not be parsed", provider);
            return BadRequest(new { error = "Unrecognised payload" });
        }
    }

    [HttpPost("sendgrid")]
    public Task<IActionResult> SendGrid(CancellationToken ct) => HandleAsync("SENDGRID", b => _svc.HandleSendGridAsync(b,
        Request.Headers["X-Twilio-Email-Event-Webhook-Signature"].FirstOrDefault(), Request.Headers["X-Twilio-Email-Event-Webhook-Timestamp"].FirstOrDefault(), ct), ct);

    /// <summary>Amazon SES events via an SNS HTTPS subscription (SNS posts text/plain JSON).</summary>
    [HttpPost("ses")]
    public Task<IActionResult> Ses(CancellationToken ct) => HandleAsync("SES", b => _svc.HandleSesAsync(b, ct), ct);

    [HttpPost("mailgun")]
    public Task<IActionResult> Mailgun(CancellationToken ct) => HandleAsync("MAILGUN", b => _svc.HandleMailgunAsync(b, ct), ct);
}
