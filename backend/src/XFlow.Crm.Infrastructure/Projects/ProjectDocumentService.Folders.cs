using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>A custom document folder of a project (tree, at most <see cref="ProjectDocumentService.MaxFolderDepth"/> levels).</summary>
public sealed record ProjectFolderDto(long Id, long ProjectId, long? ParentId, string Name, int Depth, int SortOrder, int DocumentCount, int ChildCount);

public sealed record FolderRequest(string? Name, long? ParentId, int? SortOrder);

/// <summary>Document folders and per-document staff access lists.</summary>
public sealed partial class ProjectDocumentService
{
    public const int MaxFolderDepth = 3;

    /// <summary>Folders of a project (flat, the client builds the tree), with the number of documents (latest versions) and sub-folders.</summary>
    public async Task<IReadOnlyList<ProjectFolderDto>> ListFoldersAsync(long projectId, CancellationToken ct = default)
    {
        RequireStaff();
        await using var c = await _db.OpenAsync(ct);
        await LoadProjectAsync(c, projectId, ct);
        return (await c.QueryAsync<ProjectFolderDto>(new CommandDefinition(@"
SELECT fo.Id, fo.ProjectId, fo.ParentId, fo.Name, CAST(fo.Depth AS INT) AS Depth, fo.SortOrder,
       (SELECT COUNT(*) FROM prj.ProjectDocuments d JOIN core.Files f ON f.Id = d.FileId
        WHERE d.FolderId = fo.Id AND f.IsDeleted = 0 AND NOT EXISTS (SELECT 1 FROM core.Files n WHERE n.PreviousFileId = f.Id AND n.IsDeleted = 0)) AS DocumentCount,
       (SELECT COUNT(*) FROM prj.ProjectDocumentFolders ch WHERE ch.ParentId = fo.Id) AS ChildCount
FROM prj.ProjectDocumentFolders fo WHERE fo.ProjectId=@projectId
ORDER BY fo.Depth, fo.SortOrder, fo.Name", new { projectId }, cancellationToken: ct))).ToList();
    }

    private static string CleanFolderName(string? name)
    {
        var n = name?.Trim();
        if (string.IsNullOrEmpty(n)) throw ValidationException.For("name", "Nhập tên thư mục / The folder name is required.");
        if (n.Length > 200) throw ValidationException.For("name", "Tên thư mục tối đa 200 ký tự / The folder name is limited to 200 characters.");
        if (n.IndexOfAny(new[] { '/', '\\' }) >= 0) throw ValidationException.For("name", "Tên thư mục không chứa / hoặc \\ / The folder name cannot contain / or \\.");
        return n;
    }

    private static async Task EnsureUniqueNameAsync(System.Data.IDbConnection c, System.Data.IDbTransaction tx, long projectId, long? parentId, string name, long? exceptId, CancellationToken ct)
    {
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition(@"SELECT COUNT(*) FROM prj.ProjectDocumentFolders
WHERE ProjectId=@projectId AND ((@parentId IS NULL AND ParentId IS NULL) OR ParentId=@parentId) AND Name=@name AND (@exceptId IS NULL OR Id<>@exceptId)",
                new { projectId, parentId, name, exceptId }, tx, cancellationToken: ct)) > 0)
            throw new BusinessRuleException("folder_name_taken", "Đã có thư mục cùng tên ở cấp này / A folder with this name already exists here.");
    }

    public async Task<ProjectFolderDto> CreateFolderAsync(long projectId, FolderRequest r, CancellationToken ct = default)
    {
        RequireStaff();
        var name = CleanFolderName(r.Name);
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadProjectAsync(c, projectId, ct);
        RequireManage(p);
        await using var tx = await c.BeginTransactionAsync(ct);
        var depth = 1;
        if (r.ParentId is not null)
        {
            var parentDepth = await c.ExecuteScalarAsync<int?>(new CommandDefinition(
                "SELECT CAST(Depth AS INT) FROM prj.ProjectDocumentFolders WHERE Id=@ParentId AND ProjectId=@projectId", new { r.ParentId, projectId }, tx, cancellationToken: ct))
                ?? throw ValidationException.For("parentId", "Thư mục cha không thuộc dự án / The parent folder does not belong to this project.");
            depth = parentDepth + 1;
            if (depth > MaxFolderDepth)
                throw new BusinessRuleException("folder_too_deep", $"Thư mục tối đa {MaxFolderDepth} cấp / Folders can be nested at most {MaxFolderDepth} levels deep.");
        }
        await EnsureUniqueNameAsync(c, tx, projectId, r.ParentId, name, null, ct);
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO prj.ProjectDocumentFolders (ProjectId, ParentId, Name, Depth, SortOrder, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@projectId, @ParentId, @name, @depth, @sort, @now, @uid)",
            new { projectId, r.ParentId, name, depth, sort = r.SortOrder ?? 0, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "DOCUMENT_FOLDER_CREATED", "PROJECT", projectId, null, new { folderId = id, name, r.ParentId, depth }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Project {ProjectId}: document folder {FolderId} '{Name}' created by user {UserId}", projectId, id, name, _user.UserId);
        return new ProjectFolderDto(id, projectId, r.ParentId, name, depth, r.SortOrder ?? 0, 0, 0);
    }

    /// <summary>Renames / re-orders a folder (the parent cannot change: move documents instead).</summary>
    public async Task UpdateFolderAsync(long projectId, long folderId, FolderRequest r, CancellationToken ct = default)
    {
        RequireStaff();
        var name = CleanFolderName(r.Name);
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadProjectAsync(c, projectId, ct);
        RequireManage(p);
        await using var tx = await c.BeginTransactionAsync(ct);
        var old = await c.QuerySingleOrDefaultAsync<(long Id, long? ParentId, string Name, int SortOrder)>(new CommandDefinition(
            "SELECT Id, ParentId, Name, SortOrder FROM prj.ProjectDocumentFolders WHERE Id=@folderId AND ProjectId=@projectId", new { folderId, projectId }, tx, cancellationToken: ct));
        if (old.Id == 0) throw new NotFoundException("Folder", folderId);
        await EnsureUniqueNameAsync(c, tx, projectId, old.ParentId, name, folderId, ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE prj.ProjectDocumentFolders SET Name=@name, SortOrder=@sort, UpdatedAt=@now, UpdatedBy=@uid WHERE Id=@folderId",
            new { name, sort = r.SortOrder ?? old.SortOrder, now = _clock.UtcNow, uid = _user.UserId, folderId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "DOCUMENT_FOLDER_UPDATED", "PROJECT", projectId, new { folderId, old.Name, old.SortOrder }, new { folderId, name, r.SortOrder }, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Deletes an empty folder (no sub-folders, no documents).</summary>
    public async Task DeleteFolderAsync(long projectId, long folderId, CancellationToken ct = default)
    {
        RequireStaff();
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadProjectAsync(c, projectId, ct);
        RequireManage(p);
        await using var tx = await c.BeginTransactionAsync(ct);
        var name = await c.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT Name FROM prj.ProjectDocumentFolders WITH (UPDLOCK) WHERE Id=@folderId AND ProjectId=@projectId", new { folderId, projectId }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Folder", folderId);
        var used = await c.ExecuteScalarAsync<int>(new CommandDefinition(@"SELECT (SELECT COUNT(*) FROM prj.ProjectDocumentFolders WHERE ParentId=@folderId)
 + (SELECT COUNT(*) FROM prj.ProjectDocuments d JOIN core.Files f ON f.Id = d.FileId WHERE d.FolderId=@folderId AND f.IsDeleted=0)", new { folderId }, tx, cancellationToken: ct));
        if (used > 0) throw new BusinessRuleException("folder_not_empty", "Thư mục còn tài liệu hoặc thư mục con / The folder still contains documents or sub-folders.");
        // deleted files may still point at the folder: detach them first
        await c.ExecuteAsync(new CommandDefinition("UPDATE prj.ProjectDocuments SET FolderId=NULL WHERE FolderId=@folderId; DELETE FROM prj.ProjectDocumentFolders WHERE Id=@folderId;",
            new { folderId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "DOCUMENT_FOLDER_DELETED", "PROJECT", projectId, new { folderId, name }, null, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Restricts a document (all its versions) to some project roles and/or members; empty lists lift the restriction. The PM and project
    /// administrators always keep access. Listed users must be staff members (or the PM) of the project. Audited.
    /// </summary>
    public async Task<ProjectDocumentDto> SetAccessAsync(long projectId, long fileId, DocumentAccessRequest r, CancellationToken ct = default)
    {
        RequireStaff();
        var roles = (r.Roles ?? Array.Empty<string>()).Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
        var users = (r.UserIds ?? Array.Empty<long>()).Distinct().ToList();
        var badRole = roles.FirstOrDefault(x => !ProjectService.MemberRoles.Contains(x) || x == "CUSTOMER");
        if (badRole is not null) throw ValidationException.For("roles", $"Vai trò không hợp lệ / Invalid project role: {badRole}");
        if (roles.Count + users.Count > 50) throw ValidationException.For("roles", "Tối đa 50 mục / At most 50 entries.");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadProjectAsync(c, projectId, ct);
        RequireManage(p);
        var doc = await LoadFileAsync(c, projectId, fileId, null, ct);
        if (doc.DocType is null)
            throw new BusinessRuleException("document_unclassified", "Phân loại tài liệu trước khi phân quyền / Classify the document before restricting it.");
        if (users.Count > 0)
        {
            var valid = (await c.QueryAsync<long>(new CommandDefinition(@"
SELECT u.Id FROM sec.Users u WHERE u.Id IN @users AND u.UserType='STAFF' AND u.IsDeleted=0
  AND (EXISTS (SELECT 1 FROM prj.ProjectMembers m WHERE m.ProjectId=@projectId AND m.UserId=u.Id) OR u.Id = @pm)",
                new { users, projectId, pm = p.ProjectManagerId ?? -1 }, cancellationToken: ct))).ToHashSet();
            var bad = users.FirstOrDefault(x => !valid.Contains(x));
            if (bad != 0) throw ValidationException.For("userIds", $"Người dùng {bad} không phải thành viên dự án / User {bad} is not a member of this project.");
        }
        await using var tx = await c.BeginTransactionAsync(ct);
        var before = new { roles = doc.AccessRoles, userIds = doc.AccessUserIds };
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM prj.ProjectDocumentAccess WHERE RootFileId=@root", new { root = doc.RootFileId }, tx, cancellationToken: ct));
        var now = _clock.UtcNow;
        foreach (var role in roles)
            await c.ExecuteAsync(new CommandDefinition(@"INSERT INTO prj.ProjectDocumentAccess (ProjectId, RootFileId, ProjectRole, CreatedAt, CreatedBy)
VALUES (@projectId, @root, @role, @now, @uid)", new { projectId, root = doc.RootFileId, role, now, uid = _user.UserId }, tx, cancellationToken: ct));
        foreach (var userId in users)
            await c.ExecuteAsync(new CommandDefinition(@"INSERT INTO prj.ProjectDocumentAccess (ProjectId, RootFileId, UserId, CreatedAt, CreatedBy)
VALUES (@projectId, @root, @userId, @now, @uid)", new { projectId, root = doc.RootFileId, userId, now, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "DOCUMENT_ACCESS_CHANGED", "PROJECT", projectId, new { fileId, before.roles, before.userIds },
            new { fileId, doc.FileName, roles, userIds = users }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Project {ProjectId}: document {FileId} access set to roles [{Roles}] users [{Users}] by user {UserId}",
            projectId, fileId, string.Join(",", roles), string.Join(",", users), _user.UserId);
        return await LoadFileAsync(c, projectId, fileId, null, ct);
    }
}
