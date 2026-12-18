using XFlow.Crm.Core.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Sales;

/// <summary>Factory with the bank webhook secret and an auto-approve threshold configured.</summary>
public sealed class SalesConfiguredApiFactory : CrmApiFactory
{
    public const string BankSecret = "bank-webhook-test-secret-0123456789";
    public const decimal AutoApproveBelow = 50_000_000m;
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Payments:BankWebhookSecret"] = BankSecret,
        ["Sales:QuotationAutoApproveBelow"] = AutoApproveBelow.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Sales:CompanyName"] = "Công ty Cổ phần xFlow AI (test)",
    };
}

/// <summary>Helpers shared by sales integration tests (customers are inserted directly: crm.Customers is owned by the CRM module).</summary>
public sealed class SalesTestKit
{
    private readonly CrmApiFactory _f;
    public SalesTestKit(CrmApiFactory f) => _f = f;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<long> InsertCustomerAsync(string name = "Công ty TNHH Thép Việt Đức", string? email = "ketoan@thepvietduc.vn", long? ownerUserId = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(@"
INSERT INTO crm.Customers (Name, NormalizedName, Email, OwnerUserId, Address, TaxCode) OUTPUT INSERTED.Id
VALUES (@name, UPPER(@name), @email, @ownerUserId, N'Số 1 Đường Láng, Đống Đa, Hà Nội', @tax)",
            new { name, email, ownerUserId, tax = "01" + Random.Shared.NextInt64(10_000_000, 99_999_999) });
    }

    public async Task<long> InsertOpportunityAsync(long customerId, long? ownerUserId, string stage = "DEMO")
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(@"
INSERT INTO crm.Opportunities (Name, CustomerId, Stage, OwnerUserId, EstimatedValue) OUTPUT INSERTED.Id
VALUES (N'Triển khai xFlow AI', @customerId, @stage, @ownerUserId, 600000000)", new { customerId, stage, ownerUserId });
    }

    public async Task<long> ProductIdAsync(string code)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("SELECT Id FROM crm.Products WHERE Code=@code", new { code });
    }

    public async Task<int> EventCountAsync(string eventType, string entityType, long entityId)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType=@eventType AND EntityType=@entityType AND EntityId=@entityId",
            new { eventType, entityType, entityId });
    }

    public async Task<string?> LastEventPayloadAsync(string eventType, string entityType, long entityId)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<string?>("SELECT TOP 1 PayloadJson FROM wf.DomainEvents WHERE EventType=@eventType AND EntityType=@entityType AND EntityId=@entityId ORDER BY Id DESC",
            new { eventType, entityType, entityId });
    }

    public static async Task<JsonElement> ReadAsync(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, text);
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static async Task<JsonElement> PostAsync(HttpClient c, string url, object? body = null, HttpStatusCode expected = HttpStatusCode.OK) =>
        await ReadAsync(await c.PostAsJsonAsync(url, body ?? new { }, Json), expected);

    public static async Task<JsonElement> PutAsync(HttpClient c, string url, object body, HttpStatusCode expected = HttpStatusCode.OK) =>
        await ReadAsync(await c.PutAsJsonAsync(url, body, Json), expected);

    public static async Task<JsonElement> GetAsync(HttpClient c, string url, HttpStatusCode expected = HttpStatusCode.OK) =>
        await ReadAsync(await c.GetAsync(url), expected);

    public static object QuotationBody(long customerId, long? opportunityId, decimal licencePrice = 500_000_000m, decimal implPrice = 120_000_000m,
        long? licenceProductId = null, long? implProductId = null, string title = "Báo giá triển khai nền tảng xFlow AI cho Công ty Thép Việt Đức") => new
    {
        customerId, opportunityId, title, validUntil = VietnamTime.Today(DateTime.UtcNow).AddDays(30), headerDiscountPercent = 5m,
        paymentTerms = "Thanh toán 3 đợt: 30% khi ký, 40% khi bàn giao, 30% khi nghiệm thu.",
        items = new object[]
        {
            new { productId = licenceProductId, itemType = "LICENSE", description = "Bản quyền vĩnh viễn xFlow AI Platform", phase = "Giai đoạn 1", quantity = 1m, unit = "bộ", unitPrice = licencePrice, discountPercent = 0m, vatPercent = 0m },
            new { productId = implProductId, itemType = "IMPLEMENTATION", description = "Triển khai, cấu hình quy trình", phase = "Giai đoạn 1", quantity = 1m, unit = "gói", unitPrice = implPrice, discountPercent = 10m, vatPercent = 8m },
        }
    };

    /// <summary>Creates a SIGNED contract through the API. Returns (contractId, contractCode, total, scheduleIds).</summary>
    public async Task<(long ContractId, string Code, decimal Total, long[] ScheduleIds)> SignedContractAsync(HttpClient staff, HttpClient manager,
        long customerId, decimal[]? percents = null, bool[]? triggers = null)
    {
        var licence = await ProductIdAsync("XFLOW-PLATFORM");
        var q = await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, null, licenceProductId: licence), HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/quotations/{qid}/submit");
        var approved = await GetAsync(manager, $"/api/v1/quotations/{qid}");
        if (approved.GetProperty("status").GetString() == "PENDING_APPROVAL")
            await PostAsync(manager, $"/api/v1/quotations/{qid}/approve", new { note = "OK" });
        percents ??= new[] { 30m, 40m, 30m };
        triggers ??= new[] { true, true, false };
        var installments = percents.Select((p, i) => new { name = $"Đợt {i + 1}", percent = p, dueDate = VietnamTime.Today(DateTime.UtcNow).AddDays(30 * (i + 1)), isDeploymentTrigger = triggers[i] }).ToArray();
        var contract = await PostAsync(staff, "/api/v1/contracts/from-quotation",
            new { quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), warrantyMonths = 12, maintenanceMonths = 12, installments }, HttpStatusCode.Created);
        var cid = contract.GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/contracts/{cid}/submit");
        await PostAsync(manager, $"/api/v1/contracts/{cid}/approve");
        var signed = await PostAsync(manager, $"/api/v1/contracts/{cid}/sign",
            new { signedAt = DateTime.UtcNow, signedByCustomer = "Nguyễn Văn An - Giám đốc", signedByCompany = "Trần Thị Bích - Giám đốc" });
        signed.GetProperty("status").GetString().Should().Be("SIGNED");
        return (cid, signed.GetProperty("code").GetString()!, signed.GetProperty("totalAmount").GetDecimal(),
            signed.GetProperty("paymentSchedules").EnumerateArray().Select(s => s.GetProperty("id").GetInt64()).ToArray());
    }
}
