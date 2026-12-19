using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Infrastructure.Messaging.ZaloSms;

namespace XFlow.Crm.Api.Controllers.Automation;

/// <summary>SMS provider routing (eSMS.vn / SpeedSMS) and the Zalo notice workflows overview (which events send ZNS, template mapping status).</summary>
[ApiController]
[Route("api/v1/messaging")]
public sealed class MessagingAutomationController : ControllerBase
{
    private readonly SmsRoutingService _routing;
    private readonly ZaloNoticeWorkflowService _notices;
    public MessagingAutomationController(SmsRoutingService routing, ZaloNoticeWorkflowService notices) { _routing = routing; _notices = notices; }

    /// <summary>SMS providers (configured / active / daily limit) and the SpeedSMS delivery-report URL to register in its dashboard.</summary>
    [HttpGet("sms/providers"), HasPermission(Permissions.MessagingManage)]
    public Task<SmsRoutingState> SmsProviders(CancellationToken ct) => _routing.GetAsync(ct);

    /// <summary>Makes a configured provider the one every SMS is sent through (audited).</summary>
    [HttpPut("sms/providers/active"), HasPermission(Permissions.MessagingManage)]
    public Task<SmsRoutingState> SetActive([FromBody] SmsRoutingInput input, CancellationToken ct) => _routing.SetAsync(input, ct);

    /// <summary>Workflows that send Zalo ZNS notices, per trigger event, with the mapping status of each template.</summary>
    [HttpGet("zalo/notice-workflows"), HasPermission(Permissions.MessagingManage)]
    public Task<IReadOnlyList<ZaloNoticeWorkflow>> NoticeWorkflows(CancellationToken ct) => _notices.ListAsync(ct);
}
