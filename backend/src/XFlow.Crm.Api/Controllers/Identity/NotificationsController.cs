using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

/// <summary>The signed-in user's own notifications (no extra permission: every user may read their own inbox).</summary>
[ApiController]
[Authorize]
[Route("api/v1/notifications")]
public sealed class NotificationsController : ControllerBase
{
    private readonly NotificationService _notifications;
    private readonly ICurrentUser _user;
    public NotificationsController(NotificationService notifications, ICurrentUser user) { _notifications = notifications; _user = user; }

    private long Me => _user.UserId ?? throw new UnauthorizedAccessException();

    [HttpGet]
    public Task<PagedResult<NotificationDto>> List([FromQuery] bool unreadOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default) => _notifications.ListAsync(Me, unreadOnly, page, pageSize, ct);

    [HttpGet("unread-count")]
    public async Task<object> UnreadCount(CancellationToken ct) => new { count = await _notifications.UnreadCountAsync(Me, ct) };

    [HttpPost("{id:long}/read")]
    public async Task<IActionResult> MarkRead(long id, CancellationToken ct)
    {
        await _notifications.MarkReadAsync(Me, id, ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<object> ReadAll(CancellationToken ct) => new { updated = await _notifications.MarkAllReadAsync(Me, ct) };
}
