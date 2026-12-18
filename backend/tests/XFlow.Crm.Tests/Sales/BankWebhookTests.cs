using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Sales;

public class BankWebhookTests : IClassFixture<SalesConfiguredApiFactory>
{
    private const string Path = "/api/integration/v1/payments/bank-webhook";
    private readonly SalesConfiguredApiFactory _f;
    private readonly SalesTestKit _kit;
    public BankWebhookTests(SalesConfiguredApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private async Task<HttpResponseMessage> SendAsync(object body, string? secret = SalesConfiguredApiFactory.BankSecret, long? ts = null)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, Json));
        var timestamp = (ts ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        var req = new HttpRequestMessage(HttpMethod.Post, Path) { Content = new ByteArrayContent(bytes) };
        req.Content.Headers.ContentType = new("application/json");
        req.Headers.Add("X-Timestamp", timestamp);
        if (secret is not null) req.Headers.Add("X-Signature", RequestSigning.Sign(secret, timestamp, "POST", Path, bytes));
        return await _f.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Rejects_invalid_or_missing_signature_and_stale_timestamp()
    {
        var body = new { transactionId = "TX-BAD-1", amount = 1000m, transactionAt = DateTime.UtcNow, description = "HD000001" };
        (await SendAsync(body, secret: "wrong-secret")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(body, secret: null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(body, ts: DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.BankTransactions WHERE ExternalTransactionId='TX-BAD-1'")).Should().Be(0);
    }

    [Fact]
    public async Task Matched_transfer_creates_confirmed_payment_idempotently_and_triggers_deployment()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Ngân Hàng Khớp Lệnh", "finance@khoplenh.vn", ownerUserId: staffId);
        var (cid, code, total, scheduleIds) = await _kit.SignedContractAsync(staff, manager, customerId, new[] { 50m, 50m }, new[] { true, false });
        var first = total / 2m;

        var body = new { transactionId = $"FT{cid}0001", amount = first, currency = "VND", transactionAt = DateTime.UtcNow,
            description = $"CONG TY KHOP LENH TT {code.Insert(2, " ")} DOT 1", accountNumber = "0011004455667" };
        var r1 = await ReadAsync(await SendAsync(body));
        r1.GetProperty("status").GetString().Should().Be("MATCHED");
        r1.GetProperty("duplicate").GetBoolean().Should().BeFalse();
        var paymentId = r1.GetProperty("paymentId").GetInt64();

        var r2 = await ReadAsync(await SendAsync(body));
        r2.GetProperty("duplicate").GetBoolean().Should().BeTrue();
        r2.GetProperty("paymentId").GetInt64().Should().Be(paymentId);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Payments WHERE ContractId=@cid", new { cid })).Should().Be(1);
        var p = await c.QuerySingleAsync<(string Status, string Source, string ExternalTransactionId)>(
            "SELECT Status, Source, ExternalTransactionId FROM sales.Payments WHERE Id=@paymentId", new { paymentId });
        p.Should().Be(("CONFIRMED", "BANK_WEBHOOK", $"FT{cid}0001"));
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM sales.PaymentSchedules WHERE Id=@id", new { id = scheduleIds[0] })).Should().Be("PAID");
        (await _kit.EventCountAsync("payment.confirmed", "PAYMENT", paymentId)).Should().Be(1);
        (await _kit.LastEventPayloadAsync("payment.confirmed", "PAYMENT", paymentId)).Should().Contain("finance@khoplenh.vn");
        (await _kit.EventCountAsync("contract.deployment_ready", "CONTRACT", cid)).Should().Be(1);
        (await c.ExecuteScalarAsync<string>("SELECT ActorType FROM core.AuditLogs WHERE Action='BANK_TRANSACTION_RECEIVED' AND EntityId=@id",
            new { id = r1.GetProperty("bankTransactionId").GetInt64() })).Should().Be("INTEGRATION");

        // matched transfers are visible to users who can see the linked contract, not to other OWN-scope staff
        var btId = r1.GetProperty("bankTransactionId").GetInt64();
        (await GetAsync(staff, "/api/v1/payments/bank-transactions")).GetProperty("items").EnumerateArray()
            .Should().Contain(i => i.GetProperty("id").GetInt64() == btId);
        var (_, otherStaff) = await _f.LoginAsAsync("SALES_STAFF");
        (await GetAsync(otherStaff, "/api/v1/payments/bank-transactions")).GetProperty("items").EnumerateArray()
            .Should().NotContain(i => i.GetProperty("id").GetInt64() == btId);
    }

    [Fact]
    public async Task Unmatched_transfer_is_stored_for_manual_review_and_can_be_matched()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync("Công ty CP Chuyển Khoản Lạ", ownerUserId: staffId);
        var (cid, _, _, scheduleIds) = await _kit.SignedContractAsync(staff, manager, customerId);

        var r = await ReadAsync(await SendAsync(new { transactionId = $"UNK-{cid}", amount = 10_000_000m, transactionAt = DateTime.UtcNow, description = "chuyen tien thanh toan" }));
        r.GetProperty("status").GetString().Should().Be("UNMATCHED");
        r.TryGetProperty("paymentId", out var pidEl).Should().BeTrue();
        pidEl.ValueKind.Should().Be(JsonValueKind.Null);
        var btId = r.GetProperty("bankTransactionId").GetInt64();
        (await _kit.EventCountAsync("payment.bank_unmatched", "BANK_TRANSACTION", btId)).Should().Be(1);

        var list = await GetAsync(accountant, "/api/v1/payments/bank-transactions?status=UNMATCHED");
        list.GetProperty("items").EnumerateArray().Should().Contain(i => i.GetProperty("id").GetInt64() == btId);
        // unmatched transfers are finance data: hidden from users without the ALL data scope
        var staffList = await GetAsync(staff, "/api/v1/payments/bank-transactions?status=UNMATCHED");
        staffList.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("id").GetInt64() == btId);
        staffList.GetProperty("total").GetInt32().Should().Be(0);
        await using (var db = await _f.OpenAsync())
            await db.ExecuteAsync(@"INSERT INTO sec.Roles (Code, Name, IsSystem, DataScope) VALUES (@code, N'Ghi nhận thanh toán', 0, 'OWN');
INSERT INTO sec.RolePermissions (RoleId, PermissionId) SELECT r.Id, p.Id FROM sec.Roles r CROSS JOIN sec.Permissions p
WHERE r.Code=@code AND p.Code IN ('payments.view','payments.record')", new { code = "PAYMENT_RECORDER_" + cid });
        var (_, ownScopeRecorder) = await _f.LoginAsAsync("SALES_STAFF", "PAYMENT_RECORDER_" + cid);
        await PostAsync(ownScopeRecorder, $"/api/v1/payments/bank-transactions/{btId}/match", new { contractId = cid }, HttpStatusCode.NotFound);

        var payment = await PostAsync(manager, $"/api/v1/payments/bank-transactions/{btId}/match", new { contractId = cid, paymentScheduleId = scheduleIds[0] });
        payment.GetProperty("status").GetString().Should().Be("PENDING_CONFIRMATION");
        payment.GetProperty("source").GetString().Should().Be("BANK_WEBHOOK");
        await PostAsync(manager, $"/api/v1/payments/bank-transactions/{btId}/match", new { contractId = cid }, HttpStatusCode.UnprocessableEntity);
        (await PostAsync(accountant, $"/api/v1/payments/{payment.GetProperty("id").GetInt64()}/confirm")).GetProperty("status").GetString().Should().Be("CONFIRMED");

        // over-payment from the bank is never auto-applied
        var code = (await GetAsync(manager, $"/api/v1/contracts/{cid}")).GetProperty("code").GetString();
        var big = await ReadAsync(await SendAsync(new { transactionId = $"BIG-{cid}", amount = 99_000_000_000m, transactionAt = DateTime.UtcNow, description = $"TT {code}" }));
        big.GetProperty("status").GetString().Should().Be("UNMATCHED");
        big.GetProperty("reason").GetString().Should().Contain("exceeds");
    }

    [Fact]
    public async Task Auto_approve_below_threshold()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Đơn Hàng Nhỏ", ownerUserId: staffId);
        var q = await PostAsync(staff, "/api/v1/quotations", new
        {
            customerId, title = "Đào tạo bổ sung",
            items = new object[] { new { itemType = "TRAINING", description = "Đào tạo người dùng cuối", quantity = 2m, unit = "buổi", unitPrice = 5_000_000m, vatPercent = 8m } }
        }, HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        (await PostAsync(staff, $"/api/v1/quotations/{qid}/submit")).GetProperty("status").GetString().Should().Be("APPROVED");
        (await _kit.EventCountAsync("quotation.approved", "QUOTATION", qid)).Should().Be(1);
    }
}

public class BankWebhookNotConfiguredTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public BankWebhookNotConfiguredTests(CrmApiFactory f) => _f = f;

    [Fact]
    public async Task Webhook_is_disabled_without_secret()
    {
        var res = await _f.CreateClient().PostAsync("/api/integration/v1/payments/bank-webhook",
            new StringContent("{\"transactionId\":\"X\",\"amount\":1}", Encoding.UTF8, "application/json"));
        res.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await res.Content.ReadAsStringAsync()).Should().Contain("bank_webhook_not_configured");
    }
}
