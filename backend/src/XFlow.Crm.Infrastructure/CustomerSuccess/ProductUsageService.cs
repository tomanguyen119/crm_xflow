using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Infrastructure.CustomerSuccess;

/// <summary>
/// Usage data pushed by the products / websites (public API POST usage, scope usage.write): active users per installed product of a customer.
/// The customer is found by tax code and / or the externalRef this application registered (lead or trial); each item names a product
/// (and optionally a module) by code. Every measurement lands in cs.CustomerProductUsage; the newest one becomes
/// cs.CustomerProducts.ActiveUsers (health LOW_USAGE, upsell NEAR_LICENCE_LIMIT), then the customer's health is recomputed.
/// </summary>
public sealed class ProductUsageService
{
    public const int MaxItems = 100;
    public const int MaxActiveUsers = 1_000_000;

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly CustomerHealthService _health;
    private readonly ILogger<ProductUsageService> _log;

    public ProductUsageService(IDbConnectionFactory db, IAuditWriter audit, IClock clock, CustomerHealthService health, ILogger<ProductUsageService> log)
    { _db = db; _audit = audit; _clock = clock; _health = health; _log = log; }

    private sealed record UsageItem(int Index, string ProductCode, string? ModuleCode, int ActiveUsers);

    private sealed class Installed
    {
        public long Id { get; set; }
        public int? ActiveUsers { get; set; }
        public DateTime? ActiveUsersMeasuredAt { get; set; }
    }

