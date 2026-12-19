using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Infrastructure.Messaging.ZaloSms;
using XFlow.Crm.Infrastructure.Workspace;

namespace XFlow.Crm.Api.Controllers.Automation;

/// <summary>Zalo Official Account connection (OAuth v4 + PKCE), token status / refresh, ZNS templates and inbound replies.</summary>
[ApiController]
[Route("api/v1/messaging/zalo")]
public sealed class ZaloOaController : ControllerBase
{
    private readonly ZaloOaService _oa;
    private readonly ZnsTemplateService _templates;
    private readonly MessagingCallbackService _callbacks;
    public ZaloOaController(ZaloOaService oa, ZnsTemplateService templates, MessagingCallbackService callbacks) { _oa = oa; _templates = templates; _callbacks = callbacks; }

    [HttpGet("status"), HasPermission(Permissions.MessagingManage)]
    public Task<ZaloOaStatus> Status(CancellationToken ct) => _oa.GetStatusAsync(ct);

    /// <summary>Returns the Zalo permission URL; the browser goes there and Zalo redirects back to redirectUri with code + state.</summary>
    [HttpPost("connect"), HasPermission(Permissions.MessagingManage)]
    public Task<ZaloAuthorizeResult> Connect([FromBody] ZaloConnectInput input, CancellationToken ct) => _oa.BeginAuthorizeAsync(input, ct);

    /// <summary>Exchanges the code returned to the callback page (same user, state single use, 15 minutes).</summary>
    [HttpPost("oauth-callback"), HasPermission(Permissions.MessagingManage)]
    public Task<ZaloOaStatus> Callback([FromBody] ZaloCallbackInput input, CancellationToken ct) => _oa.CompleteAuthorizeAsync(input, ct);

    [HttpPost("refresh"), HasPermission(Permissions.MessagingManage)]
    public Task<ZaloOaStatus> Refresh(CancellationToken ct) => _oa.RefreshNowAsync(ct);

    [HttpPost("disconnect"), HasPermission(Permissions.MessagingManage)]
    public Task<ZaloOaStatus> Disconnect(CancellationToken ct) => _oa.DisconnectAsync(ct);

    [HttpGet("templates"), HasPermission(Permissions.MessagingManage)]
    public Task<PagedResult<ZnsTemplateDto>> Templates([FromQuery] PageRequest page, [FromQuery] string? status, CancellationToken ct) =>
        _templates.ListAsync(page, status, ct);

    [HttpPost("templates/sync"), HasPermission(Permissions.MessagingManage)]
    public Task<ZnsSyncResult> Sync(CancellationToken ct) => _templates.SyncAsync(ct);

    [HttpGet("templates/{id:long}"), HasPermission(Permissions.MessagingManage)]
    public Task<ZnsTemplateDto> Template(long id, CancellationToken ct) => _templates.GetAsync(id, ct);

    /// <summary>CRM templates (channel ZALO) that send this ZNS template.</summary>
    [HttpGet("templates/{id:long}/mappings"), HasPermission(Permissions.MessagingManage)]
    public Task<IReadOnlyList<TemplateItem>> Mappings(long id, CancellationToken ct) => _templates.MappingsAsync(id, ct);

    /// <summary>Creates / updates the CRM template (code + language) mapping ZNS parameters to CRM variables.</summary>
    [HttpPost("templates/{id:long}/mappings"), HasPermission(Permissions.MessagingManage)]
    public Task<TemplateItem> SaveMapping(long id, [FromBody] ZnsMappingInput input, CancellationToken ct) => _templates.SaveMappingAsync(id, input, ct);

    [HttpGet("inbound"), HasPermission(Permissions.MessagingManage)]
    public Task<PagedResult<InboundMessageDto>> Inbound([FromQuery] PageRequest page, [FromQuery] bool? matched, CancellationToken ct) =>
        _callbacks.ListInboundAsync(page, matched, ct);
}

/// <summary>Monthly SMS budget, spend dashboard and customer reminder settings.</summary>
[ApiController]
[Route("api/v1/messaging")]
public sealed class SmsBudgetController : ControllerBase
{
    private readonly SmsBudgetService _budget;
    private readonly CustomerReminderService _reminders;
    private readonly IClock _clock;
    public SmsBudgetController(SmsBudgetService budget, CustomerReminderService reminders, IClock clock) { _budget = budget; _reminders = reminders; _clock = clock; }

    [HttpGet("sms/budget"), HasPermission(Permissions.MessagingManage)]
    public Task<SettingsEnvelope<SmsBudgetSettings>> Budget(CancellationToken ct) => _budget.GetSettingsAsync(ct);

    [HttpPut("sms/budget"), HasPermission(Permissions.MessagingManage)]
    public Task<SettingsEnvelope<SmsBudgetSettings>> SaveBudget([FromBody] SmsBudgetSettings input, CancellationToken ct) => _budget.SaveSettingsAsync(input, ct);

    [HttpGet("sms/dashboard"), HasPermission(Permissions.MessagingManage)]
    public Task<SmsDashboard> Dashboard([FromQuery] string? month, CancellationToken ct) => _budget.DashboardAsync(month, ct);

    [HttpGet("customer-reminders"), HasPermission(Permissions.MessagingManage)]
    public Task<SettingsEnvelope<CustomerReminderSettings>> Reminders(CancellationToken ct) => _reminders.GetSettingsAsync(ct);

