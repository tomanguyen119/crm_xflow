using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;

namespace XFlow.Crm.Infrastructure.Projects;

public sealed partial class ProjectMeetingService
{
    /// <summary>
    /// Writes the minutes text of a SCHEDULED or DONE meeting without changing its status (completion still goes through
    /// <see cref="CompleteAsync"/>). Same editing rule as the other meeting commands: projects.manage or the project manager.
    /// Used by the confirmed AI proposal MEETING_MINUTES (<paramref name="source"/> = ai-action:{id}); audited.
    /// </summary>
    public async Task SaveMinutesAsync(long projectId, long meetingId, string? minutes, string source, CancellationToken ct = default)
    {
        minutes = minutes?.Trim();
        Validate(!string.IsNullOrEmpty(minutes), "minutes", "Minutes are required.");
        Validate(minutes!.Length <= MaxMinutes, "minutes", $"Minutes must not exceed {MaxMinutes} characters.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadForStaffAsync(c, projectId, edit: true, tx);
        var m = await LoadRowAsync(c, tx, projectId, meetingId);
        if (m.Status is not (ProjectMeetingStatuses.Scheduled or ProjectMeetingStatuses.Done))
            throw new BusinessRuleException("meeting_cancelled", "Minutes can only be written for scheduled or completed meetings.");
        var old = await c.ExecuteScalarAsync<string?>("SELECT Minutes FROM prj.ProjectMeetings WHERE Id=@meetingId", new { meetingId }, tx);
        await c.ExecuteAsync("UPDATE prj.ProjectMeetings SET Minutes=@minutes, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@meetingId",
            new { meetingId, minutes, uid = _user.UserId }, tx);
        await _audit.WriteAsync(c, tx, "MINUTES", EntityType, meetingId, new { minutesLength = old?.Length ?? 0 },
            new { projectId, m.Status, minutesLength = minutes.Length, source }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Minutes of meeting {MeetingId} of project {ProjectCode} written ({Source})", meetingId, p.Code, source);
    }
}
