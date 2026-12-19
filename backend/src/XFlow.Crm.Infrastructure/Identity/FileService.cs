using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Identity;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>
/// Declares an entity type that files can be attached to, and how access is authorised.
/// Other modules can register more (services.AddSingleton(new FileEntityDefinition(...))).
/// </summary>
/// <param name="EntityType">UPPER_SNAKE entity type code used in core.Files.EntityType.</param>
/// <param name="Table">Table holding the entity (alias <c>e</c>, must have Id and IsDeleted).</param>
/// <param name="ReadPermission">Permission required to list/download.</param>
/// <param name="WritePermission">Permission required to upload/delete.</param>
/// <param name="OwnerSql">SQL expression (alias e) of the owning user for data-scope checks; null = no data-scope check.</param>
/// <param name="CustomerSql">SQL expression (alias e) of the customer id; null = never visible to customer-portal users.</param>
/// <param name="CustomerCanUpload">Portal users of the owning customer may upload (e.g. project data, ticket evidence). Uploads are still virus-scanned.</param>
/// <param name="StaffAccess">Optional record-level access rule for staff when visibility is not a plain owner column (e.g. project
/// membership). Returns a SQL predicate on alias <c>e</c> and its parameters; it replaces the <paramref name="OwnerSql"/> data-scope check.
/// It must be the same rule the owning module applies to the record itself, so files are never more visible than their record.</param>
/// <param name="AuthorSql">Optional SQL expression (alias e) of the record's author. When set, only the author may upload or delete files
/// (staff and portal users alike), e.g. attachments of a comment belong to whoever wrote it.</param>
/// <param name="CustomerVisibleSql">Optional SQL predicate (alias e). When set, a file's IsCustomerVisible is derived from the record at upload
/// (e.g. a public comment's attachments are shared with the customer, an internal comment's never are) instead of the request flag.</param>
/// <param name="RejectInfected">Refuse (422 file_infected) and discard an upload the virus scanner reports as infected instead of storing it flagged.</param>
/// <param name="FileAccess">Optional per-file rule on top of the record rule: a SQL predicate on alias <c>f</c> (core.Files) and its parameters,
/// e.g. a project document restricted to some project roles. Files failing it are hidden from lists and answered 404 on download.</param>
public sealed record FileEntityDefinition(string EntityType, string Table, string ReadPermission, string WritePermission,
    string? OwnerSql, string? CustomerSql, bool CustomerCanUpload = false,
    Func<ICurrentUser, (string Sql, DynamicParameters Params)>? StaffAccess = null,
    string? AuthorSql = null, string? CustomerVisibleSql = null, bool RejectInfected = false,
    Func<ICurrentUser, (string Sql, DynamicParameters Params)>? FileAccess = null);

public sealed partial class FileService
{
    public static readonly FileEntityDefinition[] DefaultEntities =
    {
        new("LEAD", "crm.Leads", Permissions.LeadsView, Permissions.LeadsUpdate, "e.OwnerUserId", null),
        new("CUSTOMER", "crm.Customers", Permissions.CustomersView, Permissions.CustomersUpdate, "e.OwnerUserId", "e.Id"),
        // contacts are scoped by their customer's owner (as ContactService does)
        new("CONTACT", "crm.Contacts", Permissions.CustomersView, Permissions.CustomersUpdate,
            "(SELECT cu.OwnerUserId FROM crm.Customers cu WHERE cu.Id = e.CustomerId AND cu.IsDeleted = 0)", "e.CustomerId"),
        new("OPPORTUNITY", "crm.Opportunities", Permissions.OpportunitiesView, Permissions.OpportunitiesUpdate, "e.OwnerUserId", "e.CustomerId"),
        new("QUOTATION", "sales.Quotations", Permissions.QuotationsView, Permissions.QuotationsUpdate, "e.OwnerUserId", "e.CustomerId"),
        new("CONTRACT", "sales.Contracts", Permissions.ContractsView, Permissions.ContractsUpdate, "e.OwnerUserId", "e.CustomerId"),
        new("PAYMENT", "sales.Payments", Permissions.PaymentsView, Permissions.PaymentsRecord,
            "(SELECT c.OwnerUserId FROM sales.Contracts c WHERE c.Id = e.ContractId)", "e.CustomerId"),
        new("TASK", "crm.Tasks", Permissions.TasksView, Permissions.TasksManage, "e.AssigneeUserId", null),
        new("ACTIVITY", "crm.Activities", Permissions.ActivitiesManage, Permissions.ActivitiesManage, "e.UserId", null),
        new("PRODUCT", "crm.Products", Permissions.ProductsView, Permissions.ProductsManage, null, null),
    };

    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IFileStorage _storage;
    private readonly IFileScanner _scanner;
    private readonly StorageOptions _opt;
    private readonly ILogger<FileService> _log;
    private readonly Dictionary<string, FileEntityDefinition> _entities;

