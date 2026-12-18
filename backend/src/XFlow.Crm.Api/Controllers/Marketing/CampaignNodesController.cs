using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Modules;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Integration;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Api.Controllers.Marketing;

/// <summary>Campaign builder nodes: per-node statistics and recipients, waiting recipients marked as replied, recorded replies.</summary>
[ApiController]
public sealed class CampaignNodesController : ControllerBase
{
    private readonly CampaignNodeAdminService _stats;
    private readonly MessageReplyService _replies;
    public CampaignNodesController(CampaignNodeAdminService stats, MessageReplyService replies) { _stats = stats; _replies = replies; }

    /// <summary>Per-node statistics: execution-log statuses of every node and per-recipient outcomes of the campaign nodes. from/to = Vietnamese days.</summary>
    [HttpGet("api/v1/workflows/{id:long}/node-stats"), HasPermission(Permissions.AutomationView)]
    public Task<NodeStatsResult> Stats(long id, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] bool includeTestRuns = false, CancellationToken ct = default) =>
        _stats.StatsAsync(id, from, to, includeTestRuns, ct);

    /// <summary>Recipients that went through a campaign node (outcome per recipient; waiting ones carry their wait id).</summary>
    [HttpGet("api/v1/workflows/{id:long}/node-stats/{nodeId}/recipients"), HasPermission(Permissions.AutomationView)]
    public Task<PagedResult<NodeRecipientItem>> Recipients(long id, string nodeId, [FromQuery] string? outcome, [FromQuery] bool includeTestRuns = false,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _stats.RecipientsAsync(id, nodeId, outcome, includeTestRuns, new PageRequest(page, pageSize), ct);

    /// <summary>Marks a recipient waiting in a wait_for_reply node as replied (reply answered by phone, in person ...); the flow continues on the 'replied' branch.</summary>
    [HttpPost("api/v1/reply-waits/{id:long}/mark-replied"), HasPermission(Permissions.AutomationManage)]
    public Task<ReplyRecorded> MarkReplied(long id, [FromBody] MarkRepliedInput? body, CancellationToken ct) => _replies.MarkRepliedAsync(id, body ?? new MarkRepliedInput(), ct);

    /// <summary>Replies received from leads / contacts (email, Zalo, SMS).</summary>
    [HttpGet("api/v1/message-replies"), HasPermission(MarketingPermissions.CampaignsView)]
    public Task<PagedResult<MessageReplyItem>> Replies([FromQuery] long? leadId, [FromQuery] long? contactId, [FromQuery] long? customerId, [FromQuery] long? campaignId,
        [FromQuery] string? channel, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _replies.ListAsync(leadId, contactId, customerId, campaignId, channel, new PageRequest(page, pageSize), ct);
}

/// <summary>
/// Inbound replies posted by the inbound integration (mail gateway / Zalo OA relay / SMS MO forwarder), authenticated like every
/// integration call (X-Api-Key + HMAC signature, see docs/INTEGRATION_GUIDE.md). Idempotent on messageId.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/integration/v1/message-replies")]
[Produces("application/json")]
public sealed class MessageRepliesIntegrationController : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly MessageReplyService _replies;
    public MessageRepliesIntegrationController(MessageReplyService replies) => _replies = replies;

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Post(CancellationToken ct)
    {
        var caller = HttpContext.Items[IntegrationPipeline.CallerItem] as IntegrationCaller ?? throw new UnauthorizedAccessException();
        var body = HttpContext.Items[IntegrationPipeline.BodyItem] as byte[] ?? Array.Empty<byte>();
        InboundReplyInput? input;
        try { input = JsonSerializer.Deserialize<InboundReplyInput>(body, Json); }
        catch (JsonException ex) { throw ValidationException.For("body", $"invalid JSON: {ex.Message}"); }
        if (input is null) throw ValidationException.For("body", "body must be a JSON object.");
        var r = await _replies.RecordInboundAsync(caller.ApplicationId, caller.Code, input, ct);
        return StatusCode(r.Duplicate ? 200 : 201, r);
    }
}
