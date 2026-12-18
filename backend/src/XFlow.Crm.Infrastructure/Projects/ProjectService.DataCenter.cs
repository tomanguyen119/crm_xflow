using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;

namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>
/// Customer Data Center: implementation data (employee lists, payroll, sample data…) uploaded by the customer and reviewed by the
/// delivery team. Every submission is a version chain (prj.DataSubmissions.RootSubmissionId / PreviousSubmissionId / VersionNo):
/// a corrected file is a new version, the corrected one is closed (SupersededById) and stays read-only and downloadable.
/// Every action is recorded in prj.DataSubmissionHistory in the same transaction; internal notes are never returned to the portal.
/// </summary>
public sealed partial class ProjectService
{
    private static readonly string[] DataCategories = { "EMPLOYEES", "DEPARTMENTS", "MATERIALS", "PROJECTS", "PRODUCTS", "CUSTOMERS", "FORMS", "OTHER" };
    private static readonly string[] DataReviewStatuses = { "IN_REVIEW", "NEEDS_INFO", "VALID", "PROCESSED", "REJECTED" };
    /// <summary>Statuses from which the customer may send a corrected version.</summary>
    private static readonly string[] DataCorrectableStatuses = { "NEEDS_INFO", "REJECTED" };

    private static string DataStatusVi(string status) => status switch
    {
        "IN_REVIEW" => "đang kiểm tra",
        "NEEDS_INFO" => "cần bổ sung / chỉnh sửa",
        "VALID" => "hợp lệ",
        "PROCESSED" => "đã xử lý",
        "REJECTED" => "bị từ chối",
        _ => status
    };

    private sealed record SubmissionRow(long Id, long FileId, string Category, string Title, string Status, int VersionNo, long RootSubmissionId,
        long? SupersededById, long SubmittedBy, string SubmitterType, long? SubmitterCustomerId, long? ReviewedBy);

