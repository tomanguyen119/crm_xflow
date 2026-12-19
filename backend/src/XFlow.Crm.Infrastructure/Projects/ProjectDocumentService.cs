using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>A project document as the project team sees it (latest version of a version chain, or one version in the history).</summary>
public sealed class ProjectDocumentDto
{
    public long FileId { get; init; }
    public long ProjectId { get; init; }
    public long RootFileId { get; init; }
    public string FileName { get; init; } = "";
    public string ContentType { get; init; } = "";
    public long SizeBytes { get; init; }
    public string ScanStatus { get; init; } = "";
    public int VersionNo { get; init; }
    public long? PreviousFileId { get; init; }
    /// <summary>Null = not classified yet (a project file uploaded outside the documents screen, e.g. customer data).</summary>
    public string? DocType { get; init; }
    public long? PhaseId { get; init; }
    public string? PhaseCode { get; init; }
    public string? PhaseName { get; init; }
    public int? PhaseSortOrder { get; init; }
    public string? Title { get; init; }
    /// <summary>INTERNAL (project team only) or CUSTOMER (shared with the customer portal).</summary>
    public string Visibility { get; init; } = ProjectDocumentVisibility.Internal;
    public bool UploadedByCustomer { get; init; }
    public DateTime? SharedAt { get; init; }
    public string? SharedByName { get; init; }
    public DateTime CreatedAt { get; init; }
    public string? CreatedByName { get; init; }
    /// <summary>Custom folder of the document (prj.ProjectDocumentFolders), in addition to the phase.</summary>
    public long? FolderId { get; init; }
    public string? FolderName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? AccessRolesCsv { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? AccessUserIdsCsv { get; init; }
    /// <summary>Staff restriction: project roles allowed to see the document (empty = every project member when nothing is restricted).</summary>
    public IReadOnlyList<string> AccessRoles => Split(AccessRolesCsv);
    /// <summary>Staff restriction: members allowed to see the document.</summary>
    public IReadOnlyList<long> AccessUserIds => Split(AccessUserIdsCsv).Select(long.Parse).ToList();
    /// <summary>True when the document is restricted to <see cref="AccessRoles"/> / <see cref="AccessUserIds"/> (plus the PM and project administrators).</summary>
    public bool IsRestricted => AccessRolesCsv is not null || AccessUserIdsCsv is not null;

    private static IReadOnlyList<string> Split(string? csv) =>
        string.IsNullOrEmpty(csv) ? Array.Empty<string>() : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>Concurrency token of the classification row (null while unclassified); required by classify / share.</summary>
    public byte[]? RowVersion { get; init; }
}

/// <summary>A document shared with the customer (portal). Carries no internal data (scan details, staff names, internal files).</summary>
public sealed class PortalDocumentDto
{
    public long FileId { get; init; }
    public string FileName { get; init; } = "";
    public string ContentType { get; init; } = "";
    public long SizeBytes { get; init; }
    public int VersionNo { get; init; }
    public string DocType { get; init; } = "";
    public long? PhaseId { get; init; }
    public string? PhaseName { get; init; }
    public int? PhaseSortOrder { get; init; }
    public string? Title { get; init; }
    public DateTime? SharedAt { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed record ProjectDocumentQuery(long? PhaseId = null, string? DocType = null, bool UnclassifiedOnly = false, long? FolderId = null);

public sealed record ClassifyDocumentRequest(string DocType, long? PhaseId, string? Title, string? RowVersion = null, long? FolderId = null);

/// <summary>Staff restriction of a document: empty lists remove the restriction (every project member may see it).</summary>
public sealed record DocumentAccessRequest(IReadOnlyList<string>? Roles, IReadOnlyList<long>? UserIds);

public sealed record ShareDocumentRequest(bool Shared, string? RowVersion = null);

public sealed record ProjectDocumentUpload(string FileName, string? ContentType, long Length, Func<Stream> OpenStream, string? DocType, long? PhaseId,
    string? Title, long? PreviousFileId, long? FolderId = null);

/// <summary>
/// Project document management on top of the generic project files (core.Files, EntityType PROJECT): fixed document types,
/// classification by project phase, version history (core.Files version chain) and sharing with the customer portal.
/// Staff follow the project access rule (<see cref="ProjectService.StaffAccessFilter"/>); classifying and sharing needs
/// projects.manage or being the project manager. Only CLEAN (virus-scanned) files can be shared. Portal users only ever see
/// shared, CLEAN, classified documents of their own company's project; anything else is answered as not found.
/// </summary>
public sealed partial class ProjectDocumentService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly FileService _files;
    private readonly ILogger<ProjectDocumentService> _log;

    public ProjectDocumentService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, FileService files,
        ILogger<ProjectDocumentService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _files = files; _log = log; }

