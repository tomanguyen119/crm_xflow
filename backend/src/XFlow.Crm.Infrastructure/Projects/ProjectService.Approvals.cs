using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;

namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>Staff re-sends a rejected / cancelled request; every field left empty is taken from the previous request.</summary>
public sealed record ReRequestApprovalRequest(string? Title, string? Content, long? FileId);

public sealed record ApprovalRemindRequest(string? Note);

/// <summary>One step of a customer approval request (request, reminder, response, cancellation, re-request).</summary>
public sealed record ApprovalHistoryEntry(long Id, long ApprovalId, string ApprovalTitle, string EventType, DateTime CreatedAt, string? ActorName,
    bool ActorIsCustomer, string? Note, long? FileId, int? FileVersionNo, string? FileName, long? RelatedApprovalId);

/// <summary>Approval history, reminders and re-requests (spec PHẦN VIII §5: every confirmation keeps its change history).</summary>
public sealed partial class ProjectService
{
    /// <summary>Minimum time between two reminders of the same request (customers are not spammed).</summary>
    public static readonly TimeSpan ApprovalReminderInterval = TimeSpan.FromHours(1);

    private Task AddApprovalEventAsync(SqlConnection c, IDbTransaction tx, long approvalId, string eventType, string? note, long? fileId, int? fileVersionNo,
        long? relatedApprovalId, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(@"INSERT INTO prj.ProjectApprovalEvents (ApprovalId, EventType, ActorUserId, Note, FileId, FileVersionNo, RelatedApprovalId, CreatedAt)
VALUES (@approvalId, @eventType, @uid, @note, @fileId, @fileVersionNo, @relatedApprovalId, @now)",
            new { approvalId, eventType, uid = _user.UserId, note, fileId, fileVersionNo, relatedApprovalId, now = _clock.UtcNow }, tx, cancellationToken: ct));

