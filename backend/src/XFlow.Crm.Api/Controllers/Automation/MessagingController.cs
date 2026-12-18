using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Api.Controllers.Automation;

[ApiController]
[Route("api/v1/message-templates")]
public sealed class MessageTemplatesController : ControllerBase
{
    private readonly MessagingAdminService _svc;
    public MessageTemplatesController(MessagingAdminService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.AutomationView)]
    public Task<PagedResult<TemplateItem>> List([FromQuery] PageRequest page, [FromQuery] string? channel, [FromQuery] string? purpose, CancellationToken ct) =>
        _svc.ListTemplatesAsync(page, channel, purpose, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.AutomationView)]
    public Task<TemplateItem> Get(long id, CancellationToken ct) => _svc.GetTemplateAsync(id, ct);

    [HttpPost, HasPermission(Permissions.MessagingManage)]
    public async Task<ActionResult<TemplateItem>> Create([FromBody] TemplateInput input, CancellationToken ct)
    {
        var t = await _svc.CreateTemplateAsync(input, ct);
        return CreatedAtAction(nameof(Get), new { id = t.Id }, t);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.MessagingManage)]
    public Task<TemplateItem> Update(long id, [FromBody] TemplateInput input, CancellationToken ct) => _svc.UpdateTemplateAsync(id, input, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.MessagingManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _svc.DeleteTemplateAsync(id, ct);
        return NoContent();
    }

    /// <summary>Renders the template with a JSON context and/or the real context of an entity ({entityType, entityId}).</summary>
    [HttpPost("{id:long}/preview"), HasPermission(Permissions.MessagingManage)]
    public Task<object> Preview(long id, [FromBody] PreviewInput input, CancellationToken ct) => _svc.PreviewAsync(id, input, ct);
}

[ApiController]
[Route("api/v1/message-logs")]
public sealed class MessageLogsController : ControllerBase
{
    private readonly MessagingAdminService _svc;
    public MessageLogsController(MessagingAdminService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.MessagingManage)]
    public Task<PagedResult<MessageLogItem>> List([FromQuery] PageRequest page, [FromQuery] string? channel, [FromQuery] string? status,
        [FromQuery] string? recipient, [FromQuery] string? entityType, [FromQuery] long? entityId, [FromQuery] long? workflowExecutionId,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct) =>
        _svc.ListLogsAsync(page, channel, status, recipient, entityType, entityId, workflowExecutionId, from, to, ct);
}

[ApiController]
[Route("api/v1/unsubscribes")]
public sealed class UnsubscribesController : ControllerBase
{
    private readonly MessagingAdminService _svc;
    public UnsubscribesController(MessagingAdminService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.MessagingManage)]
    public Task<PagedResult<UnsubscribeItem>> List([FromQuery] PageRequest page, [FromQuery] string? channel, CancellationToken ct) =>
        _svc.ListUnsubscribesAsync(page, channel, ct);

    [HttpPost, HasPermission(Permissions.MessagingManage)]
    public Task<UnsubscribeItem> Create([FromBody] UnsubscribeInput input, CancellationToken ct) => _svc.AddUnsubscribeAsync(input, "ADMIN", ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.MessagingManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _svc.DeleteUnsubscribeAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/messaging/providers")]
public sealed class MessagingProvidersController : ControllerBase
{
    private readonly MessagingAdminService _svc;
    private readonly ICurrentUser _user;
    public MessagingProvidersController(MessagingAdminService svc, ICurrentUser user) { _svc = svc; _user = user; }

    /// <summary>Provider settings with secrets masked: email, zalo, sms, ai, webhook.</summary>
    [HttpGet, HasPermission(Permissions.MessagingManage)]
    public Task<IReadOnlyList<object>> List(CancellationToken ct) => _svc.ListProvidersAsync(ct);

    /// <summary>Saves settings. Secrets left empty or "********" keep their stored value. ai/webhook, and any change of an endpoint
    /// field (Zalo/SMS apiUrl, SMTP host/port, AI baseUrl), also need settings.manage (403 endpoint_change_forbidden).
    /// Changing an endpoint field clears the provider's stored secrets unless new values are sent in the same request.</summary>
    [HttpPut("{channel}"), HasPermission(Permissions.MessagingManage)]
    public Task<object> Save(string channel, [FromBody] Dictionary<string, string?> settings, CancellationToken ct)
    {
        var schema = MessagingAdminService.SchemaOf(channel);
        if ((schema == ProviderSchemas.Ai || schema == ProviderSchemas.Webhook) && !_user.Has(Permissions.SettingsManage)) throw new ForbiddenException();
        return _svc.SaveProviderAsync(channel, settings, ct);
    }

    [HttpPost("{channel}/test"), HasPermission(Permissions.MessagingManage)]
    public Task<ProviderTestResult> Test(string channel, [FromBody] ProviderTestInput input, CancellationToken ct) => _svc.TestProviderAsync(channel, input, ct);
}

/// <summary>Public, signed unsubscribe link (GET from the email footer, POST for RFC 8058 one-click List-Unsubscribe).</summary>
[ApiController]
[Route("api/public/unsubscribe")]
[AllowAnonymous]
public sealed class PublicUnsubscribeController : ControllerBase
{
    private readonly MessagingAdminService _svc;
    public PublicUnsubscribeController(MessagingAdminService svc) => _svc = svc;

    [HttpGet, HttpPost]
    public async Task<IActionResult> Unsubscribe([FromQuery] string? token, CancellationToken ct)
    {
        var r = await _svc.UnsubscribeByTokenAsync(token, ct);
        var (status, title, text) = r is null
            ? (400, "Liên kết không hợp lệ", "Liên kết hủy đăng ký không hợp lệ hoặc đã bị thay đổi.")
            : (200, "Đã hủy đăng ký", $"Địa chỉ {WebUtility.HtmlEncode(r.Value.Recipient)} sẽ không nhận thêm tin tiếp thị qua kênh {r.Value.Channel} từ xFlow AI. Các thông báo dịch vụ (hợp đồng, thanh toán) vẫn được gửi khi cần thiết.");
        var html = $"<!DOCTYPE html><html lang=\"vi\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>{title}</title></head>" +
                   $"<body style=\"font-family:system-ui,sans-serif;max-width:560px;margin:60px auto;padding:0 16px;color:#222\"><h1 style=\"font-size:22px\">{title}</h1><p>{text}</p><p style=\"color:#888\">xFlow AI</p></body></html>";
        return new ContentResult { StatusCode = status, ContentType = "text/html; charset=utf-8", Content = html };
    }
}