    /// <summary>Validates and applies one usage report. Returns the JSON result (per item: applied / historyOnly / unchanged).</summary>
    public async Task<(long CustomerId, JsonObject Result)> ReportAsync(IntegrationCaller caller, JsonObject? body, CancellationToken ct)
    {
        if (body is null) throw ValidationException.For("body", "A JSON object is required.");
        var externalRef = Str(body, "externalRef");
        var taxCode = Str(body, "taxCode");
        var errors = new Dictionary<string, string[]>();
        if (externalRef is null && taxCode is null) errors["externalRef"] = new[] { "externalRef or taxCode is required." };
        if (externalRef?.Length > 200) errors["externalRef"] = new[] { "externalRef must be at most 200 characters." };
        if (taxCode?.Length > 20) errors["taxCode"] = new[] { "taxCode must be at most 20 characters." };

        var now = _clock.UtcNow;
        var measuredAt = now;
        if (Str(body, "measuredAt") is { } m)
        {
            if (!DateTimeOffset.TryParse(m, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                errors["measuredAt"] = new[] { "measuredAt must be an ISO-8601 date-time." };
            else if (parsed.UtcDateTime > now.AddMinutes(5)) errors["measuredAt"] = new[] { "measuredAt cannot be in the future." };
            else if (parsed.UtcDateTime < now.AddYears(-1)) errors["measuredAt"] = new[] { "measuredAt cannot be older than one year." };
            else measuredAt = parsed.UtcDateTime;
        }

        var items = new List<UsageItem>();
        if (body["items"] is not JsonArray arr || arr.Count == 0) errors["items"] = new[] { "items must be a non-empty array." };
        else if (arr.Count > MaxItems) errors["items"] = new[] { $"At most {MaxItems} items per call." };
        else
            for (var i = 0; i < arr.Count; i++)
            {
                var o = arr[i] as JsonObject;
                var productCode = o is null ? null : Str(o, "productCode");
                var moduleCode = o is null ? null : Str(o, "moduleCode");
                int? users = o?["activeUsers"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
                if (productCode is null || productCode.Length > 50) errors[$"items[{i}].productCode"] = new[] { "productCode is required (max 50)." };
                if (moduleCode?.Length > 50) errors[$"items[{i}].moduleCode"] = new[] { "moduleCode must be at most 50 characters." };
                if (users is null or < 0 or > MaxActiveUsers) errors[$"items[{i}].activeUsers"] = new[] { $"activeUsers must be an integer within 0..{MaxActiveUsers}." };
                if (productCode is not null && users is not null)
                    items.Add(new UsageItem(i, productCode.ToUpperInvariant(), moduleCode?.ToUpperInvariant(), users.Value));
            }
        if (errors.Count == 0 && items.GroupBy(x => (x.ProductCode, x.ModuleCode)).Any(g => g.Count() > 1))
            errors["items"] = new[] { "Each product / module may appear only once per call." };
        if (errors.Count > 0) throw new ValidationException("One or more fields are invalid.", errors);
        // stored as DATETIME2(3): compare at millisecond precision so a re-sent report is recognised
        measuredAt = new DateTime(measuredAt.Ticks - measuredAt.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Unspecified);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var customerId = await ResolveCustomerAsync(conn, tx, caller, externalRef, taxCode, ct);
        var results = new JsonArray();
        int applied = 0, historyOnly = 0;
        foreach (var item in items)
        {
            var target = await FindInstalledAsync(conn, tx, customerId, item, ct);
            if (target is null)
            {
                results.Add(new JsonObject
                {
                    ["productCode"] = item.ProductCode, ["moduleCode"] = item.ModuleCode, ["status"] = "not_installed",
                    ["message"] = "Khách hàng không có sản phẩm / module này đang hoạt động / no active installed product."
                });
                continue;
            }
            var inserted = await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO cs.CustomerProductUsage (CustomerProductId, ActiveUsers, MeasuredAt, Source, ApplicationId)
SELECT @id, @users, @measuredAt, 'API', @app
WHERE NOT EXISTS (SELECT 1 FROM cs.CustomerProductUsage WITH (UPDLOCK, HOLDLOCK)
                  WHERE CustomerProductId=@id AND MeasuredAt=@measuredAt AND ApplicationId=@app AND Source='API')",
                Params(new { id = target.Id, users = item.ActiveUsers, app = caller.ApplicationId }, measuredAt), tx, cancellationToken: ct));
            if (inserted == 0)
            {
                results.Add(new JsonObject { ["productCode"] = item.ProductCode, ["moduleCode"] = item.ModuleCode, ["status"] = "duplicate" });
                continue;
            }
            // an older measurement than the current one is history only
            var isNewest = target.ActiveUsersMeasuredAt is null || measuredAt >= target.ActiveUsersMeasuredAt.Value;
            if (isNewest)
            {
                await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE cs.CustomerProducts SET ActiveUsers=@users, ActiveUsersUpdatedAt=SYSUTCDATETIME(), ActiveUsersUpdatedBy=NULL, ActiveUsersSource='API',
  ActiveUsersMeasuredAt=@measuredAt, UpdatedAt=SYSUTCDATETIME() WHERE Id=@id",
                    Params(new { id = target.Id, users = item.ActiveUsers }, measuredAt), tx, cancellationToken: ct));
                applied++;
            }
            else historyOnly++;
            results.Add(new JsonObject
            {
                ["productCode"] = item.ProductCode, ["moduleCode"] = item.ModuleCode, ["activeUsers"] = item.ActiveUsers,
                ["status"] = isNewest ? "applied" : "history_only"
            });
        }
        if (applied + historyOnly > 0)
            await _audit.WriteAsync(conn, tx, "CUSTOMER_USAGE_REPORTED", "CUSTOMER", customerId, null,
                new { application = caller.Code, measuredAt, applied, historyOnly, items = items.Select(i => new { i.ProductCode, i.ModuleCode, i.ActiveUsers }) }, ct);
        await tx.CommitAsync(ct);
        if (applied > 0) await _health.RecomputeSystemAsync(customerId, ct);
        _log.LogInformation("Usage report from {App} for customer {CustomerId}: {Applied} applied, {History} history only, {Total} item(s)",
            caller.Code, customerId, applied, historyOnly, items.Count);
        return (customerId, new JsonObject
        {
            ["accepted"] = true, ["measuredAt"] = DateTime.SpecifyKind(measuredAt, DateTimeKind.Utc), ["applied"] = applied, ["historyOnly"] = historyOnly,
            ["items"] = results
        });
    }

    /// <summary>
    /// Tax code (crm.Customers) and / or externalRef (a lead or trial THIS application registered, converted to a customer).
    /// Both given and pointing at different customers, or an externalRef matching several customers → 422 customer_mismatch.
    /// </summary>
    private static async Task<long> ResolveCustomerAsync(IDbConnection conn, IDbTransaction tx, IntegrationCaller caller, string? externalRef, string? taxCode,
        CancellationToken ct)
    {
        long? byTax = null, byRef = null;
        if (taxCode is not null)
            byTax = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT Id FROM crm.Customers WHERE TaxCode=@taxCode AND IsDeleted=0", new { taxCode }, tx, cancellationToken: ct));
        if (externalRef is not null)
        {
            var ids = (await conn.QueryAsync<long>(new CommandDefinition(@"
SELECT l.CustomerId FROM crm.Leads l JOIN crm.Customers cu ON cu.Id = l.CustomerId AND cu.IsDeleted = 0
WHERE l.SourceApplicationId=@app AND l.ExternalRef=@externalRef AND l.IsDeleted=0
UNION
SELECT t.CustomerId FROM crm.ProductTrials t JOIN crm.Customers cu ON cu.Id = t.CustomerId AND cu.IsDeleted = 0
WHERE t.ApplicationId=@app AND t.ExternalRef=@externalRef", new { app = caller.ApplicationId, externalRef }, tx, cancellationToken: ct))).ToList();
            if (ids.Count > 1)
                throw new BusinessRuleException("customer_mismatch", "The externalRef matches several customers; send the taxCode.");
            byRef = ids.Count == 1 ? ids[0] : null;
        }
        if (byTax is not null && byRef is not null && byTax != byRef)
            throw new BusinessRuleException("customer_mismatch", "The taxCode and the externalRef belong to different customers.");
        return byTax ?? byRef ?? throw new NotFoundException("Customer", taxCode ?? externalRef!);
    }

    /// <summary>The newest active licence of the product (module) the customer owns; upgrade rows only when there is no licence row.</summary>
    private static Task<Installed?> FindInstalledAsync(IDbConnection conn, IDbTransaction tx, long customerId, UsageItem item, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<Installed?>(new CommandDefinition(@"
SELECT TOP 1 cp.Id, cp.ActiveUsers, cp.ActiveUsersMeasuredAt
FROM cs.CustomerProducts cp WITH (UPDLOCK)
JOIN crm.Products p ON p.Id = cp.ProductId
LEFT JOIN crm.ProductModules m ON m.Id = cp.ModuleId
WHERE cp.CustomerId=@customerId AND cp.Status='ACTIVE' AND p.Code=@ProductCode
  AND ((@ModuleCode IS NULL AND cp.ModuleId IS NULL) OR (@ModuleCode IS NOT NULL AND m.Code=@ModuleCode))
ORDER BY CASE cp.ItemType WHEN 'LICENSE' THEN 0 ELSE 1 END, cp.StartDate DESC, cp.Id DESC",
            new { customerId, item.ProductCode, item.ModuleCode }, tx, cancellationToken: ct));

    /// <summary>measuredAt as DATETIME2 (Dapper's default DATETIME rounds to 1/300 s and would never equal the stored value).</summary>
    private static DynamicParameters Params(object values, DateTime measuredAt)
    {
        var p = new DynamicParameters(values);
        p.Add("measuredAt", measuredAt, DbType.DateTime2);
        return p;
    }

    private static string? Str(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    internal static string Serialize(JsonObject? body) => body?.ToJsonString() ?? JsonSerializer.Serialize(new { raw = "<malformed JSON>" });
}
