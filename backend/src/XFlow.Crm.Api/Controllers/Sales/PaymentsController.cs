using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

[ApiController]
[Route("api/v1/payments")]
public sealed class PaymentsController : ControllerBase
{
    private readonly IPaymentService _svc;
    private readonly IPaymentRefundService _refunds;
    public PaymentsController(IPaymentService svc, IPaymentRefundService refunds) { _svc = svc; _refunds = refunds; }

    [HttpGet, HasPermission(Permissions.PaymentsView)]
    public Task<PagedResult<PaymentDto>> List([FromQuery] long? contractId, [FromQuery] string? status, [FromQuery] long? customerId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _svc.ListAsync(new PaymentQuery(contractId, status, customerId), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.PaymentsView)]
    public Task<PaymentDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(Permissions.PaymentsRecord)]
    public async Task<ActionResult<PaymentDto>> Record([FromBody] RecordPaymentRequest body, CancellationToken ct)
    {
        var dto = await _svc.RecordAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPost("{id:long}/confirm"), HasPermission(Permissions.PaymentsConfirm)]
    public Task<PaymentDto> Confirm(long id, CancellationToken ct) => _svc.ConfirmAsync(id, ct);

    [HttpPost("{id:long}/reject"), HasPermission(Permissions.PaymentsConfirm)]
    public Task<PaymentDto> Reject(long id, [FromBody] RejectPaymentRequest body, CancellationToken ct) => _svc.RejectAsync(id, body.Reason, ct);

    // ---- refunds / reversals of confirmed payments (request → approve | reject, approver ≠ requester) ----
    [HttpPost("{id:long}/refunds"), HasPermission(Permissions.PaymentsRecord)]
    public async Task<ActionResult<PaymentRefundDto>> RequestRefund(long id, [FromBody] RequestRefundRequest body, CancellationToken ct)
    {
        var dto = await _refunds.RequestAsync(id, body, ct);
        return CreatedAtAction(nameof(GetRefund), new { refundId = dto.Id }, dto);
    }

    [HttpGet("refunds"), HasPermission(Permissions.PaymentsView)]
    public Task<PagedResult<PaymentRefundDto>> Refunds([FromQuery] string? status, [FromQuery] long? contractId, [FromQuery] long? paymentId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _refunds.ListAsync(new RefundQuery(status, contractId, paymentId), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("refunds/{refundId:long}"), HasPermission(Permissions.PaymentsView)]
    public Task<PaymentRefundDto> GetRefund(long refundId, CancellationToken ct) => _refunds.GetAsync(refundId, ct);

    [HttpPost("refunds/{refundId:long}/approve"), HasPermission(Permissions.PaymentsConfirm)]
    public Task<PaymentRefundDto> ApproveRefund(long refundId, [FromBody] RefundDecisionRequest? body, CancellationToken ct) =>
        _refunds.ApproveAsync(refundId, body?.Note, ct);

    [HttpPost("refunds/{refundId:long}/reject"), HasPermission(Permissions.PaymentsConfirm)]
    public Task<PaymentRefundDto> RejectRefund(long refundId, [FromBody] RefundDecisionRequest body, CancellationToken ct) =>
        _refunds.RejectAsync(refundId, body.Note, ct);

    /// <summary>The requester withdraws their own pending refund request.</summary>
    [HttpPost("refunds/{refundId:long}/cancel"), HasPermission(Permissions.PaymentsRecord)]
    public Task<PaymentRefundDto> CancelRefund(long refundId, [FromBody] RefundDecisionRequest? body, CancellationToken ct) =>
        _refunds.CancelAsync(refundId, body?.Note, ct);

    // ---- bank transfers received through the bank webhook (manual review of unmatched ones) ----
    [HttpGet("bank-transactions"), HasPermission(Permissions.PaymentsView)]
    public Task<PagedResult<BankTransactionDto>> BankTransactions([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, [FromQuery] string? source = null, CancellationToken ct = default) =>
        _svc.ListBankTransactionsAsync(status, new PageRequest(page, pageSize, search), ct, source);

    [HttpPost("bank-transactions/{id:long}/match"), HasPermission(Permissions.PaymentsRecord)]
    public Task<PaymentDto> MatchBankTransaction(long id, [FromBody] MatchBankTransactionRequest body, CancellationToken ct) =>
        _svc.MatchBankTransactionAsync(id, body, ct);

    [HttpPost("bank-transactions/{id:long}/ignore"), HasPermission(Permissions.PaymentsConfirm)]
    public Task<BankTransactionDto> IgnoreBankTransaction(long id, [FromBody] RejectPaymentRequest body, CancellationToken ct) =>
        _svc.IgnoreBankTransactionAsync(id, body.Reason, ct);
}

[ApiController]
[Route("api/v1/receivables")]
public sealed class ReceivablesController : ControllerBase
{
    private readonly IPaymentService _svc;
    public ReceivablesController(IPaymentService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ReceivablesView)]
    public Task<ReceivablesResult> List([FromQuery] long? customerId, [FromQuery] long? contractId, [FromQuery] bool overdueOnly = false,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, [FromQuery] string? search = null, [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDesc = false, CancellationToken ct = default) =>
        _svc.ReceivablesAsync(new ReceivableQuery(customerId, contractId, overdueOnly), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);
}
