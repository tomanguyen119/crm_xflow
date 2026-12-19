using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed class ProductDto : VersionedDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProductLine { get; set; } = "";
    public string Category { get; set; } = "";
    public string? Description { get; set; }
    public string? Version { get; set; }
    public string? TargetSegment { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? FeaturesJson { get; set; }
    public JsonElement? Features => JsonText.Parse(FeaturesJson);
    public string LicenseModel { get; set; } = "";
    public string? DeploymentPolicy { get; set; }
    public string? MaintenancePolicy { get; set; }
    public string? UpgradePolicy { get; set; }
    public decimal? DefaultMaintenanceRatePercent { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int ModuleCount { get; set; }
    public List<ProductModuleDto>? Modules { get; set; }
}

public sealed class ProductModuleDto
{
    public long Id { get; set; }
    public long ProductId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsActive { get; set; }
}

public sealed record ProductRequest(string? Code, string? Name, string? ProductLine, string? Category, string? Description, string? Version,
    string? TargetSegment, JsonElement? Features, string? LicenseModel, string? DeploymentPolicy, string? MaintenancePolicy,
    string? UpgradePolicy, decimal? DefaultMaintenanceRatePercent, bool? IsActive, string? RowVersion);

public sealed record ProductModuleRequest(string? Code, string? Name, string? Description, bool? IsActive);

public sealed record ProductQuery(string? ProductLine, bool? IsActive) ;

public sealed class PriceListDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Currency { get; set; } = "VND";
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public bool IsActive { get; set; }
    public int ItemCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    /// <summary>Optimistic concurrency token (base64); send it back on update.</summary>
    public byte[]? RowVersion { get; set; }
    public List<PriceListItemDto>? Items { get; set; }
}

public sealed class PriceListItemDto
{
    public long Id { get; set; }
    public long PriceListId { get; set; }
    public long ProductId { get; set; }
    public string? ProductCode { get; set; }
    public string? ProductName { get; set; }
    public long? ModuleId { get; set; }
    public string? ModuleName { get; set; }
    public string ItemType { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public string? Note { get; set; }
}

public sealed record PriceListRequest(string? Code, string? Name, string? Currency, DateTime? EffectiveFrom, DateTime? EffectiveTo, bool? IsActive,
    string? RowVersion = null);
public sealed record PriceListItemRequest(long ProductId, long? ModuleId, string? ItemType, string? Unit, decimal UnitPrice, string? Note);

public sealed class PriceLookupResult
{
    public long PriceListId { get; set; }
    public string PriceListCode { get; set; } = "";
    public string Currency { get; set; } = "";
    public long ProductId { get; set; }
    public long? ModuleId { get; set; }
    public string ItemType { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
}

// ------------------------------ Service ------------------------------
public interface IProductCatalogService
{
    Task<PagedResult<ProductDto>> ListProductsAsync(ProductQuery q, PageRequest page, CancellationToken ct = default);
    Task<ProductDto> GetProductAsync(long id, CancellationToken ct = default);
    Task<ProductDto> CreateProductAsync(ProductRequest r, CancellationToken ct = default);
    Task<ProductDto> UpdateProductAsync(long id, ProductRequest r, CancellationToken ct = default);
    Task DeleteProductAsync(long id, CancellationToken ct = default);
    Task<ProductModuleDto> AddModuleAsync(long productId, ProductModuleRequest r, CancellationToken ct = default);
    Task<ProductModuleDto> UpdateModuleAsync(long moduleId, ProductModuleRequest r, CancellationToken ct = default);
    Task DeleteModuleAsync(long moduleId, CancellationToken ct = default);

