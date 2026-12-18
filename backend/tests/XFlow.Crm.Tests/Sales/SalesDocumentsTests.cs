using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Tests.Automation;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Sales;

/// <summary>eContract provider double: records requests; the status of each envelope is set by the test.</summary>
public sealed class StubESignProvider : IESignProvider
{
    public bool Configured { get; set; } = true;
    public string? Code => Configured ? "TESTSIGN" : null;
    public bool IsConfigured => Configured;
    public ConcurrentQueue<ESignRequest> Requests { get; } = new();
    public ConcurrentDictionary<string, (string Status, DateTime? SignedAt)> Statuses { get; } = new();

    public Task<ESignEnvelope> SendForSignatureAsync(ESignRequest request, CancellationToken ct = default)
    {
        Requests.Enqueue(request);
        var id = "DOC-" + Guid.NewGuid().ToString("N")[..12];
        Statuses[id] = ("SENT", null);
        return Task.FromResult(new ESignEnvelope("TESTSIGN", id, "SENT", "https://sign.test.local/" + id));
    }

    public Task<ESignDocumentStatus> GetStatusAsync(string documentId, CancellationToken ct = default)
    {
        var (status, signedAt) = Statuses[documentId];
        return Task.FromResult(new ESignDocumentStatus("TESTSIGN", documentId, status, signedAt));
    }
}

public sealed class SalesDocsApiFactory : CrmApiFactory
{
    public const string ESignSecret = "esign-callback-test-secret-0123456789";
    public StubEmailProvider Email { get; } = new();
    public StubESignProvider ESign { get; } = new();

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Messaging:PublicBaseUrl"] = "https://crm.test.local",
        ["ESign:CallbackSecret"] = ESignSecret,
        ["Sales:CompanyName"] = "Công ty Cổ phần xFlow AI (test)",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IEmailProvider>(); s.AddSingleton<IEmailProvider>(Email);
            s.RemoveAll<IESignProvider>(); s.AddSingleton<IESignProvider>(ESign);
        });
    }
}

internal static class SalesDocsHelpers
{
    public static async Task<long> ContactAsync(CrmApiFactory f, long customerId, string name, string? email)
    {
        await using var c = await f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Contacts (CustomerId, FullName, Email) OUTPUT INSERTED.Id VALUES (@customerId, @name, @email)",
            new { customerId, name, email });
    }

    /// <summary>Quotation submitted and approved by the manager (status APPROVED).</summary>
    public static async Task<(long Id, string Code)> ApprovedQuotationAsync(SalesTestKit kit, HttpClient staff, HttpClient manager, long customerId)
    {
        var q = await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, null), HttpStatusCode.Created);
        var qid = q.GetProperty("id").GetInt64();
        await PostAsync(staff, $"/api/v1/quotations/{qid}/submit");
        var cur = await GetAsync(manager, $"/api/v1/quotations/{qid}");
        if (cur.GetProperty("status").GetString() == "PENDING_APPROVAL") await PostAsync(manager, $"/api/v1/quotations/{qid}/approve", new { note = "OK" });
        return (qid, q.GetProperty("code").GetString()!);
    }

    /// <summary>Contract created from an approved quotation and approved by the manager (PENDING_SIGNATURE) – or left in DRAFT.</summary>
    public static async Task<long> ContractAsync(SalesTestKit kit, HttpClient staff, HttpClient manager, long customerId, bool approve = true)
    {
        var (qid, _) = await ApprovedQuotationAsync(kit, staff, manager, customerId);
        var installments = new[] { new { name = "Đợt 1", percent = 100m, dueDate = VietnamTime.Today(DateTime.UtcNow).AddDays(30), isDeploymentTrigger = true } };
        var contract = await PostAsync(staff, "/api/v1/contracts/from-quotation",
            new { quotationId = qid, startDate = VietnamTime.Today(DateTime.UtcNow), warrantyMonths = 12, maintenanceMonths = 12, installments }, HttpStatusCode.Created);
        var cid = contract.GetProperty("id").GetInt64();
        if (!approve) return cid;
        await PostAsync(staff, $"/api/v1/contracts/{cid}/submit");
        var approved = await PostAsync(manager, $"/api/v1/contracts/{cid}/approve");
        approved.GetProperty("status").GetString().Should().Be("PENDING_SIGNATURE");
        return cid;
    }

    public static async Task<long> UploadAsync(HttpClient c, string entityType, long entityId, string fileName, byte[] content, string contentType)
    {
        var form = new MultipartFormDataContent { { new StringContent(entityType), "entityType" }, { new StringContent(entityId.ToString()), "entityId" } };
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return (await ReadAsync(await c.PostAsync("/api/v1/files", form), HttpStatusCode.Created)).GetProperty("id").GetInt64();
    }

    public static async Task<int> NotificationCountAsync(CrmApiFactory f, long userId, string type, long entityId)
    {
        await using var c = await f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND Type=@type AND EntityId=@entityId",
            new { userId, type, entityId });
    }

    public static async Task<string?> CodeOf(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        if (string.IsNullOrEmpty(text)) return null;
        try { return JsonDocument.Parse(text).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null; }
        catch (JsonException) { return null; }
    }
}

