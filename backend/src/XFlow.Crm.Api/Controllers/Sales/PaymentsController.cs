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
    public PaymentsController(IPaymentService svc) => _svc = svc;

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

    // ---- bank transfers received through the bank webhook (manual review of unmatched ones) ----
    [HttpGet("bank-transactions"), HasPermission(Permissions.PaymentsView)]
    public Task<PagedResult<BankTransactionDto>> BankTransactions([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, CancellationToken ct = default) =>
        _svc.ListBankTransactionsAsync(status, new PageRequest(page, pageSize, search), ct);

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
