using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.CustomerSuccess;

public sealed class UpsellSuggestionDto
{
    public string Kind { get; set; } = "";
    public long CustomerId { get; set; }
    public string CustomerCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public string? HealthBand { get; set; }
    public long ProductId { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string ProductLine { get; set; } = "";
    public long? ModuleId { get; set; }
    public string? ModuleName { get; set; }
    /// <summary>NEAR_LICENCE_LIMIT: the installed product row, its licensed quantity, recorded active users and usage %.</summary>
    public long? InstalledProductId { get; set; }
    public decimal? Quantity { get; set; }
    public string? Unit { get; set; }
    public int? ActiveUsers { get; set; }
    public decimal? UsagePercent { get; set; }
}

public sealed record UpsellQuery(string? Kind, string? ProductLine, long? CustomerId);

public sealed record UpsellOpportunityInput(long CustomerId, string? Kind, long ProductId, long? ModuleId, decimal? EstimatedValue, DateTime? ExpectedCloseDate,
    long? OwnerUserId);

/// <summary>
/// Upsell opportunities from the installed base: products / modules of a product line the customer already uses that it does not own yet,
/// and installed products whose recorded active users reached the configured share of the licensed quantity. A suggestion disappears while an
/// open opportunity for the same customer and product exists. "Create opportunity" goes through <see cref="OpportunityService"/>.
/// </summary>
public sealed class UpsellService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly OpportunityService _opportunities;
    private readonly ILogger<UpsellService> _log;

    public UpsellService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, OpportunityService opportunities, ILogger<UpsellService> log)
    { _db = db; _user = user; _audit = audit; _opportunities = opportunities; _log = log; }

    private const string NoOpenOpportunity = @"NOT EXISTS (SELECT 1 FROM crm.Opportunities o WHERE o.CustomerId = x.CustomerId AND o.ProductId = x.ProductId
  AND o.IsDeleted = 0 AND o.Stage NOT IN ('WON','LOST'))";

    /// <summary>All current suggestions as one derived table <c>x</c> (no scope / filters applied).</summary>
    private const string SuggestionsSql = @"
SELECT 'MISSING_PRODUCT' AS Kind, own.CustomerId, pr.Id AS ProductId, CAST(NULL AS BIGINT) AS ModuleId, CAST(NULL AS BIGINT) AS InstalledProductId,
       CAST(NULL AS DECIMAL(18,2)) AS Quantity, CAST(NULL AS NVARCHAR(50)) AS Unit, CAST(NULL AS INT) AS ActiveUsers, CAST(NULL AS DECIMAL(9,2)) AS UsagePercent
FROM (SELECT DISTINCT CustomerId, ProductLine FROM cs.CustomerProducts WHERE Status = 'ACTIVE') own
JOIN crm.Products pr ON pr.ProductLine = own.ProductLine AND pr.IsActive = 1 AND pr.IsDeleted = 0 AND pr.Category = 'SOFTWARE'
WHERE NOT EXISTS (SELECT 1 FROM cs.CustomerProducts cp WHERE cp.CustomerId = own.CustomerId AND cp.ProductId = pr.Id AND cp.Status = 'ACTIVE')
UNION ALL
SELECT 'MISSING_MODULE', own.CustomerId, own.ProductId, m.Id, NULL, NULL, NULL, NULL, NULL
FROM (SELECT DISTINCT CustomerId, ProductId FROM cs.CustomerProducts WHERE Status = 'ACTIVE' AND ModuleId IS NOT NULL) own
JOIN crm.ProductModules m ON m.ProductId = own.ProductId AND m.IsActive = 1 AND m.IsDeleted = 0
JOIN crm.Products pr ON pr.Id = own.ProductId AND pr.IsActive = 1 AND pr.IsDeleted = 0
WHERE NOT EXISTS (SELECT 1 FROM cs.CustomerProducts cp WHERE cp.CustomerId = own.CustomerId AND cp.ProductId = own.ProductId AND cp.Status = 'ACTIVE'
                  AND (cp.ModuleId IS NULL OR cp.ModuleId = m.Id))
UNION ALL
SELECT 'NEAR_LICENCE_LIMIT', cp.CustomerId, cp.ProductId, cp.ModuleId, cp.Id, cp.Quantity, cp.Unit, cp.ActiveUsers,
       CAST(cp.ActiveUsers * 100.0 / cp.Quantity AS DECIMAL(9,2))