    Task<PagedResult<PriceListDto>> ListPriceListsAsync(bool? isActive, PageRequest page, CancellationToken ct = default);
    Task<PriceListDto> GetPriceListAsync(long id, CancellationToken ct = default);
    Task<PriceListDto> CreatePriceListAsync(PriceListRequest r, CancellationToken ct = default);
    Task<PriceListDto> UpdatePriceListAsync(long id, PriceListRequest r, CancellationToken ct = default);
    Task<PriceListDto> ReplaceItemsAsync(long id, IReadOnlyList<PriceListItemRequest> items, CancellationToken ct = default);
    Task<PriceLookupResult?> LookupPriceAsync(IDbConnection conn, IDbTransaction? tx, long productId, long? moduleId, string itemType,
        string currency, DateTime onDate, CancellationToken ct = default);
    Task<PriceLookupResult> LookupPriceAsync(long productId, long? moduleId, string itemType, string? currency, DateTime? onDate, CancellationToken ct = default);
}

public sealed class ProductCatalogService : IProductCatalogService
{
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly ILogger<ProductCatalogService> _log;

    public ProductCatalogService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, IClock clock, ILogger<ProductCatalogService> log)
    { _db = db; _audit = audit; _user = user; _clock = clock; _log = log; }

    private const string ProductColumns = @"p.Id, p.Code, p.Name, p.ProductLine, p.Category, p.Description, p.Version, p.TargetSegment, p.FeaturesJson,
p.LicenseModel, p.DeploymentPolicy, p.MaintenancePolicy, p.UpgradePolicy, p.DefaultMaintenanceRatePercent, p.IsActive, p.CreatedAt, p.UpdatedAt,
p.RowVersion AS RowVersionRaw,
(SELECT COUNT(*) FROM crm.ProductModules m WHERE m.ProductId = p.Id AND m.IsDeleted = 0) AS ModuleCount";

    private static readonly Dictionary<string, string> ProductSort = new()
    {
        ["code"] = "p.Code", ["name"] = "p.Name", ["productline"] = "p.ProductLine", ["createdat"] = "p.CreatedAt"
    };