// =====================================================================================================================
public class QuotationShareTests : IClassFixture<SalesDocsApiFactory>
{
    private readonly SalesDocsApiFactory _f;
    private readonly SalesTestKit _kit;
    public QuotationShareTests(SalesDocsApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static string TokenFrom(string html)
    {
        var m = Regex.Match(html, @"/api/public/quotations/view\?t=([A-Za-z0-9_\-.%]+)");
        m.Success.Should().BeTrue("the email body contains the tracked link");
        return Uri.UnescapeDataString(m.Groups[1].Value);
    }

    [Fact]
    public async Task Email_with_pdf_and_tracked_link_records_views_and_notifies_owner_once()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, otherStaff) = await _f.LoginAsAsync("SALES_STAFF");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Báo Giá Điện Tử", ownerUserId: staffId);
        var otherCustomer = await _kit.InsertCustomerAsync("Công ty TNHH Khác", ownerUserId: staffId);
        var email = $"giamdoc-{Guid.NewGuid():N}@baogia.vn";
        var contact = await SalesDocsHelpers.ContactAsync(_f, customerId, "Nguyễn Văn Bình", email);
        var noEmail = await SalesDocsHelpers.ContactAsync(_f, customerId, "Trần Không Email", null);
        var foreign = await SalesDocsHelpers.ContactAsync(_f, otherCustomer, "Lê Người Ngoài", "nguoingoai@khac.vn");
        var (qid, code) = await SalesDocsHelpers.ApprovedQuotationAsync(_kit, staff, manager, customerId);

        var templates = await GetAsync(staff, "/api/v1/quotations/email-templates");
        templates.EnumerateArray().Select(t => t.GetProperty("code").GetString()).Should().Contain("QUOTATION_SEND");

        // validation: foreign contact, contact without email, unknown template, no contacts
        await PostAsync(staff, $"/api/v1/quotations/{qid}/email", new { contactIds = new[] { foreign }, templateCode = "QUOTATION_SEND", language = "vi" }, HttpStatusCode.BadRequest);
        await PostAsync(staff, $"/api/v1/quotations/{qid}/email", new { contactIds = new[] { noEmail }, templateCode = "QUOTATION_SEND", language = "vi" }, HttpStatusCode.BadRequest);
        await PostAsync(staff, $"/api/v1/quotations/{qid}/email", new { contactIds = new[] { contact }, templateCode = "WELCOME", language = "vi" }, HttpStatusCode.BadRequest);
        await PostAsync(staff, $"/api/v1/quotations/{qid}/email", new { contactIds = Array.Empty<long>(), templateCode = "QUOTATION_SEND" }, HttpStatusCode.BadRequest);
        // data scope: another sales staff cannot send or see the tracking
        await PostAsync(otherStaff, $"/api/v1/quotations/{qid}/email", new { contactIds = new[] { contact }, templateCode = "QUOTATION_SEND", language = "vi" }, HttpStatusCode.NotFound);
        await GetAsync(otherStaff, $"/api/v1/quotations/{qid}/tracking", HttpStatusCode.NotFound);

        var res = await PostAsync(staff, $"/api/v1/quotations/{qid}/email",
            new { contactIds = new[] { contact }, templateCode = "QUOTATION_SEND", language = "vi", attachPdf = true, message = "Kính gửi anh Bình báo giá đã thống nhất." });
        res.GetProperty("sentCount").GetInt32().Should().Be(1);
        res.GetProperty("quotationStatus").GetString().Should().Be("SENT");

        var sent = _f.Email.Sent.Single(e => e.To == email);
        sent.Subject.Should().Contain(code);
        sent.Attachments.Should().ContainSingle(a => a.ContentType == "application/pdf");
        Encoding.ASCII.GetString(sent.Attachments![0].Content, 0, 4).Should().Be("%PDF");
        sent.HtmlBody.Should().Contain("Kính gửi anh Bình");
        var token = TokenFrom(sent.HtmlBody);

