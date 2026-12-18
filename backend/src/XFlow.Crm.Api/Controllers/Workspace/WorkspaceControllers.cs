using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Workspace;

namespace XFlow.Crm.Api.Controllers.Workspace;

/// <summary>Notification centre of the signed-in user: filtered history, read/unread, per-type preferences (own data only).</summary>
[ApiController]
[Authorize]
[Route("api/v1/notifications")]
public sealed class NotificationCenterController : ControllerBase
{
    private readonly NotificationCenterService _svc;
    public NotificationCenterController(NotificationCenterService svc) => _svc = svc;

    /// <summary>type, read (true/false), from/to (Vietnamese calendar days, inclusive), search (title/body).</summary>
    [HttpGet("history")]
    public Task<PagedResult<NotificationDto>> History([FromQuery] string? type, [FromQuery] bool? read, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _svc.ListAsync(new NotificationFilter(type, read, from, to, search, page, pageSize), ct);

    [HttpGet("types")]
    public Task<IReadOnlyList<NotificationTypeCount>> Types(CancellationToken ct) => _svc.TypeCountsAsync(ct);

    [HttpPost("{id:long}/unread")]
    public async Task<IActionResult> MarkUnread(long id, CancellationToken ct) { await _svc.SetReadAsync(id, false, ct); return NoContent(); }

    /// <summary>Marks every unread notification matching type / from / to / search as read.</summary>
    [HttpPost("history/read-all")]
    public async Task<object> ReadAllFiltered([FromQuery] string? type, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? search,
        CancellationToken ct) => new { updated = await _svc.MarkAllReadAsync(new NotificationFilter(type, null, from, to, search), ct) };

    [HttpGet("preferences")]
    public Task<IReadOnlyList<NotificationPreferenceDto>> Preferences(CancellationToken ct) => _svc.PreferencesAsync(ct);

    [HttpPut("preferences")]
    public Task<IReadOnlyList<NotificationPreferenceDto>> SavePreferences([FromBody] List<NotificationPreferenceInput> items, CancellationToken ct) =>
        _svc.SavePreferencesAsync(items, ct);
}

/// <summary>The signed-in user's sign-in sessions (devices).</summary>
[ApiController]
[Authorize]
[Route("api/v1/auth/sessions")]
public sealed class MySessionsController : ControllerBase
{
    private readonly SessionService _svc;
    private readonly ICurrentUser _user;
    public MySessionsController(SessionService svc, ICurrentUser user) { _svc = svc; _user = user; }

    private Guid? Current => Guid.TryParse(User.FindFirst(SessionClaims.SessionId)?.Value, out var g) ? g : null;
    private long Me => _user.UserId ?? throw new UnauthorizedAccessException();

    [HttpGet]
    public Task<IReadOnlyList<SessionDto>> List(CancellationToken ct) => _svc.ListAsync(Me, Current, ct);

    [HttpDelete("{sessionId:guid}")]
    public async Task<IActionResult> Revoke(Guid sessionId, CancellationToken ct) { await _svc.RevokeAsync(Me, sessionId, ct); return NoContent(); }

    /// <summary>Signs out every other device; the current session (token "sid") is kept.</summary>
    [HttpPost("revoke-others")]
    public async Task<object> RevokeOthers(CancellationToken ct)
    {
        if (Current is not { } current)
            throw new BusinessRuleException("current_session_unknown", "The current session cannot be identified; sign in again and retry.");
        return new { revoked = await _svc.RevokeAllAsync(Me, current, ct) };
    }
}

/// <summary>Administrators (users.manage) view and revoke any user's sessions.</summary>
[ApiController]
[Route("api/v1/users/{userId:long}/sessions")]
public sealed class UserSessionsController : ControllerBase
{
    private readonly SessionService _svc;
    public UserSessionsController(SessionService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.UsersManage)]
    public Task<IReadOnlyList<SessionDto>> List(long userId, CancellationToken ct) => _svc.ListAsync(userId, null, ct);

    [HttpDelete("{sessionId:guid}"), HasPermission(Permissions.UsersManage)]
    public async Task<IActionResult> Revoke(long userId, Guid sessionId, CancellationToken ct) { await _svc.RevokeAsync(userId, sessionId, ct); return NoContent(); }