    public async Task<PagedResult<ProductDto>> ListProductsAsync(ProductQuery q, PageRequest page, CancellationToken ct = default)
    {
        var where = "p.IsDeleted = 0";
        var p = new DynamicParameters();
        if (!string.IsNullOrWhiteSpace(q.ProductLine)) { where += " AND p.ProductLine = @line"; p.Add("line", q.ProductLine); }
        if (q.IsActive is not null) { where += " AND p.IsActive = @active"; p.Add("active", q.IsActive.Value); }
        if (!string.IsNullOrWhiteSpace(page.Search)) { where += " AND (p.Code LIKE @s OR p.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Products p WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<ProductDto>(new CommandDefinition(
            $"SELECT {ProductColumns} FROM crm.Products p WHERE {where} {SqlSort.OrderBy(page with { SortDesc = page.SortBy is null ? false : page.SortDesc }, ProductSort, "p.Code")} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<ProductDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<ProductDto> GetProductAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadProductAsync(conn, null, id, ct);
    }

    private static async Task<ProductDto> LoadProductAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var product = await conn.QuerySingleOrDefaultAsync<ProductDto>(new CommandDefinition(
            $"SELECT {ProductColumns} FROM crm.Products p WHERE p.Id = @id AND p.IsDeleted = 0", new { id }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Product", id);
        product.Modules = (await conn.QueryAsync<ProductModuleDto>(new CommandDefinition(
            "SELECT Id, ProductId, Code, Name, Description, IsActive FROM crm.ProductModules WHERE ProductId = @id AND IsDeleted = 0 ORDER BY Code",
            new { id }, tx, cancellationToken: ct))).ToList();
        return product;
    }

    private static void ValidateProduct(ProductRequest r, bool isCreate)
    {
        var v = new Validator()
            .Required("code", r.Code, 50)
            .Required("name", r.Name, 200)
            .OneOf("productLine", r.ProductLine, ProductLines.All)
            .OneOf("category", r.Category, ProductCategories.All, required: false)
            .OneOf("licenseModel", r.LicenseModel, LicenseModels.All, required: false)
            .Max("version", r.Version, 50).Max("targetSegment", r.TargetSegment, 500)
            .Max("deploymentPolicy", r.DeploymentPolicy, 2000).Max("maintenancePolicy", r.MaintenancePolicy, 2000).Max("upgradePolicy", r.UpgradePolicy, 2000)
            .Percent("defaultMaintenanceRatePercent", r.DefaultMaintenanceRatePercent);
        if (r.Code is not null && !System.Text.RegularExpressions.Regex.IsMatch(r.Code, "^[A-Za-z0-9][A-Za-z0-9_.-]*$"))
            v.Add("code", "code may only contain letters, digits, '-', '_' and '.'.");
        if (!isCreate && string.IsNullOrWhiteSpace(r.RowVersion)) v.Add("rowVersion", "rowVersion is required.");
        v.ThrowIfInvalid();
    }

    public async Task<ProductDto> CreateProductAsync(ProductRequest r, CancellationToken ct = default)
    {
        ValidateProduct(r, true);
        var features = JsonText.Normalize(r.Features, "features");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Products (Code, Name, ProductLine, Category, Description, Version, TargetSegment, FeaturesJson, LicenseModel,
  DeploymentPolicy, MaintenancePolicy, UpgradePolicy, DefaultMaintenanceRatePercent, IsActive, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@Code, @Name, @ProductLine, @Category, @Description, @Version, @TargetSegment, @features, @LicenseModel,
  @DeploymentPolicy, @MaintenancePolicy, @UpgradePolicy, @DefaultMaintenanceRatePercent, @IsActive, @userId)",
            new
            {
                Code = r.Code!.Trim().ToUpperInvariant(), Name = r.Name!.Trim(), r.ProductLine,
                Category = r.Category ?? (r.ProductLine == ProductLines.Service ? ProductCategories.Service : ProductCategories.Software),
                r.Description, r.Version, r.TargetSegment, features,
                LicenseModel = r.LicenseModel ?? LicenseModels.Perpetual,
                r.DeploymentPolicy, r.MaintenancePolicy, r.UpgradePolicy, r.DefaultMaintenanceRatePercent,
                IsActive = r.IsActive ?? true, userId = _user.UserId
            }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRODUCT_CREATED", SalesEntityTypes.Product, id, null, r with { RowVersion = null }, ct);
        var dto = await LoadProductAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Product {ProductId} {Code} created by {UserId}", id, dto.Code, _user.UserId);
        return dto;
    }

    public async Task<ProductDto> UpdateProductAsync(long id, ProductRequest r, CancellationToken ct = default)
    {
        ValidateProduct(r, false);
        var rv = RowVersions.Decode(r.RowVersion);
        var features = JsonText.Normalize(r.Features, "features");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadProductAsync(conn, tx, id, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Products SET Code=@Code, Name=@Name, ProductLine=@ProductLine, Category=@Category, Description=@Description, Version=@Version,
  TargetSegment=@TargetSegment, FeaturesJson=@features, LicenseModel=@LicenseModel, DeploymentPolicy=@DeploymentPolicy,
  MaintenancePolicy=@MaintenancePolicy, UpgradePolicy=@UpgradePolicy, DefaultMaintenanceRatePercent=@DefaultMaintenanceRatePercent,
  IsActive=@IsActive, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE Id=@id AND IsDeleted=0 AND RowVersion=@rv",
            new
            {
                id, rv, Code = r.Code!.Trim().ToUpperInvariant(), Name = r.Name!.Trim(), r.ProductLine,
                Category = r.Category ?? before.Category, r.Description, r.Version, r.TargetSegment, features,
                LicenseModel = r.LicenseModel ?? before.LicenseModel, r.DeploymentPolicy, r.MaintenancePolicy, r.UpgradePolicy,
                r.DefaultMaintenanceRatePercent, IsActive = r.IsActive ?? before.IsActive, userId = _user.UserId
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The product was changed by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "PRODUCT_UPDATED", SalesEntityTypes.Product, id, before, r with { RowVersion = null }, ct);
        var dto = await LoadProductAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task DeleteProductAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadProductAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.Products SET IsDeleted=1, IsActive=0, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id",
            new { id, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRODUCT_DELETED", SalesEntityTypes.Product, id, new { before.Code, before.Name }, null, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<ProductModuleDto> AddModuleAsync(long productId, ProductModuleRequest r, CancellationToken ct = default)
    {
        new Validator().Required("code", r.Code, 50).Required("name", r.Name, 200).Max("description", r.Description, 2000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LoadProductAsync(conn, tx, productId, ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.ProductModules (ProductId, Code, Name, Description, IsActive, CreatedBy) OUTPUT INSERTED.Id
VALUES (@productId, @code, @name, @Description, @active, @userId)",
            new { productId, code = r.Code!.Trim().ToUpperInvariant(), name = r.Name!.Trim(), r.Description, active = r.IsActive ?? true, userId = _user.UserId },
            tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRODUCT_MODULE_CREATED", SalesEntityTypes.ProductModule, id, null, new { productId, r.Code, r.Name }, ct);
        var dto = await LoadModuleAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    private static async Task<ProductModuleDto> LoadModuleAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<ProductModuleDto>(new CommandDefinition(
            "SELECT Id, ProductId, Code, Name, Description, IsActive FROM crm.ProductModules WHERE Id=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("ProductModule", id);

    public async Task<ProductModuleDto> UpdateModuleAsync(long moduleId, ProductModuleRequest r, CancellationToken ct = default)
    {
        new Validator().Required("code", r.Code, 50).Required("name", r.Name, 200).Max("description", r.Description, 2000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadModuleAsync(conn, tx, moduleId, ct);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.ProductModules SET Code=@code, Name=@name, Description=@Description, IsActive=@active, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE Id=@moduleId", new { moduleId, code = r.Code!.Trim().ToUpperInvariant(), name = r.Name!.Trim(), r.Description, active = r.IsActive ?? before.IsActive, userId = _user.UserId },
            tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRODUCT_MODULE_UPDATED", SalesEntityTypes.ProductModule, moduleId, before, r, ct);
        var dto = await LoadModuleAsync(conn, tx, moduleId, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task DeleteModuleAsync(long moduleId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadModuleAsync(conn, tx, moduleId, ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.ProductModules SET IsDeleted=1, IsActive=0, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@moduleId",
            new { moduleId, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRODUCT_MODULE_DELETED", SalesEntityTypes.ProductModule, moduleId, before, null, ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------ Price lists ------------------------------
    private const string PriceListColumns = @"pl.Id, pl.Code, pl.Name, pl.Currency, pl.EffectiveFrom, pl.EffectiveTo, pl.IsActive, pl.CreatedAt, pl.UpdatedAt, pl.RowVersion,
(SELECT COUNT(*) FROM crm.PriceListItems i WHERE i.PriceListId = pl.Id) AS ItemCount";

    private static readonly Dictionary<string, string> PriceListSort = new()
    {
        ["code"] = "pl.Code", ["name"] = "pl.Name", ["effectivefrom"] = "pl.EffectiveFrom", ["createdat"] = "pl.CreatedAt"
    };

    public async Task<PagedResult<PriceListDto>> ListPriceListsAsync(bool? isActive, PageRequest page, CancellationToken ct = default)
    {
        var where = "1=1";
        var p = new DynamicParameters();
        if (isActive is not null) { where += " AND pl.IsActive=@active"; p.Add("active", isActive.Value); }
        if (!string.IsNullOrWhiteSpace(page.Search)) { where += " AND (pl.Code LIKE @s OR pl.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.PriceLists pl WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<PriceListDto>(new CommandDefinition(
            $"SELECT {PriceListColumns} FROM crm.PriceLists pl WHERE {where} {SqlSort.OrderBy(page, PriceListSort, "pl.EffectiveFrom")} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<PriceListDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<PriceListDto> GetPriceListAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadPriceListAsync(conn, null, id, ct);
    }

    private static async Task<PriceListDto> LoadPriceListAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var pl = await conn.QuerySingleOrDefaultAsync<PriceListDto>(new CommandDefinition(
            $"SELECT {PriceListColumns} FROM crm.PriceLists pl WHERE pl.Id=@id", new { id }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("PriceList", id);
        pl.Items = (await conn.QueryAsync<PriceListItemDto>(new CommandDefinition(@"
SELECT i.Id, i.PriceListId, i.ProductId, p.Code AS ProductCode, p.Name AS ProductName, i.ModuleId, m.Name AS ModuleName,
       i.ItemType, i.Unit, i.UnitPrice, i.Note
FROM crm.PriceListItems i JOIN crm.Products p ON p.Id = i.ProductId LEFT JOIN crm.ProductModules m ON m.Id = i.ModuleId
WHERE i.PriceListId=@id ORDER BY p.Code, m.Code, i.ItemType", new { id }, tx, cancellationToken: ct))).ToList();
        return pl;
    }

    private static void ValidatePriceList(PriceListRequest r)
    {
        new Validator().Required("code", r.Code, 50).Required("name", r.Name, 200)
            .When(r.Currency is not null && !System.Text.RegularExpressions.Regex.IsMatch(r.Currency, "^[A-Z]{3}$"), "currency", "currency must be an ISO 4217 code.")
            .When(r.EffectiveFrom is null, "effectiveFrom", "effectiveFrom is required.")
            .When(r.EffectiveFrom is not null && r.EffectiveTo is not null && r.EffectiveTo < r.EffectiveFrom, "effectiveTo", "effectiveTo must be on or after effectiveFrom.")
            .ThrowIfInvalid();
    }

    public async Task<PriceListDto> CreatePriceListAsync(PriceListRequest r, CancellationToken ct = default)
    {
        ValidatePriceList(r);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.PriceLists (Code, Name, Currency, EffectiveFrom, EffectiveTo, IsActive, CreatedBy) OUTPUT INSERTED.Id
VALUES (@code, @name, @currency, @from, @to, @active, @userId)",
            new { code = r.Code!.Trim().ToUpperInvariant(), name = r.Name!.Trim(), currency = r.Currency ?? "VND", from = r.EffectiveFrom!.Value.Date,
                to = r.EffectiveTo?.Date, active = r.IsActive ?? true, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRICE_LIST_CREATED", SalesEntityTypes.PriceList, id, null, r, ct);
        var dto = await LoadPriceListAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<PriceListDto> UpdatePriceListAsync(long id, PriceListRequest r, CancellationToken ct = default)
    {
        ValidatePriceList(r);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await Concurrency.CheckAsync(conn, tx, "crm.PriceLists", id, r.RowVersion, "price list", ct);
        var before = await LoadPriceListAsync(conn, tx, id, ct);
        var currency = r.Currency ?? before.Currency;
        if (currency != before.Currency && before.Items!.Count > 0)
            throw new BusinessRuleException("currency_locked", "The currency of a price list with items cannot be changed.");
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.PriceLists SET Code=@code, Name=@name, Currency=@currency, EffectiveFrom=@from, EffectiveTo=@to, IsActive=@active,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id",
            new { id, code = r.Code!.Trim().ToUpperInvariant(), name = r.Name!.Trim(), currency, from = r.EffectiveFrom!.Value.Date,
                to = r.EffectiveTo?.Date, active = r.IsActive ?? before.IsActive, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRICE_LIST_UPDATED", SalesEntityTypes.PriceList, id,
            new { before.Code, before.Name, before.Currency, before.EffectiveFrom, before.EffectiveTo, before.IsActive }, r, ct);
        var dto = await LoadPriceListAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<PriceListDto> ReplaceItemsAsync(long id, IReadOnlyList<PriceListItemRequest> items, CancellationToken ct = default)
    {
        var v = new Validator();
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            v.When(it.ProductId <= 0, $"items[{i}].productId", "productId is required.")
             .OneOf($"items[{i}].itemType", it.ItemType, SalesItemTypes.All)
             .Required($"items[{i}].unit", it.Unit, 50)
             .When(it.UnitPrice < 0, $"items[{i}].unitPrice", "unitPrice must be >= 0.")
             .Max($"items[{i}].note", it.Note, 500);
        }
        var dup = items.GroupBy(x => (x.ProductId, x.ModuleId, x.ItemType)).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) v.Add("items", $"Duplicate price for product {dup.Key.ProductId}, module {dup.Key.ModuleId}, type {dup.Key.ItemType}.");
        v.ThrowIfInvalid();

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadPriceListAsync(conn, tx, id, ct);

        var productIds = items.Select(x => x.ProductId).Distinct().ToArray();
        var known = (await conn.QueryAsync<long>(new CommandDefinition("SELECT Id FROM crm.Products WHERE Id IN @productIds AND IsDeleted=0",
            new { productIds }, tx, cancellationToken: ct))).ToHashSet();
        var moduleIds = items.Where(x => x.ModuleId is not null).Select(x => x.ModuleId!.Value).Distinct().ToArray();
        var modules = (await conn.QueryAsync<(long Id, long ProductId)>(new CommandDefinition(
            "SELECT Id, ProductId FROM crm.ProductModules WHERE Id IN @moduleIds AND IsDeleted=0", new { moduleIds }, tx, cancellationToken: ct)))
            .ToDictionary(x => x.Id, x => x.ProductId);
        for (var i = 0; i < items.Count; i++)
        {
            if (!known.Contains(items[i].ProductId)) v.Add($"items[{i}].productId", "Product not found.");
            if (items[i].ModuleId is { } mid && (!modules.TryGetValue(mid, out var pid) || pid != items[i].ProductId))
                v.Add($"items[{i}].moduleId", "Module not found for this product.");
        }
        v.ThrowIfInvalid();

        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM crm.PriceListItems WHERE PriceListId=@id", new { id }, tx, cancellationToken: ct));
        foreach (var it in items)
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.PriceListItems (PriceListId, ProductId, ModuleId, ItemType, Unit, UnitPrice, Note)
VALUES (@id, @ProductId, @ModuleId, @ItemType, @Unit, @UnitPrice, @Note)",
                new { id, it.ProductId, it.ModuleId, it.ItemType, Unit = it.Unit!.Trim(), it.UnitPrice, it.Note }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.PriceLists SET UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id",
            new { id, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PRICE_LIST_ITEMS_REPLACED", SalesEntityTypes.PriceList, id, before.Items, items, ct);
        var dto = await LoadPriceListAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Price list {PriceListId} items replaced ({Count} items) by {UserId}", id, items.Count, _user.UserId);
        return dto;
    }

    public Task<PriceLookupResult?> LookupPriceAsync(IDbConnection conn, IDbTransaction? tx, long productId, long? moduleId, string itemType,
        string currency, DateTime onDate, CancellationToken ct = default) =>
        conn.QueryFirstOrDefaultAsync<PriceLookupResult?>(new CommandDefinition(@"
SELECT TOP 1 pl.Id AS PriceListId, pl.Code AS PriceListCode, pl.Currency, i.ProductId, i.ModuleId, i.ItemType, i.Unit, i.UnitPrice,
       pl.EffectiveFrom, pl.EffectiveTo
FROM crm.PriceListItems i JOIN crm.PriceLists pl ON pl.Id = i.PriceListId
WHERE i.ProductId = @productId
  AND ((@moduleId IS NULL AND i.ModuleId IS NULL) OR i.ModuleId = @moduleId)
  AND i.ItemType = @itemType AND pl.Currency = @currency AND pl.IsActive = 1
  AND pl.EffectiveFrom <= @onDate AND (pl.EffectiveTo IS NULL OR pl.EffectiveTo >= @onDate)
ORDER BY pl.EffectiveFrom DESC, pl.Id DESC",
            new { productId, moduleId, itemType, currency, onDate = onDate.Date }, tx, cancellationToken: ct));

    public async Task<PriceLookupResult> LookupPriceAsync(long productId, long? moduleId, string itemType, string? currency, DateTime? onDate, CancellationToken ct = default)
    {
        new Validator().When(productId <= 0, "productId", "productId is required.").OneOf("itemType", itemType, SalesItemTypes.All).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        return await LookupPriceAsync(conn, null, productId, moduleId, itemType, currency ?? "VND", onDate ?? VietnamTime.Today(_clock), ct)
               ?? throw new NotFoundException("Active price", $"product {productId}, module {moduleId?.ToString() ?? "-"}, {itemType}");
    }
}