    private bool IsCustomer => _user.CustomerId is not null || _user.DataScope == DataScope.Customer;

    private const string StaffSelect = @"
SELECT f.Id AS FileId, f.EntityId AS ProjectId, COALESCE(d.RootFileId, f.Id) AS RootFileId, f.FileName, f.ContentType, f.SizeBytes, f.ScanStatus,
       f.VersionNo, f.PreviousFileId, d.DocType, d.PhaseId, ph.Code AS PhaseCode, ph.Name AS PhaseName, ph.SortOrder AS PhaseSortOrder, d.Title,
       CASE WHEN f.IsCustomerVisible = 1 THEN 'CUSTOMER' ELSE 'INTERNAL' END AS Visibility,
       CAST(CASE WHEN cu.UserType = 'CUSTOMER' THEN 1 ELSE 0 END AS BIT) AS UploadedByCustomer,
       d.SharedAt, su.FullName AS SharedByName, f.CreatedAt, cu.FullName AS CreatedByName, d.FolderId, fo.Name AS FolderName,
       STUFF((SELECT ',' + a.ProjectRole FROM prj.ProjectDocumentAccess a WHERE a.RootFileId = d.RootFileId AND a.ProjectRole IS NOT NULL
               FOR XML PATH(''), TYPE).value('.', 'NVARCHAR(MAX)'), 1, 1, '') AS AccessRolesCsv,
       STUFF((SELECT ',' + CAST(a.UserId AS VARCHAR(20)) FROM prj.ProjectDocumentAccess a WHERE a.RootFileId = d.RootFileId AND a.UserId IS NOT NULL
               FOR XML PATH(''), TYPE).value('.', 'NVARCHAR(MAX)'), 1, 1, '') AS AccessUserIdsCsv,
       d.RowVersion
FROM core.Files f
LEFT JOIN prj.ProjectDocuments d ON d.FileId = f.Id
LEFT JOIN prj.ProjectDocumentFolders fo ON fo.Id = d.FolderId
LEFT JOIN prj.ProjectPhases ph ON ph.Id = d.PhaseId
LEFT JOIN sec.Users cu ON cu.Id = f.CreatedBy
LEFT JOIN sec.Users su ON su.Id = d.SharedBy";

    // ------------------------------------------------------------------ access
    private sealed record ProjectRef(long Id, long CustomerId, long? ProjectManagerId);

    /// <summary>404 when the project does not exist or belongs to another customer (portal); 403 for staff outside the project.</summary>
    private async Task<ProjectRef> LoadProjectAsync(SqlConnection c, long projectId, CancellationToken ct)
    {
        var p = await c.QuerySingleOrDefaultAsync<ProjectRef>(new CommandDefinition(
            "SELECT Id, CustomerId, ProjectManagerId FROM prj.Projects WHERE Id=@projectId AND IsDeleted=0", new { projectId }, cancellationToken: ct))
            ?? throw new NotFoundException("Project", projectId);
        if (IsCustomer)
        {
            if (_user.CustomerId is null || p.CustomerId != _user.CustomerId) throw new NotFoundException("Project", projectId);
            return p;
        }
        var (sql, prm) = ProjectService.StaffAccessFilter(_user, "p");
        prm.Add("projectId", projectId);
        var ok = await c.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT CASE WHEN {sql} THEN 1 ELSE 0 END FROM prj.Projects p WHERE p.Id=@projectId", prm, cancellationToken: ct));
        if (ok == 0) throw new ForbiddenException("Bạn không phải thành viên dự án / You are not a member of this project.");
        return p;
    }

