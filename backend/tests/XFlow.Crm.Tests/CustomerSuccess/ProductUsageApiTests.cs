using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Integration;
using XFlow.Crm.Tests.Sales;

namespace XFlow.Crm.Tests.CustomerSuccess;

/// <summary>
/// Migration 1132: product usage pushed through the public API (POST /api/integration/v1/usage, scope usage.write): customer by tax code /
/// externalRef, product by code, history, newest value on the installed product, health factor LOW_USAGE.
/// </summary>
public class ProductUsageApiTests : IClassFixture<IntegrationApiFactory>
{
    private const string Path = "/api/integration/v1/usage";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IntegrationApiFactory _f;
    public ProductUsageApiTests(IntegrationApiFactory f) => _f = f;

    private static string U() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private async Task<AppCredentials> RegisterAsync(params string[] scopes)
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var code = "usage-" + Guid.NewGuid().ToString("N")[..8];
        var res = await admin.PostAsJsonAsync("/api/v1/integration/applications", new
        {
            code, name = "Sản phẩm " + code, website = "https://app.example.vn", productLine = "HRONLINE", scopes, rateLimitPerMinute = 600
        }, Json);
        var body = await SalesTestKit.ReadAsync(res, HttpStatusCode.Created);
        var creds = body.GetProperty("credentials");
        return new AppCredentials(body.GetProperty("application").GetProperty("id").GetInt64(), code, creds.GetProperty("apiKey").GetString()!,
            creds.GetProperty("hmacSecret").GetString()!);
    }

    private sealed record World(long CustomerId, string TaxCode, string ProductCode, long InstalledId);

    /// <summary>A customer (tax code) owning a 50-user licence of a product (installed base row of a signed contract).</summary>
    private async Task<World> CustomerWithLicenceAsync()
    {
        await using var c = await _f.OpenAsync();
        var taxCode = "03" + Random.Shared.NextInt64(10_000_000, 99_999_999);
        var customerId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Customers (Name, NormalizedName, TaxCode, Status) OUTPUT INSERTED.Id
VALUES (@name, UPPER(@name), @taxCode, 'ACTIVE')", new { name = "Công ty Dùng Thật " + U(), taxCode });
        var productCode = "USAGE-" + U();
        var productId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Products (Code, Name, ProductLine, Category, LicenseModel) OUTPUT INSERTED.Id
VALUES (@productCode, N'HrOnline Chấm công', 'HRONLINE', 'SOFTWARE', 'SUBSCRIPTION')", new { productCode });
        var contractId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, TotalAmount)
OUTPUT INSERTED.Id VALUES (@customerId, N'Bản quyền chấm công', 'SIGNED', SYSUTCDATETIME(), 50000000)", new { customerId });
        var itemId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice,
  DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal)
OUTPUT INSERTED.Id VALUES (@contractId, 1, @productId, 'LICENSE', N'Bản quyền 50 người dùng', 50, N'người dùng', 1000000, 0, 0, 50000000, 0, 0, 50000000)",
            new { contractId, productId });
        var installedId = await c.ExecuteScalarAsync<long>(@"INSERT INTO cs.CustomerProducts (CustomerId, ProductId, ContractId, ContractItemId, ProductLine, LicenseType,
  ItemType, Quantity, Unit, StartDate, Status) OUTPUT INSERTED.Id
