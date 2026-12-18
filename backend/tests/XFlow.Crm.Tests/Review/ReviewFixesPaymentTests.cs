using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Tests.Sales;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Review;

/// <summary>P1: the bank webhook counts payments awaiting confirmation, locks contract then schedules, and survives concurrency.</summary>
public class ReviewFixesPaymentTests : IClassFixture<SalesConfiguredApiFactory>
{
    private const string Path = "/api/integration/v1/payments/bank-webhook";
    private readonly SalesConfiguredApiFactory _f;
    private readonly SalesTestKit _kit;
    public ReviewFixesPaymentTests(SalesConfiguredApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private async Task<HttpResponseMessage> SendAsync(object body)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, Json));
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var req = new HttpRequestMessage(HttpMethod.Post, Path) { Content = new ByteArrayContent(bytes) };
        req.Content.Headers.ContentType = new("application/json");
        req.Headers.Add("X-Timestamp", timestamp);
        req.Headers.Add("X-Signature", RequestSigning.Sign(SalesConfiguredApiFactory.BankSecret, timestamp, "POST", Path, bytes));
        return await _f.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Transfer_that_would_overpay_together_with_pending_payments_is_left_for_review()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync("Công ty Chờ Xác Nhận", "kt@choxacnhan.vn", staffId);
        var (cid, code, total, _) = await _kit.SignedContractAsync(staff, manager, customerId, new[] { 100m }, new[] { true });

        // accountant recorded the customer's transfer by hand; it is waiting for confirmation
        var manual = await PostAsync(manager, "/api/v1/payments", new { contractId = cid, amount = total, paidAt = DateTime.UtcNow, method = "BANK_TRANSFER" },
            HttpStatusCode.Created);

        // the bank then reports the same money: it must not be auto-confirmed on top of the pending payment
        var r = await ReadAsync(await SendAsync(new { transactionId = $"PEND{cid}", amount = total, currency = "VND", transactionAt = DateTime.UtcNow,
            description = $"TT {code}" }));
        r.GetProperty("status").GetString().Should().Be("UNMATCHED");
        r.GetProperty("reason").GetString().Should().Contain("awaiting confirmation");

        // the pending manual payment can still be confirmed: no over-payment, schedule fully paid once
        (await PostAsync(accountant, $"/api/v1/payments/{manual.GetProperty("id").GetInt64()}/confirm")).GetProperty("status").GetString().Should().Be("CONFIRMED");
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<decimal>("SELECT SUM(PaidAmount) FROM sales.PaymentSchedules WHERE ContractId=@cid", new { cid })).Should().Be(total);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Payments WHERE ContractId=@cid AND Status='CONFIRMED'", new { cid })).Should().Be(1);
    }

    [Fact]
    public async Task Concurrent_transfers_and_manual_payments_on_one_contract_never_overpay_or_fail()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync("Công ty Chuyển Khoản Dồn Dập", "kt@dondap.vn", staffId);
        var (cid, code, total, _) = await _kit.SignedContractAsync(staff, manager, customerId, new[] { 50m, 50m }, new[] { true, false });
        var part = total / 4m;

        var webhooks = Enumerable.Range(0, 6).Select(i => SendAsync(new
        {
            transactionId = $"RACE{cid}-{i}", amount = part, currency = "VND", transactionAt = DateTime.UtcNow, description = $"TT {code} lan {i}"
        }));
        var manuals = Enumerable.Range(0, 3).Select(_ => accountant.PostAsJsonAsync("/api/v1/payments",
            new { contractId = cid, amount = part, paidAt = DateTime.UtcNow, method = "CASH" }, Json));
        var results = await Task.WhenAll(webhooks.Concat(manuals));

        results.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.UnprocessableEntity,
            "deadlocks are retried and over-payment is a 422 or an UNMATCHED transaction, never a 500");
        await using var c = await _f.OpenAsync();
        var committed = await c.ExecuteScalarAsync<decimal>(
            "SELECT COALESCE(SUM(Amount),0) FROM sales.Payments WHERE ContractId=@cid AND Status IN ('CONFIRMED','PENDING_CONFIRMATION')", new { cid });
        committed.Should().BeLessThanOrEqualTo(total);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.BankTransactions WHERE ExternalTransactionId LIKE @p", new { p = $"RACE{cid}-%" })).Should().Be(6);
        (await c.ExecuteScalarAsync<decimal>("SELECT SUM(PaidAmount) FROM sales.PaymentSchedules WHERE ContractId=@cid", new { cid }))
            .Should().Be(await c.ExecuteScalarAsync<decimal>("SELECT COALESCE(SUM(Amount),0) FROM sales.Payments WHERE ContractId=@cid AND Status='CONFIRMED'", new { cid }));
    }
}
