using System.Net;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Sales;

public class ProductPackageTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    private readonly SalesTestKit _kit;
    public ProductPackageTests(CrmApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static string U() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private sealed record Catalog(long ProductId, long[] Modules);

    /// <summary>A product with four modules, created through the catalogue API.</summary>
    private static async Task<Catalog> CatalogAsync(HttpClient admin, decimal? maintenanceRate = 20m)
    {
        var p = await PostAsync(admin, "/api/v1/products", new
        {
            code = $"HRO-{U()}", name = "HrOnline", productLine = "HRONLINE", licenseModel = "PERPETUAL", defaultMaintenanceRatePercent = maintenanceRate
        }, HttpStatusCode.Created);
        var id = p.GetProperty("id").GetInt64();
        var modules = new List<long>();
        foreach (var (code, name) in new[] { ("HR", "Hồ sơ nhân sự"), ("TS", "Chấm công"), ("PAY", "Tính lương"), ("KPI", "Đánh giá KPI") })
            modules.Add((await PostAsync(admin, $"/api/v1/products/{id}/modules", new { code = $"{code}-{U()}", name })).GetProperty("id").GetInt64());
        return new Catalog(id, modules.ToArray());
    }

    private static object Body(Catalog cat, string code, decimal price = 120_000_000m, long[]? modules = null, int? min = 1, int? max = 50,
        decimal? maint = 18m, string? rowVersion = null, string edition = "Standard", string currency = "VND") => new
    {
        code, productId = cat.ProductId, name = "HrOnline Standard", edition, description = "Gói tiêu chuẩn cho doanh nghiệp vừa",
        minUsers = min, maxUsers = max, listPrice = price, currency, maintenancePercent = maint,
        moduleIds = modules ?? cat.Modules[..3], changeNote = "Bảng giá 2026", rowVersion
    };

    private async Task DispatchAllAsync()
    {
        for (var i = 0; i < 20; i++)
        {
            await using var scope = ActorScope.Create(_f.Services, ActorScope.Automation);
            if (await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync() == 0) return;
        }
    }

    [Fact]
    public async Task Packages_are_versioned_validated_and_need_products_manage()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var cat = await CatalogAsync(admin);
        var code = $"HRO-STD-{U()}";

        // permissions: sales staff can read the catalogue but not manage it
        await PostAsync(staff, "/api/v1/product-packages", Body(cat, code), HttpStatusCode.Forbidden);

        // validation
        var bad = await admin.PostAsync("/api/v1/product-packages", System.Net.Http.Json.JsonContent.Create(new
        {
            code = "bad code!", productId = cat.ProductId, name = "", edition = "Standard", minUsers = 60, maxUsers = 50, listPrice = -1m, currency = "vnd",
            maintenancePercent = 120m, moduleIds = Array.Empty<long>()
        }, options: Json));
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var badText = await bad.Content.ReadAsStringAsync();
        foreach (var field in new[] { "code", "name", "maxUsers", "listPrice", "maintenancePercent", "moduleIds" }) badText.Should().Contain(field);
        var other = await CatalogAsync(admin);
        (await PostAsync(admin, "/api/v1/product-packages", Body(cat, $"X-{U()}", modules: new[] { other.Modules[0] }), HttpStatusCode.BadRequest))
            .ToString().Should().Contain("not active modules of this product");

        // create (version 1)
        var created = await PostAsync(admin, "/api/v1/product-packages", Body(cat, code.ToLowerInvariant()), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        created.GetProperty("code").GetString().Should().Be(code);
        created.GetProperty("currentVersionNo").GetInt32().Should().Be(1);
        created.GetProperty("modules").GetArrayLength().Should().Be(3);
        created.GetProperty("tierLabel").GetString().Should().Be("1–50 người dùng");
        await PostAsync(admin, "/api/v1/product-packages", Body(cat, code), HttpStatusCode.BadRequest); // duplicate code

        // renaming only: same version; changing price / modules: version 2, version 1 unchanged
        var renamed = await PutAsync(admin, $"/api/v1/product-packages/{id}", Body(cat, code, edition: "Standard+", rowVersion: created.GetProperty("rowVersion").GetString()));
        renamed.GetProperty("currentVersionNo").GetInt32().Should().Be(1);
        renamed.GetProperty("edition").GetString().Should().Be("Standard+");
        await PutAsync(admin, $"/api/v1/product-packages/{id}", Body(cat, code, rowVersion: created.GetProperty("rowVersion").GetString()), HttpStatusCode.Conflict);
        var v2 = await PutAsync(admin, $"/api/v1/product-packages/{id}", Body(cat, code, price: 135_000_000m, modules: cat.Modules,
            rowVersion: renamed.GetProperty("rowVersion").GetString()));
        v2.GetProperty("currentVersionNo").GetInt32().Should().Be(2);
        v2.GetProperty("listPrice").GetDecimal().Should().Be(135_000_000m);
        v2.GetProperty("versions").GetArrayLength().Should().Be(2);
        var v1 = await GetAsync(staff, $"/api/v1/product-packages/{id}/versions/1");
        v1.GetProperty("listPrice").GetDecimal().Should().Be(120_000_000m);
        v1.GetProperty("modules").GetArrayLength().Should().Be(3);
        await GetAsync(staff, $"/api/v1/product-packages/{id}/versions/9", HttpStatusCode.NotFound);
        await GetAsync(staff, "/api/v1/product-packages/999999999", HttpStatusCode.NotFound);

        // versions are immutable in the database
        await using (var c = await _f.OpenAsync())
        {
            var act = () => c.ExecuteAsync("UPDATE crm.ProductPackageVersions SET ListPrice=1 WHERE PackageId=@id", new { id });
            await act.Should().ThrowAsync<SqlException>();
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='PRODUCT_PACKAGE' AND EntityId=@id", new { id })).Should().Be(3);
        }

        // list + filters
        var list = await GetAsync(staff, $"/api/v1/product-packages?productId={cat.ProductId}");
        list.GetProperty("items").EnumerateArray().Should().ContainSingle(i => i.GetProperty("id").GetInt64() == id);

        // deactivate / activate; activating a package of an inactive product is refused
        var off = await PostAsync(admin, $"/api/v1/product-packages/{id}/active", new { isActive = false, rowVersion = v2.GetProperty("rowVersion").GetString() });
        off.GetProperty("isActive").GetBoolean().Should().BeFalse();
        (await GetAsync(staff, $"/api/v1/product-packages?productId={cat.ProductId}&isActive=true")).GetProperty("items").GetArrayLength().Should().Be(0);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE crm.Products SET IsActive=0 WHERE Id=@ProductId", new { cat.ProductId });
        var refused = await admin.PostAsync($"/api/v1/product-packages/{id}/active",
            System.Net.Http.Json.JsonContent.Create(new { isActive = true, rowVersion = off.GetProperty("rowVersion").GetString() }, options: Json));
        refused.IsSuccessStatusCode.Should().BeFalse();
        (await refused.Content.ReadAsStringAsync()).Should().Contain("package_product_inactive");

        // an unused package can be deleted
        (await staff.DeleteAsync($"/api/v1/product-packages/{id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync($"/api/v1/product-packages/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await GetAsync(staff, $"/api/v1/product-packages/{id}", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_package_line_is_priced_from_the_package_and_expands_into_modules_on_the_contract_and_installed_base()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var cat = await CatalogAsync(admin);
        var pkg = await PostAsync(admin, "/api/v1/product-packages", Body(cat, $"HRO-STD-{U()}", maint: null), HttpStatusCode.Created);
        var packageId = pkg.GetProperty("id").GetInt64();
        var customerId = await _kit.InsertCustomerAsync("Công ty CP Dệt May " + U(), ownerUserId: staffId);

        object Quote(params object[] items) => new
        {
            customerId, title = "Báo giá HrOnline Standard", validUntil = VietnamTime.Today(DateTime.UtcNow).AddDays(30), headerDiscountPercent = 0m, items
        };
        // invalid package lines
        var invalid = await staff.PostAsync("/api/v1/quotations", System.Net.Http.Json.JsonContent.Create(Quote(
            new { packageId, itemType = "TRAINING", quantity = 1m, vatPercent = 0m },
            new { packageId, itemType = "LICENSE", productId = (await _kit.ProductIdAsync("XFLOW-PLATFORM")), quantity = 1m, vatPercent = 0m },
            new { packageId = 999999999L, itemType = "LICENSE", quantity = 1m, vatPercent = 0m }), options: Json));
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var invalidText = await invalid.Content.ReadAsStringAsync();
        invalidText.Should().Contain("items[0].itemType").And.Contain("items[1].productId").And.Contain("items[2].packageId");

        // licence at the list price; maintenance at the product's default rate (the package has no own %)
        var q = await PostAsync(staff, "/api/v1/quotations", Quote(
            new { packageId, itemType = "LICENSE", quantity = 1m, discountPercent = 0m, vatPercent = 0m },
            new { packageId, itemType = "MAINTENANCE", quantity = 1m, discountPercent = 0m, vatPercent = 8m }), HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        var items = q.GetProperty("items").EnumerateArray().ToList();
        items[0].GetProperty("unitPrice").GetDecimal().Should().Be(120_000_000m);
        items[0].GetProperty("productId").GetInt64().Should().Be(cat.ProductId);
        items[0].GetProperty("packageId").GetInt64().Should().Be(packageId);
        items[0].GetProperty("packageVersionNo").GetInt32().Should().Be(1);
        items[0].GetProperty("unit").GetString().Should().Be("Gói");
        items[0].GetProperty("description").GetString().Should().Contain("HrOnline Standard").And.Contain("1–50 người dùng");
        items[1].GetProperty("unitPrice").GetDecimal().Should().Be(24_000_000m);
        q.GetProperty("totalAmount").GetDecimal().Should().Be(120_000_000m + 25_920_000m);

        // the package cannot be deleted any more
        var del = await admin.DeleteAsync($"/api/v1/product-packages/{packageId}");
        del.IsSuccessStatusCode.Should().BeFalse();
        (await del.Content.ReadAsStringAsync()).Should().Contain("package_in_use");

        // a new package version does not change the priced quotation
        await PutAsync(admin, $"/api/v1/product-packages/{packageId}", Body(cat, pkg.GetProperty("code").GetString()!, price: 150_000_000m, maint: null,
            rowVersion: pkg.GetProperty("rowVersion").GetString()));
        (await GetAsync(staff, $"/api/v1/quotations/{qid}")).GetProperty("items")[0].GetProperty("packageVersionNo").GetInt32().Should().Be(1);

        // contract: the package line keeps the price, modules are added as zero-priced child lines
        await PostAsync(staff, $"/api/v1/quotations/{qid}/submit");
        if ((await GetAsync(manager, $"/api/v1/quotations/{qid}")).GetProperty("status").GetString() == "PENDING_APPROVAL")
            await PostAsync(manager, $"/api/v1/quotations/{qid}/approve", new { note = "OK" });
        var contract = await PostAsync(staff, "/api/v1/contracts/from-quotation", new
        {
            quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), warrantyMonths = 12, maintenanceMonths = 12,
            installments = new[] { new { name = "Đợt 1", percent = 100m, dueDate = VietnamTime.Today(DateTime.UtcNow).AddDays(30), isDeploymentTrigger = true } }
        }, HttpStatusCode.Created);
        var cid = contract.GetProperty("id").GetInt64();
        contract.GetProperty("totalAmount").GetDecimal().Should().Be(q.GetProperty("totalAmount").GetDecimal());
        var lines = contract.GetProperty("items").EnumerateArray().ToList();
        lines.Should().HaveCount(5);
        var parent = lines.Single(l => l.GetProperty("itemType").GetString() == "LICENSE" && l.GetProperty("parentItemId").ValueKind == JsonValueKind.Null);
        var children = lines.Where(l => l.GetProperty("parentItemId").ValueKind == JsonValueKind.Number).ToList();
        children.Should().HaveCount(3).And.OnlyContain(l => l.GetProperty("parentItemId").GetInt64() == parent.GetProperty("id").GetInt64()
                                                           && l.GetProperty("lineTotal").GetDecimal() == 0m);
        children.Select(l => l.GetProperty("moduleId").GetInt64()).Should().BeEquivalentTo(cat.Modules[..3]);
        parent.GetProperty("lineTotal").GetDecimal().Should().Be(120_000_000m);

        await PostAsync(staff, $"/api/v1/contracts/{cid}/submit");
        await PostAsync(manager, $"/api/v1/contracts/{cid}/approve");
        await PostAsync(manager, $"/api/v1/contracts/{cid}/sign", new { signedAt = DateTime.UtcNow, signedByCustomer = "Nguyễn Văn An", signedByCompany = "Trần Thị Bích" });
        await DispatchAllAsync();
        await using var c = await _f.OpenAsync();
        var installed = (await c.QueryAsync<(long ProductId, long? ModuleId, string ItemType)>(
            "SELECT ProductId, ModuleId, ItemType FROM cs.CustomerProducts WHERE ContractId=@cid", new { cid })).ToList();
        installed.Where(r => r.ItemType == "LICENSE").Should().HaveCount(4);
        installed.Where(r => r.ModuleId != null).Select(r => r.ModuleId!.Value).Should().BeEquivalentTo(cat.Modules[..3]);
        installed.Should().OnlyContain(r => r.ProductId == cat.ProductId);
    }
}