    public FileService(IDbConnectionFactory db, IClock clock, ICurrentUser user, IAuditWriter audit, IFileStorage storage, IFileScanner scanner,
        StorageOptions opt, IEnumerable<FileEntityDefinition> extraEntities, ILogger<FileService> log)
    {
        _db = db; _clock = clock; _user = user; _audit = audit; _storage = storage; _scanner = scanner; _opt = opt; _log = log;
        _entities = new Dictionary<string, FileEntityDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DefaultEntities.Concat(extraEntities)) _entities[d.EntityType] = d;
    }

    public long MaxUploadBytes => (long)Math.Max(1, _opt.MaxUploadMb) * 1024 * 1024;

    [GeneratedRegex("^[A-Z0-9_]{1,50}$")]
    private static partial Regex CategoryRegex();

    private bool IsCustomerUser => _user.DataScope == DataScope.Customer || _user.CustomerId is not null;

    // ------------------------------------------------------------------ access control
    private FileEntityDefinition Definition(string? entityType) =>
        entityType is not null && _entities.TryGetValue(entityType.Trim(), out var d) ? d
            : throw ValidationException.For("entityType", $"Loại đối tượng không hỗ trợ đính kèm / Unsupported entity type: {entityType}");

    /// <summary>Checks permission, entity existence, data scope (staff) or customer ownership (portal users).</summary>
    private async Task AuthorizeAsync(IDbConnection conn, FileEntityDefinition def, long entityId, bool write, CancellationToken ct)
    {
        if (IsCustomerUser)
        {
            if ((write && !def.CustomerCanUpload) || def.CustomerSql is null || _user.CustomerId is null) throw new ForbiddenException();
            var customerId = await conn.QuerySingleOrDefaultAsync<long?>(new CommandDefinition(
                $"SELECT {def.CustomerSql} FROM {def.Table} e WHERE e.Id=@entityId AND e.IsDeleted=0", new { entityId }, cancellationToken: ct));
            if (customerId != _user.CustomerId) throw new NotFoundException(def.EntityType, entityId);
            await RequireAuthorAsync(conn, def, entityId, write, ct);
            return;
        }

        if (!_user.Permissions.Contains(write ? def.WritePermission : def.ReadPermission)) throw new ForbiddenException();
        var (scopeSql, p) = def.StaffAccess is not null ? def.StaffAccess(_user)
            : def.OwnerSql is null ? ("1=1", new DynamicParameters()) : DataScopeFilter.For(_user, def.OwnerSql);
        p.Add("entityId", entityId);
        var inScope = await conn.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            $"SELECT CASE WHEN {scopeSql} THEN 1 ELSE 0 END FROM {def.Table} e WHERE e.Id=@entityId AND e.IsDeleted=0", p, cancellationToken: ct));
        if (inScope is null) throw new NotFoundException(def.EntityType, entityId);
        if (inScope == 0) throw new ForbiddenException("Bạn không có quyền truy cập đối tượng này / You cannot access this record.");
        await RequireAuthorAsync(conn, def, entityId, write, ct);
    }

    private async Task RequireAuthorAsync(IDbConnection conn, FileEntityDefinition def, long entityId, bool write, CancellationToken ct)
    {
        if (!write || def.AuthorSql is null) return;
        var author = await conn.QuerySingleOrDefaultAsync<long?>(new CommandDefinition(
            $"SELECT {def.AuthorSql} FROM {def.Table} e WHERE e.Id=@entityId AND e.IsDeleted=0", new { entityId }, cancellationToken: ct));
        if (author is null || author != _user.UserId)
            throw new ForbiddenException("Chỉ người viết mới có thể đính kèm hoặc xoá tệp / Only the author can attach or remove files here.");
    }

    // ------------------------------------------------------------------ queries
    private const string SelectFile = @"