    [HttpPut("customer-reminders"), HasPermission(Permissions.MessagingManage)]
    public Task<SettingsEnvelope<CustomerReminderSettings>> SaveReminders([FromBody] CustomerReminderSettings input, CancellationToken ct) =>
        _reminders.SaveSettingsAsync(input, ct);

    /// <summary>Runs the customer reminder scan now (otherwise every workspace reminder interval). Idempotent.</summary>
    [HttpPost("customer-reminders/run"), HasPermission(Permissions.MessagingManage)]
    public Task<CustomerReminderRunResult> RunReminders(CancellationToken ct) => _reminders.RunAsync(_clock.UtcNow, ct);
}

/// <summary>Reminder opt-in of a contact (customer's consent recorded by staff). Visibility follows the customer's data scope.</summary>
[ApiController]
[Route("api/v1/contacts/{id:long}/reminder-preferences")]
public sealed class ContactReminderPreferencesController : ControllerBase
{
    private readonly CustomerReminderService _svc;
    public ContactReminderPreferencesController(CustomerReminderService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.CustomersView)]
    public Task<ReminderPreferenceDto> Get(long id, CancellationToken ct) => _svc.GetPreferenceAsync(id, ct);

    [HttpPut, HasPermission(Permissions.CustomersUpdate)]
    public Task<ReminderPreferenceDto> Save(long id, [FromBody] ReminderPreferenceInput input, CancellationToken ct) => _svc.SavePreferenceAsync(id, input, ct);
}

/// <summary>Portal: the customer verifies a phone number with an SMS OTP and opts in to Zalo / SMS reminders for their own contact.</summary>
[ApiController]
[Route("api/v1/portal/phone")]
public sealed class PortalPhoneController : ControllerBase
{
    private readonly CustomerReminderService _svc;
    public PortalPhoneController(CustomerReminderService svc) => _svc = svc;

    [HttpGet, HasPermission(ProjectPermissions.PortalAccess)]
    public Task<PortalPhoneState> Get(CancellationToken ct) => _svc.GetPortalStateAsync(ct);

    [HttpPost("otp"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<OtpSendResult> RequestOtp([FromBody] PortalPhoneInput input, CancellationToken ct)
    {
        var lang = Request.Headers.AcceptLanguage.ToString().StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
        return _svc.RequestPortalOtpAsync(input, lang, ct);
    }

    [HttpPost("verify"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<PortalPhoneState> Verify([FromBody] PortalPhoneInput input, CancellationToken ct) => _svc.VerifyPortalOtpAsync(input, ct);

    [HttpPut("reminders"), HasPermission(ProjectPermissions.PortalAccess)]
    public Task<PortalPhoneState> Reminders([FromBody] ReminderPreferenceInput input, CancellationToken ct) => _svc.SavePortalPreferenceAsync(input, ct);
}

/// <summary>Public provider callbacks: Zalo OA webhook (signed) and eSMS delivery reports (signed CallbackUrl).</summary>
[ApiController]
[Route("api/public/messaging")]
[AllowAnonymous]
public sealed class MessagingCallbacksController : ControllerBase
{
    private readonly MessagingCallbackService _svc;
    public MessagingCallbacksController(MessagingCallbackService svc) => _svc = svc;

    [HttpPost("zalo/webhook")]
    public async Task<IActionResult> Zalo(CancellationToken ct)
    {
        var body = await ReadBodyAsync(ct);
        if (body is null) return StatusCode(413);
        var r = await _svc.ZaloWebhookAsync(body, Request.Headers["X-ZEvent-Signature"].ToString(), ct);
        return StatusCode(r.StatusCode, new { outcome = r.Outcome });
    }

    /// <summary>SpeedSMS delivery reports (JSON) posted to the URL configured in the SpeedSMS dashboard (?t= token shown in the CRM).</summary>
    [HttpPost("speedsms/callback")]
    public async Task<IActionResult> SpeedSms([FromQuery(Name = "t")] string? token, CancellationToken ct)
    {
        var body = await ReadBodyAsync(ct);
        if (body is null) return StatusCode(413);
        var r = await _svc.SpeedSmsCallbackAsync(token, body, ct);
        return StatusCode(r.StatusCode, new { outcome = r.Outcome });
    }

    /// <summary>eSMS posts JSON (or form / query fields) to the CallbackUrl given at send time.</summary>
    [HttpGet("esms/callback"), HttpPost("esms/callback")]
    public async Task<IActionResult> Esms([FromQuery(Name = "t")] string? token, CancellationToken ct)
    {
        var fields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in Request.Query.Where(q => q.Key != "t")) fields[q.Key] = q.Value.ToString();
        var raw = Request.QueryString.Value ?? "";
        if (HttpMethods.IsPost(Request.Method))
        {
            if (Request.HasFormContentType)
            {
                var form = await Request.ReadFormAsync(ct);
                foreach (var f in form) fields[f.Key] = f.Value.ToString();
                raw += "&" + string.Join("&", form.Select(f => $"{f.Key}={f.Value}"));
            }
            else
            {
                var body = await ReadBodyAsync(ct);
                if (body is null) return StatusCode(413);
                raw += body;
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        foreach (var p in doc.RootElement.EnumerateObject())
                            fields[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText();
                }
                catch (JsonException) { return BadRequest(); }
            }
        }
        var r = await _svc.EsmsCallbackAsync(token, fields, raw, ct);
        return StatusCode(r.StatusCode, new { outcome = r.Outcome });
    }

    private async Task<string?> ReadBodyAsync(CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await Request.Body.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > MessagingCallbackService.MaxBodyBytes) return null;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