    private static async Task EnsureReRequestableAsync(SqlConnection c, IDbTransaction tx, long projectId, long previousApprovalId, CancellationToken ct)
    {
        var prev = await c.QuerySingleOrDefaultAsync<(long Id, string Status)>(new CommandDefinition(
            "SELECT Id, Status FROM prj.ProjectApprovals WITH (UPDLOCK) WHERE Id=@previousApprovalId AND ProjectId=@projectId",
            new { previousApprovalId, projectId }, tx, cancellationToken: ct));
        if (prev.Id == 0) throw new NotFoundException("Approval", previousApprovalId);
        if (prev.Status is not ("REJECTED" or "CANCELLED"))
            throw new BusinessRuleException("approval_not_rerequestable", "Chỉ gửi lại được yêu cầu đã bị từ chối hoặc đã huỷ / Only rejected or cancelled requests can be sent again.");
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM prj.ProjectApprovals WHERE PreviousApprovalId=@previousApprovalId",
                new { previousApprovalId }, tx, cancellationToken: ct)) > 0)
            throw new BusinessRuleException("approval_already_rerequested", "Yêu cầu này đã được gửi lại / This request was already sent again.");
    }

    /// <summary>
    /// Sends a rejected / cancelled request again as a new request linked to it (PreviousApprovalId). Type and task are kept; title,
    /// content and file default to the previous request (a corrected file version is usually given). Both requests get a history row.
    /// </summary>
    public async Task<long> ReRequestApprovalAsync(long projectId, long approvalId, ReRequestApprovalRequest r, CancellationToken ct = default)
    {
        RequireManage();
        (long Id, string ApprovalType, string Title, string? Content, long? TaskId, long? FileId) prev;
        await using (var c = await _db.OpenAsync(ct))
        {
            await LoadAccessibleAsync(c, projectId);
            prev = await c.QuerySingleOrDefaultAsync<(long, string, string, string?, long?, long?)>(
                "SELECT Id, ApprovalType, Title, Content, TaskId, FileId FROM prj.ProjectApprovals WHERE Id=@approvalId AND ProjectId=@projectId", new { approvalId, projectId });
            if (prev.Id == 0) throw new NotFoundException("Approval", approvalId);
        }
        var request = new ApprovalRequest(prev.ApprovalType, string.IsNullOrWhiteSpace(r.Title) ? prev.Title : r.Title.Trim(),
            string.IsNullOrWhiteSpace(r.Content) ? prev.Content : r.Content, prev.TaskId, r.FileId ?? prev.FileId);
        var id = await RequestApprovalCoreAsync(projectId, request, approvalId, ct);
        _log.LogInformation("Project {ProjectId}: approval {ApprovalId} sent again as {NewApprovalId} by user {UserId}", projectId, approvalId, id, _user.UserId);
        return id;
    }

    /// <summary>Reminds the customer's authorised representatives (CUSTOMER_ADMIN) of a pending request; at most once per <see cref="ApprovalReminderInterval"/>.</summary>
    public async Task RemindApprovalAsync(long projectId, long approvalId, ApprovalRemindRequest r, CancellationToken ct = default)
    {
        RequireManage();
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        Validate(note is null || note.Length <= 2000, "note", "Note is limited to 2000 characters.");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var a = await c.QuerySingleOrDefaultAsync<(long Id, string Status, string Title, DateTime? LastRemindedAt)>(
            "SELECT Id, Status, Title, LastRemindedAt FROM prj.ProjectApprovals WITH (UPDLOCK) WHERE Id=@approvalId AND ProjectId=@projectId", new { approvalId, projectId }, tx);
        if (a.Id == 0) throw new NotFoundException("Approval", approvalId);
        if (a.Status != "PENDING") throw new BusinessRuleException("approval_closed", "Only pending requests can be reminded.");
        var now = _clock.UtcNow;
        if (a.LastRemindedAt is not null && now - a.LastRemindedAt.Value < ApprovalReminderInterval)
            throw new BusinessRuleException("approval_reminded_recently", "Yêu cầu vừa được nhắc, vui lòng chờ ít nhất 1 giờ / The customer was reminded less than an hour ago.");
        await c.ExecuteAsync("UPDATE prj.ProjectApprovals SET LastRemindedAt=@now, ReminderCount=ReminderCount+1 WHERE Id=@approvalId", new { now, approvalId }, tx);
        await AddApprovalEventAsync(c, tx, approvalId, "REMINDED", note, null, null, null, ct);
        var recipients = 0;
        if (Notifier is { } n)
        {
            var customerUsers = await c.QueryAsync<long>(@"SELECT DISTINCT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles ro ON ro.Id=ur.RoleId
WHERE u.CustomerId=@cid AND u.IsActive=1 AND u.IsDeleted=0 AND ro.Code='CUSTOMER_ADMIN'", new { cid = p.CustomerId }, tx);
            foreach (var uid in customerUsers)
            {
                await n.NotifyAsync(c, tx, uid, "PORTAL_APPROVAL_REMINDER", $"Nhắc xác nhận: {a.Title}", note, $"/portal/projects/{projectId}?tab=approvals", "PROJECT", projectId, ct);
                recipients++;
            }
        }
        await _audit.WriteAsync(c, tx, "REMIND_APPROVAL", "PROJECT_APPROVAL", approvalId, null, new { projectId, note, recipients }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Project {ProjectId}: approval {ApprovalId} reminded to {Recipients} customer representatives by user {UserId}", projectId, approvalId, recipients, _user.UserId);
    }

    /// <summary>
    /// History of a request and of the requests it re-sends (oldest first). Staff and the customer's portal users alike; portal users only
    /// for their own company's project, and staff reminder notes are shown to them as sent.
    /// </summary>
    public async Task<IReadOnlyList<ApprovalHistoryEntry>> ApprovalHistoryAsync(long projectId, long approvalId, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalAccess) : !_user.Has(ProjectPermissions.View)) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectApprovals WHERE Id=@approvalId AND ProjectId=@projectId", new { approvalId, projectId }) == 0)
            throw new NotFoundException("Approval", approvalId);
        return (await c.QueryAsync<ApprovalHistoryEntry>(@"
WITH chain AS (SELECT Id, PreviousApprovalId, 0 AS Depth FROM prj.ProjectApprovals WHERE Id=@approvalId
               UNION ALL SELECT a.Id, a.PreviousApprovalId, chain.Depth + 1 FROM prj.ProjectApprovals a JOIN chain ON a.Id = chain.PreviousApprovalId WHERE chain.Depth < 100)
SELECT e.Id, e.ApprovalId, a.Title AS ApprovalTitle, e.EventType, e.CreatedAt, u.FullName AS ActorName,
       CAST(CASE WHEN u.UserType='CUSTOMER' THEN 1 ELSE 0 END AS BIT) AS ActorIsCustomer, e.Note, e.FileId, e.FileVersionNo, f.FileName, e.RelatedApprovalId
FROM chain JOIN prj.ProjectApprovalEvents e ON e.ApprovalId = chain.Id
JOIN prj.ProjectApprovals a ON a.Id = e.ApprovalId AND a.ProjectId = @projectId
LEFT JOIN sec.Users u ON u.Id = e.ActorUserId
LEFT JOIN core.Files f ON f.Id = e.FileId
ORDER BY e.CreatedAt, e.Id OPTION (MAXRECURSION 100)", new { approvalId, projectId })).ToList();
    }
}