        // public page (anonymous)
        var anon = _f.CreateClient();
        anon.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (TestBrowser)");
        var page = await anon.GetAsync($"/api/public/quotations/view?t={Uri.EscapeDataString(token)}");
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).Should().Contain(code).And.Contain("Bản quyền vĩnh viễn xFlow AI Platform");
        (await anon.GetAsync($"/api/public/quotations/view?t={Uri.EscapeDataString(token)}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var pdf = await anon.GetAsync($"/api/public/quotations/pdf?t={Uri.EscapeDataString(token)}");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");

        var tracking = await GetAsync(staff, $"/api/v1/quotations/{qid}/tracking");
        tracking.GetProperty("viewCount").GetInt32().Should().Be(2);
        tracking.GetProperty("pdfDownloadCount").GetInt32().Should().Be(1);
        tracking.GetProperty("lastViewedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        tracking.GetProperty("emails").GetArrayLength().Should().Be(1);
        var view = tracking.GetProperty("recentViews")[0];
        view.GetProperty("userAgent").GetString().Should().Contain("TestBrowser");

        // the IP is stored only as a hash
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.QuotationViews WHERE QuotationId=@qid AND LEN(IpHash)=64", new { qid })).Should().Be(3);

        // first view only: one notification to the owner and one quotation.viewed event
        (await SalesDocsHelpers.NotificationCountAsync(_f, staffId, "QUOTATION_VIEWED", qid)).Should().Be(1);
        (await _kit.EventCountAsync("quotation.viewed", "QUOTATION", qid)).Should().Be(1);

        // tampered token, then revoked link
        var tampered = token[..^2] + (token[^1] == 'A' ? "BB" : "AA");
        (await anon.GetAsync($"/api/public/quotations/view?t={Uri.EscapeDataString(tampered)}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await anon.GetAsync("/api/public/quotations/view")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var linkId = tracking.GetProperty("links")[0].GetProperty("id").GetInt64();
        (await otherStaff.PostAsync($"/api/v1/quotations/{qid}/links/{linkId}/revoke", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await staff.PostAsync($"/api/v1/quotations/{qid}/links/{linkId}/revoke", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await anon.GetAsync($"/api/public/quotations/view?t={Uri.EscapeDataString(token)}")).StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task Expired_links_and_unapproved_quotations_are_refused()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Hết Hạn", ownerUserId: staffId);
        var contact = await SalesDocsHelpers.ContactAsync(_f, customerId, "Phạm Thu", $"thu-{Guid.NewGuid():N}@hethan.vn");

        // a draft quotation cannot be shared
        var draft = await PostAsync(staff, "/api/v1/quotations", QuotationBody(customerId, null), HttpStatusCode.Created);
        var draftId = draft.GetProperty("id").GetInt64();
        var r = await staff.PostAsync($"/api/v1/quotations/{draftId}/links", JsonContent(new { validDays = 7 }));
        r.StatusCode.Should().Be((HttpStatusCode)422);
        (await SalesDocsHelpers.CodeOf(r)).Should().Be("quotation_not_shareable");

        var (qid, _) = await SalesDocsHelpers.ApprovedQuotationAsync(_kit, staff, manager, customerId);
        await PostAsync(staff, $"/api/v1/quotations/{qid}/links", new { validDays = 0 }, HttpStatusCode.BadRequest);
        await PostAsync(accountant, $"/api/v1/quotations/{qid}/links", new { validDays = 7 }, HttpStatusCode.Forbidden); // no quotations.send
        var link = await PostAsync(staff, $"/api/v1/quotations/{qid}/links", new { validDays = 7, language = "en", contactId = contact });
        var url = link.GetProperty("url").GetString()!;
        url.Should().StartWith("https://crm.test.local/api/public/quotations/view?t=");
        var path = url["https://crm.test.local".Length..];
        var anon = _f.CreateClient();
        var page = await anon.GetAsync(path);
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).Should().Contain("Quotation");

        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sales.QuotationShareLinks SET ExpiresAt=DATEADD(DAY,-1,SYSUTCDATETIME()) WHERE Id=@id", new { id = link.GetProperty("id").GetInt64() });
        // the token carries its own expiry, so the DB change alone does not expire it; a token signed with a past expiry is refused
        var key = _f.Services.GetRequiredService<XFlow.Crm.Infrastructure.Sales.QuotationLinkKey>().Key;
        await using (var c = await _f.OpenAsync())
        {
            var nonce = QuotationLinkToken.NewNonce();
            var expired = DateTime.UtcNow.AddMinutes(-5);
            var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.QuotationShareLinks (QuotationId, NonceHash, Language, ExpiresAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@qid, @hash, 'vi', @expired, @staffId)", new { qid, hash = QuotationLinkToken.HashNonce(nonce), expired, staffId });
            var token = QuotationLinkToken.Create(key, id, expired, nonce);
            (await anon.GetAsync($"/api/public/quotations/view?t={Uri.EscapeDataString(token)}")).StatusCode.Should().Be(HttpStatusCode.Gone);
        }
        (await anon.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Gone, "the stored expiry is checked as well");
    }

    private static StringContent JsonContent(object body) => new(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
}

// =====================================================================================================================
public class ContractESignTests : IClassFixture<SalesDocsApiFactory>
{
    private readonly SalesDocsApiFactory _f;
    private readonly SalesTestKit _kit;
    public ContractESignTests(SalesDocsApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");

    private static object Signers => new[]
    {
        new { fullName = "Nguyễn Văn An", email = "an@khachhang.vn", phone = (string?)"0901234567", role = "CUSTOMER" },
        new { fullName = "Trần Thị Bích", email = "bich@xflow.vn", phone = (string?)null, role = "COMPANY" },
    };

    private async Task<HttpResponseMessage> CallbackAsync(string documentId, string secret = SalesDocsApiFactory.ESignSecret)
    {
        const string path = "/api/integration/v1/esign/callback";
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { documentId }, Json));
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(bytes) };
        req.Content.Headers.ContentType = new("application/json");
        req.Headers.Add("X-Timestamp", ts);
        req.Headers.Add("X-Signature", RequestSigning.Sign(secret, ts, "POST", path, bytes));
        return await _f.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Without_a_provider_nothing_is_simulated()
    {
        _f.ESign.Configured = false;
        try
        {
            var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
            var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
            var status = await GetAsync(staff, "/api/v1/contracts/esign/status");
            status.GetProperty("configured").GetBoolean().Should().BeFalse();
            status.GetProperty("requiredSettings").GetArrayLength().Should().BeGreaterThan(0);
            var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Chưa Cấu Hình", ownerUserId: staffId);
            var cid = await SalesDocsHelpers.ContractAsync(_kit, staff, manager, customerId);
            var fileId = await SalesDocsHelpers.UploadAsync(manager, "CONTRACT", cid, "hop-dong.pdf", Pdf, "application/pdf");
            var r = await manager.PostAsync($"/api/v1/contracts/{cid}/esign", new StringContent(JsonSerializer.Serialize(new { fileId, signers = Signers }, Json), Encoding.UTF8, "application/json"));
            r.StatusCode.Should().Be((HttpStatusCode)422);
            (await SalesDocsHelpers.CodeOf(r)).Should().Be("esign_not_configured");
            (await GetAsync(manager, $"/api/v1/contracts/{cid}")).GetProperty("status").GetString().Should().Be("PENDING_SIGNATURE");
        }
        finally { _f.ESign.Configured = true; }
    }

    [Fact]
    public async Task Send_then_signed_callback_signs_the_contract()
    {
        _f.ESign.Configured = true;
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Ký Số", ownerUserId: staffId);
        var cid = await SalesDocsHelpers.ContractAsync(_kit, staff, manager, customerId);
        var fileId = await SalesDocsHelpers.UploadAsync(manager, "CONTRACT", cid, "hop-dong.pdf", Pdf, "application/pdf");
        var csv = await SalesDocsHelpers.UploadAsync(manager, "CONTRACT", cid, "phu-luc.csv", "a,b\n"u8.ToArray(), "text/csv");

        (await GetAsync(staff, "/api/v1/contracts/esign/status")).GetProperty("configured").GetBoolean().Should().BeTrue();
        await PostAsync(staff, $"/api/v1/contracts/{cid}/esign", new { fileId, signers = Signers }, HttpStatusCode.Forbidden); // no contracts.sign
        await PostAsync(manager, $"/api/v1/contracts/{cid}/esign", new { fileId = csv, signers = Signers }, HttpStatusCode.BadRequest); // not a PDF
        await PostAsync(manager, $"/api/v1/contracts/{cid}/esign",
            new { fileId, signers = new[] { new { fullName = "A", email = "a@b.vn", role = "CUSTOMER" } } }, HttpStatusCode.BadRequest); // no COMPANY signer

        var req = await PostAsync(manager, $"/api/v1/contracts/{cid}/esign", new { fileId, signers = Signers });
        req.GetProperty("status").GetString().Should().Be("SENT");
        req.GetProperty("signers").GetArrayLength().Should().Be(2);
        var documentId = req.GetProperty("documentId").GetString()!;
        var sentDoc = _f.ESign.Requests.Single(x => x.ContractId == cid);
        sentDoc.Document.Should().Equal(Pdf);
        sentDoc.CallbackUrl.Should().Be("https://crm.test.local/api/integration/v1/esign/callback");

        var again = await manager.PostAsync($"/api/v1/contracts/{cid}/esign", new StringContent(JsonSerializer.Serialize(new { fileId, signers = Signers }, Json), Encoding.UTF8, "application/json"));
        again.StatusCode.Should().Be((HttpStatusCode)422);
        (await SalesDocsHelpers.CodeOf(again)).Should().Be("esign_request_open");

        // callback before signing: status unchanged; wrong signature refused
        (await CallbackAsync(documentId, "wrong-secret")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CallbackAsync(documentId)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetAsync(staff, $"/api/v1/contracts/{cid}")).GetProperty("status").GetString().Should().Be("PENDING_SIGNATURE");

        var signedAt = DateTime.UtcNow.AddMinutes(-3);
        _f.ESign.Statuses[documentId] = ("SIGNED", signedAt);
        (await CallbackAsync(documentId)).StatusCode.Should().Be(HttpStatusCode.OK);
        var contract = await GetAsync(staff, $"/api/v1/contracts/{cid}");
        contract.GetProperty("status").GetString().Should().Be("SIGNED");
        contract.GetProperty("signedByCustomer").GetString().Should().Contain("Nguyễn Văn An");
        var list = await GetAsync(staff, $"/api/v1/contracts/{cid}/esign");
        list[0].GetProperty("status").GetString().Should().Be("SIGNED");
        (await CallbackAsync("DOC-UNKNOWN")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Declined_envelope_publishes_failure_event_on_refresh()
    {
        _f.ESign.Configured = true;
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, otherStaff) = await _f.LoginAsAsync("SALES_STAFF");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Từ Chối Ký", ownerUserId: staffId);
        var cid = await SalesDocsHelpers.ContractAsync(_kit, staff, manager, customerId);
        var fileId = await SalesDocsHelpers.UploadAsync(manager, "CONTRACT", cid, "hop-dong.pdf", Pdf, "application/pdf");
        var req = await PostAsync(manager, $"/api/v1/contracts/{cid}/esign", new { fileId, signers = Signers });
        var requestId = req.GetProperty("id").GetInt64();
        await GetAsync(otherStaff, $"/api/v1/contracts/{cid}/esign", HttpStatusCode.NotFound);

        _f.ESign.Statuses[req.GetProperty("documentId").GetString()!] = ("DECLINED", null);
        var refreshed = await PostAsync(manager, $"/api/v1/contracts/{cid}/esign/{requestId}/refresh");
        refreshed.GetProperty("status").GetString().Should().Be("DECLINED");
        (await _kit.EventCountAsync("contract.esign_failed", "CONTRACT", cid)).Should().Be(1);
        await PostAsync(manager, $"/api/v1/contracts/{cid}/esign/{requestId}/refresh"); // idempotent
        (await _kit.EventCountAsync("contract.esign_failed", "CONTRACT", cid)).Should().Be(1);
        (await GetAsync(staff, $"/api/v1/contracts/{cid}")).GetProperty("status").GetString().Should().Be("PENDING_SIGNATURE");
        // a new request can be sent once the previous one is final
        (await PostAsync(manager, $"/api/v1/contracts/{cid}/esign", new { fileId, signers = Signers })).GetProperty("status").GetString().Should().Be("SENT");
    }
}

// =====================================================================================================================
public class ContractAppendixTests : IClassFixture<SalesDocsApiFactory>
{
    private readonly SalesDocsApiFactory _f;
    private readonly SalesTestKit _kit;
    public ContractAppendixTests(SalesDocsApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static object Body(string number, string? rowVersion = null) => new
    {
        appendixNumber = number, title = "Bổ sung phân hệ Kho", effectiveDate = VietnamTime.Today(DateTime.UtcNow).AddDays(7),
        reason = "Khách hàng yêu cầu bổ sung phạm vi", rowVersion,
        items = new[]
        {
            new { itemDescription = "Phân hệ quản lý kho", oldValue = "Không có", newValue = "Triển khai đầy đủ", amountDelta = 80_000_000m },
            new { itemDescription = "Đào tạo", oldValue = "2 buổi", newValue = "4 buổi", amountDelta = 10_000_000m },
        }
    };

    [Fact]
    public async Task Appendix_lifecycle_with_separation_of_duties()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (managerId, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, otherStaff) = await _f.LoginAsAsync("SALES_STAFF");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Phụ Lục", ownerUserId: staffId);
        var (cid, _, _, _) = await _kit.SignedContractAsync(staff, manager, customerId);

        await PostAsync(staff, $"/api/v1/contracts/{cid}/appendices", new { title = "x", items = Array.Empty<object>() }, HttpStatusCode.BadRequest);
        await PostAsync(otherStaff, $"/api/v1/contracts/{cid}/appendices", Body("PL-01"), HttpStatusCode.NotFound);
        var a = await PostAsync(staff, $"/api/v1/contracts/{cid}/appendices", Body("PL-01"), HttpStatusCode.Created);
        var id = a.GetProperty("id").GetInt64();
        a.GetProperty("status").GetString().Should().Be("DRAFT");
        a.GetProperty("valueDelta").GetDecimal().Should().Be(90_000_000m);
        a.GetProperty("items").GetArrayLength().Should().Be(2);
        await PostAsync(staff, $"/api/v1/contracts/{cid}/appendices", Body("PL-01"), HttpStatusCode.Conflict);

        var updated = await PutAsync(staff, $"/api/v1/contract-appendices/{id}", Body("PL-01", a.GetProperty("rowVersion").GetString()));
        await PostAsync(staff, $"/api/v1/contract-appendices/{id}/submit");
        await PutAsync(staff, $"/api/v1/contract-appendices/{id}", Body("PL-01", updated.GetProperty("rowVersion").GetString()), (HttpStatusCode)422); // not editable
        await PostAsync(staff, $"/api/v1/contract-appendices/{id}/approve", new { note = "OK" }, HttpStatusCode.Forbidden); // no contracts.approve
        await PostAsync(manager, $"/api/v1/contract-appendices/{id}/reject", new { note = "" }, HttpStatusCode.BadRequest);
        var approved = await PostAsync(manager, $"/api/v1/contract-appendices/{id}/approve", new { note = "Đồng ý" });
        approved.GetProperty("status").GetString().Should().Be("APPROVED");
        (await _kit.EventCountAsync("contract.appendix_approved", "CONTRACT", cid)).Should().Be(1);
        (await SalesDocsHelpers.NotificationCountAsync(_f, staffId, "CONTRACT_APPENDIX_APPROVED", cid)).Should().Be(1);
        await PostAsync(staff, $"/api/v1/contract-appendices/{id}/cancel", new { note = "Hủy" }, (HttpStatusCode)422);

        // the manager cannot approve an appendix they submitted themselves
        var own = await PostAsync(manager, $"/api/v1/contracts/{cid}/appendices", Body("PL-02"), HttpStatusCode.Created);
        var ownId = own.GetProperty("id").GetInt64();
        await PostAsync(manager, $"/api/v1/contract-appendices/{ownId}/submit");
        var sod = await manager.PostAsync($"/api/v1/contract-appendices/{ownId}/approve", new StringContent("{}", Encoding.UTF8, "application/json"));
        sod.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SalesDocsHelpers.CodeOf(sod)).Should().Be("separation_of_duties");
        await PostAsync(manager, $"/api/v1/contract-appendices/{ownId}/cancel", new { note = "Lập nhầm" });

        var list = await GetAsync(staff, $"/api/v1/contracts/{cid}/appendices");
        list.EnumerateArray().Select(x => x.GetProperty("status").GetString()).Should().BeEquivalentTo(new[] { "APPROVED", "CANCELLED" });
        await GetAsync(otherStaff, $"/api/v1/contracts/{cid}/appendices", HttpStatusCode.NotFound);
        await GetAsync(otherStaff, $"/api/v1/contract-appendices/{id}", HttpStatusCode.NotFound);
        _ = managerId;
    }

    [Fact]
    public async Task Appendix_requires_an_active_contract()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Hợp Đồng Nháp", ownerUserId: staffId);
        var cid = await SalesDocsHelpers.ContractAsync(_kit, staff, manager, customerId, approve: false);
        var r = await staff.PostAsync($"/api/v1/contracts/{cid}/appendices", new StringContent(JsonSerializer.Serialize(Body("PL-01"), Json), Encoding.UTF8, "application/json"));
        r.StatusCode.Should().Be((HttpStatusCode)422);
        (await SalesDocsHelpers.CodeOf(r)).Should().Be("contract_not_active");
    }
}

// =====================================================================================================================
public class PaymentProofTests : IClassFixture<SalesDocsApiFactory>
{
    private readonly SalesDocsApiFactory _f;
    private readonly SalesTestKit _kit;
    public PaymentProofTests(SalesDocsApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private async Task<(long Id, HttpClient Client)> PortalUserAsync(long customerId)
    {
        var id = await _f.CreateUserAsync($"portal-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { "CUSTOMER_USER" }, userType: "CUSTOMER", customerId: customerId);
        return (id, await _f.ClientForAsync(id));
    }

    private static MultipartFormDataContent Form(long scheduleId, decimal amount, int files = 1)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(scheduleId.ToString()), "paymentScheduleId" },
            { new StringContent(amount.ToString(System.Globalization.CultureInfo.InvariantCulture)), "amount" },
            { new StringContent(DateTime.UtcNow.AddHours(-2).ToString("O")), "paidAt" },
            { new StringContent("FT26350001"), "referenceNo" },
            { new StringContent("Chuyển khoản đợt 1"), "note" },
        };
        for (var i = 0; i < files; i++)
        {
            var f = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4 uy nhiem chi\n%%EOF"));
            f.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(f, "files", $"uy-nhiem-chi-{i + 1}.pdf");
        }
        return form;
    }

    [Fact]
    public async Task Portal_proof_is_recorded_as_pending_payment_and_confirmed_by_another_person()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var (_, accountant2) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Chứng Từ", ownerUserId: staffId);
        var otherCustomer = await _kit.InsertCustomerAsync("Công ty TNHH Người Lạ");
        var (cid, _, total, scheduleIds) = await _kit.SignedContractAsync(staff, manager, customerId);
        var first = Math.Round(total * 0.3m, 2);
        var (_, portal) = await PortalUserAsync(customerId);
        var (_, stranger) = await PortalUserAsync(otherCustomer);

        (await stranger.PostAsync("/api/v1/portal/payment-proofs", Form(scheduleIds[0], first))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await portal.PostAsync("/api/v1/portal/payment-proofs", Form(scheduleIds[0], first, files: 0))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await portal.PostAsync("/api/v1/portal/payment-proofs", Form(scheduleIds[0], total * 2))).StatusCode.Should().Be((HttpStatusCode)422);
        (await staff.PostAsync("/api/v1/portal/payment-proofs", Form(scheduleIds[0], first))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var proof = await ReadAsync(await portal.PostAsync("/api/v1/portal/payment-proofs", Form(scheduleIds[0], first, files: 2)));
        var proofId = proof.GetProperty("id").GetInt64();
        proof.GetProperty("status").GetString().Should().Be("SUBMITTED");
        proof.GetProperty("fileCount").GetInt32().Should().Be(2);
        (await _kit.EventCountAsync("contract.payment_proof_submitted", "CONTRACT", cid)).Should().Be(1);
        (await SalesDocsHelpers.NotificationCountAsync(_f, staffId, "PAYMENT_PROOF_SUBMITTED", cid)).Should().Be(1);

        (await GetAsync(portal, "/api/v1/portal/payment-proofs")).GetArrayLength().Should().Be(1);
        (await GetAsync(stranger, "/api/v1/portal/payment-proofs")).GetArrayLength().Should().Be(0);
        (await GetAsync(portal, $"/api/v1/files?entityType=PAYMENT_PROOF&entityId={proofId}")).GetArrayLength().Should().Be(2);
        (await stranger.GetAsync($"/api/v1/files?entityType=PAYMENT_PROOF&entityId={proofId}")).StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);

        var staffList = await GetAsync(staff, $"/api/v1/payment-proofs?contractId={cid}");
        staffList.GetProperty("items").GetArrayLength().Should().Be(1);
        await PostAsync(staff, $"/api/v1/payment-proofs/{proofId}/record", new { }, HttpStatusCode.Forbidden); // no payments.record

        var recorded = await PostAsync(accountant, $"/api/v1/payment-proofs/{proofId}/record", new { method = "BANK_TRANSFER" });
        recorded.GetProperty("status").GetString().Should().Be("RECORDED");
        var paymentId = recorded.GetProperty("paymentId").GetInt64();
        var payment = await GetAsync(accountant, $"/api/v1/payments/{paymentId}");
        payment.GetProperty("status").GetString().Should().Be("PENDING_CONFIRMATION");
        payment.GetProperty("amount").GetDecimal().Should().Be(first);
        await PostAsync(accountant, $"/api/v1/payment-proofs/{proofId}/record", new { }, (HttpStatusCode)422); // already recorded
        await PostAsync(accountant, $"/api/v1/payments/{paymentId}/confirm", new { }, HttpStatusCode.Forbidden); // separation of duties
        (await PostAsync(accountant2, $"/api/v1/payments/{paymentId}/confirm", new { })).GetProperty("status").GetString().Should().Be("CONFIRMED");

        // a second proof can be rejected (reason required)
        var second = await ReadAsync(await portal.PostAsync("/api/v1/portal/payment-proofs", Form(scheduleIds[1], 1_000_000m)));
        var secondId = second.GetProperty("id").GetInt64();
        await PostAsync(accountant, $"/api/v1/payment-proofs/{secondId}/reject", new { note = "" }, HttpStatusCode.BadRequest);
        (await PostAsync(accountant, $"/api/v1/payment-proofs/{secondId}/reject", new { note = "Không thấy giao dịch trên sao kê" })).GetProperty("status").GetString().Should().Be("REJECTED");
    }
}

