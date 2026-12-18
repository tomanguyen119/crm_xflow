using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

// =====================================================================================================================
//  Sales documents: quotation e-mail / tracked links, contract e-signature + appendices, payment proofs, bank statements
// =====================================================================================================================

[ApiController]
[Route("api/v1/quotations")]
public sealed class QuotationShareController : ControllerBase
{
    private readonly IQuotationShareService _svc;
    public QuotationShareController(IQuotationShareService svc) => _svc = svc;

    [HttpGet("email-templates"), HasPermission(Permissions.QuotationsSend)]
    public Task<IReadOnlyList<QuotationEmailTemplateDto>> Templates(CancellationToken ct) => _svc.ListTemplatesAsync(ct);

    [HttpPost("{id:long}/email"), HasPermission(Permissions.QuotationsSend)]
    public Task<SendQuotationEmailResponse> SendEmail(long id, [FromBody] SendQuotationEmailRequest body, CancellationToken ct) => _svc.SendEmailAsync(id, body, ct);

    [HttpPost("{id:long}/links"), HasPermission(Permissions.QuotationsSend)]
    public Task<QuotationLinkCreated> CreateLink(long id, [FromBody] CreateQuotationLinkRequest body, CancellationToken ct) => _svc.CreateLinkAsync(id, body, ct);

    [HttpPost("{id:long}/links/{linkId:long}/revoke"), HasPermission(Permissions.QuotationsSend)]
    public async Task<IActionResult> RevokeLink(long id, long linkId, CancellationToken ct) { await _svc.RevokeLinkAsync(id, linkId, ct); return NoContent(); }

    [HttpGet("{id:long}/tracking"), HasPermission(Permissions.QuotationsView)]
    public Task<QuotationTrackingDto> Tracking(long id, CancellationToken ct) => _svc.GetTrackingAsync(id, ct);
}

/// <summary>
/// Public quotation page opened from the e-mailed link (signed token with expiry, no login). Every open is recorded (time, hashed IP,
/// user agent); the page shows only customer-facing content (the same as the PDF).
/// </summary>
[ApiController]
[Route("api/public/quotations")]
[AllowAnonymous] // authenticated by the signed link token
public sealed class PublicQuotationController : ControllerBase
{
    private readonly IQuotationShareService _svc;
    public PublicQuotationController(IQuotationShareService svc) => _svc = svc;

    private string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();
    private string? Ua => Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null;

    [HttpGet("view")]
    public async Task<IActionResult> View([FromQuery] string? t, CancellationToken ct)
    {
        var (state, view) = await _svc.OpenPublicAsync(t, "VIEW", Ip, Ua, ct);
        if (state != PublicLinkState.Ok || view is null) return Error(state);
        return Html(200, Render(view, t!), view.Language);
    }

    [HttpGet("pdf")]
    public async Task<IActionResult> Pdf([FromQuery] string? t, CancellationToken ct)
    {
        var (state, pdf, name) = await _svc.PublicPdfAsync(t, Ip, Ua, ct);
        if (state != PublicLinkState.Ok || pdf is null) return Error(state);
        return File(pdf, "application/pdf", name ?? "quotation.pdf");
    }

    private ContentResult Error(PublicLinkState state)
    {
        var (status, title, text) = state switch
        {
            PublicLinkState.Expired => (410, "Liên kết đã hết hạn / Link expired",
                "Liên kết xem báo giá đã hết hạn. Vui lòng liên hệ nhân viên kinh doanh để nhận liên kết mới.<br>This quotation link has expired. Please contact your sales representative for a new link."),
            PublicLinkState.Revoked => (410, "Liên kết đã bị thu hồi / Link revoked",
                "Liên kết xem báo giá đã bị thu hồi.<br>This quotation link has been revoked."),
            _ => (400, "Liên kết không hợp lệ / Invalid link",
                "Liên kết xem báo giá không hợp lệ hoặc đã bị thay đổi.<br>The quotation link is invalid or has been altered."),
        };
        return Html(status, $"<h1 style=\"font-size:22px\">{title}</h1><p>{text}</p>", "vi");
    }

