using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed class PackageModuleDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; }
}

public sealed class ProductPackageVersionDto
{
    public long Id { get; set; }
    public long PackageId { get; set; }
    public int VersionNo { get; set; }
    public int? MinUsers { get; set; }
    public int? MaxUsers { get; set; }
    public string TierLabel => ProductPackageRules.TierLabel(MinUsers, MaxUsers);
    public decimal ListPrice { get; set; }
    public string Currency { get; set; } = "VND";
    public decimal? MaintenancePercent { get; set; }
    public string? ChangeNote { get; set; }
    public DateTime CreatedAt { get; set; }
    public long? CreatedBy { get; set; }
    public string? CreatedByName { get; set; }
    public bool IsCurrent { get; set; }
    public List<PackageModuleDto> Modules { get; set; } = new();
}

public sealed class ProductPackageDto : VersionedDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public long ProductId { get; set; }
    public string? ProductCode { get; set; }
    public string? ProductName { get; set; }
    public string? ProductLine { get; set; }
    public string Name { get; set; } = "";
    public string Edition { get; set; } = "";
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public int CurrentVersionNo { get; set; }
    public long CurrentVersionId { get; set; }
    public int? MinUsers { get; set; }
    public int? MaxUsers { get; set; }
    public string TierLabel => ProductPackageRules.TierLabel(MinUsers, MaxUsers);
    public decimal ListPrice { get; set; }
    public string Currency { get; set; } = "VND";
    public decimal? MaintenancePercent { get; set; }
    public int ModuleCount { get; set; }
    public bool InUse { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<PackageModuleDto>? Modules { get; set; }
    public List<ProductPackageVersionDto>? Versions { get; set; }
}

public sealed record ProductPackageRequest(string? Code, long? ProductId, string? Name, string? Edition, string? Description, int? MinUsers, int? MaxUsers,
    decimal? ListPrice, string? Currency, decimal? MaintenancePercent, List<long>? ModuleIds, string? ChangeNote, bool? IsActive, string? RowVersion);

public sealed record ProductPackageActiveRequest(bool IsActive, string? RowVersion);

/// <summary>A package as priced on a quotation line (current version).</summary>
internal sealed record PackageForLine(long PackageId, string Code, string Name, string Edition, long ProductId, string ProductName, bool IsActive, long VersionId,
    int VersionNo, int? MinUsers, int? MaxUsers, decimal ListPrice, string Currency, decimal? MaintenancePercent, decimal? ProductMaintenancePercent);

// ------------------------------ Service ------------------------------
/// <summary>
/// Product packages / editions: a named set of modules of one product with a user tier, a list price and an optional maintenance %.
/// Content changes create a new immutable version (crm.ProductPackageVersions); quotation and contract lines keep the version they
/// were priced with. A package licence line on a contract is expanded into one zero-priced line per module (ParentItemId) so the
/// installed base knows the modules while the package keeps its price.
/// </summary>
public sealed class ProductPackageService
{
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<ProductPackageService> _log;

    public const string EntityType = "PRODUCT_PACKAGE";

    public ProductPackageService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, ILogger<ProductPackageService> log)
    { _db = db; _audit = audit; _user = user; _log = log; }

    private const string Columns = @"pk.Id, pk.Code, pk.ProductId, p.Code AS ProductCode, p.Name AS ProductName, p.ProductLine, pk.Name, pk.Edition, pk.Description,
pk.IsActive, pk.CurrentVersionNo, v.Id AS CurrentVersionId, v.MinUsers, v.MaxUsers, v.ListPrice, v.Currency, v.MaintenancePercent,
(SELECT COUNT(*) FROM crm.ProductPackageVersionModules vm WHERE vm.VersionId = v.Id) AS ModuleCount,
CAST(CASE WHEN EXISTS (SELECT 1 FROM crm.ProductPackageVersions x JOIN sales.QuotationItems qi ON qi.PackageVersionId = x.Id WHERE x.PackageId = pk.Id)
            OR EXISTS (SELECT 1 FROM crm.ProductPackageVersions x JOIN sales.ContractItems ci ON ci.PackageVersionId = x.Id WHERE x.PackageId = pk.Id)
     THEN 1 ELSE 0 END AS BIT) AS InUse,