    private static Task<SubmissionRow?> LockSubmissionAsync(SqlConnection c, SqlTransaction tx, long projectId, long submissionId) =>
        c.QuerySingleOrDefaultAsync<SubmissionRow>(@"
SELECT d.Id, d.FileId, d.Category, d.Title, d.Status, d.VersionNo, ISNULL(d.RootSubmissionId, d.Id) AS RootSubmissionId, d.SupersededById,
       d.SubmittedBy, u.UserType AS SubmitterType, u.CustomerId AS SubmitterCustomerId, d.ReviewedBy
FROM prj.DataSubmissions d WITH (UPDLOCK, HOLDLOCK) JOIN sec.Users u ON u.Id=d.SubmittedBy
WHERE d.Id=@submissionId AND d.ProjectId=@projectId AND d.IsDeleted=0", new { submissionId, projectId }, tx);

    private static Task InsertDataHistoryAsync(SqlConnection c, SqlTransaction tx, long submissionId, long rootId, int versionNo, string action,
        string? fromStatus, string toStatus, string? note, string? internalNote, long? fileId, long actorUserId) =>
        c.ExecuteAsync(@"INSERT INTO prj.DataSubmissionHistory (SubmissionId, RootSubmissionId, VersionNo, Action, FromStatus, ToStatus, Note, InternalNote, FileId, ActorUserId)
VALUES (@submissionId, @rootId, @versionNo, @action, @fromStatus, @toStatus, @note, @internalNote, @fileId, @actorUserId)",
            new { submissionId, rootId, versionNo, action, fromStatus, toStatus, note, internalNote, fileId, actorUserId }, tx);

    /// <summary>
    /// The file must have been uploaded to this project (core.Files, EntityType PROJECT). A portal user may only use a file that a
    /// user of their own customer uploaded through the portal (customer-visible by construction). Staff files are never re-classified:
    /// an internal file id – sequential and guessable – is answered with 404 so its existence is not revealed.
    /// </summary>
    private async Task EnsureSubmittableFileAsync(SqlConnection c, long projectId, long fileId)
    {
        var file = await c.QuerySingleOrDefaultAsync<(long Id, string ScanStatus)>(@"
SELECT f.Id, f.ScanStatus FROM core.Files f
WHERE f.Id=@fileId AND f.EntityType='PROJECT' AND f.EntityId=@projectId AND f.IsDeleted=0
  AND (@cust=0 OR (f.IsCustomerVisible=1 AND EXISTS (SELECT 1 FROM sec.Users u WHERE u.Id=f.CreatedBy AND u.UserType='CUSTOMER' AND u.CustomerId=@customerId)))",
            new { fileId, projectId, cust = IsCustomer ? 1 : 0, customerId = _user.CustomerId });
        if (file.Id == 0)
        {
            if (IsCustomer)
            {
                _log.LogWarning("Portal user {UserId} tried to submit file {FileId} that is not their own upload on project {ProjectId}", _user.UserId, fileId, projectId);
                throw new NotFoundException("File", fileId);
            }
            throw ValidationException.For("fileId", "Upload the file to this project first.");
        }
        if (file.ScanStatus == "INFECTED") throw new BusinessRuleException("file_infected", "The file failed the virus scan.");
    }

    /// <summary>Internal team of the project (staff members + PM), plus <paramref name="extra"/> (e.g. the last reviewer).</summary>
    private static async Task<List<long>> ProjectTeamAsync(SqlConnection c, SqlTransaction tx, long projectId, long? extra)
    {
        var ids = (await c.QueryAsync<long>(@"SELECT m.UserId FROM prj.ProjectMembers m JOIN sec.Users u ON u.Id=m.UserId WHERE m.ProjectId=@projectId AND u.UserType='STAFF' AND u.IsActive=1 AND u.IsDeleted=0
UNION SELECT ProjectManagerId FROM prj.Projects WHERE Id=@projectId AND ProjectManagerId IS NOT NULL
UNION SELECT Id FROM sec.Users WHERE Id=@extra AND UserType='STAFF' AND IsActive=1 AND IsDeleted=0", new { projectId, extra = extra ?? -1 }, tx)).ToList();
        return ids;
    }

    /// <summary>Registers an uploaded file (core.Files, EntityType PROJECT, uploaded through the files API) as a data submission (version 1).</summary>
    public async Task<long> SubmitDataAsync(long projectId, long fileId, string category, string title, string? note, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalAccess) : !_user.Has(ProjectPermissions.TasksUpdate) && !_user.Has(ProjectPermissions.Manage)) throw new ForbiddenException();
        Validate(DataCategories.Contains(category), "category", "Invalid category.");
        Validate(!string.IsNullOrWhiteSpace(title) && title.Trim().Length <= 300, "title", "Title is required (max 300 characters).");
        Validate(note is null || note.Length <= 2000, "note", "Note is too long (max 2000 characters).");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        await EnsureSubmittableFileAsync(c, projectId, fileId);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        title = title.Trim();
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.DataSubmissions (ProjectId, FileId, Category, Title, Note, SubmittedBy, VersionNo)
OUTPUT INSERTED.Id VALUES (@projectId, @fileId, @category, @title, @note, @uid, 1)", new { projectId, fileId, category, title, note, uid = _user.UserId }, tx);
        await c.ExecuteAsync("UPDATE prj.DataSubmissions SET RootSubmissionId=Id WHERE Id=@id", new { id }, tx);
        await InsertDataHistoryAsync(c, tx, id, id, 1, "SUBMITTED", null, "SUBMITTED", note, null, fileId, _user.UserId!.Value);
        if (IsCustomer && Notifier is { } n)
            foreach (var uid in await ProjectTeamAsync(c, tx, projectId, null))
                await n.NotifyAsync(c, tx, uid, "PROJECT_DATA_SUBMITTED", $"Khách hàng gửi dữ liệu: {title}", note, $"/projects/{projectId}?tab=data", "PROJECT", projectId, ct);
        await _audit.WriteAsync(c, tx, "SUBMIT_DATA", "PROJECT", projectId, null, new { submissionId = id, fileId, category, title }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectEvents.DataSubmitted, "PROJECT", projectId, new { projectId, submissionId = id, category, versionNo = 1, customerId = p.CustomerId }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Data submission {SubmissionId} created on project {ProjectId} by user {UserId}", id, projectId, _user.UserId);
        return id;
    }

    /// <summary>
    /// The customer sends a corrected file for a submission that needs correction (NEEDS_INFO / REJECTED). A new version is created
    /// (VersionNo + 1, linked to the previous one), the previous version is closed and stays read-only. Only the latest version of a
    /// submission sent by a user of the caller's own company can be corrected; accepted (VALID / PROCESSED) data cannot.
    /// </summary>
    public async Task<long> ResubmitDataAsync(long projectId, long submissionId, DataResubmitRequest r, CancellationToken ct = default)
    {
        if (!IsCustomer || !_user.Has(ProjectPermissions.PortalAccess)) throw new ForbiddenException("Only the customer can send a corrected version.");
        Validate(r.Title is null || (!string.IsNullOrWhiteSpace(r.Title) && r.Title.Trim().Length <= 300), "title", "Title is required (max 300 characters).");
        Validate(r.Note is null || r.Note.Length <= 2000, "note", "Note is too long (max 2000 characters).");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        await EnsureSubmittableFileAsync(c, projectId, r.FileId);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var prev = await LockSubmissionAsync(c, tx, projectId, submissionId);
        if (prev is null || prev.SubmitterType != "CUSTOMER" || prev.SubmitterCustomerId != _user.CustomerId)
            throw new NotFoundException("Data submission", submissionId);
        if (prev.SupersededById is not null)
            throw new BusinessRuleException("data_submission_superseded", "A newer version of this submission exists; correct the latest version.");
        if (prev.Status is "VALID" or "PROCESSED")
            throw new BusinessRuleException("data_submission_accepted", "Accepted data cannot be re-submitted.");
        if (!DataCorrectableStatuses.Contains(prev.Status))
            throw new BusinessRuleException("data_submission_not_reviewed", "This submission has not been reviewed yet; wait for the team's review.");
        var reused = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.DataSubmissions WHERE ISNULL(RootSubmissionId, Id)=@root AND FileId=@FileId",
            new { root = prev.RootSubmissionId, r.FileId }, tx);
        Validate(reused == 0, "fileId", "Upload the corrected file: this file was already sent for this submission.");

        var title = r.Title?.Trim() ?? prev.Title;
        var version = prev.VersionNo + 1;
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.DataSubmissions (ProjectId, FileId, Category, Title, Note, SubmittedBy, VersionNo, RootSubmissionId, PreviousSubmissionId)
OUTPUT INSERTED.Id VALUES (@projectId, @FileId, @Category, @title, @Note, @uid, @version, @root, @prevId)",
            new { projectId, r.FileId, prev.Category, title, r.Note, uid = _user.UserId, version, root = prev.RootSubmissionId, prevId = prev.Id }, tx);
        await c.ExecuteAsync("UPDATE prj.DataSubmissions SET SupersededById=@id, SupersededAt=SYSUTCDATETIME() WHERE Id=@prevId", new { id, prevId = prev.Id }, tx);
        await InsertDataHistoryAsync(c, tx, id, prev.RootSubmissionId, version, "RESUBMITTED", prev.Status, "SUBMITTED", r.Note, null, r.FileId, _user.UserId!.Value);
        if (Notifier is { } n)
            foreach (var uid in await ProjectTeamAsync(c, tx, projectId, prev.ReviewedBy))
                await n.NotifyAsync(c, tx, uid, "PROJECT_DATA_RESUBMITTED", $"Khách hàng gửi bản sửa (lần {version}): {title}", r.Note, $"/projects/{projectId}?tab=data", "PROJECT", projectId, ct);
        await _audit.WriteAsync(c, tx, "RESUBMIT_DATA", "PROJECT", projectId, null,
            new { submissionId = id, previousSubmissionId = prev.Id, rootSubmissionId = prev.RootSubmissionId, versionNo = version, r.FileId, previousStatus = prev.Status }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectEvents.DataSubmitted, "PROJECT", projectId,
            new { projectId, submissionId = id, previousSubmissionId = prev.Id, category = prev.Category, versionNo = version, customerId = p.CustomerId }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Data submission {SubmissionId} re-submitted as version {Version} ({NewId}) on project {ProjectId}", prev.Id, version, id, projectId);
        return id;
    }

    /// <summary>Latest version of every submission of the project (older versions: <see cref="GetDataSubmissionHistoryAsync"/>).</summary>
    public async Task<IEnumerable<dynamic>> ListDataSubmissionsAsync(long projectId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        return await c.QueryAsync(@"
SELECT d.Id, d.FileId, f.FileName, f.ContentType, f.SizeBytes, f.VersionNo AS FileVersionNo, f.ScanStatus, d.Category, d.Title, d.Note, d.Status, d.ReviewNote,
       rv.FullName AS ReviewedByName, d.ReviewedAt, sb.FullName AS SubmittedByName, d.SubmittedAt,
       d.VersionNo, ISNULL(d.RootSubmissionId, d.Id) AS RootSubmissionId, d.PreviousSubmissionId,
       (SELECT COUNT(*) FROM prj.DataSubmissions v WHERE ISNULL(v.RootSubmissionId, v.Id)=ISNULL(d.RootSubmissionId, d.Id) AND v.IsDeleted=0) AS VersionCount,
       CAST(CASE WHEN d.Status IN ('NEEDS_INFO','REJECTED') AND sb.UserType='CUSTOMER' AND sb.CustomerId=@customerId THEN 1 ELSE 0 END AS BIT) AS CanResubmit
FROM prj.DataSubmissions d JOIN core.Files f ON f.Id=d.FileId JOIN sec.Users sb ON sb.Id=d.SubmittedBy LEFT JOIN sec.Users rv ON rv.Id=d.ReviewedBy
WHERE d.ProjectId=@projectId AND d.IsDeleted=0 AND d.SupersededById IS NULL ORDER BY d.SubmittedAt DESC, d.Id DESC", new { projectId, customerId = p.CustomerId });
    }

    /// <summary>Every version (newest first) and every action (oldest first) of the chain containing <paramref name="submissionId"/>.
    /// Portal callers never receive internal notes.</summary>
    public async Task<object> GetDataSubmissionHistoryAsync(long projectId, long submissionId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        var root = await c.ExecuteScalarAsync<long?>("SELECT ISNULL(RootSubmissionId, Id) FROM prj.DataSubmissions WHERE Id=@submissionId AND ProjectId=@projectId AND IsDeleted=0",
            new { submissionId, projectId });
        if (root is null) throw new NotFoundException("Data submission", submissionId);
        var versions = await c.QueryAsync(@"
SELECT d.Id, d.VersionNo, d.PreviousSubmissionId, d.SupersededById, d.SupersededAt, d.FileId, f.FileName, f.ContentType, f.SizeBytes, f.ScanStatus,
       d.Category, d.Title, d.Note, d.Status, d.ReviewNote, rv.FullName AS ReviewedByName, d.ReviewedAt, sb.FullName AS SubmittedByName, d.SubmittedAt
FROM prj.DataSubmissions d JOIN core.Files f ON f.Id=d.FileId JOIN sec.Users sb ON sb.Id=d.SubmittedBy LEFT JOIN sec.Users rv ON rv.Id=d.ReviewedBy
WHERE ISNULL(d.RootSubmissionId, d.Id)=@root AND d.ProjectId=@projectId AND d.IsDeleted=0 ORDER BY d.VersionNo DESC", new { root, projectId });
        var history = await c.QueryAsync(@"
SELECT h.Id, h.SubmissionId, h.VersionNo, h.Action, h.FromStatus, h.ToStatus, h.Note,
       CASE WHEN @cust=1 THEN NULL ELSE h.InternalNote END AS InternalNote, h.FileId, f.FileName,
       u.FullName AS ActorName, u.UserType AS ActorType, h.CreatedAt
FROM prj.DataSubmissionHistory h JOIN sec.Users u ON u.Id=h.ActorUserId LEFT JOIN core.Files f ON f.Id=h.FileId
WHERE h.RootSubmissionId=@root ORDER BY h.CreatedAt, h.Id", new { root, cust = IsCustomer ? 1 : 0 });
        return new { rootSubmissionId = root.Value, versions, history };
    }

    /// <summary>Staff review of the latest version. Status change, customer-visible note and internal note are kept in the history.</summary>
    public async Task ReviewDataAsync(long projectId, long submissionId, DataReviewRequest r, CancellationToken ct = default)
    {
        if (IsCustomer || !(_user.Has(ProjectPermissions.Manage) || _user.Has(ProjectPermissions.TasksUpdate))) throw new ForbiddenException();
        Validate(DataReviewStatuses.Contains(r.Status), "status", "Invalid review status.");
        Validate(r.Status is not ("NEEDS_INFO" or "REJECTED") || !string.IsNullOrWhiteSpace(r.ReviewNote), "reviewNote", "Please explain what is missing or wrong.");
        Validate(r.ReviewNote is null || r.ReviewNote.Length <= 2000, "reviewNote", "Note is too long (max 2000 characters).");
        Validate(r.InternalNote is null || r.InternalNote.Length <= 2000, "internalNote", "Note is too long (max 2000 characters).");
        var reviewNote = string.IsNullOrWhiteSpace(r.ReviewNote) ? null : r.ReviewNote.Trim();
        var internalNote = string.IsNullOrWhiteSpace(r.InternalNote) ? null : r.InternalNote.Trim();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var s = await LockSubmissionAsync(c, tx, projectId, submissionId) ?? throw new NotFoundException("Data submission", submissionId);
        if (s.SupersededById is not null)
            throw new BusinessRuleException("data_submission_superseded", "A newer version of this submission exists; review the latest version.");
        await c.ExecuteAsync("UPDATE prj.DataSubmissions SET Status=@Status, ReviewNote=@reviewNote, ReviewedBy=@uid, ReviewedAt=SYSUTCDATETIME() WHERE Id=@submissionId",
            new { r.Status, reviewNote, uid = _user.UserId, submissionId }, tx);
        await InsertDataHistoryAsync(c, tx, s.Id, s.RootSubmissionId, s.VersionNo, "REVIEWED", s.Status, r.Status, reviewNote, internalNote, null, _user.UserId!.Value);
        if (Notifier is { } n)
        {
            // customer submission → every active portal user of the submitter's company; staff submission → the submitter
            var recipients = s.SubmitterType == "CUSTOMER" && s.SubmitterCustomerId is not null
                ? (await c.QueryAsync<long>("SELECT Id FROM sec.Users WHERE CustomerId=@cid AND UserType='CUSTOMER' AND IsActive=1 AND IsDeleted=0",
                    new { cid = s.SubmitterCustomerId }, tx)).ToList()
                : new List<long> { s.SubmittedBy };
            var link = s.SubmitterType == "CUSTOMER" ? $"/portal/projects/{projectId}?tab=data" : $"/projects/{projectId}?tab=data";
            foreach (var uid in recipients.Where(u => u != _user.UserId))
                await n.NotifyAsync(c, tx, uid, "PORTAL_DATA_REVIEWED", $"Dữ liệu \"{s.Title}\" (lần {s.VersionNo}): {DataStatusVi(r.Status)}", reviewNote, link, "PROJECT", projectId, ct);
        }
        await _audit.WriteAsync(c, tx, "REVIEW_DATA", "PROJECT", projectId, null,
            new { submissionId, s.VersionNo, fromStatus = s.Status, r.Status, ReviewNote = reviewNote, InternalNote = internalNote }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Data submission {SubmissionId} reviewed {From} -> {To} by user {UserId}", submissionId, s.Status, r.Status, _user.UserId);
    }
}