    [HttpPost("revoke-all"), HasPermission(Permissions.UsersManage)]
    public async Task<object> RevokeAll(long userId, CancellationToken ct) => new { revoked = await _svc.RevokeAllAsync(userId, null, ct) };
}

/// <summary>Top-bar search across modules (each group follows its module's permission and data scope).</summary>
[ApiController]
[Authorize]
[Route("api/v1/search")]
public sealed class GlobalSearchController : ControllerBase
{
    private readonly GlobalSearchService _svc;
    public GlobalSearchController(GlobalSearchService svc) => _svc = svc;

    /// <summary>q: at least 2 characters; limit: hits per group (1-10, default 5); groups: optional comma list (leads,customers,...).</summary>
    [HttpGet]
    public Task<GlobalSearchResult> Search([FromQuery] string? q, [FromQuery] int limit = 5, [FromQuery] string? groups = null, CancellationToken ct = default) =>
        _svc.SearchAsync(q, limit, groups, ct);
}

/// <summary>Workspace administration settings: reminders, lead scoring, data retention.</summary>
[ApiController]
[Route("api/v1/settings")]
public sealed class WorkspaceSettingsController : ControllerBase
{
    private readonly ReminderSettingsService _reminders;
    private readonly LeadScoringSettingsService _scoring;
    private readonly DataRetentionService _retention;

    public WorkspaceSettingsController(ReminderSettingsService reminders, LeadScoringSettingsService scoring, DataRetentionService retention)
    { _reminders = reminders; _scoring = scoring; _retention = retention; }

    /// <summary>Readable by every signed-in user (the calendar uses the default reminder); changed with settings.manage.</summary>
    [HttpGet("reminders"), Authorize]
    public Task<SettingsEnvelope<ReminderSettings>> GetReminders(CancellationToken ct) => _reminders.GetAsync(ct);

    [HttpPut("reminders"), HasPermission(Permissions.SettingsManage)]
    public Task<SettingsEnvelope<ReminderSettings>> SaveReminders([FromBody] ReminderSettings body, CancellationToken ct) => _reminders.SaveAsync(body, ct);

    [HttpGet("lead-scoring"), HasPermission(Permissions.SettingsManage)]
    public Task<LeadScoringSettingsDto> GetScoring(CancellationToken ct) => _scoring.GetAsync(ct);

    [HttpPut("lead-scoring"), HasPermission(Permissions.SettingsManage)]
    public Task<LeadScoringSettingsDto> SaveScoring([FromBody] LeadScoringConfig body, CancellationToken ct) => _scoring.SaveAsync(body, ct);

    [HttpPost("lead-scoring/reset"), HasPermission(Permissions.SettingsManage)]
    public Task<LeadScoringSettingsDto> ResetScoring(CancellationToken ct) => _scoring.ResetAsync(ct);

    /// <summary>Scores sample lead facts with an unsaved configuration (nothing is stored).</summary>
    [HttpPost("lead-scoring/preview"), HasPermission(Permissions.SettingsManage)]
    public LeadScoreResult PreviewScoring([FromBody] LeadScorePreviewRequest body) => _scoring.Preview(body);

    /// <summary>Re-scores every lead that is not converted with the active rules.</summary>
    [HttpPost("lead-scoring/rescore"), HasPermission(Permissions.SettingsManage)]
    public Task<LeadRescoreResult> Rescore(CancellationToken ct) => _scoring.RescoreAllAsync(ct);

    [HttpGet("retention"), HasPermission(Permissions.SettingsManage)]
    public Task<SettingsEnvelope<RetentionSettings>> GetRetention(CancellationToken ct) => _retention.GetSettingsAsync(ct);

    [HttpPut("retention"), HasPermission(Permissions.SettingsManage)]
    public Task<SettingsEnvelope<RetentionSettings>> SaveRetention([FromBody] RetentionSettings body, CancellationToken ct) => _retention.SaveSettingsAsync(body, ct);

    /// <summary>Dry run: how many rows the purge would delete now (nothing is deleted).</summary>
    [HttpPost("retention/preview"), HasPermission(Permissions.SettingsManage)]
    public Task<RetentionRunResult> PreviewRetention(CancellationToken ct) => _retention.RunAsync(true, ct);

    [HttpPost("retention/purge"), HasPermission(Permissions.SettingsManage)]
    public Task<RetentionRunResult> Purge(CancellationToken ct) => _retention.RunAsync(false, ct);
}