FROM cs.CustomerProducts cp
WHERE cp.Status = 'ACTIVE' AND cp.ActiveUsers IS NOT NULL AND cp.Quantity > 0 AND cp.ActiveUsers * 100.0 >= cp.Quantity * @threshold";

    private const string ProjectionSql = @"
SELECT x.Kind, x.CustomerId, cu.Code AS CustomerCode, cu.Name AS CustomerName, cu.OwnerUserId, u.FullName AS OwnerName, h.Band AS HealthBand,
       x.ProductId, pr.Code AS ProductCode, pr.Name AS ProductName, pr.ProductLine, x.ModuleId, m.Name AS ModuleName, x.InstalledProductId,
       x.Quantity, x.Unit, x.ActiveUsers, x.UsagePercent
FROM ({0}) x
JOIN crm.Customers cu ON cu.Id = x.CustomerId
JOIN crm.Products pr ON pr.Id = x.ProductId
LEFT JOIN crm.ProductModules m ON m.Id = x.ModuleId
LEFT JOIN sec.Users u ON u.Id = cu.OwnerUserId
LEFT JOIN cs.CustomerHealth h ON h.CustomerId = x.CustomerId";

    public async Task<PagedResult<UpsellSuggestionDto>> ListAsync(UpsellQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        var where = new List<string> { "cu.IsDeleted = 0", "cu.Status <> 'CHURNED'", scope, NoOpenOpportunity };
        var kind = CrmSql.Upper(q.Kind);
        if (kind is not null)
        {
            if (!UpsellKinds.All.Contains(kind)) throw ValidationException.For("kind", $"kind must be one of: {string.Join(", ", UpsellKinds.All)}.");
            where.Add("x.Kind = @kind"); p.Add("kind", kind);
        }
        if (CrmSql.Upper(q.ProductLine) is { } line) { where.Add("pr.ProductLine = @line"); p.Add("line", line); }
        if (q.CustomerId is not null) { where.Add("x.CustomerId = @customerId"); p.Add("customerId", q.CustomerId); }
        if (CrmSql.LikePattern(page.Search) is { } like)
        { where.Add(@"(cu.Name LIKE @like ESCAPE '\' OR cu.Code LIKE @like ESCAPE '\' OR pr.Name LIKE @like ESCAPE '\' OR m.Name LIKE @like ESCAPE '\')"); p.Add("like", like); }
        await using var conn = await _db.OpenAsync(ct);
        var settings = await CustomerHealthService.LoadSettingsAsync(conn, null, ct);
        p.Add("threshold", settings.LicenceUsageThresholdPercent);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        var from = string.Format(ProjectionSql, SuggestionsSql);
        var w = string.Join(" AND ", where);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM ({from} WHERE {w}) z", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<UpsellSuggestionDto>(new CommandDefinition($@"{from} WHERE {w}
ORDER BY CASE x.Kind WHEN 'NEAR_LICENCE_LIMIT' THEN 0 WHEN 'MISSING_MODULE' THEN 1 ELSE 2 END, x.UsagePercent DESC, cu.Name, pr.Name, m.Name
OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<UpsellSuggestionDto>(items, total, page.SafePage, page.SafePageSize);
    }

    /// <summary>Creates a real opportunity (stage NEW) for a current suggestion through the CRM opportunity service.</summary>
    public async Task<OpportunityDto> CreateOpportunityAsync(UpsellOpportunityInput input, CancellationToken ct = default)
    {
        var kind = CrmSql.Upper(input.Kind);
        var errors = new Dictionary<string, string[]>();
        if (input.CustomerId <= 0) errors["customerId"] = new[] { "customerId is required." };
        if (input.ProductId <= 0) errors["productId"] = new[] { "productId is required." };
        if (kind is null || !UpsellKinds.All.Contains(kind)) errors["kind"] = new[] { $"kind must be one of: {string.Join(", ", UpsellKinds.All)}." };
        if (kind == UpsellKinds.MissingModule && input.ModuleId is null) errors["moduleId"] = new[] { "moduleId is required for a missing module." };
        if (input.EstimatedValue is < 0) errors["estimatedValue"] = new[] { "estimatedValue cannot be negative." };
        if (errors.Count > 0) throw new ValidationException("Invalid upsell opportunity.", errors);

        UpsellSuggestionDto suggestion;
        long? ownerCandidate;
        await using (var conn = await _db.OpenAsync(ct))
        {
            var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
            p.Add("id", input.CustomerId);
            ownerCandidate = await conn.QuerySingleOrDefaultAsync<long?>(new CommandDefinition($@"
SELECT CASE WHEN EXISTS (SELECT 1 FROM sec.Users ou WHERE ou.Id = cu.OwnerUserId AND ou.IsActive = 1 AND ou.IsDeleted = 0) THEN cu.OwnerUserId END
FROM crm.Customers cu WHERE cu.Id = @id AND cu.IsDeleted = 0 AND {scope}", p, cancellationToken: ct));
            if (await conn.ExecuteScalarAsync<int?>(new CommandDefinition($"SELECT 1 FROM crm.Customers cu WHERE cu.Id = @id AND cu.IsDeleted = 0 AND {scope}", p, cancellationToken: ct)) is null)
                throw new NotFoundException("Customer", input.CustomerId);
            var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(*) FROM crm.Opportunities WHERE CustomerId = @c AND ProductId = @pr AND IsDeleted = 0 AND Stage NOT IN ('WON','LOST')",
                new { c = input.CustomerId, pr = input.ProductId }, cancellationToken: ct));
            if (open > 0) throw new BusinessRuleException("upsell_opportunity_exists", "An open opportunity for this customer and product already exists.");
            var settings = await CustomerHealthService.LoadSettingsAsync(conn, null, ct);
            suggestion = await conn.QueryFirstOrDefaultAsync<UpsellSuggestionDto>(new CommandDefinition(
                $"{string.Format(ProjectionSql, SuggestionsSql)} WHERE x.Kind = @kind AND x.CustomerId = @c AND x.ProductId = @pr AND ISNULL(x.ModuleId, 0) = ISNULL(@m, 0)",
                new { kind, c = input.CustomerId, pr = input.ProductId, m = input.ModuleId, threshold = settings.LicenceUsageThresholdPercent }, cancellationToken: ct))
                ?? throw new BusinessRuleException("upsell_not_applicable", "This upsell suggestion no longer applies to the customer (already owned or not eligible).");
        }

        var name = kind switch
        {
            UpsellKinds.NearLicenceLimit => $"Mở rộng giấy phép {suggestion.ProductName}" + (suggestion.ModuleName is null ? "" : $" – {suggestion.ModuleName}"),
            UpsellKinds.MissingModule => $"Bán thêm phân hệ {suggestion.ModuleName} ({suggestion.ProductName})",
            _ => $"Bán thêm {suggestion.ProductName}"
        } + $" – {suggestion.CustomerName}";
        var needs = kind switch
        {
            UpsellKinds.NearLicenceLimit =>
                $"Customer Success: khách đang dùng {suggestion.ActiveUsers} / {suggestion.Quantity:0.##} {suggestion.Unit} ({suggestion.UsagePercent:0.#}%) của giấy phép {suggestion.ProductName}.",
            UpsellKinds.MissingModule => $"Customer Success: khách đã dùng {suggestion.ProductName} nhưng chưa có phân hệ {suggestion.ModuleName}.",
            _ => $"Customer Success: khách đang dùng dòng sản phẩm {suggestion.ProductLine} nhưng chưa có {suggestion.ProductName}."
        };
        var opp = await _opportunities.CreateAsync(new OpportunityInput(name, input.CustomerId, null, input.ProductId, "NEW", input.EstimatedValue, "VND", null,
            input.ExpectedCloseDate, input.OwnerUserId ?? ownerCandidate, needs, null, null), ct);
        await using (var conn = await _db.OpenAsync(ct))
            await _audit.WriteAsync(conn, null, "UPSELL_OPPORTUNITY_CREATED", "CUSTOMER", input.CustomerId, null,
                new { opportunityId = opp.Id, kind, input.ProductId, input.ModuleId, suggestion.InstalledProductId, suggestion.UsagePercent }, ct);
        _log.LogInformation("Upsell opportunity {OpportunityId} ({Kind}) created for customer {CustomerId} by {UserId}", opp.Id, kind, input.CustomerId, _user.UserId);
        return opp;
    }
}