VALUES (@customerId, @productId, @contractId, @itemId, 'HRONLINE', 'SUBSCRIPTION', 'LICENSE', 50, N'người dùng', CAST(SYSUTCDATETIME() AS DATE), 'ACTIVE')",
            new { customerId, productId, contractId, itemId });
        return new World(customerId, taxCode, productCode, installedId);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PushAsync(AppCredentials app, object payload)
    {
        var res = await _f.CreateClient().PostSignedAsync(app, Path, payload);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task Usage_by_tax_code_updates_the_installed_product_keeps_history_and_feeds_health()
    {
        var w = await CustomerWithLicenceAsync();
        var noScope = await RegisterAsync("lead.write");
        var app = await RegisterAsync("usage.write");

        (await PushAsync(noScope, new { taxCode = w.TaxCode, items = new[] { new { productCode = w.ProductCode, activeUsers = 10 } } })).Status
            .Should().Be(HttpStatusCode.Forbidden, "usage.write is required");

        // validation
        (await PushAsync(app, new { taxCode = w.TaxCode, items = Array.Empty<object>() })).Status.Should().Be(HttpStatusCode.BadRequest);
        (await PushAsync(app, new { items = new[] { new { productCode = w.ProductCode, activeUsers = 1 } } })).Status.Should().Be(HttpStatusCode.BadRequest);
        (await PushAsync(app, new { taxCode = w.TaxCode, items = new[] { new { productCode = w.ProductCode, activeUsers = -1 } } })).Status.Should().Be(HttpStatusCode.BadRequest);
        (await PushAsync(app, new { taxCode = w.TaxCode, measuredAt = DateTime.UtcNow.AddDays(2), items = new[] { new { productCode = w.ProductCode, activeUsers = 1 } } }))
            .Status.Should().Be(HttpStatusCode.BadRequest);
        (await PushAsync(app, new { taxCode = "0000000001", items = new[] { new { productCode = w.ProductCode, activeUsers = 1 } } })).Status.Should().Be(HttpStatusCode.NotFound);

        var measuredAt = DateTime.UtcNow.AddMinutes(-10);
        var (status, body) = await PushAsync(app, new
        {
            taxCode = w.TaxCode, measuredAt,
            items = new object[] { new { productCode = w.ProductCode, activeUsers = 10 }, new { productCode = "KHONG-CO-" + U(), activeUsers = 3 } }
        });
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("applied").GetInt32().Should().Be(1);
        var items = body.GetProperty("items").EnumerateArray().ToList();
        items[0].GetProperty("status").GetString().Should().Be("applied");
        items[1].GetProperty("status").GetString().Should().Be("not_installed");

        // re-sent payload: idempotent; an older measurement only lands in the history
        var resent = await PushAsync(app, new { taxCode = w.TaxCode, measuredAt, items = new[] { new { productCode = w.ProductCode, activeUsers = 10 } } });
        resent.Status.Should().Be(HttpStatusCode.OK, resent.Body.ToString());
        resent.Body.GetProperty("items")[0].GetProperty("status").GetString().Should().Be("duplicate");
        (await PushAsync(app, new { taxCode = w.TaxCode, measuredAt = measuredAt.AddDays(-7), items = new[] { new { productCode = w.ProductCode, activeUsers = 40 } } })).Body
            .GetProperty("items")[0].GetProperty("status").GetString().Should().Be("history_only");

        await using (var c = await _f.OpenAsync())
        {
            var cp = await c.QuerySingleAsync<(int ActiveUsers, string Source)>("SELECT ActiveUsers, ActiveUsersSource AS Source FROM cs.CustomerProducts WHERE Id=@id",
                new { id = w.InstalledId });
            cp.Should().Be((10, "API"));
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM cs.CustomerProductUsage WHERE CustomerProductId=@id AND Source='API' AND ApplicationId=@app",
                new { id = w.InstalledId, app = app.Id })).Should().Be(2);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='CUSTOMER_USAGE_REPORTED' AND EntityId=@id", new { id = w.CustomerId }))
                .Should().Be(2);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationRequests WHERE ApplicationId=@app AND Endpoint='usage'", new { app = app.Id }))
                .Should().BeGreaterThan(0, "every call is in the request log");
        }

        // health: 10 / 50 users = 20 % → LOW_USAGE observed (weight 0 by default, so it does not change the score)
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var health = await SalesTestKit.GetAsync(admin, $"/api/v1/customer-success/customers/{w.CustomerId}/health");
        var low = health.GetProperty("factors").EnumerateArray().Single(f => f.GetProperty("code").GetString() == "LOW_USAGE");
        low.GetProperty("value").GetDecimal().Should().Be(20m);
        low.GetProperty("weight").GetInt32().Should().Be(0);

        // a manual correction is recorded in the history too
        await SalesTestKit.PutAsync(admin, $"/api/v1/customer-success/installed-products/{w.InstalledId}/usage", new { activeUsers = 12 });
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM cs.CustomerProductUsage WHERE CustomerProductId=@id AND Source='MANUAL' AND ActiveUsers=12",
                new { id = w.InstalledId })).Should().Be(1);
    }

    [Fact]
    public async Task Usage_by_external_ref_resolves_the_registration_of_the_calling_application_only()
    {
        var w = await CustomerWithLicenceAsync();
        var other = await CustomerWithLicenceAsync();
        var app = await RegisterAsync("usage.write");
        var stranger = await RegisterAsync("usage.write");
        var externalRef = "tenant-" + U();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync(@"INSERT INTO crm.Leads (FullName, ProductLine, RequestType, SourceChannel, SourceApplicationId, ExternalRef, Status, CustomerId)
VALUES (N'Nguyễn Văn An', 'HRONLINE', 'TRIAL', 'WEBSITE', @app, @externalRef, 'CONVERTED', @customerId)", new { app = app.Id, externalRef, customerId = w.CustomerId });

        var item = new[] { new { productCode = w.ProductCode, activeUsers = 7 } };
        (await PushAsync(stranger, new { externalRef, items = item })).Status.Should().Be(HttpStatusCode.NotFound, "externalRef is scoped to the application that registered it");
        var (status, body) = await PushAsync(app, new { externalRef, items = item });
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("applied").GetInt32().Should().Be(1);

        var mismatch = await PushAsync(app, new { externalRef, taxCode = other.TaxCode, items = item });
        mismatch.Status.Should().Be(HttpStatusCode.UnprocessableEntity);
        mismatch.Body.GetProperty("code").GetString().Should().Be("customer_mismatch");
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT ActiveUsers FROM cs.CustomerProducts WHERE Id=@id", new { id = w.InstalledId })).Should().Be(7);
    }
}

/// <summary>LOW_USAGE scoring rule (no database).</summary>
public class LowUsageScoringTests
{
    [Fact]
    public void Low_usage_is_scored_linearly_below_the_threshold_once_it_has_a_weight()
    {
        var s = new XFlow.Crm.Core.CustomerSuccess.HealthSettings { WeightLowUsage = 10, WeightInactivity = 0 };
        s.Validate();
        var none = XFlow.Crm.Core.CustomerSuccess.HealthScorer.Score(new XFlow.Crm.Core.CustomerSuccess.HealthMetrics { LowestUsagePercent = 45m }, s);
        none.Factors.Single(f => f.Code == "LOW_USAGE").Penalty.Should().Be(0);
        var low = XFlow.Crm.Core.CustomerSuccess.HealthScorer.Score(new XFlow.Crm.Core.CustomerSuccess.HealthMetrics { LowestUsagePercent = 15m }, s);
        low.Factors.Single(f => f.Code == "LOW_USAGE").Penalty.Should().Be(5, "(30 - 15) / 30 × 10");
        var unknown = XFlow.Crm.Core.CustomerSuccess.HealthScorer.Score(new XFlow.Crm.Core.CustomerSuccess.HealthMetrics(), s);
        unknown.Factors.Single(f => f.Code == "LOW_USAGE").Penalty.Should().Be(0, "no recent usage figure: no penalty");
        new XFlow.Crm.Core.CustomerSuccess.HealthSettings().Validate();   // the default weight 0 keeps old settings valid
    }
}