    private static ContentResult Html(int status, string body, string lang) => new()
    {
        StatusCode = status,
        ContentType = "text/html; charset=utf-8",
        Content = $"<!DOCTYPE html><html lang=\"{lang}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                  "<meta name=\"robots\" content=\"noindex,nofollow\"><title>xFlow AI</title></head>" +
                  "<body style=\"font-family:system-ui,sans-serif;max-width:900px;margin:40px auto;padding:0 16px;color:#1f2937\">" + body +
                  "<p style=\"color:#9ca3af;margin-top:32px\">xFlow AI</p></body></html>",
    };

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string Render(PublicQuotationView v, string token)
    {
        var en = v.Language == "en";
        var q = v.Quotation;
        string L(string vi, string eng) => en ? eng : vi;
        string M(decimal x) => E(QuotationPdfRenderer.FormatMoney(x, q.Currency, v.Language));
        string D(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        string Num(decimal x) => x.ToString(en ? "#,##0.##" : "#,##0.##", en ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.GetCultureInfo("vi-VN"));
        var sb = new StringBuilder();
        sb.Append($"<h1 style=\"font-size:24px;margin-bottom:4px\">{L("Báo giá", "Quotation")} {E(q.Code)}</h1>");
        sb.Append($"<p style=\"margin-top:0;color:#4b5563\">{E(q.Title)}</p>");
        if (!v.IsCurrent)
            sb.Append($"<p style=\"background:#fef3c7;padding:10px 12px;border-radius:6px\">{L("Báo giá này không còn hiệu lực hoặc đã được thay thế. Vui lòng liên hệ nhân viên kinh doanh.", "This quotation is no longer valid or has been superseded. Please contact your sales representative.")}</p>");
        sb.Append("<table style=\"border-collapse:collapse;margin:12px 0\">");
        void Row(string k, string val) => sb.Append($"<tr><td style=\"padding:2px 16px 2px 0;color:#6b7280\">{k}</td><td>{val}</td></tr>");
        Row(L("Khách hàng", "Customer"), E(v.Customer.CustomerName));
        Row(L("Ngày báo giá", "Issue date"), D(q.IssueDate));
        if (q.ValidUntil is { } vu) Row(L("Hiệu lực đến", "Valid until"), D(vu));
        sb.Append("</table>");
        sb.Append("<table style=\"width:100%;border-collapse:collapse;font-size:14px\"><thead><tr style=\"background:#f3f4f6;text-align:left\">");
        foreach (var h in new[] { "#", L("Hạng mục", "Item"), L("SL", "Qty"), L("ĐVT", "Unit"), L("Đơn giá", "Unit price"), L("CK %", "Disc. %"), L("VAT %", "VAT %"), L("Thành tiền", "Amount") })
            sb.Append($"<th style=\"padding:6px;border-bottom:1px solid #e5e7eb\">{h}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var i in q.Items ?? new List<SalesItemDto>())
            sb.Append($"<tr><td style=\"padding:6px;border-bottom:1px solid #f3f4f6\">{i.LineNumber}</td><td style=\"padding:6px;border-bottom:1px solid #f3f4f6\">{E(i.ProductName ?? i.Description)}" +
                      (i.ProductName is not null && i.Description != i.ProductName ? $"<div style=\"color:#6b7280;font-size:12px\">{E(i.Description)}</div>" : "") +
                      $"</td><td style=\"padding:6px\">{Num(i.Quantity)}</td><td style=\"padding:6px\">{E(i.Unit)}</td><td style=\"padding:6px;text-align:right\">{M(i.UnitPrice)}</td>" +
                      $"<td style=\"padding:6px;text-align:right\">{Num(i.DiscountPercent)}</td><td style=\"padding:6px;text-align:right\">{Num(i.VatPercent)}</td><td style=\"padding:6px;text-align:right\">{M(i.LineTotal)}</td></tr>");
        sb.Append("</tbody></table>");
        sb.Append("<table style=\"margin:12px 0 0 auto;font-size:14px\">");
        void Total(string k, string val, bool bold = false) => sb.Append($"<tr><td style=\"padding:2px 16px;color:#6b7280\">{k}</td><td style=\"text-align:right{(bold ? ";font-weight:700" : "")}\">{val}</td></tr>");
        Total(L("Tạm tính", "Subtotal"), M(q.SubTotal));
        Total(L("Chiết khấu", "Discount"), M(q.DiscountAmount));
        Total("VAT", M(q.VatAmount));
        Total(L("Tổng cộng", "Total"), M(q.TotalAmount), true);
        sb.Append("</table>");
        if (!string.IsNullOrWhiteSpace(q.PaymentTerms)) sb.Append($"<h3>{L("Điều khoản thanh toán", "Payment terms")}</h3><p style=\"white-space:pre-line\">{E(q.PaymentTerms)}</p>");
        if (!string.IsNullOrWhiteSpace(q.Notes)) sb.Append($"<h3>{L("Ghi chú", "Notes")}</h3><p style=\"white-space:pre-line\">{E(q.Notes)}</p>");
        sb.Append($"<p style=\"margin-top:24px\"><a href=\"pdf?t={Uri.EscapeDataString(token)}\" style=\"background:#2563eb;color:#fff;padding:8px 14px;border-radius:6px;text-decoration:none\">{L("Tải báo giá PDF", "Download PDF")}</a></p>");
        sb.Append($"<p style=\"color:#9ca3af;font-size:12px\">{L("Liên kết có hiệu lực đến", "This link is valid until")} {D(VietnamTime.ToLocal(v.ExpiresAt))}</p>");
        return sb.ToString();
    }
}

[ApiController]
[Route("api/v1")]
public sealed class ContractDocumentsController : ControllerBase
{
    private readonly IContractESignService _esign;
    private readonly IContractAppendixService _appendices;
    public ContractDocumentsController(IContractESignService esign, IContractAppendixService appendices) { _esign = esign; _appendices = appendices; }

    // ---- e-signature (eContract provider) ----
    [HttpGet("contracts/esign/status"), HasPermission(Permissions.ContractsView)]
    public ESignSetupDto ESignStatus() => _esign.GetSetup();

    [HttpGet("contracts/{id:long}/esign"), HasPermission(Permissions.ContractsView)]
    public Task<IReadOnlyList<ESignRequestDto>> ESignRequests(long id, CancellationToken ct) => _esign.ListAsync(id, ct);

    /// <summary>Sends a PDF already attached to the contract (fileId) to the configured provider. 422 esign_not_configured without one.</summary>
    [HttpPost("contracts/{id:long}/esign"), HasPermission(Permissions.ContractsSign)]
    public Task<ESignRequestDto> SendForSignature(long id, [FromBody] SendForSignatureRequest body, CancellationToken ct) => _esign.SendAsync(id, body, ct);

    [HttpPost("contracts/{id:long}/esign/{requestId:long}/refresh"), HasPermission(Permissions.ContractsSign)]
    public Task<ESignRequestDto> RefreshSignature(long id, long requestId, CancellationToken ct) => _esign.RefreshAsync(id, requestId, ct);

    // ---- appendices ----
    [HttpGet("contracts/{id:long}/appendices"), HasPermission(Permissions.ContractsView)]
    public Task<IReadOnlyList<ContractAppendixDto>> Appendices(long id, CancellationToken ct) => _appendices.ListAsync(id, ct);

    [HttpPost("contracts/{id:long}/appendices"), HasPermission(Permissions.ContractsUpdate)]
    public async Task<ActionResult<ContractAppendixDto>> CreateAppendix(long id, [FromBody] AppendixRequest body, CancellationToken ct)
    {
        var dto = await _appendices.CreateAsync(id, body, ct);
        return CreatedAtAction(nameof(GetAppendix), new { appendixId = dto.Id }, dto);
    }

    [HttpGet("contract-appendices/{appendixId:long}"), HasPermission(Permissions.ContractsView)]
    public Task<ContractAppendixDto> GetAppendix(long appendixId, CancellationToken ct) => _appendices.GetAsync(appendixId, ct);

    [HttpPut("contract-appendices/{appendixId:long}"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractAppendixDto> UpdateAppendix(long appendixId, [FromBody] AppendixRequest body, CancellationToken ct) => _appendices.UpdateAsync(appendixId, body, ct);

    [HttpPost("contract-appendices/{appendixId:long}/submit"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractAppendixDto> SubmitAppendix(long appendixId, CancellationToken ct) => _appendices.SubmitAsync(appendixId, ct);

    [HttpPost("contract-appendices/{appendixId:long}/approve"), HasPermission(Permissions.ContractsApprove)]
    public Task<ContractAppendixDto> ApproveAppendix(long appendixId, [FromBody] AppendixDecisionRequest? body, CancellationToken ct) =>
        _appendices.ApproveAsync(appendixId, body?.Note, ct);

    [HttpPost("contract-appendices/{appendixId:long}/reject"), HasPermission(Permissions.ContractsApprove)]
    public Task<ContractAppendixDto> RejectAppendix(long appendixId, [FromBody] AppendixDecisionRequest? body, CancellationToken ct) =>
        _appendices.RejectAsync(appendixId, body?.Note, ct);

    [HttpPost("contract-appendices/{appendixId:long}/cancel"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractAppendixDto> CancelAppendix(long appendixId, [FromBody] AppendixDecisionRequest? body, CancellationToken ct) =>
        _appendices.CancelAsync(appendixId, body?.Note, ct);
}

/// <summary>
/// Status notification from the eContract provider. Authenticated by HMAC with ESign:CallbackSecret
/// (X-Timestamp / X-Signature, same scheme as the bank webhook). Body: {"documentId": "..."}; the status is re-read from the provider.
/// </summary>
[ApiController]
[Route(ContractESignService.CallbackPath)]
[AllowAnonymous] // authenticated by HMAC signature below
public sealed class ESignCallbackController : ControllerBase
{
    private const int MaxBodyBytes = 64 * 1024;
    private readonly IContractESignService _svc;
    private readonly SalesOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<ESignCallbackController> _log;

    public ESignCallbackController(IContractESignService svc, SalesOptions options, IClock clock, ILogger<ESignCallbackController> log)
    { _svc = svc; _options = options; _clock = clock; _log = log; }

    public sealed record CallbackBody(string? DocumentId);

    [HttpPost]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ESignCallbackSecret))
            return Problem(503, "esign_callback_not_configured", "The e-signature callback is not configured (ESign:CallbackSecret).");
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms, ct);
        var body = ms.ToArray();
        if (!RequestSigning.Verify(_options.ESignCallbackSecret, Request.Headers[BankWebhookController.TimestampHeader].ToString(), Request.Method,
                Request.Path.Value ?? "", body, Request.Headers[BankWebhookController.SignatureHeader].ToString(), _clock.UtcNow))
        {
            _log.LogWarning("Rejected e-signature callback with invalid signature from {Ip}", HttpContext.Connection.RemoteIpAddress);
            return Problem(401, "invalid_signature", "Invalid signature.");
        }
        CallbackBody? payload;
        try { payload = JsonSerializer.Deserialize<CallbackBody>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { throw new ValidationException("The request body is not valid JSON."); }
        if (string.IsNullOrWhiteSpace(payload?.DocumentId)) throw ValidationException.For("documentId", "documentId is required.");

        HttpContext.Items[HttpCurrentUser.IntegrationAppItem] = "esign-callback";
        var result = await _svc.HandleCallbackAsync(payload.DocumentId, ct);
        return result is null ? NotFound() : Ok(new { result.Id, result.Status });
    }

    private ObjectResult Problem(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = HttpContext.TraceIdentifier;
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}

[ApiController]
[Route("api/v1/payment-proofs")]
public sealed class PaymentProofsController : ControllerBase
{
    private readonly IPaymentProofService _svc;
    public PaymentProofsController(IPaymentProofService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.PaymentsView)]
    public Task<PagedResult<PaymentProofDto>> List([FromQuery] long? contractId, [FromQuery] string? status, [FromQuery] long? paymentId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, CancellationToken ct = default) =>
        _svc.ListAsync(new PaymentProofQuery(contractId, status, paymentId), new PageRequest(page, pageSize, search), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.PaymentsView)]
    public Task<PaymentProofDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost("{id:long}/record"), HasPermission(Permissions.PaymentsRecord)]
    public Task<PaymentProofDto> Record(long id, [FromBody] RecordFromProofRequest body, CancellationToken ct) => _svc.RecordPaymentAsync(id, body, ct);

    [HttpPost("{id:long}/reject"), HasPermission(Permissions.PaymentsRecord)]
    public Task<PaymentProofDto> Reject(long id, [FromBody] AppendixDecisionRequest body, CancellationToken ct) => _svc.RejectAsync(id, body.Note, ct);
}

/// <summary>Portal: the customer's own transfer receipts (only their open installments; files virus-scanned).</summary>
[ApiController]
[Route("api/v1/portal/payment-proofs")]
public sealed class PortalPaymentProofsController : ControllerBase
{
    private readonly IPaymentProofService _svc;
    public PortalPaymentProofsController(IPaymentProofService svc) => _svc = svc;

    [HttpGet, HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IReadOnlyList<PaymentProofDto>> Mine(CancellationToken ct) => _svc.ListMineAsync(ct);

    /// <summary>multipart: paymentScheduleId, amount, paidAt?, referenceNo?, note?, files (1–5).</summary>
    [HttpPost, HasPermission(ProjectPermissions.PortalAccess)]
    [RequestSizeLimit(60 * 1024 * 1024)]
    public Task<PaymentProofDto> Submit([FromForm] long paymentScheduleId, [FromForm] decimal amount, [FromForm] DateTime? paidAt,
        [FromForm] string? referenceNo, [FromForm] string? note, [FromForm] List<IFormFile>? files, CancellationToken ct) =>
        _svc.SubmitFromPortalAsync(new PaymentProofRequest(paymentScheduleId, amount, paidAt, referenceNo, note),
            (files ?? new List<IFormFile>()).Select(f => new ProofUpload(f.FileName, f.ContentType, f.Length, f.OpenReadStream)).ToList(), ct);
}

[ApiController]
[Route("api/v1/payments")]
public sealed class BankStatementsController : ControllerBase
{
    private readonly IBankStatementService _svc;
    public BankStatementsController(IBankStatementService svc) => _svc = svc;

    [HttpPost("bank-statements/preview"), HasPermission(Permissions.PaymentsRecord)]
    [RequestSizeLimit(BankStatementService.MaxFileBytes + 64 * 1024)]
    public async Task<BankStatementPreview> Preview(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw ValidationException.For("file", "The bank statement file is required.");
        await using var s = file.OpenReadStream();
        return await _svc.PreviewAsync(s, file.FileName, ct);
    }

    /// <summary>multipart: file, mapping (JSON <see cref="BankStatementMapping"/>), accountNumber?</summary>
    [HttpPost("bank-statements/import"), HasPermission(Permissions.PaymentsRecord)]
    [RequestSizeLimit(BankStatementService.MaxFileBytes + 64 * 1024)]
    public async Task<BankStatementImportResult> Import(IFormFile? file, [FromForm] string? mapping, [FromForm] string? accountNumber, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw ValidationException.For("file", "The bank statement file is required.");
        BankStatementMapping? m;
        try { m = JsonSerializer.Deserialize<BankStatementMapping>(mapping ?? "", new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { throw ValidationException.For("mapping", "mapping must be a JSON object."); }
        if (m is null) throw ValidationException.For("mapping", "The column mapping is required.");
        await using var s = file.OpenReadStream();
        return await _svc.ImportAsync(s, file.FileName, m, accountNumber, ct);
    }

    [HttpGet("bank-statements"), HasPermission(Permissions.PaymentsRecord)]
    public Task<PagedResult<BankStatementImportDto>> Imports([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _svc.ListImportsAsync(new PageRequest(page, pageSize), ct);

    [HttpGet("bank-transactions/{id:long}/suggestions"), HasPermission(Permissions.PaymentsRecord)]
    public Task<IReadOnlyList<BankMatchSuggestionDto>> Suggestions(long id, CancellationToken ct) => _svc.SuggestAsync(id, ct);
}
