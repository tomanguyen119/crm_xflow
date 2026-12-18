using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed class QuotationDto : VersionedDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public long? QuotationGroupId { get; set; }
    public int VersionNo { get; set; }
    public long CustomerId { get; set; }
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    public long? ContactId { get; set; }
    public string? ContactName { get; set; }
    public long? OpportunityId { get; set; }
    public string? OpportunityName { get; set; }
    public long? SourceContractId { get; set; }
    public string QuotationType { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public string Currency { get; set; } = "VND";
    public DateTime IssueDate { get; set; }
    public DateTime? ValidUntil { get; set; }
    public decimal SubTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal HeaderDiscountPercent { get; set; }
    public string? PaymentTerms { get; set; }
    public string? Notes { get; set; }
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public long? SubmittedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public long? ApprovedBy { get; set; }
    public string? ApprovalNote { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? RespondedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public long? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<SalesItemDto>? Items { get; set; }
    public List<QuotationVersionDto>? Versions { get; set; }
}

/// <summary>Line of a quotation or contract.</summary>
public sealed class SalesItemDto
{
    public long Id { get; set; }
    public int LineNumber { get; set; }
    public long? ProductId { get; set; }
    public string? ProductCode { get; set; }
    public string? ProductName { get; set; }
    public long? ModuleId { get; set; }
    public string? ModuleName { get; set; }
    public string ItemType { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Phase { get; set; }
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal VatPercent { get; set; }
    public decimal LineSubTotal { get; set; }
    public decimal LineDiscount { get; set; }
    public decimal LineVat { get; set; }
    public decimal LineTotal { get; set; }
    /// <summary>Product package (edition) version the line was priced with; contract module lines expanded from it carry ParentItemId.</summary>
    public long? PackageVersionId { get; set; }
    public long? PackageId { get; set; }
    public string? PackageCode { get; set; }
    public string? PackageName { get; set; }
    public int? PackageVersionNo { get; set; }
    public long? ParentItemId { get; set; }
}

public sealed class QuotationVersionDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public int VersionNo { get; set; }
    public string Status { get; set; } = "";
    public decimal TotalAmount { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed record QuotationItemRequest(long? ProductId, long? ModuleId, string? ItemType, string? Description, string? Phase,
    decimal Quantity, string? Unit, decimal? UnitPrice, decimal? DiscountPercent, decimal? VatPercent, long? PackageId = null);

public sealed record QuotationRequest(long CustomerId, long? ContactId, long? OpportunityId, string? QuotationType, string? Title, string? Currency,
    DateTime? IssueDate, DateTime? ValidUntil, decimal? HeaderDiscountPercent, string? PaymentTerms, string? Notes, long? OwnerUserId,
    List<QuotationItemRequest>? Items, string? RowVersion);

public sealed record QuotationQuery(string? Status, long? CustomerId, long? OpportunityId, string? QuotationType, long? OwnerUserId);

public sealed record NoteRequest(string? Note);

// ------------------------------ Service ------------------------------
public interface IQuotationService
{
    Task<PagedResult<QuotationDto>> ListAsync(QuotationQuery q, PageRequest page, CancellationToken ct = default);
    Task<QuotationDto> GetAsync(long id, CancellationToken ct = default);
    Task<QuotationDto> CreateAsync(QuotationRequest r, CancellationToken ct = default);
    Task<QuotationDto> UpdateAsync(long id, QuotationRequest r, CancellationToken ct = default);
    Task<QuotationDto> SubmitAsync(long id, CancellationToken ct = default);
    Task<QuotationDto> ApproveAsync(long id, string? note, CancellationToken ct = default);
    Task<QuotationDto> RejectAsync(long id, string? note, CancellationToken ct = default);
    Task<QuotationDto> SendAsync(long id, CancellationToken ct = default);
    Task<QuotationDto> AcceptAsync(long id, CancellationToken ct = default);
    Task<QuotationDto> DeclineAsync(long id, string? note, CancellationToken ct = default);
    Task<QuotationDto> NewVersionAsync(long id, CancellationToken ct = default);
    Task<(byte[] Content, string FileName)> RenderPdfAsync(long id, string language, CancellationToken ct = default);
    /// <summary>Creates a DRAFT quotation inside the caller's transaction (used for renewal quotations). The customer / contact /
    /// opportunity must be in the caller's data scope unless <paramref name="enforceScope"/> is false because the caller already
    /// authorised the request through a scoped parent record.</summary>
    Task<long> CreateInTransactionAsync(IDbConnection conn, IDbTransaction tx, QuotationRequest r, long? sourceContractId, CancellationToken ct,
        bool enforceScope = true);
    /// <summary>Loads a quotation (with items) applying the caller's data scope.</summary>
    Task<QuotationDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, bool forUpdate, CancellationToken ct);
}

public sealed class QuotationService : IQuotationService
{
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IProductCatalogService _catalog;
    private readonly SalesOptions _options;
    private readonly IQuotationPdfRenderer _pdf;
    private readonly ILogger<QuotationService> _log;

    public QuotationService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user, IClock clock,
        IProductCatalogService catalog, SalesOptions options, IQuotationPdfRenderer pdf, ILogger<QuotationService> log)
    {
        _db = db; _audit = audit; _events = events; _user = user; _clock = clock; _catalog = catalog; _options = options; _pdf = pdf; _log = log;
    }

    private const string HeaderColumns = @"q.Id, q.Code, q.QuotationGroupId, q.VersionNo, q.CustomerId, cu.Code AS CustomerCode, cu.Name AS CustomerName,
q.ContactId, ct.FullName AS ContactName, q.OpportunityId, op.Name AS OpportunityName, q.SourceContractId, q.QuotationType, q.Title, q.Status,
q.Currency, q.IssueDate, q.ValidUntil, q.SubTotal, q.DiscountAmount, q.VatAmount, q.TotalAmount, q.HeaderDiscountPercent, q.PaymentTerms, q.Notes,
q.OwnerUserId, u.FullName AS OwnerName, q.SubmittedAt, q.SubmittedBy, q.ApprovedAt, q.ApprovedBy, q.ApprovalNote, q.SentAt, q.RespondedAt,
q.CreatedAt, q.CreatedBy, q.UpdatedAt, q.RowVersion AS RowVersionRaw";

    private const string HeaderFrom = @"sales.Quotations q
JOIN crm.Customers cu ON cu.Id = q.CustomerId
LEFT JOIN crm.Contacts ct ON ct.Id = q.ContactId
LEFT JOIN crm.Opportunities op ON op.Id = q.OpportunityId
LEFT JOIN sec.Users u ON u.Id = q.OwnerUserId";

    private static readonly Dictionary<string, string> Sort = new()
    {
        ["code"] = "q.Id", ["title"] = "q.Title", ["status"] = "q.Status", ["issuedate"] = "q.IssueDate", ["totalamount"] = "q.TotalAmount",
        ["customername"] = "cu.Name", ["createdat"] = "q.CreatedAt", ["validuntil"] = "q.ValidUntil"
    };

    public async Task<PagedResult<QuotationDto>> ListAsync(QuotationQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "q.OwnerUserId");
        var where = $"q.IsDeleted = 0 AND {scope}";
        if (!string.IsNullOrWhiteSpace(q.Status)) { where += " AND q.Status = @status"; p.Add("status", q.Status); }
        if (q.CustomerId is not null) { where += " AND q.CustomerId = @customerId"; p.Add("customerId", q.CustomerId); }
        if (q.OpportunityId is not null) { where += " AND q.OpportunityId = @opportunityId"; p.Add("opportunityId", q.OpportunityId); }
        if (!string.IsNullOrWhiteSpace(q.QuotationType)) { where += " AND q.QuotationType = @qtype"; p.Add("qtype", q.QuotationType); }
        if (q.OwnerUserId is not null) { where += " AND q.OwnerUserId = @owner"; p.Add("owner", q.OwnerUserId); }
        if (!string.IsNullOrWhiteSpace(page.Search)) { where += " AND (q.Code LIKE @s OR q.Title LIKE @s OR cu.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {HeaderFrom} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<QuotationDto>(new CommandDefinition(
            $"SELECT {HeaderColumns} FROM {HeaderFrom} WHERE {where} {SqlSort.OrderBy(page, Sort, "q.Id")} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<QuotationDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<QuotationDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var q = await LoadAsync(conn, null, id, false, ct);
        q.Versions = (await conn.QueryAsync<QuotationVersionDto>(new CommandDefinition(@"
SELECT Id, Code, VersionNo, Status, TotalAmount, CreatedAt FROM sales.Quotations
WHERE IsDeleted = 0 AND QuotationGroupId = @g ORDER BY VersionNo", new { g = q.QuotationGroupId ?? q.Id }, cancellationToken: ct))).ToList();
        return q;
    }

    public Task<QuotationDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, bool forUpdate, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "q.OwnerUserId");
        return LoadCoreAsync(conn, tx, id, forUpdate, scope, p, ct);
    }

    /// <summary>Loads a quotation (with items) WITHOUT data scope: only for callers that authorised the access otherwise
    /// (the signed public quotation link).</summary>
    internal static Task<QuotationDto> LoadUnscopedAsync(IDbConnection conn, IDbTransaction? tx, long id, bool forUpdate, CancellationToken ct) =>
        LoadCoreAsync(conn, tx, id, forUpdate, "1=1", new DynamicParameters(), ct);

    private static async Task<QuotationDto> LoadCoreAsync(IDbConnection conn, IDbTransaction? tx, long id, bool forUpdate, string scope, DynamicParameters p,
        CancellationToken ct)
    {
        p.Add("id", id);
        if (forUpdate)
            await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.Quotations WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var q = await conn.QuerySingleOrDefaultAsync<QuotationDto>(new CommandDefinition(
            $"SELECT {HeaderColumns} FROM {HeaderFrom} WHERE q.Id = @id AND q.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Quotation", id);
        q.Items = (await conn.QueryAsync<SalesItemDto>(new CommandDefinition(@"
SELECT i.Id, i.LineNumber, i.ProductId, p.Code AS ProductCode, p.Name AS ProductName, i.ModuleId, m.Name AS ModuleName, i.ItemType, i.Description,
       i.Phase, i.Quantity, i.Unit, i.UnitPrice, i.DiscountPercent, i.VatPercent, i.LineSubTotal, i.LineDiscount, i.LineVat, i.LineTotal,
       i.PackageVersionId, pv.PackageId, pk.Code AS PackageCode, pk.Name AS PackageName, pv.VersionNo AS PackageVersionNo
FROM sales.QuotationItems i LEFT JOIN crm.Products p ON p.Id = i.ProductId LEFT JOIN crm.ProductModules m ON m.Id = i.ModuleId
LEFT JOIN crm.ProductPackageVersions pv ON pv.Id = i.PackageVersionId LEFT JOIN crm.ProductPackages pk ON pk.Id = pv.PackageId
WHERE i.QuotationId = @id ORDER BY i.LineNumber", new { id }, tx, cancellationToken: ct))).ToList();
        return q;
    }

    // ------------------------------ create / update ------------------------------
    private sealed record ResolvedLine(long? ProductId, long? ModuleId, string ItemType, string Description, string? Phase, decimal Quantity,
        string Unit, decimal UnitPrice, decimal DiscountPercent, decimal VatPercent, long? PackageVersionId = null);

    private void ValidateHeader(QuotationRequest r, bool isCreate)
    {
        var v = new Validator()
            .When(r.CustomerId <= 0, "customerId", "customerId is required.")
            .Required("title", r.Title, 300)
            .OneOf("quotationType", r.QuotationType, QuotationTypes.All, required: false)
            .When(r.Currency is not null && !System.Text.RegularExpressions.Regex.IsMatch(r.Currency, "^[A-Z]{3}$"), "currency", "currency must be an ISO 4217 code.")
            .Percent("headerDiscountPercent", r.HeaderDiscountPercent)
            .Max("paymentTerms", r.PaymentTerms, 4000).Max("notes", r.Notes, 4000)
            .When(r.Items is null || r.Items.Count == 0, "items", "At least one item is required.")
            .When(r.Items is { Count: > 200 }, "items", "A quotation can contain at most 200 items.")
            .When(!isCreate && string.IsNullOrWhiteSpace(r.RowVersion), "rowVersion", "rowVersion is required.");
        var issue = r.IssueDate?.Date ?? VietnamTime.Today(_clock);
        v.When(r.ValidUntil is not null && r.ValidUntil.Value.Date < issue, "validUntil", "validUntil must be on or after the issue date.");
        for (var i = 0; i < (r.Items?.Count ?? 0); i++)
        {
            var it = r.Items![i];
            v.OneOf($"items[{i}].itemType", it.ItemType, SalesItemTypes.All)
             .When(it.Quantity <= 0, $"items[{i}].quantity", "quantity must be greater than 0.")
             .When(it.UnitPrice is < 0, $"items[{i}].unitPrice", "unitPrice must be >= 0.")
             .Percent($"items[{i}].discountPercent", it.DiscountPercent)
             .When(it.VatPercent is null, $"items[{i}].vatPercent", "vatPercent is required (use 0 for VAT-exempt software licences).")
             .Percent($"items[{i}].vatPercent", it.VatPercent)
             .Max($"items[{i}].description", it.Description, 1000).Max($"items[{i}].phase", it.Phase, 100).Max($"items[{i}].unit", it.Unit, 50)
             .When(it.ProductId is null && it.PackageId is null && string.IsNullOrWhiteSpace(it.Description), $"items[{i}].description", "description is required for lines without a product.")
             .When(it.ProductId is null && it.PackageId is null && it.UnitPrice is null, $"items[{i}].unitPrice", "unitPrice is required for lines without a product.")
             .When(it.ProductId is null && it.ModuleId is not null, $"items[{i}].productId", "productId is required when moduleId is set.");
        }
        v.ThrowIfInvalid();
    }

    /// <summary>
    /// Checks the customer / contact / opportunity of a quotation. With <paramref name="enforceScope"/> (every user request) they must
    /// also be within the caller's data scope, exactly as the CRM screens apply it: customers and their contacts by the customer
    /// owner, opportunities by the opportunity owner. A customer outside the scope is answered 404 like GET /customers/{id};
    /// contacts and opportunities that are unknown, of another customer or out of scope get the same 400 message.
    /// </summary>
    private async Task ValidateRelationsAsync(IDbConnection conn, IDbTransaction tx, QuotationRequest r, CancellationToken ct, bool enforceScope = true)
    {
        var v = new Validator();
        var (custScope, cp) = enforceScope ? DataScopeFilter.For(_user, "cu.OwnerUserId") : ("1=1", new DynamicParameters());
        cp.Add("CustomerId", r.CustomerId);
        var customerVisible = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM crm.Customers cu WHERE cu.Id=@CustomerId AND cu.IsDeleted=0 AND {custScope}", cp, tx, cancellationToken: ct));
        if (customerVisible == 0)
        {
            if (enforceScope) _log.LogWarning("User {UserId} referenced customer {CustomerId} outside their data scope (or unknown) in a quotation", _user.UserId, r.CustomerId);
            throw new NotFoundException("Customer", r.CustomerId);
        }
        if (r.ContactId is not null)
        {
            var c = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT CustomerId FROM crm.Contacts WHERE Id=@ContactId AND IsDeleted=0",
                new { r.ContactId }, tx, cancellationToken: ct));
            v.When(c != r.CustomerId, "contactId", "The contact does not belong to the customer.");
        }
        if (r.OpportunityId is not null)
        {
            var (oppScope, op) = enforceScope ? DataScopeFilter.For(_user, "o.OwnerUserId") : ("1=1", new DynamicParameters());
            op.Add("OpportunityId", r.OpportunityId);
            var c = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                $"SELECT o.CustomerId FROM crm.Opportunities o WHERE o.Id=@OpportunityId AND o.IsDeleted=0 AND {oppScope}", op, tx, cancellationToken: ct));
            v.When(c != r.CustomerId, "opportunityId", "The opportunity does not belong to the customer.");
        }
        if (r.OwnerUserId is not null)
        {
            var u = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE Id=@OwnerUserId AND IsDeleted=0 AND IsActive=1 AND UserType='STAFF'", new { r.OwnerUserId }, tx, cancellationToken: ct));
            v.When(u == 0, "ownerUserId", "Owner user not found.");
        }
        v.ThrowIfInvalid();
    }

    private async Task<List<ResolvedLine>> ResolveLinesAsync(IDbConnection conn, IDbTransaction tx, IReadOnlyList<QuotationItemRequest> items,
        string currency, DateTime issueDate, CancellationToken ct)
    {
        var v = new Validator();
        var productIds = items.Where(i => i.ProductId is not null).Select(i => i.ProductId!.Value).Distinct().ToArray();
        var products = (await conn.QueryAsync<(long Id, string Name, bool IsActive)>(new CommandDefinition(
            "SELECT Id, Name, IsActive FROM crm.Products WHERE Id IN @productIds AND IsDeleted=0", new { productIds }, tx, cancellationToken: ct)))
            .ToDictionary(x => x.Id);
        var moduleIds = items.Where(i => i.ModuleId is not null).Select(i => i.ModuleId!.Value).Distinct().ToArray();
        var modules = (await conn.QueryAsync<(long Id, long ProductId, string Name)>(new CommandDefinition(
            "SELECT Id, ProductId, Name FROM crm.ProductModules WHERE Id IN @moduleIds AND IsDeleted=0", new { moduleIds }, tx, cancellationToken: ct)))
            .ToDictionary(x => x.Id);

        var packages = await ProductPackageService.LoadForLinesAsync(conn, tx, items.Where(i => i.PackageId is not null).Select(i => i.PackageId!.Value), ct);

        var result = new List<ResolvedLine>();
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.PackageId is { } packageId)
            {
                if (ProductPackageLines.Resolve(it, i, packages.GetValueOrDefault(packageId), currency, v) is { } pl)
                    result.Add(new ResolvedLine(pl.ProductId, null, pl.ItemType, pl.Description, string.IsNullOrWhiteSpace(it.Phase) ? null : it.Phase.Trim(), it.Quantity,
                        pl.Unit, pl.UnitPrice, it.DiscountPercent ?? 0, it.VatPercent ?? 0, pl.PackageVersionId));
                continue;
            }
            string? defaultDescription = null;
            if (it.ProductId is { } pid)
            {
                if (!products.TryGetValue(pid, out var prod)) { v.Add($"items[{i}].productId", "Product not found."); continue; }
                defaultDescription = prod.Name;
                if (it.ModuleId is { } mid)
                {
                    if (!modules.TryGetValue(mid, out var mod) || mod.ProductId != pid) { v.Add($"items[{i}].moduleId", "Module not found for this product."); continue; }
                    defaultDescription = $"{prod.Name} - {mod.Name}";
                }
                defaultDescription = $"{SalesItemTypes.Label(it.ItemType!)}: {defaultDescription}";
            }

            var unitPrice = it.UnitPrice;
            var unit = it.Unit;
            if (unitPrice is null || string.IsNullOrWhiteSpace(unit))
            {
                PriceLookupResult? price = null;
                if (it.ProductId is not null)
                    price = await _catalog.LookupPriceAsync(conn, tx, it.ProductId.Value, it.ModuleId, it.ItemType!, currency, issueDate, ct);
                if (price is null && unitPrice is null)
                {
                    v.Add($"items[{i}].unitPrice", "No active price list entry for this product/module/item type; enter the unit price.");
                    continue;
                }
                unitPrice ??= price!.UnitPrice;
                unit = string.IsNullOrWhiteSpace(unit) ? price?.Unit : unit;
                if (string.IsNullOrWhiteSpace(unit)) { v.Add($"items[{i}].unit", "unit is required."); continue; }
            }

            result.Add(new ResolvedLine(it.ProductId, it.ModuleId, it.ItemType!, string.IsNullOrWhiteSpace(it.Description) ? defaultDescription! : it.Description.Trim(),
                string.IsNullOrWhiteSpace(it.Phase) ? null : it.Phase.Trim(), it.Quantity, unit!.Trim(), unitPrice.Value, it.DiscountPercent ?? 0, it.VatPercent ?? 0));
        }
        v.ThrowIfInvalid();
        return result;
    }

    private static async Task WriteItemsAsync(IDbConnection conn, IDbTransaction tx, long quotationId, IReadOnlyList<ResolvedLine> lines,
        decimal headerDiscount, string currency, CancellationToken ct)
    {
        var priced = QuotationCalculator.Calculate(lines.Select(l => new PricedLineInput(l.Quantity, l.UnitPrice, l.DiscountPercent, l.VatPercent)), headerDiscount, currency);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sales.QuotationItems WHERE QuotationId=@quotationId", new { quotationId }, tx, cancellationToken: ct));
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i]; var p = priced.Lines[i];
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.QuotationItems (QuotationId, LineNumber, ProductId, ModuleId, ItemType, Description, Phase, Quantity, Unit, UnitPrice,
  DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal, PackageVersionId)
VALUES (@quotationId, @line, @ProductId, @ModuleId, @ItemType, @Description, @Phase, @Quantity, @Unit, @UnitPrice,
  @DiscountPercent, @VatPercent, @sub, @disc, @vat, @total, @PackageVersionId)",
                new { quotationId, line = i + 1, l.ProductId, l.ModuleId, l.ItemType, l.Description, l.Phase, l.Quantity, l.Unit, l.UnitPrice,
                    l.DiscountPercent, l.VatPercent, sub = p.SubTotal, disc = p.Discount, vat = p.Vat, total = p.Total, l.PackageVersionId }, tx, cancellationToken: ct));
        }
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Quotations SET SubTotal=@SubTotal, DiscountAmount=@DiscountAmount, VatAmount=@VatAmount, TotalAmount=@TotalAmount WHERE Id=@quotationId",
            new { quotationId, priced.SubTotal, priced.DiscountAmount, priced.VatAmount, priced.TotalAmount }, tx, cancellationToken: ct));
    }

    public async Task<QuotationDto> CreateAsync(QuotationRequest r, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await CreateInTransactionAsync(conn, tx, r, null, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Quotation {QuotationId} created for customer {CustomerId} total {Total} by {UserId}", id, r.CustomerId, dto.TotalAmount, _user.UserId);
        return dto;
    }

    /// <param name="enforceScope">false only when the caller already authorised the request through a scoped parent record
    /// (renewal quotation of a contract the user can open).</param>
    public async Task<long> CreateInTransactionAsync(IDbConnection conn, IDbTransaction tx, QuotationRequest r, long? sourceContractId, CancellationToken ct,
        bool enforceScope = true)
    {
        ValidateHeader(r, true);
        await ValidateRelationsAsync(conn, tx, r, ct, enforceScope);
        var currency = r.Currency ?? "VND";
        var issue = r.IssueDate?.Date ?? VietnamTime.Today(_clock);
        var lines = await ResolveLinesAsync(conn, tx, r.Items!, currency, issue, ct);
        var owner = r.OwnerUserId ?? _user.UserId;
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.Quotations (VersionNo, CustomerId, ContactId, OpportunityId, QuotationType, Title, Status, Currency, IssueDate, ValidUntil,
  HeaderDiscountPercent, PaymentTerms, Notes, OwnerUserId, SourceContractId, CreatedBy)
OUTPUT INSERTED.Id
VALUES (1, @CustomerId, @ContactId, @OpportunityId, @type, @title, 'DRAFT', @currency, @issue, @validUntil,
  @disc, @PaymentTerms, @Notes, @owner, @sourceContractId, @userId)",
            new { r.CustomerId, r.ContactId, r.OpportunityId, type = r.QuotationType ?? QuotationTypes.New, title = r.Title!.Trim(), currency, issue,
                validUntil = r.ValidUntil?.Date, disc = r.HeaderDiscountPercent ?? 0, r.PaymentTerms, r.Notes, owner, sourceContractId, userId = _user.UserId },
            tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.Quotations SET QuotationGroupId=@id WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await WriteItemsAsync(conn, tx, id, lines, r.HeaderDiscountPercent ?? 0, currency, ct);
        await _audit.WriteAsync(conn, tx, "QUOTATION_CREATED", SalesEntityTypes.Quotation, id, null, r with { RowVersion = null }, ct);
        return id;
    }

    public async Task<QuotationDto> UpdateAsync(long id, QuotationRequest r, CancellationToken ct = default)
    {
        ValidateHeader(r, false);
        var rv = RowVersions.Decode(r.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        if (!before.RowVersionRaw!.SequenceEqual(rv)) throw new ConflictException("The quotation was changed by someone else. Reload and try again.");
        if (!QuotationWorkflow.IsEditable(before.Status))
            throw new BusinessRuleException("quotation_not_editable", $"A quotation in status {before.Status} cannot be edited; create a new version instead.");
        if (r.CustomerId != before.CustomerId)
            throw ValidationException.For("customerId", "The customer of a quotation cannot be changed.");
        await ValidateRelationsAsync(conn, tx, r, ct);
        var currency = r.Currency ?? before.Currency;
        var issue = r.IssueDate?.Date ?? before.IssueDate;
        var lines = await ResolveLinesAsync(conn, tx, r.Items!, currency, issue, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Quotations SET ContactId=@ContactId, OpportunityId=@OpportunityId, QuotationType=@type, Title=@title, Status='DRAFT', Currency=@currency,
  IssueDate=@issue, ValidUntil=@validUntil, HeaderDiscountPercent=@disc, PaymentTerms=@PaymentTerms, Notes=@Notes, OwnerUserId=@owner,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE Id=@id AND RowVersion=@rv",
            new { id, rv, r.ContactId, r.OpportunityId, type = r.QuotationType ?? before.QuotationType, title = r.Title!.Trim(), currency, issue,
                validUntil = r.ValidUntil?.Date, disc = r.HeaderDiscountPercent ?? 0, r.PaymentTerms, r.Notes, owner = r.OwnerUserId ?? before.OwnerUserId,
                userId = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The quotation was changed by someone else. Reload and try again.");
        await WriteItemsAsync(conn, tx, id, lines, r.HeaderDiscountPercent ?? 0, currency, ct);
        await _audit.WriteAsync(conn, tx, "QUOTATION_UPDATED", SalesEntityTypes.Quotation, id,
            new { before.Status, before.TotalAmount, before.Items }, r with { RowVersion = null }, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    // ------------------------------ workflow ------------------------------
    private sealed class ContactInfo { public long Id { get; set; } public string FullName { get; set; } = ""; public string? Email { get; set; } public string? Phone { get; set; } }

    private async Task<object> EventPayloadAsync(IDbConnection conn, IDbTransaction tx, QuotationDto q, string? note, CancellationToken ct)
    {
        var customer = await SalesCrmSync.LoadCustomerAsync(conn, tx, q.CustomerId, ct);
        var contact = q.ContactId is null ? null : await conn.QuerySingleOrDefaultAsync<ContactInfo>(
            new CommandDefinition("SELECT Id, FullName, Email, Phone FROM crm.Contacts WHERE Id=@ContactId", new { q.ContactId }, tx, cancellationToken: ct));
        return new
        {
            quotation = new
            {
                id = q.Id, code = q.Code, title = q.Title, status = q.Status, versionNo = q.VersionNo, quotationType = q.QuotationType,
                currency = q.Currency, totalAmount = q.TotalAmount, subTotal = q.SubTotal, vatAmount = q.VatAmount, discountAmount = q.DiscountAmount,
                issueDate = q.IssueDate, validUntil = q.ValidUntil, ownerUserId = q.OwnerUserId, createdBy = q.CreatedBy,
                opportunityId = q.OpportunityId, pdfUrl = $"/api/v1/quotations/{q.Id}/pdf"
            },
            customer = new { id = customer.CustomerId, code = customer.CustomerCode, name = customer.CustomerName, email = customer.CustomerEmail, phone = customer.CustomerPhone },
            contact = contact is null ? null : new { id = contact.Id, fullName = contact.FullName, email = contact.Email, phone = contact.Phone },
            recipientEmail = contact?.Email ?? customer.CustomerEmail,
            note
        };
    }

    private async Task<QuotationDto> TransitionAsync(long id, string action, Func<IDbConnection, IDbTransaction, QuotationDto, Task<(string EventType, string? Note)?>> apply,
        CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        var evt = await apply(conn, tx, before);
        var after = await LoadAsync(conn, tx, id, false, ct);
        await _audit.WriteAsync(conn, tx, action, SalesEntityTypes.Quotation, id, new { before.Status }, new { after.Status, after.ApprovalNote }, ct);
        if (evt is not null)
            await _events.PublishAsync(conn, tx, new DomainEventMessage(evt.Value.EventType, SalesEntityTypes.Quotation, id,
                await EventPayloadAsync(conn, tx, after, evt.Value.Note, ct)), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Quotation {QuotationId} {Action}: {From} -> {To} by {UserId}", id, action, before.Status, after.Status, _user.UserId);
        return after;
    }

    private Task SetStatusAsync(IDbConnection conn, IDbTransaction tx, long id, string status, string extraSet = "", object? extra = null, CancellationToken ct = default)
    {
        var p = new DynamicParameters(extra);
        p.Add("id", id); p.Add("status", status); p.Add("userId", _user.UserId);
        return conn.ExecuteAsync(new CommandDefinition(
            $"UPDATE sales.Quotations SET Status=@status{extraSet}, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id", p, tx, cancellationToken: ct));
    }

    public async Task<QuotationDto> SubmitAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var q = await LoadAsync(conn, tx, id, true, ct);
        QuotationWorkflow.EnsureTransition(q.Status, QuotationStatuses.PendingApproval);
        if (q.Items is null || q.Items.Count == 0) throw new BusinessRuleException("quotation_empty", "The quotation has no items.");
        await SetStatusAsync(conn, tx, id, QuotationStatuses.PendingApproval,
            ", SubmittedAt=SYSUTCDATETIME(), SubmittedBy=@userId, ApprovedAt=NULL, ApprovedBy=NULL, ApprovalNote=NULL", null, ct);
        var autoApprove = !QuotationWorkflow.RequiresApproval(q.TotalAmount, _options.QuotationAutoApproveBelow);
        if (autoApprove)
            await SetStatusAsync(conn, tx, id, QuotationStatuses.Approved, ", ApprovedAt=SYSUTCDATETIME(), ApprovalNote=@note",
                new { note = $"Tự động duyệt: tổng giá trị dưới ngưỡng {_options.QuotationAutoApproveBelow:#,0} {q.Currency}" }, ct);
        var after = await LoadAsync(conn, tx, id, false, ct);
        await _audit.WriteAsync(conn, tx, autoApprove ? "QUOTATION_SUBMITTED_AUTO_APPROVED" : "QUOTATION_SUBMITTED", SalesEntityTypes.Quotation, id,
            new { q.Status }, new { after.Status }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.QuotationSubmitted, SalesEntityTypes.Quotation, id,
            await EventPayloadAsync(conn, tx, after, null, ct)), ct);
        if (autoApprove)
            await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.QuotationApproved, SalesEntityTypes.Quotation, id,
                await EventPayloadAsync(conn, tx, after, after.ApprovalNote, ct)), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Quotation {QuotationId} submitted by {UserId}; auto-approved: {Auto}", id, _user.UserId, autoApprove);
        return after;
    }

    public Task<QuotationDto> ApproveAsync(long id, string? note, CancellationToken ct = default) =>
        TransitionAsync(id, "QUOTATION_APPROVED", async (conn, tx, q) =>
        {
            QuotationWorkflow.EnsureTransition(q.Status, QuotationStatuses.Approved);
            EnsureNotOwnWork(q);
            new Validator().Max("note", note, 1000).ThrowIfInvalid();
            await SetStatusAsync(conn, tx, id, QuotationStatuses.Approved, ", ApprovedAt=SYSUTCDATETIME(), ApprovedBy=@userId, ApprovalNote=@note", new { note }, ct);
            return (EventTypes.QuotationApproved, note);
        }, ct);

    public Task<QuotationDto> RejectAsync(long id, string? note, CancellationToken ct = default) =>
        TransitionAsync(id, "QUOTATION_REJECTED", async (conn, tx, q) =>
        {
            QuotationWorkflow.EnsureTransition(q.Status, QuotationStatuses.Rejected);
            EnsureNotOwnWork(q);
            new Validator().Required("note", note, 1000).ThrowIfInvalid();
            await SetStatusAsync(conn, tx, id, QuotationStatuses.Rejected, ", ApprovedAt=SYSUTCDATETIME(), ApprovedBy=@userId, ApprovalNote=@note", new { note }, ct);
            return (EventTypes.QuotationRejected, note);
        }, ct);

    /// <summary>Separation of duties: the creator/submitter of a quotation cannot approve or reject it.</summary>
    private void EnsureNotOwnWork(QuotationDto q)
    {
        if (_user.UserId is null || q.CreatedBy == _user.UserId || q.SubmittedBy == _user.UserId)
            throw new ForbiddenException("separation_of_duties", "Separation of duties: a quotation must be approved by someone other than its creator or submitter.");
    }

    public Task<QuotationDto> SendAsync(long id, CancellationToken ct = default) =>
        TransitionAsync(id, "QUOTATION_SENT", async (conn, tx, q) =>
        {
            QuotationWorkflow.EnsureTransition(q.Status, QuotationStatuses.Sent);
            if (q.ValidUntil is not null && q.ValidUntil.Value.Date < VietnamTime.Today(_clock))
                throw new BusinessRuleException("quotation_expired", "The quotation validity date has passed; create a new version.");
            await SetStatusAsync(conn, tx, id, QuotationStatuses.Sent, ", SentAt=SYSUTCDATETIME()", null, ct);
            if (q.OpportunityId is not null)
                await SalesCrmSync.AdvanceOpportunityAsync(conn, tx, _events, _audit, q.OpportunityId.Value, OpportunityStages.QuoteSent,
                    $"Đã gửi báo giá {q.Code}", _user.UserId, null, ct);
            return (EventTypes.QuotationSent, null);
        }, ct);

    public Task<QuotationDto> AcceptAsync(long id, CancellationToken ct = default) =>
        TransitionAsync(id, "QUOTATION_ACCEPTED", async (conn, tx, q) =>
        {
            QuotationWorkflow.EnsureTransition(q.Status, QuotationStatuses.Accepted);
            if (q.ValidUntil is not null && q.ValidUntil.Value.Date < VietnamTime.Today(_clock))
                throw new BusinessRuleException("quotation_expired", "The quotation validity date has passed; create a new version.");
            await SetStatusAsync(conn, tx, id, QuotationStatuses.Accepted, ", RespondedAt=SYSUTCDATETIME()", null, ct);
            return (SalesEvents.QuotationAccepted, null);
        }, ct);

    public Task<QuotationDto> DeclineAsync(long id, string? note, CancellationToken ct = default) =>
        TransitionAsync(id, "QUOTATION_DECLINED", async (conn, tx, q) =>
        {
            QuotationWorkflow.EnsureTransition(q.Status, QuotationStatuses.Declined);
            new Validator().Max("note", note, 1000).ThrowIfInvalid();
            await SetStatusAsync(conn, tx, id, QuotationStatuses.Declined,
                ", RespondedAt=SYSUTCDATETIME(), Notes = CASE WHEN @note IS NULL THEN Notes ELSE CONCAT(Notes, CASE WHEN Notes IS NULL THEN N'' ELSE NCHAR(10) END, N'Khách hàng từ chối: ', @note) END",
                new { note }, ct);
            return (SalesEvents.QuotationDeclined, note);
        }, ct);

    public async Task<QuotationDto> NewVersionAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var q = await LoadAsync(conn, tx, id, true, ct);
        if (!QuotationWorkflow.CanCreateNewVersion(q.Status))
            throw new BusinessRuleException("invalid_status_transition", $"A new version cannot be created from a quotation in status {q.Status}.");
        var groupId = q.QuotationGroupId ?? q.Id;
        var maxVersion = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT MAX(VersionNo) FROM sales.Quotations WITH (UPDLOCK) WHERE QuotationGroupId=@groupId AND IsDeleted=0", new { groupId }, tx, cancellationToken: ct));
        if (q.VersionNo != maxVersion) throw new BusinessRuleException("not_latest_version", "Only the latest version of a quotation can be revised.");
        var contracted = await ActiveContractForGroupAsync(conn, tx, groupId, ct);
        if (contracted is not null)
            throw new BusinessRuleException("quotation_already_contracted",
                $"Contract {contracted} already exists for this deal; change the signed scope with an addendum or upgrade quotation, or cancel the contract first.");

        var today = VietnamTime.Today(_clock);
        var newId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.Quotations (QuotationGroupId, VersionNo, CustomerId, ContactId, OpportunityId, QuotationType, Title, Status, Currency, IssueDate,
  ValidUntil, SubTotal, DiscountAmount, VatAmount, TotalAmount, HeaderDiscountPercent, PaymentTerms, Notes, OwnerUserId, SourceContractId, CreatedBy)
OUTPUT INSERTED.Id
SELECT @groupId, @version, CustomerId, ContactId, OpportunityId, QuotationType, Title, 'DRAFT', Currency, @today,
  CASE WHEN ValidUntil >= @today THEN ValidUntil ELSE NULL END, SubTotal, DiscountAmount, VatAmount, TotalAmount, HeaderDiscountPercent,
  PaymentTerms, Notes, OwnerUserId, SourceContractId, @userId
FROM sales.Quotations WHERE Id=@id",
            new { id, groupId, version = maxVersion + 1, today, userId = _user.UserId }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.QuotationItems (QuotationId, LineNumber, ProductId, ModuleId, ItemType, Description, Phase, Quantity, Unit, UnitPrice,
  DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal, PackageVersionId)
SELECT @newId, LineNumber, ProductId, ModuleId, ItemType, Description, Phase, Quantity, Unit, UnitPrice,
  DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal, PackageVersionId
FROM sales.QuotationItems WHERE QuotationId=@id", new { id, newId }, tx, cancellationToken: ct));
        await SetStatusAsync(conn, tx, id, QuotationStatuses.Superseded, "", null, ct);
        await _audit.WriteAsync(conn, tx, "QUOTATION_SUPERSEDED", SalesEntityTypes.Quotation, id, new { q.Status }, new { Status = QuotationStatuses.Superseded, newVersionId = newId }, ct);
        await _audit.WriteAsync(conn, tx, "QUOTATION_VERSION_CREATED", SalesEntityTypes.Quotation, newId, null, new { fromQuotationId = id, versionNo = maxVersion + 1 }, ct);
        var after = await LoadAsync(conn, tx, newId, false, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.QuotationVersionCreated, SalesEntityTypes.Quotation, newId,
            await EventPayloadAsync(conn, tx, after, $"Phiên bản mới từ {q.Code}", ct)), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Quotation {QuotationId} revised as {NewId} (v{Version}) by {UserId}", id, newId, maxVersion + 1, _user.UserId);
        return after;
    }

    /// <summary>
    /// Code of the non-cancelled contract created from any version of the quotation group (one deal = one active contract), or null.
    /// Takes update locks on the group's quotation rows so a concurrent revise / create-contract on the same deal waits.
    /// </summary>
    internal static async Task<string?> ActiveContractForGroupAsync(IDbConnection conn, IDbTransaction tx, long groupId, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT Id FROM sales.Quotations WITH (UPDLOCK, HOLDLOCK) WHERE Id=@groupId OR QuotationGroupId=@groupId", new { groupId }, tx, cancellationToken: ct));
        return await conn.ExecuteScalarAsync<string?>(new CommandDefinition(@"
SELECT TOP 1 c.Code FROM sales.Contracts c JOIN sales.Quotations q ON q.Id = c.QuotationId
WHERE (q.Id=@groupId OR q.QuotationGroupId=@groupId) AND c.IsDeleted=0 AND c.Status<>'CANCELLED' ORDER BY c.Id", new { groupId }, tx, cancellationToken: ct));
    }

    public async Task<(byte[] Content, string FileName)> RenderPdfAsync(long id, string language, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var q = await LoadAsync(conn, null, id, false, ct);
        var customer = await SalesCrmSync.LoadCustomerAsync(conn, null, q.CustomerId, ct);
        var bytes = _pdf.Render(q, customer, language == "en" ? "en" : "vi");
        return (bytes, $"{q.Code}-v{q.VersionNo}.pdf");
    }
}

/// <summary>Moves APPROVED/SENT quotations whose validity date has passed to EXPIRED and publishes quotation.expired.</summary>
public sealed class QuotationExpiryJob
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ILogger<QuotationExpiryJob> _log;
    private readonly ICurrentUser _system = new SystemUser("SYSTEM", "sales-quotation-expiry");

    public QuotationExpiryJob(IDbConnectionFactory db, IClock clock, ILogger<QuotationExpiryJob> log) { _db = db; _clock = clock; _log = log; }

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var audit = new AuditWriter(_system);
        var events = new OutboxEventPublisher(_system);
        var today = VietnamTime.Today(_clock);
        await using var conn = await _db.OpenAsync(ct);
        var due = (await conn.QueryAsync<(long Id, string Code, string Status, long CustomerId, long? OwnerUserId, DateTime ValidUntil)>(new CommandDefinition(@"
SELECT Id, Code, Status, CustomerId, OwnerUserId, ValidUntil FROM sales.Quotations
WHERE IsDeleted=0 AND Status IN ('APPROVED','SENT') AND ValidUntil < @today", new { today }, cancellationToken: ct))).ToList();
        var count = 0;
        foreach (var q in due)
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE sales.Quotations SET Status='EXPIRED', UpdatedAt=SYSUTCDATETIME() WHERE Id=@Id AND Status=@Status", new { q.Id, q.Status }, tx, cancellationToken: ct));
            if (n == 1)
            {
                await audit.WriteAsync(conn, tx, "QUOTATION_EXPIRED", SalesEntityTypes.Quotation, q.Id, new { q.Status }, new { Status = QuotationStatuses.Expired }, ct);
                await events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.QuotationExpired, SalesEntityTypes.Quotation, q.Id,
                    new { quotation = new { id = q.Id, code = q.Code, status = QuotationStatuses.Expired, previousStatus = q.Status, customerId = q.CustomerId, ownerUserId = q.OwnerUserId, validUntil = q.ValidUntil } }), ct);
                count++;
            }
            await tx.CommitAsync(ct);
        }
        if (count > 0) _log.LogInformation("Expired {Count} quotations", count);
        return count;
    }
}