// =====================================================================================================================
public class BankStatementImportTests : IClassFixture<SalesDocsApiFactory>
{
    private readonly SalesDocsApiFactory _f;
    private readonly SalesTestKit _kit;
    public BankStatementImportTests(SalesDocsApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static MultipartFormDataContent Form(string csv, object? mapping = null, string fileName = "sao-ke.csv")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", fileName);
        if (mapping is not null) form.Add(new StringContent(JsonSerializer.Serialize(mapping, Json)), "mapping");
        return form;
    }

    [Fact]
    public async Task Import_suggest_and_match_creates_pending_bank_import_payment()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync("Công ty TNHH Sao Kê Ngân Hàng", ownerUserId: staffId);
        var (cid, code, total, scheduleIds) = await _kit.SignedContractAsync(staff, manager, customerId);
        var first = Math.Round(total * 0.3m, 2);
        var amountText = first.ToString("#,##0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));
        var today = VietnamTime.Today(DateTime.UtcNow).ToString("dd/MM/yyyy");
        var csv = "Ngày giao dịch,Số tiền ghi có,Số tiền ghi nợ,Nội dung,Số tham chiếu\n" +
                  $"{today},\"{amountText}\",,CONG TY SAO KE TT {code} DOT 1,FT{cid}9001\n" +
                  $"{today},,\"2.000.000\",Phi dich vu,FT{cid}9002\n" +
                  $"32/13/2026,\"1.000.000\",,Sai ngay,FT{cid}9003\n";

        await ReadAsync(await staff.PostAsync("/api/v1/payments/bank-statements/preview", Form(csv)), HttpStatusCode.Forbidden);
        var preview = await ReadAsync(await accountant.PostAsync("/api/v1/payments/bank-statements/preview", Form(csv)));
        preview.GetProperty("totalRows").GetInt32().Should().Be(3);
        var suggested = preview.GetProperty("suggestedMapping");
        suggested.GetProperty("transactionAt").GetInt32().Should().Be(0);
        suggested.GetProperty("credit").GetInt32().Should().Be(1);
        suggested.GetProperty("debit").GetInt32().Should().Be(2);
        suggested.GetProperty("description").GetInt32().Should().Be(3);
        suggested.GetProperty("referenceNo").GetInt32().Should().Be(4);

        await ReadAsync(await accountant.PostAsync("/api/v1/payments/bank-statements/import", Form(csv, new { transactionAt = 0, amount = 9 })), HttpStatusCode.BadRequest);
        await ReadAsync(await accountant.PostAsync("/api/v1/payments/bank-statements/import", Form(csv, new { transactionAt = 0, credit = 1 }, "sao-ke.pdf")), HttpStatusCode.BadRequest);

        var mapping = new { transactionAt = 0, credit = 1, debit = 2, description = 3, referenceNo = 4, dateFormat = "dd/MM/yyyy" };
        var result = await ReadAsync(await accountant.PostAsync("/api/v1/payments/bank-statements/import", Form(csv, mapping)));
        result.GetProperty("imported").GetInt32().Should().Be(1);
        result.GetProperty("skippedDebits").GetInt32().Should().Be(1);
        result.GetProperty("errors").GetArrayLength().Should().Be(1);
        result.GetProperty("errors")[0].GetProperty("row").GetInt32().Should().Be(4);
        var again = await ReadAsync(await accountant.PostAsync("/api/v1/payments/bank-statements/import", Form(csv, mapping)));
        again.GetProperty("imported").GetInt32().Should().Be(0);
        again.GetProperty("duplicates").GetInt32().Should().Be(1);
        (await GetAsync(accountant, "/api/v1/payments/bank-statements")).GetProperty("total").GetInt32().Should().Be(2);

        var txs = await GetAsync(accountant, "/api/v1/payments/bank-transactions?source=IMPORT&status=UNMATCHED");
        txs.GetProperty("items").GetArrayLength().Should().Be(1);
        var tx = txs.GetProperty("items")[0];
        tx.GetProperty("amount").GetDecimal().Should().Be(first);
        tx.GetProperty("source").GetString().Should().Be("IMPORT");
        var txId = tx.GetProperty("id").GetInt64();
        // OWN-scope staff do not see unmatched transfers
        (await GetAsync(staff, "/api/v1/payments/bank-transactions?source=IMPORT")).GetProperty("items").GetArrayLength().Should().Be(0);
        await GetAsync(staff, $"/api/v1/payments/bank-transactions/{txId}/suggestions", HttpStatusCode.Forbidden);

        var suggestions = await GetAsync(accountant, $"/api/v1/payments/bank-transactions/{txId}/suggestions");
        var best = suggestions[0];
        best.GetProperty("paymentScheduleId").GetInt64().Should().Be(scheduleIds[0]);
        best.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).Should().Contain(new[] { "CONTRACT_CODE_IN_TEXT", "AMOUNT_EQUALS_REMAINING" });

        var payment = await PostAsync(accountant, $"/api/v1/payments/bank-transactions/{txId}/match", new { contractId = cid, paymentScheduleId = scheduleIds[0], note = "Khớp từ sao kê" });
        payment.GetProperty("status").GetString().Should().Be("PENDING_CONFIRMATION");
        payment.GetProperty("source").GetString().Should().Be("BANK_IMPORT");
        (await GetAsync(accountant, $"/api/v1/payments/bank-transactions/{txId}/suggestions")).GetArrayLength().Should().Be(0);
    }
}