    private void RequireStaff()
    {
        if (IsCustomer) throw new ForbiddenException();
    }

    /// <summary>Classifying, uploading and sharing documents: projects.manage, or the project manager of this project.</summary>
    private void RequireManage(ProjectRef p)
    {
        if (IsCustomer || !(_user.Has(ProjectPermissions.Manage) || (p.ProjectManagerId is not null && p.ProjectManagerId == _user.UserId)))
            throw new ForbiddenException("Chỉ PM hoặc người quản lý dự án được thực hiện / Only the project manager or a project administrator can do this.");
    }

    /// <summary>
    /// Per-document staff restriction (prj.ProjectDocumentAccess, keyed by the version-chain root) as a SQL predicate on a core.Files alias
    /// of a PROJECT file. Unrestricted documents pass; restricted ones only for project administrators (projects.manage), the project
    /// manager, the listed members and members holding a listed project role. Customers are governed by the CUSTOMER visibility instead.
    /// Used by the documents API and by the generic file API (list / download of PROJECT files).
    /// </summary>
    public static (string Sql, DynamicParameters Params) DocumentAccessFilter(ICurrentUser u, string fileAlias)
    {
        var p = new DynamicParameters();
        if (u.CustomerId is not null || u.DataScope == DataScope.Customer || u.Has(ProjectPermissions.Manage)) return ("1=1", p);
        p.Add("__docUser", u.UserId ?? -1);
        return ($@"(NOT EXISTS (SELECT 1 FROM prj.ProjectDocuments d0 JOIN prj.ProjectDocumentAccess a0 ON a0.RootFileId = d0.RootFileId WHERE d0.FileId = {fileAlias}.Id)
  OR EXISTS (SELECT 1 FROM prj.Projects p0 WHERE p0.Id = {fileAlias}.EntityId AND p0.ProjectManagerId = @__docUser)
  OR EXISTS (SELECT 1 FROM prj.ProjectDocuments d1 JOIN prj.ProjectDocumentAccess a1 ON a1.RootFileId = d1.RootFileId
             WHERE d1.FileId = {fileAlias}.Id AND (a1.UserId = @__docUser
               OR a1.ProjectRole IN (SELECT m.ProjectRole FROM prj.ProjectMembers m WHERE m.ProjectId = {fileAlias}.EntityId AND m.UserId = @__docUser))))", p);
    }

    private async Task EnsureDocumentVisibleAsync(SqlConnection c, long fileId, CancellationToken ct)
    {
        var (sql, prm) = DocumentAccessFilter(_user, "f");
        prm.Add("fileId", fileId);
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM core.Files f WHERE f.Id=@fileId AND {sql}", prm, cancellationToken: ct)) == 0)
            throw new NotFoundException("Document", fileId);
    }