pk.CreatedAt, pk.UpdatedAt, pk.RowVersion AS RowVersionRaw";
    private const string From = @"crm.ProductPackages pk JOIN crm.Products p ON p.Id = pk.ProductId
JOIN crm.ProductPackageVersions v ON v.PackageId = pk.Id AND v.VersionNo = pk.CurrentVersionNo";

    private static readonly Dictionary<string, string> Sort = new()
    {
        ["code"] = "pk.Code", ["name"] = "pk.Name", ["edition"] = "pk.Edition", ["listprice"] = "v.ListPrice", ["createdat"] = "pk.CreatedAt"
    };

    public async Task<PagedResult<ProductPackageDto>> ListAsync(long? productId, bool? isActive, PageRequest page, CancellationToken ct = default)
    {
        var where = "pk.IsDeleted = 0";
        var p = new DynamicParameters();
        if (productId is not null) { where += " AND pk.ProductId = @productId"; p.Add("productId", productId); }
        if (isActive is not null) { where += " AND pk.IsActive = @active AND (@active = 0 OR p.IsActive = 1)"; p.Add("active", isActive.Value); }
        if (!string.IsNullOrWhiteSpace(page.Search)) { where += " AND (pk.Code LIKE @s OR pk.Name LIKE @s OR pk.Edition LIKE @s OR p.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {From} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<ProductPackageDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE {where} {SqlSort.OrderBy(page with { SortDesc = page.SortBy is not null && page.SortDesc }, Sort, "pk.Code")} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<ProductPackageDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<ProductPackageDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, id, true, ct);
    }

    public async Task<ProductPackageVersionDto> GetVersionAsync(long id, int versionNo, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await LoadAsync(conn, null, id, false, ct);
        return (await VersionsAsync(conn, null, id, versionNo, ct)).SingleOrDefault() ?? throw new NotFoundException("ProductPackageVersion", versionNo);
    }

    private static async Task<ProductPackageDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, bool details, CancellationToken ct)
    {
        var dto = await conn.QuerySingleOrDefaultAsync<ProductPackageDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE pk.Id = @id AND pk.IsDeleted = 0", new { id }, tx, cancellationToken: ct)) ?? throw new NotFoundException("ProductPackage", id);
        if (!details) return dto;
        dto.Versions = (await VersionsAsync(conn, tx, id, null, ct)).ToList();
        foreach (var v in dto.Versions) v.IsCurrent = v.VersionNo == dto.CurrentVersionNo;
        dto.Modules = dto.Versions.First(v => v.IsCurrent).Modules;
        return dto;
    }

    private static async Task<IReadOnlyList<ProductPackageVersionDto>> VersionsAsync(IDbConnection conn, IDbTransaction? tx, long packageId, int? versionNo, CancellationToken ct)
    {
        var versions = (await conn.QueryAsync<ProductPackageVersionDto>(new CommandDefinition(@"
SELECT v.Id, v.PackageId, v.VersionNo, v.MinUsers, v.MaxUsers, v.ListPrice, v.Currency, v.MaintenancePercent, v.ChangeNote, v.CreatedAt, v.CreatedBy,
       u.FullName AS CreatedByName, CAST(CASE WHEN pk.CurrentVersionNo = v.VersionNo THEN 1 ELSE 0 END AS BIT) AS IsCurrent
FROM crm.ProductPackageVersions v JOIN crm.ProductPackages pk ON pk.Id = v.PackageId LEFT JOIN sec.Users u ON u.Id = v.CreatedBy
WHERE v.PackageId = @packageId AND (@versionNo IS NULL OR v.VersionNo = @versionNo) ORDER BY v.VersionNo DESC", new { packageId, versionNo }, tx, cancellationToken: ct))).ToList();
        var ids = versions.Select(v => v.Id).ToArray();
        var modules = (await conn.QueryAsync<(long VersionId, long Id, string Code, string Name, bool IsActive)>(new CommandDefinition(@"
SELECT vm.VersionId, m.Id, m.Code, m.Name, CAST(CASE WHEN m.IsActive = 1 AND m.IsDeleted = 0 THEN 1 ELSE 0 END AS BIT)
FROM crm.ProductPackageVersionModules vm JOIN crm.ProductModules m ON m.Id = vm.ModuleId WHERE vm.VersionId IN @ids ORDER BY m.Code", new { ids }, tx, cancellationToken: ct)))
            .ToLookup(x => x.VersionId);
        foreach (var v in versions)
            v.Modules = modules[v.Id].Select(m => new PackageModuleDto { Id = m.Id, Code = m.Code, Name = m.Name, IsActive = m.IsActive }).ToList();
        return versions;
    }

    // ------------------------------ write ------------------------------
    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static async Task<List<long>> ValidateAsync(IDbConnection conn, IDbTransaction tx, ProductPackageRequest r, bool isCreate, long productId, CancellationToken ct)
    {
        var v = new Validator()
            .Required("code", r.Code, 50).Required("name", r.Name, 200).Required("edition", r.Edition, 50)
            .Max("description", r.Description, 2000).Max("changeNote", r.ChangeNote, 500)
            .When(!isCreate && string.IsNullOrWhiteSpace(r.RowVersion), "rowVersion", "rowVersion is required.");
        if (r.Code is not null && !System.Text.RegularExpressions.Regex.IsMatch(r.Code.Trim(), "^[A-Za-z0-9][A-Za-z0-9_.-]*$"))
            v.Add("code", "code may only contain letters, digits, '-', '_' and '.'.");
        var moduleIds = (r.ModuleIds ?? new List<long>()).Distinct().ToList();
        foreach (var (field, message) in ProductPackageRules.ValidateVersion(r.MinUsers, r.MaxUsers, r.ListPrice, (r.Currency ?? "VND").Trim().ToUpperInvariant(),
                     r.MaintenancePercent, moduleIds.Count))
            v.Add(field, message);
        if (isCreate)
        {
            var product = await conn.QueryFirstOrDefaultAsync<(long Id, bool IsActive)?>(new CommandDefinition(
                "SELECT Id, IsActive FROM crm.Products WHERE Id=@productId AND IsDeleted=0", new { productId }, tx, cancellationToken: ct));
            if (product is null) v.Add("productId", "Product not found.");
            else if (!product.Value.IsActive) v.Add("productId", "The product is inactive.");
        }
        if (moduleIds.Count > 0)
        {
            var valid = (await conn.QueryAsync<long>(new CommandDefinition(
                "SELECT Id FROM crm.ProductModules WHERE Id IN @moduleIds AND ProductId=@productId AND IsDeleted=0 AND IsActive=1",
                new { moduleIds, productId }, tx, cancellationToken: ct))).ToHashSet();
            var bad = moduleIds.Where(m => !valid.Contains(m)).ToList();
            if (bad.Count > 0) v.Add("moduleIds", $"Modules {string.Join(", ", bad)} are not active modules of this product.");
        }
        v.ThrowIfInvalid();
        return moduleIds;
    }

    private async Task<long> InsertVersionAsync(IDbConnection conn, IDbTransaction tx, long packageId, int versionNo, ProductPackageRequest r, IReadOnlyList<long> modules,
        CancellationToken ct)
    {
        var versionId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.ProductPackageVersions (PackageId, VersionNo, MinUsers, MaxUsers, ListPrice, Currency, MaintenancePercent, ChangeNote, CreatedBy)
OUTPUT INSERTED.Id VALUES (@packageId, @versionNo, @MinUsers, @MaxUsers, @ListPrice, @currency, @MaintenancePercent, @note, @userId)",
            new
            {
                packageId, versionNo, r.MinUsers, r.MaxUsers, r.ListPrice, currency = (r.Currency ?? "VND").Trim().ToUpperInvariant(), r.MaintenancePercent,
                note = Trim(r.ChangeNote), userId = _user.UserId
            }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("INSERT INTO crm.ProductPackageVersionModules (VersionId, ModuleId) VALUES (@versionId, @moduleId)",
            modules.Select(m => new { versionId, moduleId = m }), tx, cancellationToken: ct));
        return versionId;
    }

    private static async Task EnsureCodeFreeAsync(IDbConnection conn, IDbTransaction tx, string code, long? exceptId, CancellationToken ct)
    {
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM crm.ProductPackages WITH (UPDLOCK, HOLDLOCK) WHERE Code=@code AND IsDeleted=0 AND (@exceptId IS NULL OR Id<>@exceptId)",
                new { code, exceptId }, tx, cancellationToken: ct)) > 0)
            throw ValidationException.For("code", $"Package code {code} already exists.");
    }

    public async Task<ProductPackageDto> CreateAsync(ProductPackageRequest r, CancellationToken ct = default)
    {
        if (r.ProductId is not > 0) throw ValidationException.For("productId", "productId is required.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var modules = await ValidateAsync(conn, tx, r, true, r.ProductId.Value, ct);
        var code = r.Code!.Trim().ToUpperInvariant();
        await EnsureCodeFreeAsync(conn, tx, code, null, ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.ProductPackages (Code, ProductId, Name, Edition, Description, CurrentVersionNo, IsActive, CreatedBy)
OUTPUT INSERTED.Id VALUES (@code, @ProductId, @name, @edition, @description, 1, @active, @userId)",
            new { code, r.ProductId, name = r.Name!.Trim(), edition = r.Edition!.Trim(), description = Trim(r.Description), active = r.IsActive ?? true, userId = _user.UserId },
            tx, cancellationToken: ct));
        await InsertVersionAsync(conn, tx, id, 1, r, modules, ct);
        await _audit.WriteAsync(conn, tx, "PRODUCT_PACKAGE_CREATED", EntityType, id, null, r with { RowVersion = null, Code = code }, ct);
        var dto = await LoadAsync(conn, tx, id, true, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Product package {PackageId} {Code} created by {UserId}", id, code, _user.UserId);
        return dto;
    }

    /// <summary>Updates name / edition / description / active flag; a change of modules, user tier, price or maintenance % creates version N+1.</summary>
    public async Task<ProductPackageDto> UpdateAsync(long id, ProductPackageRequest r, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        if (r.ProductId is not null && r.ProductId != before.ProductId) throw ValidationException.For("productId", "The product of a package cannot be changed.");
        var modules = await ValidateAsync(conn, tx, r, false, before.ProductId, ct);
        var rv = RowVersions.Decode(r.RowVersion);
        var code = r.Code!.Trim().ToUpperInvariant();
        await EnsureCodeFreeAsync(conn, tx, code, id, ct);
        var currency = (r.Currency ?? "VND").Trim().ToUpperInvariant();
        var changed = ProductPackageRules.ContentChanged(before.MinUsers, before.MaxUsers, before.ListPrice, before.Currency, before.MaintenancePercent,
            before.Modules!.Select(m => m.Id), r.MinUsers, r.MaxUsers, r.ListPrice!.Value, currency, r.MaintenancePercent, modules);
        var versionNo = changed ? before.CurrentVersionNo + 1 : before.CurrentVersionNo;
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.ProductPackages SET Code=@code, Name=@name, Edition=@edition, Description=@description, IsActive=@active, CurrentVersionNo=@versionNo,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE Id=@id AND IsDeleted=0 AND RowVersion=@rv",
            new { id, rv, code, name = r.Name!.Trim(), edition = r.Edition!.Trim(), description = Trim(r.Description), active = r.IsActive ?? before.IsActive, versionNo, userId = _user.UserId },
            tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The package was changed by someone else. Reload and try again.");
        if (changed) await InsertVersionAsync(conn, tx, id, versionNo, r with { Currency = currency }, modules, ct);
        await _audit.WriteAsync(conn, tx, changed ? "PRODUCT_PACKAGE_VERSION_CREATED" : "PRODUCT_PACKAGE_UPDATED", EntityType, id,
            new { before.Code, before.Name, before.Edition, before.IsActive, before.CurrentVersionNo, before.MinUsers, before.MaxUsers, before.ListPrice, before.Currency,
                before.MaintenancePercent, ModuleIds = before.Modules!.Select(m => m.Id) },
            new { Code = code, r.Name, r.Edition, r.IsActive, VersionNo = versionNo, r.MinUsers, r.MaxUsers, r.ListPrice, Currency = currency, r.MaintenancePercent,
                ModuleIds = modules, r.ChangeNote }, ct);
        var dto = await LoadAsync(conn, tx, id, true, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Product package {PackageId} updated by {UserId} (version {VersionNo}, new version: {Changed})", id, _user.UserId, versionNo, changed);
        return dto;
    }

    public async Task<ProductPackageDto> SetActiveAsync(long id, ProductPackageActiveRequest r, CancellationToken ct = default)
    {
        var rv = RowVersions.Decode(r.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, false, ct);
        if (r.IsActive && await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM crm.Products WHERE Id=@ProductId AND IsDeleted=0 AND IsActive=1", new { before.ProductId }, tx, cancellationToken: ct)) == 0)
            throw new BusinessRuleException("package_product_inactive", "The product of this package is inactive; activate the product first.");
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.ProductPackages SET IsActive=@active, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id AND IsDeleted=0 AND RowVersion=@rv",
            new { id, rv, active = r.IsActive, userId = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The package was changed by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, r.IsActive ? "PRODUCT_PACKAGE_ACTIVATED" : "PRODUCT_PACKAGE_DEACTIVATED", EntityType, id,
            new { before.IsActive }, new { r.IsActive }, ct);
        var dto = await LoadAsync(conn, tx, id, true, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, false, ct);
        if (before.InUse)
            throw new BusinessRuleException("package_in_use", "The package is used by quotations or contracts; deactivate it instead of deleting it.");
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.ProductPackages SET IsDeleted=1, IsActive=0, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id",
            new { id, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRODUCT_PACKAGE_DELETED", EntityType, id, new { before.Code, before.Name }, null, ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------ used by quotations / contracts ------------------------------
    /// <summary>Current version of the given packages (not deleted), keyed by package id.</summary>
    internal static async Task<Dictionary<long, PackageForLine>> LoadForLinesAsync(IDbConnection conn, IDbTransaction tx, IEnumerable<long> packageIds, CancellationToken ct)
    {
        var ids = packageIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<long, PackageForLine>();
        return (await conn.QueryAsync<PackageForLine>(new CommandDefinition(@"
SELECT pk.Id AS PackageId, pk.Code, pk.Name, pk.Edition, pk.ProductId, p.Name AS ProductName, CAST(CASE WHEN pk.IsActive = 1 AND p.IsActive = 1 THEN 1 ELSE 0 END AS BIT) AS IsActive,
       v.Id AS VersionId, v.VersionNo, v.MinUsers, v.MaxUsers, v.ListPrice, v.Currency, v.MaintenancePercent, p.DefaultMaintenanceRatePercent AS ProductMaintenancePercent
FROM crm.ProductPackages pk JOIN crm.Products p ON p.Id = pk.ProductId AND p.IsDeleted = 0
JOIN crm.ProductPackageVersions v ON v.PackageId = pk.Id AND v.VersionNo = pk.CurrentVersionNo
WHERE pk.Id IN @ids AND pk.IsDeleted = 0", new { ids }, tx, cancellationToken: ct))).ToDictionary(x => x.PackageId);
    }

    /// <summary>
    /// Expands every package licence line of a contract into one line per module of the package version (unit price 0, same quantity /
    /// unit / VAT, ParentItemId = the package line). The package line keeps the price; the totals of the contract do not change.
    /// Idempotent (lines already expanded are skipped). Returns the number of module lines inserted.
    /// </summary>
    internal static Task<int> ExpandContractPackagesAsync(IDbConnection conn, IDbTransaction tx, long contractId, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ModuleId, ItemType, Description, Phase, Quantity, Unit, UnitPrice,
  DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal, PackageVersionId, ParentItemId)
SELECT i.ContractId, i.LineNumber, i.ProductId, m.Id, i.ItemType, LEFT(CONCAT(m.Name, N' (thuộc gói ', pk.Name, N')'), 1000), i.Phase, i.Quantity, i.Unit, 0,
  0, i.VatPercent, 0, 0, 0, 0, i.PackageVersionId, i.Id
FROM sales.ContractItems i
JOIN crm.ProductPackageVersions v ON v.Id = i.PackageVersionId
JOIN crm.ProductPackages pk ON pk.Id = v.PackageId
JOIN crm.ProductPackageVersionModules vm ON vm.VersionId = v.Id
JOIN crm.ProductModules m ON m.Id = vm.ModuleId
WHERE i.ContractId = @contractId AND i.ParentItemId IS NULL AND i.ItemType = 'LICENSE'
  AND NOT EXISTS (SELECT 1 FROM sales.ContractItems c WHERE c.ParentItemId = i.Id)
ORDER BY i.LineNumber, m.Code", new { contractId }, tx, cancellationToken: ct));
}

/// <summary>Resolution of a quotation line that references a package (QuotationItemRequest.PackageId).</summary>
internal static class ProductPackageLines
{
    internal sealed record Line(long ProductId, string ItemType, string Description, string Unit, decimal UnitPrice, long PackageVersionId);

    /// <summary>
    /// The licence line (default) is priced at the package list price, the MAINTENANCE line at list price × maintenance % (package, else
    /// the product's default rate). Product must be the package product, no module, same currency. Adds field errors to <paramref name="v"/>.
    /// </summary>
    internal static Line? Resolve(QuotationItemRequest it, int i, PackageForLine? pk, string currency, Validator v)
    {
        if (pk is null) { v.Add($"items[{i}].packageId", "Package not found."); return null; }
        if (!pk.IsActive) { v.Add($"items[{i}].packageId", $"Package {pk.Code} is inactive."); return null; }
        var itemType = it.ItemType ?? SalesItemTypes.License;
        if (!ProductPackageRules.LineItemTypes.Contains(itemType)) { v.Add($"items[{i}].itemType", "A package line is a LICENSE or MAINTENANCE line."); return null; }
        if (it.ProductId is not null && it.ProductId != pk.ProductId) { v.Add($"items[{i}].productId", "The product must be the product of the package."); return null; }
        if (it.ModuleId is not null) { v.Add($"items[{i}].moduleId", "A package line covers all modules of the package; remove the module."); return null; }
        if (!string.Equals(pk.Currency, currency, StringComparison.OrdinalIgnoreCase))
        { v.Add($"items[{i}].packageId", $"Package {pk.Code} is priced in {pk.Currency}; the quotation is in {currency}."); return null; }
        var price = it.UnitPrice ?? ProductPackageRules.LinePrice(itemType, pk.ListPrice, pk.MaintenancePercent ?? pk.ProductMaintenancePercent, pk.Currency);
        if (price is null) { v.Add($"items[{i}].unitPrice", $"Package {pk.Code} has no maintenance %; enter the unit price."); return null; }
        var tier = ProductPackageRules.TierLabel(pk.MinUsers, pk.MaxUsers);
        var description = string.IsNullOrWhiteSpace(it.Description)
            ? $"{SalesItemTypes.Label(itemType)}: {pk.ProductName} {pk.Edition} – gói {pk.Name} ({tier})"
            : it.Description.Trim();
        var unit = string.IsNullOrWhiteSpace(it.Unit) ? (itemType == SalesItemTypes.Maintenance ? "Năm" : "Gói") : it.Unit.Trim();
        return new Line(pk.ProductId, itemType, description.Length > 1000 ? description[..1000] : description, unit, price.Value, pk.VersionId);
    }
}