SELECT f.Id, f.EntityType, f.EntityId, f.Category, f.FileName, f.ContentType, f.SizeBytes, f.Sha256, f.ScanStatus, f.VersionNo, f.PreviousFileId,
       f.IsCustomerVisible, f.CreatedAt, f.CreatedBy, u.FullName AS CreatedByName
FROM core.Files f LEFT JOIN sec.Users u ON u.Id = f.CreatedBy";

    public async Task<IReadOnlyList<FileDto>> ListAsync(string? entityType, long entityId, bool includeAllVersions, CancellationToken ct = default)
    {
        var def = Definition(entityType);
        await using var conn = await _db.OpenAsync(ct);
        await AuthorizeAsync(conn, def, entityId, write: false, ct);
        var (accessSql, prm) = def.FileAccess is null ? ("1=1", new DynamicParameters()) : def.FileAccess(_user);
        prm.AddDynamicParams(new { et = def.EntityType, entityId, customerOnly = IsCustomerUser, all = includeAllVersions });
        var sql = $@"{SelectFile}
WHERE f.EntityType=@et AND f.EntityId=@entityId AND f.IsDeleted=0
  AND (@customerOnly = 0 OR f.IsCustomerVisible = 1)
  AND (@all = 1 OR NOT EXISTS (SELECT 1 FROM core.Files n WHERE n.PreviousFileId=f.Id AND n.IsDeleted=0))
  AND {accessSql}
ORDER BY f.CreatedAt DESC, f.Id DESC";
        return (await conn.QueryAsync<FileDto>(new CommandDefinition(sql, prm, cancellationToken: ct))).ToList();
    }

    private async Task<(FileDto File, string StorageKey)> LoadAsync(IDbConnection conn, long id, bool write, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<FileDto>(new CommandDefinition($"{SelectFile} WHERE f.Id=@id AND f.IsDeleted=0", new { id }, cancellationToken: ct))
            ?? throw new NotFoundException("File", id);
        var def = Definition(row.EntityType);
        await AuthorizeAsync(conn, def, row.EntityId, write, ct);
        if (IsCustomerUser && !row.IsCustomerVisible) throw new NotFoundException("File", id);
        if (def.FileAccess is not null)
        {
            var (accessSql, prm) = def.FileAccess(_user);
            prm.Add("__fileId", id);
            if (await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM core.Files f WHERE f.Id=@__fileId AND {accessSql}", prm, cancellationToken: ct)) == 0)
            {
                _log.LogInformation("File {FileId} hidden from user {UserId} by its access list", id, _user.UserId);
                throw new NotFoundException("File", id);
            }
        }
        var key = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT StorageKey FROM core.Files WHERE Id=@id", new { id }, cancellationToken: ct));
        return (row, key!);
    }

    public async Task<FileDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await LoadAsync(conn, id, write: false, ct)).File;
    }

    public async Task<FileDownload> DownloadAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (file, key) = await LoadAsync(conn, id, write: false, ct);
        if (file.ScanStatus == "INFECTED")
        {
            _log.LogWarning("Blocked download of infected file {FileId} by user {UserId}", id, _user.UserId);
            throw new BusinessRuleException("file_infected", "Tệp bị phát hiện mã độc và đã bị chặn / The file is infected and cannot be downloaded.");
        }
        Stream stream;
        try { stream = await _storage.OpenReadAsync(key, ct); }
        catch (FileNotFoundException)
        {
            _log.LogError("File {FileId} content missing in storage (key {Key})", id, key);
            throw new NotFoundException("File content", id);
        }
        await _audit.WriteAsync(conn, null, "file.downloaded", "FILE", id, null, new { file.EntityType, file.EntityId, file.FileName }, ct);
        return new FileDownload(stream, file.FileName, file.ContentType, file.SizeBytes);
    }

    // ------------------------------------------------------------------ commands
    public static string SanitizeFileName(string? name)
    {
        var n = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last());
        n = new string(n.Where(c => !char.IsControl(c) && c is not ('"' or '<' or '>' or '|' or ':' or '*' or '?')).ToArray()).Trim().TrimStart('.');
        if (n.Length > 200)
        {
            var ext = Path.GetExtension(n);
            n = n[..(200 - ext.Length)] + ext;
        }
        return n;
    }

    public async Task<FileDto> UploadAsync(FileUploadCommand cmd, CancellationToken ct = default)
    {
        var def = Definition(cmd.EntityType);
        if (cmd.EntityId <= 0) throw ValidationException.For("entityId", "entityId không hợp lệ / Invalid entityId.");
        var category = string.IsNullOrWhiteSpace(cmd.Category) ? null : cmd.Category.Trim().ToUpperInvariant();
        if (category is not null && !CategoryRegex().IsMatch(category))
            throw ValidationException.For("category", "Danh mục: A-Z, 0-9, _ (≤ 50) / Category must be A-Z, 0-9, _ (max 50).");
        var fileName = SanitizeFileName(cmd.FileName);
        if (fileName.Length == 0) throw ValidationException.For("file", "Tên tệp không hợp lệ / Invalid file name.");
        if (cmd.Length <= 0) throw ValidationException.For("file", "Tệp rỗng / The file is empty.");
        if (cmd.Length > MaxUploadBytes)
            throw ValidationException.For("file", $"Tệp vượt quá {_opt.MaxUploadMb} MB / File exceeds {_opt.MaxUploadMb} MB.");
        var contentType = FileTypePolicy.Resolve(fileName, cmd.ContentType)
            ?? throw ValidationException.For("file", $"Định dạng tệp không được phép / File type not allowed. Allowed: {string.Join(", ", FileTypePolicy.Extensions)}");

        await using (var head = cmd.OpenStream())
        {
            var buf = new byte[512];
            var n = await head.ReadAtLeastAsync(buf, buf.Length, throwOnEndOfStream: false, ct);
            if (!FileTypePolicy.MatchesSignature(fileName, buf.AsSpan(0, n)))
                throw ValidationException.For("file", "Nội dung tệp không khớp với định dạng / File content does not match its extension.");
        }

        await using var conn = await _db.OpenAsync(ct);
        await AuthorizeAsync(conn, def, cmd.EntityId, write: true, ct);

        var versionNo = 1;
        if (cmd.PreviousFileId is not null)
        {
            var prev = await conn.QuerySingleOrDefaultAsync<(string EntityType, long EntityId, int VersionNo)?>(new CommandDefinition(
                "SELECT EntityType, EntityId, VersionNo FROM core.Files WHERE Id=@PreviousFileId AND IsDeleted=0", new { cmd.PreviousFileId }, cancellationToken: ct));
            if (prev is null || !string.Equals(prev.Value.EntityType, def.EntityType, StringComparison.OrdinalIgnoreCase) || prev.Value.EntityId != cmd.EntityId)
                throw ValidationException.For("previousFileId", "Phiên bản trước không thuộc cùng đối tượng / Previous file not found on this record.");
            if (await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT COUNT(*) FROM core.Files WHERE PreviousFileId=@PreviousFileId AND IsDeleted=0", new { cmd.PreviousFileId }, cancellationToken: ct)) > 0)
                throw new ConflictException("Tệp này đã có phiên bản mới hơn / A newer version of this file already exists.");
            versionNo = prev.Value.VersionNo + 1;
        }

        var now = _clock.UtcNow;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var storageKey = $"{def.EntityType.ToLowerInvariant().Replace('_', '-')}/{cmd.EntityId}/{now:yyyy}/{now:MM}/{Guid.NewGuid():N}{ext}";
        string sha;
        long size;
        try
        {
            await using var src = cmd.OpenStream();
            await using var hashing = new HashingReadStream(src, MaxUploadBytes);
            size = await _storage.SaveAsync(storageKey, hashing, ct);
            sha = hashing.HashHex();
        }
        catch (InvalidDataException)
        {
            await SafeDeleteAsync(storageKey);
            throw ValidationException.For("file", $"Tệp vượt quá {_opt.MaxUploadMb} MB / File exceeds {_opt.MaxUploadMb} MB.");
        }

        var scan = new ScanResult(ScanVerdict.Skipped);
        if (_scanner.IsEnabled)
        {
            await using var s = await _storage.OpenReadAsync(storageKey, ct);
            scan = await _scanner.ScanAsync(s, ct);
        }

        if (scan.Verdict == ScanVerdict.Infected && def.RejectInfected)
        {
            await SafeDeleteAsync(storageKey);
            await _audit.WriteAsync(conn, null, "file.rejected_infected", def.EntityType, cmd.EntityId, null,
                new { fileName, size, sha256 = sha, signature = scan.Signature }, ct);
            _log.LogWarning("Rejected infected upload {FileName} on {EntityType} {EntityId} by user {UserId}: {Signature}",
                fileName, def.EntityType, cmd.EntityId, _user.UserId, scan.Signature);
            throw new BusinessRuleException("file_infected", "Tệp bị phát hiện mã độc và đã bị từ chối / The file is infected and was refused.");
        }

        var customerVisible = cmd.IsCustomerVisible || IsCustomerUser;
        if (def.CustomerVisibleSql is not null)
            customerVisible = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                $"SELECT CASE WHEN {def.CustomerVisibleSql} THEN 1 ELSE 0 END FROM {def.Table} e WHERE e.Id=@EntityId", new { cmd.EntityId }, cancellationToken: ct)) == 1;

        try
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO core.Files (EntityType, EntityId, Category, FileName, ContentType, SizeBytes, Sha256, StorageKey, ScanStatus, VersionNo, PreviousFileId,
                        IsCustomerVisible, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@et, @EntityId, @category, @fileName, @contentType, @size, @sha, @storageKey, @status, @versionNo, @PreviousFileId, @IsCustomerVisible, @now, @actor)",
                new
                {
                    et = def.EntityType, cmd.EntityId, category, fileName, contentType, size, sha, storageKey, status = scan.Status, versionNo,
                    cmd.PreviousFileId, IsCustomerVisible = customerVisible, now, actor = _user.UserId
                }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "file.uploaded", "FILE", id, null,
                new { entityType = def.EntityType, cmd.EntityId, fileName, size, sha256 = sha, scanStatus = scan.Status, versionNo }, ct);
            if (scan.Verdict == ScanVerdict.Infected)
                await _audit.WriteAsync(conn, tx, "file.infected", "FILE", id, null, new { signature = scan.Signature }, ct);
            await tx.CommitAsync(ct);
            if (scan.Verdict == ScanVerdict.Infected)
                _log.LogWarning("Uploaded file {FileId} ({FileName}) is infected: {Signature}", id, fileName, scan.Signature);
            await using var c2 = await _db.OpenAsync(ct);
            return await c2.QuerySingleAsync<FileDto>(new CommandDefinition($"{SelectFile} WHERE f.Id=@id", new { id }, cancellationToken: ct));
        }
        catch
        {
            await SafeDeleteAsync(storageKey);
            throw;
        }
    }

    private async Task SafeDeleteAsync(string key)
    {
        try { await _storage.DeleteAsync(key); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not remove stored file {Key}", key); }
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        if (IsCustomerUser) throw new ForbiddenException("Khách hàng không thể xoá tệp đã gửi / Portal users cannot delete submitted files.");
        var (file, _) = await LoadAsync(conn, id, write: true, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE core.Files SET IsDeleted=1 WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "file.deleted", "FILE", id, new { file.EntityType, file.EntityId, file.FileName, file.Sha256 }, null, ct);
        await tx.CommitAsync(ct);
    }
}