    private static async Task ValidateFolderAsync(SqlConnection c, long projectId, long? folderId, CancellationToken ct)
    {
        if (folderId is null) return;
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM prj.ProjectDocumentFolders WHERE Id=@folderId AND ProjectId=@projectId",
                new { folderId, projectId }, cancellationToken: ct)) == 0)
            throw ValidationException.For("folderId", "Thư mục không thuộc dự án / The folder does not belong to this project.");
    }

    private static string? NormalizeType(string? docType) => string.IsNullOrWhiteSpace(docType) ? null : docType.Trim().ToUpperInvariant();

    private static void ValidateType(string? docType)
    {
        if (!ProjectDocumentTypes.IsValid(docType))
            throw ValidationException.For("docType", $"Loại tài liệu không hợp lệ / Invalid document type. Allowed: {string.Join(", ", ProjectDocumentTypes.All)}");
    }

    private static async Task ValidatePhaseAsync(SqlConnection c, long projectId, long? phaseId, CancellationToken ct)
    {
        if (phaseId is null) return;
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM prj.ProjectPhases WHERE Id=@phaseId AND ProjectId=@projectId",
                new { phaseId, projectId }, cancellationToken: ct)) == 0)
            throw ValidationException.For("phaseId", "Giai đoạn không thuộc dự án / The phase does not belong to this project.");
    }

    private static string? CleanTitle(string? title)
    {
        var t = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (t is { Length: > 300 }) throw ValidationException.For("title", "Tiêu đề tối đa 300 ký tự / Title is limited to 300 characters.");
        return t;
    }

    private static async Task<ProjectDocumentDto> LoadFileAsync(SqlConnection c, long projectId, long fileId, IDbTransaction? tx, CancellationToken ct) =>
        await c.QuerySingleOrDefaultAsync<ProjectDocumentDto>(new CommandDefinition(
            $"{StaffSelect} WHERE f.Id=@fileId AND f.EntityType='PROJECT' AND f.EntityId=@projectId AND f.IsDeleted=0",
            new { fileId, projectId }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("Document", fileId);

    /// <summary>Every file of the version chain <paramref name="fileId"/> belongs to (same project), and the chain's first file.</summary>
    private static async Task<(long Root, IReadOnlyList<long> Ids)> ChainAsync(SqlConnection c, long projectId, long fileId, IDbTransaction? tx, CancellationToken ct)
    {
        var root = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
WITH up AS (SELECT Id, PreviousFileId, 0 AS Depth FROM core.Files WHERE Id=@fileId
            UNION ALL SELECT f.Id, f.PreviousFileId, up.Depth + 1 FROM core.Files f JOIN up ON f.Id = up.PreviousFileId WHERE up.Depth < 1000)
SELECT TOP 1 Id FROM up ORDER BY Depth DESC OPTION (MAXRECURSION 1000)", new { fileId }, tx, cancellationToken: ct));
        var ids = (await c.QueryAsync<long>(new CommandDefinition(@"
WITH down AS (SELECT Id, 0 AS Depth FROM core.Files WHERE Id=@root
              UNION ALL SELECT f.Id, down.Depth + 1 FROM core.Files f JOIN down ON f.PreviousFileId = down.Id WHERE down.Depth < 1000)
SELECT d.Id FROM down d JOIN core.Files f ON f.Id = d.Id WHERE f.EntityType='PROJECT' AND f.EntityId=@projectId OPTION (MAXRECURSION 1000)",
            new { root, projectId }, tx, cancellationToken: ct))).ToList();
        return (root, ids);
    }

    // ------------------------------------------------------------------ queries
    /// <summary>Latest version of every project file with its document metadata (staff), filterable by phase / type / unclassified.</summary>
    public async Task<IReadOnlyList<ProjectDocumentDto>> ListAsync(long projectId, ProjectDocumentQuery q, CancellationToken ct = default)
    {
        RequireStaff();
        var docType = NormalizeType(q.DocType);
        if (docType is not null) ValidateType(docType);
        await using var c = await _db.OpenAsync(ct);
        await LoadProjectAsync(c, projectId, ct);
        var (accessSql, prm) = DocumentAccessFilter(_user, "f");
        prm.AddDynamicParams(new { projectId, q.PhaseId, docType, unclassified = q.UnclassifiedOnly ? 1 : 0, q.FolderId });
        var sql = $@"{StaffSelect}
WHERE f.EntityType='PROJECT' AND f.EntityId=@projectId AND f.IsDeleted=0
  AND NOT EXISTS (SELECT 1 FROM core.Files n WHERE n.PreviousFileId = f.Id AND n.IsDeleted = 0)
  AND (@phaseId IS NULL OR d.PhaseId = @phaseId)
  AND (@docType IS NULL OR d.DocType = @docType)
  AND (@unclassified = 0 OR d.FileId IS NULL)
  AND (@FolderId IS NULL OR d.FolderId = @FolderId)
  AND {accessSql}
ORDER BY CASE WHEN ph.SortOrder IS NULL THEN 1 ELSE 0 END, ph.SortOrder, d.DocType, f.CreatedAt DESC, f.Id DESC";
        return (await c.QueryAsync<ProjectDocumentDto>(new CommandDefinition(sql, prm, cancellationToken: ct))).ToList();
    }

    /// <summary>All versions of the document <paramref name="fileId"/> belongs to, newest first (staff).</summary>
    public async Task<IReadOnlyList<ProjectDocumentDto>> VersionsAsync(long projectId, long fileId, CancellationToken ct = default)
    {
        RequireStaff();
        await using var c = await _db.OpenAsync(ct);
        await LoadProjectAsync(c, projectId, ct);
        await LoadFileAsync(c, projectId, fileId, null, ct);
        await EnsureDocumentVisibleAsync(c, fileId, ct);
        var (_, ids) = await ChainAsync(c, projectId, fileId, null, ct);
        return (await c.QueryAsync<ProjectDocumentDto>(new CommandDefinition(
            $"{StaffSelect} WHERE f.Id IN @ids AND f.IsDeleted=0 ORDER BY f.VersionNo DESC, f.Id DESC", new { ids }, cancellationToken: ct))).ToList();
    }

    /// <summary>
    /// Portal: the latest shared version of each classified document of the customer's own project, only CLEAN files.
    /// Another company's project → 404. Downloads go through GET /api/v1/files/{id}/download (customer-visible files only).
    /// </summary>
    public async Task<IReadOnlyList<PortalDocumentDto>> ListForCustomerAsync(long projectId, CancellationToken ct = default)
    {
        if (!IsCustomer || _user.CustomerId is null) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        await LoadProjectAsync(c, projectId, ct);
        return (await c.QueryAsync<PortalDocumentDto>(new CommandDefinition(@"
WITH s AS (
    SELECT f.Id AS FileId, f.FileName, f.ContentType, f.SizeBytes, f.VersionNo, d.DocType, d.PhaseId, ph.Name AS PhaseName, ph.SortOrder AS PhaseSortOrder,
           d.Title, d.SharedAt, f.CreatedAt,
           ROW_NUMBER() OVER (PARTITION BY d.RootFileId ORDER BY f.VersionNo DESC, f.Id DESC) AS Rn
    FROM prj.ProjectDocuments d
    JOIN core.Files f ON f.Id = d.FileId
    JOIN prj.Projects p ON p.Id = d.ProjectId
    LEFT JOIN prj.ProjectPhases ph ON ph.Id = d.PhaseId
    WHERE d.ProjectId = @projectId AND p.CustomerId = @customerId AND p.IsDeleted = 0
      AND f.EntityType = 'PROJECT' AND f.EntityId = @projectId AND f.IsDeleted = 0
      AND f.IsCustomerVisible = 1 AND f.ScanStatus = 'CLEAN')
SELECT FileId, FileName, ContentType, SizeBytes, VersionNo, DocType, PhaseId, PhaseName, PhaseSortOrder, Title, SharedAt, CreatedAt
FROM s WHERE Rn = 1
ORDER BY CASE WHEN PhaseSortOrder IS NULL THEN 1 ELSE 0 END, PhaseSortOrder, DocType, CreatedAt DESC",
            new { projectId, customerId = _user.CustomerId }, cancellationToken: ct))).ToList();
    }

    // ------------------------------------------------------------------ commands
    /// <summary>
    /// Uploads a document (virus-scanned and stored by <see cref="FileService"/>, internal at first) with its type and phase.
    /// A new version (<see cref="ProjectDocumentUpload.PreviousFileId"/>) keeps the previous version's type, phase and title unless
    /// given, and stays shared with the customer only when the previous version was shared and the new file is CLEAN.
    /// </summary>
    public async Task<ProjectDocumentDto> UploadAsync(long projectId, ProjectDocumentUpload u, CancellationToken ct = default)
    {
        RequireStaff();
        var docType = NormalizeType(u.DocType);
        if (docType is not null) ValidateType(docType);
        var title = CleanTitle(u.Title);
        long? phaseId = u.PhaseId;
        long? folderId = u.FolderId;
        long root;
        var inheritShare = false;
        await using (var c = await _db.OpenAsync(ct))
        {
            var p = await LoadProjectAsync(c, projectId, ct);
            RequireManage(p);
            if (u.PreviousFileId is { } prevId)
            {
                ProjectDocumentDto prev;
                try { prev = await LoadFileAsync(c, projectId, prevId, null, ct); }
                catch (NotFoundException) { throw ValidationException.For("previousFileId", "Phiên bản trước không thuộc dự án / The previous version is not a file of this project."); }
                docType ??= prev.DocType;
                phaseId ??= prev.PhaseId;
                folderId ??= prev.FolderId;
                title ??= prev.Title;
                root = prev.RootFileId;
                inheritShare = prev.DocType is not null && prev.Visibility == ProjectDocumentVisibility.Customer && prev.SharedAt is not null;
            }
            else root = 0;
            if (docType is null) throw ValidationException.For("docType", "Chọn loại tài liệu / The document type is required.");
            await ValidatePhaseAsync(c, projectId, phaseId, ct);
            await ValidateFolderAsync(c, projectId, folderId, ct);
        }

        var file = await _files.UploadAsync(new FileUploadCommand("PROJECT", projectId, docType, u.FileName, u.ContentType, u.Length, u.OpenStream,
            u.PreviousFileId, false), ct);
        var share = inheritShare && file.ScanStatus == "CLEAN";
        if (root == 0) root = file.Id;

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var now = _clock.UtcNow;
        // a chain started outside the documents screen gets its earlier versions classified too, so the history stays one document
        var (chainRoot, chain) = await ChainAsync(conn, projectId, file.Id, tx, ct);
        if (u.PreviousFileId is not null) root = chainRoot;
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO prj.ProjectDocuments (FileId, ProjectId, RootFileId, DocType, PhaseId, Title, SharedAt, SharedBy, CreatedAt, CreatedBy, FolderId)
SELECT f.Id, @projectId, @root, @docType, @phaseId, @title, NULL, NULL, @now, @uid, @folderId
FROM core.Files f WHERE f.Id IN @chain AND NOT EXISTS (SELECT 1 FROM prj.ProjectDocuments d WHERE d.FileId = f.Id)",
            new { projectId, root, docType, phaseId, title, now, uid = _user.UserId, chain, folderId }, tx, cancellationToken: ct));
        if (share)
        {
            await conn.ExecuteAsync(new CommandDefinition("UPDATE core.Files SET IsCustomerVisible=1 WHERE Id=@id", new { id = file.Id }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("UPDATE prj.ProjectDocuments SET SharedAt=@now, SharedBy=@uid WHERE FileId=@id",
                new { id = file.Id, now, uid = _user.UserId }, tx, cancellationToken: ct));
        }
        await _audit.WriteAsync(conn, tx, "DOCUMENT_UPLOADED", "PROJECT", projectId, null,
            new { fileId = file.Id, file.FileName, docType, phaseId, folderId, title, file.VersionNo, previousFileId = u.PreviousFileId, file.ScanStatus, shared = share }, ct);
        if (share)
            await _audit.WriteAsync(conn, tx, "DOCUMENT_SHARED", "PROJECT", projectId, null, new { fileId = file.Id, file.FileName, docType, inherited = true }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Project {ProjectId}: document {FileId} ({DocType}, v{Version}) uploaded by user {UserId}, shared={Shared}",
            projectId, file.Id, docType, file.VersionNo, _user.UserId, share);
        return await LoadFileAsync(conn, projectId, file.Id, null, ct);
    }

    /// <summary>Sets the type / phase / title of a document; applies to every version of it (also classifies a plain project file).</summary>
    public async Task<ProjectDocumentDto> ClassifyAsync(long projectId, long fileId, ClassifyDocumentRequest r, CancellationToken ct = default)
    {
        RequireStaff();
        var docType = NormalizeType(r.DocType);
        ValidateType(docType);
        var title = CleanTitle(r.Title);
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadProjectAsync(c, projectId, ct);
        RequireManage(p);
        var before = await LoadFileAsync(c, projectId, fileId, null, ct);
        await ValidatePhaseAsync(c, projectId, r.PhaseId, ct);
        await ValidateFolderAsync(c, projectId, r.FolderId, ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (before.RowVersion is not null) // already classified: optimistic concurrency (a plain file has no row yet)
            await Concurrency.CheckAsync(c, tx, "prj.ProjectDocuments", fileId, r.RowVersion, "document", ct);
        var (root, chain) = await ChainAsync(c, projectId, fileId, tx, ct);
        var now = _clock.UtcNow;
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE prj.ProjectDocuments SET DocType=@docType, PhaseId=@PhaseId, Title=@title, RootFileId=@root, FolderId=@FolderId, UpdatedAt=@now, UpdatedBy=@uid WHERE FileId IN @chain;
INSERT INTO prj.ProjectDocuments (FileId, ProjectId, RootFileId, DocType, PhaseId, Title, CreatedAt, CreatedBy, FolderId)
SELECT f.Id, @projectId, @root, @docType, @PhaseId, @title, @now, @uid, @FolderId
FROM core.Files f WHERE f.Id IN @chain AND NOT EXISTS (SELECT 1 FROM prj.ProjectDocuments d WHERE d.FileId = f.Id);
UPDATE prj.ProjectDocumentAccess SET RootFileId=@root WHERE RootFileId IN @chain AND RootFileId <> @root;",
            new { docType, r.PhaseId, title, root, now, uid = _user.UserId, chain, projectId, r.FolderId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "DOCUMENT_CLASSIFIED", "PROJECT", projectId,
            new { fileId, before.DocType, before.PhaseId, before.Title, before.FolderId }, new { fileId, docType, r.PhaseId, title, r.FolderId, versions = chain.Count }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Project {ProjectId}: document {FileId} classified as {DocType} (phase {PhaseId}) by user {UserId}",
            projectId, fileId, docType, r.PhaseId, _user.UserId);
        return await LoadFileAsync(c, projectId, fileId, null, ct);
    }

    /// <summary>Shares a document version with the customer (only CLEAN, classified files) or makes it internal again.</summary>
    public async Task<ProjectDocumentDto> ShareAsync(long projectId, long fileId, bool shared, string? rowVersion, CancellationToken ct = default)
    {
        RequireStaff();
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadProjectAsync(c, projectId, ct);
        RequireManage(p);
        var doc = await LoadFileAsync(c, projectId, fileId, null, ct);
        if (doc.DocType is null)
            throw new BusinessRuleException("document_unclassified", "Phân loại tài liệu trước khi chia sẻ / Classify the document before sharing it.");
        if (shared && doc.ScanStatus != "CLEAN")
        {
            _log.LogWarning("Project {ProjectId}: refused to share document {FileId} with scan status {ScanStatus}", projectId, fileId, doc.ScanStatus);
            throw new BusinessRuleException("document_not_clean",
                "Chỉ chia sẻ được tệp đã quét virus an toàn (CLEAN) / Only files with a clean virus scan can be shared with the customer.");
        }
        if (!shared && doc.UploadedByCustomer)
            throw new BusinessRuleException("document_customer_upload",
                "Tệp do khách hàng tải lên luôn hiển thị với khách hàng / Files uploaded by the customer always stay visible to them.");
        var isShared = doc.Visibility == ProjectDocumentVisibility.Customer;
        Concurrency.Parse(rowVersion);
        if (isShared == shared && (!shared || doc.SharedAt is not null)) return doc;

        await using var tx = await c.BeginTransactionAsync(ct);
        await Concurrency.CheckAsync(c, tx, "prj.ProjectDocuments", fileId, rowVersion, "document", ct);
        var now = _clock.UtcNow;
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE core.Files SET IsCustomerVisible=@shared WHERE Id=@fileId;
UPDATE prj.ProjectDocuments SET SharedAt=CASE WHEN @shared=1 THEN @now END, SharedBy=CASE WHEN @shared=1 THEN @uid END, UpdatedAt=@now, UpdatedBy=@uid
WHERE FileId=@fileId;", new { shared, fileId, now, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, shared ? "DOCUMENT_SHARED" : "DOCUMENT_UNSHARED", "PROJECT", projectId,
            new { fileId, visibility = doc.Visibility }, new { fileId, doc.FileName, doc.DocType, doc.VersionNo,
                visibility = shared ? ProjectDocumentVisibility.Customer : ProjectDocumentVisibility.Internal }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Project {ProjectId}: document {FileId} {Action} by user {UserId}", projectId, fileId, shared ? "shared with the customer" : "made internal", _user.UserId);
        return await LoadFileAsync(c, projectId, fileId, null, ct);
    }
}
