using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

/// <summary>
/// Bank transfer notifications from the bank connector. Authenticated by HMAC (no JWT):
///   X-Timestamp: unix seconds, X-Signature: hex(HMAC-SHA256(Payments:BankWebhookSecret, "{ts}\nPOST\n{path}\n{sha256(body)}")).
/// Idempotent on transactionId. Matched transfers create CONFIRMED payments; others are stored for manual review.
/// </summary>
[ApiController]
[Route("api/integration/v1/payments/bank-webhook")]
[AllowAnonymous] // authenticated by HMAC signature below
public sealed class BankWebhookController : ControllerBase
{
    public const string TimestampHeader = "X-Timestamp", SignatureHeader = "X-Signature";
    private const int MaxBodyBytes = 64 * 1024;
    private readonly IPaymentService _svc;
    private readonly SalesOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<BankWebhookController> _log;

    public BankWebhookController(IPaymentService svc, SalesOptions options, IClock clock, ILogger<BankWebhookController> log)
    { _svc = svc; _options = options; _clock = clock; _log = log; }

    [HttpPost]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.BankWebhookSecret))
            return ProblemResult(503, "bank_webhook_not_configured", "The bank webhook is not configured (Payments:BankWebhookSecret).");

        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms, ct);
        var body = ms.ToArray();
        var ts = Request.Headers[TimestampHeader].ToString();
        var sig = Request.Headers[SignatureHeader].ToString();
        if (!RequestSigning.Verify(_options.BankWebhookSecret, ts, Request.Method, Request.Path.Value ?? "", body, sig, _clock.UtcNow))
        {
            _log.LogWarning("Rejected bank webhook with invalid signature from {Ip}", HttpContext.Connection.RemoteIpAddress);
            return ProblemResult(401, "invalid_signature", "Invalid signature.");
        }

        BankWebhookRequest? payload;
        try { payload = JsonSerializer.Deserialize<BankWebhookRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { throw new ValidationException("The request body is not valid JSON."); }
        if (payload is null) throw new ValidationException("The request body is empty.");

        HttpContext.Items[HttpCurrentUser.IntegrationAppItem] = "bank-webhook";
        var result = await _svc.ProcessBankTransactionAsync(payload, System.Text.Encoding.UTF8.GetString(body), ct);
        return Ok(result);
    }

    private ObjectResult ProblemResult(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = HttpContext.TraceIdentifier;
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
