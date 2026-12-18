using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed class PaymentDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public long ContractId { get; set; }
    public string? ContractCode { get; set; }
    public long? PaymentScheduleId { get; set; }
    public string? InstallmentName { get; set; }
    public long CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Sum of the CONFIRMED refunds of this payment (status REFUNDED once it equals Amount).</summary>
    public decimal RefundedAmount { get; set; }
    public string Currency { get; set; } = "VND";
    public DateTime PaidAt { get; set; }
    public string Method { get; set; } = "";
    public string? ReferenceNo { get; set; }
    public string Source { get; set; } = "";
    public string? ExternalTransactionId { get; set; }
    public string Status { get; set; } = "";
    public DateTime? ConfirmedAt { get; set; }
    public long? ConfirmedBy { get; set; }
    public string? ConfirmedByName { get; set; }
    public string? RejectReason { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public long? CreatedBy { get; set; }
    public string? CreatedByName { get; set; }
    /// <summary>Refund requests of the payment (newest first). Filled by GET payments/{id}; null in lists.</summary>
    public List<PaymentRefundDto>? Refunds { get; set; }
}

public sealed record RecordPaymentRequest(long ContractId, long? PaymentScheduleId, decimal Amount, DateTime? PaidAt, string? Method,
    string? ReferenceNo, string? Note);

public sealed record RejectPaymentRequest(string? Reason);
public sealed record PaymentQuery(long? ContractId, string? Status, long? CustomerId);

public sealed class ReceivableRow
{
    public long PaymentScheduleId { get; set; }
    public long ContractId { get; set; }
    public string ContractCode { get; set; } = "";
    public string ContractTitle { get; set; } = "";
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public int InstallmentNo { get; set; }
    public string InstallmentName { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public DateTime? DueDate { get; set; }
    public string Status { get; set; } = "";
    public bool IsOverdue { get; set; }
    public long? OwnerUserId { get; set; }
    /// <summary>Status of the contract (SIGNED, IN_PROGRESS, COMPLETED or LIQUIDATED – unsigned contracts have no receivables).</summary>
    public string ContractStatus { get; set; } = "";
    /// <summary>Confirmed refunds reversed from this installment (PaidAmount is already net of them).</summary>
    public decimal RefundedAmount { get; set; }
}

public sealed class ReceivableTotals
{
    public decimal Receivable { get; set; }
    public decimal Paid { get; set; }
    public decimal Remaining { get; set; }
    public decimal Overdue { get; set; }
    public int OverdueCount { get; set; }
}

public sealed record ReceivablesResult(IReadOnlyList<ReceivableRow> Items, int Total, int Page, int PageSize, ReceivableTotals Totals);
public sealed record ReceivableQuery(long? CustomerId, long? ContractId, bool OverdueOnly);

public sealed record BankWebhookRequest(string? TransactionId, decimal Amount, string? Currency, DateTime? TransactionAt, string? Description,
    string? AccountNumber, string? ReferenceNo);

public sealed record BankWebhookResult(string Status, long BankTransactionId, long? PaymentId, string? PaymentCode, long? ContractId, string? Reason, bool Duplicate);

public sealed class BankTransactionDto : VersionedDto
{
    public long Id { get; set; }
    public string ExternalTransactionId { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public DateTime TransactionAt { get; set; }
    public string? Description { get; set; }
    public string? AccountNumber { get; set; }
    public string? ReferenceNo { get; set; }
    public string Status { get; set; } = "";
    public string? MatchNote { get; set; }
    public long? ContractId { get; set; }
    public string? ContractCode { get; set; }
    public long? PaymentId { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public long? ResolvedBy { get; set; }
    /// <summary>WEBHOOK (bank connector) or IMPORT (statement file uploaded by a user).</summary>
    public string Source { get; set; } = "";
    public long? ImportId { get; set; }
}

public sealed record MatchBankTransactionRequest(long ContractId, long? PaymentScheduleId, string? Note);

// ------------------------------ Service ------------------------------
public interface IPaymentService
{
    Task<PagedResult<PaymentDto>> ListAsync(PaymentQuery q, PageRequest page, CancellationToken ct = default);
    Task<PaymentDto> GetAsync(long id, CancellationToken ct = default);
    Task<PaymentDto> RecordAsync(RecordPaymentRequest r, CancellationToken ct = default);
    Task<PaymentDto> ConfirmAsync(long id, CancellationToken ct = default);
    Task<PaymentDto> RejectAsync(long id, string? reason, CancellationToken ct = default);
    Task<ReceivablesResult> ReceivablesAsync(ReceivableQuery q, PageRequest page, CancellationToken ct = default);
    Task<BankWebhookResult> ProcessBankTransactionAsync(BankWebhookRequest r, string rawPayload, CancellationToken ct = default);
    Task<PagedResult<BankTransactionDto>> ListBankTransactionsAsync(string? status, PageRequest page, CancellationToken ct = default, string? source = null);
    Task<PaymentDto> MatchBankTransactionAsync(long id, MatchBankTransactionRequest r, CancellationToken ct = default);
    Task<BankTransactionDto> IgnoreBankTransactionAsync(long id, string? reason, CancellationToken ct = default);
}

public sealed class PaymentService : IPaymentService
{
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly ILogger<PaymentService> _log;

    public PaymentService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user, IClock clock, ILogger<PaymentService> log)
    { _db = db; _audit = audit; _events = events; _user = user; _clock = clock; _log = log; }

    internal const string Columns = @"p.Id, p.Code, p.ContractId, c.Code AS ContractCode, p.PaymentScheduleId, ps.Name AS InstallmentName, p.CustomerId,
cu.Name AS CustomerName, p.Amount, p.RefundedAmount, p.Currency, p.PaidAt, p.Method, p.ReferenceNo, p.Source, p.ExternalTransactionId, p.Status, p.ConfirmedAt,
p.ConfirmedBy, cb.FullName AS ConfirmedByName, p.RejectReason, p.Note, p.CreatedAt, p.CreatedBy, rb.FullName AS CreatedByName";

    internal const string From = @"sales.Payments p
JOIN sales.Contracts c ON c.Id = p.ContractId
JOIN crm.Customers cu ON cu.Id = p.CustomerId
LEFT JOIN sales.PaymentSchedules ps ON ps.Id = p.PaymentScheduleId
LEFT JOIN sec.Users cb ON cb.Id = p.ConfirmedBy
LEFT JOIN sec.Users rb ON rb.Id = p.CreatedBy";

    private static readonly Dictionary<string, string> Sort = new()
    {
        ["code"] = "p.Id", ["paidat"] = "p.PaidAt", ["amount"] = "p.Amount", ["status"] = "p.Status", ["createdat"] = "p.CreatedAt", ["customername"] = "cu.Name"
    };

    public async Task<PagedResult<PaymentDto>> ListAsync(PaymentQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        var where = $"p.IsDeleted=0 AND {scope}";
        if (q.ContractId is not null) { where += " AND p.ContractId=@contractId"; p.Add("contractId", q.ContractId); }
        if (q.CustomerId is not null) { where += " AND p.CustomerId=@customerId"; p.Add("customerId", q.CustomerId); }
        if (!string.IsNullOrWhiteSpace(q.Status)) { where += " AND p.Status=@status"; p.Add("status", q.Status); }
        if (!string.IsNullOrWhiteSpace(page.Search))
        { where += " AND (p.Code LIKE @s OR p.ReferenceNo LIKE @s OR c.Code LIKE @s OR cu.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {From} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<PaymentDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE {where} {SqlSort.OrderBy(page, Sort, "p.Id")} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<PaymentDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<PaymentDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var dto = await LoadAsync(conn, null, id, ct);
        dto.Refunds = await PaymentRefundService.ListForPaymentAsync(conn, null, id, ct);
        return dto;
    }

    private async Task<PaymentDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct, bool applyScope = true)
    {
        var (scope, p) = applyScope ? DataScopeFilter.For(_user, "c.OwnerUserId") : ("1=1", new DynamicParameters());
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<PaymentDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE p.Id=@id AND p.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Payment", id);
    }

    private sealed class ContractRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Status { get; set; } = "";
        public long CustomerId { get; set; }
        public string Currency { get; set; } = "";
        public long? OwnerUserId { get; set; }
    }

    private async Task<ContractRow> LoadContractAsync(IDbConnection conn, IDbTransaction tx, long contractId, bool applyScope, CancellationToken ct)
    {
        var (scope, p) = applyScope ? DataScopeFilter.For(_user, "c.OwnerUserId") : ("1=1", new DynamicParameters());
        p.Add("contractId", contractId);
        return await conn.QuerySingleOrDefaultAsync<ContractRow>(new CommandDefinition(
            $"SELECT c.Id, c.Code, c.Status, c.CustomerId, c.Currency, c.OwnerUserId FROM sales.Contracts c WITH (UPDLOCK, ROWLOCK) WHERE c.Id=@contractId AND c.IsDeleted=0 AND {scope}",
            p, tx, cancellationToken: ct)) ?? throw new NotFoundException("Contract", contractId);
    }

    private static async Task<List<ScheduleBalance>> LockSchedulesAsync(IDbConnection conn, IDbTransaction tx, long contractId, CancellationToken ct) =>
        (await conn.QueryAsync<ScheduleBalance>(new CommandDefinition(@"
SELECT Id, InstallmentNo, Amount, PaidAmount, Status FROM sales.PaymentSchedules WITH (UPDLOCK, ROWLOCK)
WHERE ContractId=@contractId ORDER BY InstallmentNo", new { contractId }, tx, cancellationToken: ct))).ToList();

    /// <summary>Validates the amount against the outstanding balance, counting payments still awaiting confirmation.</summary>
    private static async Task EnsureNoOverpaymentAsync(IDbConnection conn, IDbTransaction tx, long contractId, long? scheduleId, decimal amount,
        List<ScheduleBalance> schedules, CancellationToken ct)
    {
        PaymentAllocator.Allocate(schedules, amount, scheduleId); // throws on over-payment against confirmed balances
        var pending = await conn.ExecuteScalarAsync<decimal>(new CommandDefinition(@"
SELECT COALESCE(SUM(Amount),0) FROM sales.Payments WHERE ContractId=@contractId AND IsDeleted=0 AND Status='PENDING_CONFIRMATION'
  AND (@scheduleId IS NULL OR PaymentScheduleId=@scheduleId OR PaymentScheduleId IS NULL)", new { contractId, scheduleId }, tx, cancellationToken: ct));
        var remaining = scheduleId is null ? schedules.Sum(s => s.Remaining) : schedules.First(s => s.Id == scheduleId).Remaining;
        if (amount + pending > remaining)
            throw new BusinessRuleException("overpayment",
                $"Payment amount {amount:0.##} plus payments awaiting confirmation ({pending:0.##}) exceeds the outstanding amount {remaining:0.##}.");
    }

    public async Task<PaymentDto> RecordAsync(RecordPaymentRequest r, CancellationToken ct = default)
    {
        new Validator().When(r.ContractId <= 0, "contractId", "contractId is required.")
            .When(r.Amount <= 0, "amount", "amount must be greater than 0.")
            .When(r.PaidAt is null, "paidAt", "paidAt is required.")
            .When(r.PaidAt is not null && r.PaidAt.Value.ToUniversalTime() > _clock.UtcNow.AddDays(1), "paidAt", "paidAt cannot be in the future.")
            .OneOf("method", r.Method ?? PaymentMethods.BankTransfer, PaymentMethods.All)
            .Max("referenceNo", r.ReferenceNo, 100).Max("note", r.Note, 1000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var contract = await LoadContractAsync(conn, tx, r.ContractId, true, ct);
        if (!ContractWorkflow.IsPayable(contract.Status))
            throw new BusinessRuleException("contract_not_payable", $"Payments can only be recorded for signed contracts (current: {contract.Status}).");
        var schedules = await LockSchedulesAsync(conn, tx, contract.Id, ct);
        await EnsureNoOverpaymentAsync(conn, tx, contract.Id, r.PaymentScheduleId, r.Amount, schedules, ct);

        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.Payments (ContractId, PaymentScheduleId, CustomerId, Amount, Currency, PaidAt, Method, ReferenceNo, Source, Status, Note, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@ContractId, @PaymentScheduleId, @customerId, @Amount, @currency, @paidAt, @method, @ReferenceNo, 'MANUAL', 'PENDING_CONFIRMATION', @Note, @userId)",
            new { r.ContractId, r.PaymentScheduleId, customerId = contract.CustomerId, r.Amount, currency = contract.Currency, paidAt = r.PaidAt!.Value.ToUniversalTime(),
                method = r.Method ?? PaymentMethods.BankTransfer, r.ReferenceNo, r.Note, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PAYMENT_RECORDED", SalesEntityTypes.Payment, id, null, r, ct);
        var dto = await LoadAsync(conn, tx, id, ct, applyScope: false);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.PaymentRecorded, SalesEntityTypes.Payment, id,
            await PaymentPayloadAsync(conn, tx, dto, contract, ct)), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Payment {PaymentId} of {Amount} recorded on contract {ContractId} by {UserId}", id, r.Amount, r.ContractId, _user.UserId);
        return dto;
    }

    private static async Task<object> PaymentPayloadAsync(IDbConnection conn, IDbTransaction tx, PaymentDto p, ContractRow contract, CancellationToken ct,
        IReadOnlyList<ScheduleAllocation>? allocations = null)
    {
        var customer = await SalesCrmSync.LoadCustomerAsync(conn, tx, contract.CustomerId, ct);
        var scheduleIds = allocations?.Select(a => a.ScheduleId).ToArray() ?? (p.PaymentScheduleId is null ? Array.Empty<long>() : new[] { p.PaymentScheduleId.Value });
        var schedules = (await conn.QueryAsync<PaymentScheduleDto>(new CommandDefinition(@"
SELECT Id, ContractId, InstallmentNo, Name, SharePercent, Amount, DueDate, Condition, PaidAmount, Amount - PaidAmount AS RemainingAmount, Status, IsDeploymentTrigger
FROM sales.PaymentSchedules WHERE Id IN @scheduleIds ORDER BY InstallmentNo", new { scheduleIds }, tx, cancellationToken: ct))).ToList();
        var contractInfo = await conn.QuerySingleAsync<(string Title, decimal TotalAmount, string? ContractNumber)>(new CommandDefinition(
            "SELECT Title, TotalAmount, ContractNumber FROM sales.Contracts WHERE Id=@Id", new { contract.Id }, tx, cancellationToken: ct));
        var first = schedules.FirstOrDefault();
        return new
        {
            payment = new { id = p.Id, code = p.Code, amount = p.Amount, currency = p.Currency, paidAt = p.PaidAt, method = p.Method, referenceNo = p.ReferenceNo,
                source = p.Source, status = p.Status, recordedBy = p.CreatedBy, confirmedBy = p.ConfirmedBy },
            contract = new { id = contract.Id, code = contract.Code, contractNumber = contractInfo.ContractNumber, title = contractInfo.Title, status = contract.Status,
                totalAmount = contractInfo.TotalAmount, ownerUserId = contract.OwnerUserId, customerId = contract.CustomerId },
            customer = new { id = customer.CustomerId, code = customer.CustomerCode, name = customer.CustomerName, email = customer.CustomerEmail, phone = customer.CustomerPhone },
            schedule = first is null ? null : new { id = first.Id, installmentNo = first.InstallmentNo, name = first.Name, amount = first.Amount, paidAmount = first.PaidAmount, status = first.Status },
            schedules = schedules.Select(s => new { id = s.Id, installmentNo = s.InstallmentNo, name = s.Name, amount = s.Amount, paidAmount = s.PaidAmount, status = s.Status,
                applied = allocations?.FirstOrDefault(a => a.ScheduleId == s.Id)?.Applied }),
            // flat fields used by the PAYMENT_CONFIRMED message template
            paymentCode = p.Code, contractCode = contract.Code, customerName = customer.CustomerName,
            amount = QuotationPdfRenderer.FormatMoney(p.Amount, p.Currency, "vi"), currency = p.Currency,
            installmentName = schedules.Count == 0 ? null : string.Join(", ", schedules.Select(s => s.Name))
        };
    }

    /// <summary>Applies a payment to the installments, marks it CONFIRMED, publishes payment.confirmed and checks deployment readiness.</summary>
    private async Task<IReadOnlyList<ScheduleAllocation>> ApplyConfirmedAsync(IDbConnection conn, IDbTransaction tx, long paymentId, long? scheduleId,
        decimal amount, ContractRow contract, CancellationToken ct)
    {
        var schedules = await LockSchedulesAsync(conn, tx, contract.Id, ct);
        var allocations = PaymentAllocator.Allocate(schedules, amount, scheduleId);
        foreach (var a in allocations)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE sales.PaymentSchedules SET PaidAmount=@NewPaidAmount, Status=@NewStatus, UpdatedAt=SYSUTCDATETIME() WHERE Id=@ScheduleId",
                a, tx, cancellationToken: ct));
            // remembered so that a later refund reverses exactly the installments this payment paid
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO sales.PaymentAllocations (PaymentId, PaymentScheduleId, Amount) VALUES (@paymentId, @ScheduleId, @Applied)",
                new { paymentId, a.ScheduleId, a.Applied }, tx, cancellationToken: ct));
        }
        var singleSchedule = allocations.Count == 1 ? allocations[0].ScheduleId : (long?)null;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Payments SET Status='CONFIRMED', ConfirmedAt=SYSUTCDATETIME(), ConfirmedBy=@userId,
  PaymentScheduleId=COALESCE(PaymentScheduleId, @singleSchedule), UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE Id=@paymentId", new { paymentId, userId = _user.UserId, singleSchedule }, tx, cancellationToken: ct));
        var dto = await LoadAsync(conn, tx, paymentId, ct, applyScope: false);
        await _audit.WriteAsync(conn, tx, "PAYMENT_CONFIRMED", SalesEntityTypes.Payment, paymentId, new { Status = PaymentStatuses.PendingConfirmation },
            new { dto.Status, allocations }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.PaymentConfirmed, SalesEntityTypes.Payment, paymentId,
            await PaymentPayloadAsync(conn, tx, dto, contract, ct, allocations)), ct);
        await ContractDeployment.TryPublishAsync(conn, tx, _events, _audit, contract.Id, ct);
        return allocations;
    }

    public async Task<PaymentDto> ConfirmAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.Payments WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var p = await LoadAsync(conn, tx, id, ct);
        if (p.Status != PaymentStatuses.PendingConfirmation)
            throw new BusinessRuleException("invalid_status_transition", $"Only payments awaiting confirmation can be confirmed (current: {p.Status}).");
        if (_user.UserId is null || p.CreatedBy == _user.UserId)
            throw new ForbiddenException("separation_of_duties", "Separation of duties: a payment must be confirmed by someone other than the person who recorded it.");
        var contract = await LoadContractAsync(conn, tx, p.ContractId, false, ct);
        if (!ContractWorkflow.IsPayable(contract.Status))
            throw new BusinessRuleException("contract_not_payable", $"The contract is {contract.Status}; the payment cannot be confirmed.");
        await ApplyConfirmedAsync(conn, tx, id, p.PaymentScheduleId, p.Amount, contract, ct);
        var dto = await LoadAsync(conn, tx, id, ct, applyScope: false);
        await tx.CommitAsync(ct);
        _log.LogInformation("Payment {PaymentId} confirmed by {UserId}", id, _user.UserId);
        return dto;
    }

    public async Task<PaymentDto> RejectAsync(long id, string? reason, CancellationToken ct = default)
    {
        new Validator().Required("reason", reason, 500).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.Payments WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var p = await LoadAsync(conn, tx, id, ct);
        if (p.Status != PaymentStatuses.PendingConfirmation)
            throw new BusinessRuleException("invalid_status_transition", $"Only payments awaiting confirmation can be rejected (current: {p.Status}).");
        if (_user.UserId is null || p.CreatedBy == _user.UserId)
            throw new ForbiddenException("separation_of_duties", "Separation of duties: a payment must be reviewed by someone other than the person who recorded it.");
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Payments SET Status='REJECTED', RejectReason=@reason, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id",
            new { id, reason = reason!.Trim(), userId = _user.UserId }, tx, cancellationToken: ct));
        var dto = await LoadAsync(conn, tx, id, ct, applyScope: false);
        var contract = await LoadContractAsync(conn, tx, p.ContractId, false, ct);
        await _audit.WriteAsync(conn, tx, "PAYMENT_REJECTED", SalesEntityTypes.Payment, id, new { p.Status }, new { dto.Status, reason }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.PaymentRejected, SalesEntityTypes.Payment, id,
            await PaymentPayloadAsync(conn, tx, dto, contract, ct)), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Payment {PaymentId} rejected by {UserId}", id, _user.UserId);
        return dto;
    }

    // ------------------------------ receivables ------------------------------
    private static readonly Dictionary<string, string> ReceivableSort = new()
    {
        ["duedate"] = "v.DueDate", ["remainingamount"] = "v.RemainingAmount", ["customername"] = "v.CustomerName", ["contractcode"] = "v.ContractId"
    };

    public async Task<ReceivablesResult> ReceivablesAsync(ReceivableQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "v.OwnerUserId");
        var where = $"v.Status IN ('PENDING','PARTIAL','PAID') AND {scope}";
        if (q.CustomerId is not null) { where += " AND v.CustomerId=@customerId"; p.Add("customerId", q.CustomerId); }
        if (q.ContractId is not null) { where += " AND v.ContractId=@contractId"; p.Add("contractId", q.ContractId); }
        if (q.OverdueOnly) where += " AND v.IsOverdue=1";
        if (!string.IsNullOrWhiteSpace(page.Search)) { where += " AND (v.ContractCode LIKE @s OR v.CustomerName LIKE @s OR v.ContractTitle LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var totals = await conn.QuerySingleAsync<ReceivableTotals>(new CommandDefinition($@"
SELECT COALESCE(SUM(v.Amount),0) AS Receivable, COALESCE(SUM(v.PaidAmount),0) AS Paid, COALESCE(SUM(v.RemainingAmount),0) AS Remaining,
       COALESCE(SUM(CASE WHEN v.IsOverdue=1 THEN v.RemainingAmount ELSE 0 END),0) AS Overdue,
       COALESCE(SUM(CASE WHEN v.IsOverdue=1 THEN 1 ELSE 0 END),0) AS OverdueCount
FROM sales.vReceivables v WHERE {where}", p, cancellationToken: ct));
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM sales.vReceivables v WHERE {where}", p, cancellationToken: ct));
        var orderBy = page.SortBy is null ? "ORDER BY CASE WHEN v.DueDate IS NULL THEN 1 ELSE 0 END, v.DueDate, v.ContractId, v.InstallmentNo"
            : SqlSort.OrderBy(page, ReceivableSort, "v.DueDate");
        var items = (await conn.QueryAsync<ReceivableRow>(new CommandDefinition(
            $"SELECT v.* FROM sales.vReceivables v WHERE {where} {orderBy} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new ReceivablesResult(items, total, page.SafePage, page.SafePageSize, totals);
    }

    // ------------------------------ bank webhook ------------------------------
    private sealed class MatchCandidate
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Status { get; set; } = "";
        public string Currency { get; set; } = "";
    }

    public async Task<BankWebhookResult> ProcessBankTransactionAsync(BankWebhookRequest r, string rawPayload, CancellationToken ct = default)
    {
        new Validator().Required("transactionId", r.TransactionId, 200)
            .When(r.Amount <= 0, "amount", "amount must be greater than 0.")
            .When(r.TransactionAt is null, "transactionAt", "transactionAt is required.")
            .When(r.Currency is not null && !System.Text.RegularExpressions.Regex.IsMatch(r.Currency, "^[A-Z]{3}$"), "currency", "currency must be an ISO 4217 code.")
            .Max("description", r.Description, 1000).Max("accountNumber", r.AccountNumber, 50).Max("referenceNo", r.ReferenceNo, 100).ThrowIfInvalid();
        var externalId = r.TransactionId!.Trim();
        var currency = r.Currency ?? "VND";

        await using var conn = await _db.OpenAsync(ct);
        var existing = await FindBankTransactionAsync(conn, null, externalId, ct);
        if (existing is not null) return existing;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ProcessBankTransactionOnceAsync(conn, r, rawPayload, externalId, currency, ct);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627 or 1205)
            {
                // 2601/2627: a concurrent delivery of the same transaction won the unique index.
                // 1205: chosen as deadlock victim (the transaction was rolled back) - retry, unless the other request stored it.
                var winner = await FindBankTransactionAsync(conn, null, externalId, ct);
                if (winner is not null) return winner;
                if (ex.Number != 1205 || attempt >= BankWebhookMaxAttempts) throw;
                _log.LogWarning("Bank transaction {ExternalId} hit a deadlock (attempt {Attempt}), retrying", externalId, attempt);
                await Task.Delay(Random.Shared.Next(20, 80) * attempt, ct);
            }
        }
    }

    private const int BankWebhookMaxAttempts = 3;

    /// <summary>
    /// One attempt at storing and matching a bank transaction. Lock order is the same as manual record / confirm:
    /// contract (UPDLOCK) first, then its payment schedules. Duplicate deliveries are stopped by the unique index on
    /// ExternalTransactionId, so the transaction runs at READ COMMITTED (no range locks that convert into deadlocks).
    /// </summary>
    private async Task<BankWebhookResult> ProcessBankTransactionOnceAsync(SqlConnection conn, BankWebhookRequest r, string rawPayload,
        string externalId, string currency, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var again = await FindBankTransactionAsync(conn, tx, externalId, ct);
        if (again is not null) { await tx.RollbackAsync(ct); return again; }

        var text = $"{r.Description} {r.ReferenceNo}";
        var codes = BankReferenceMatcher.ExtractContractCodes(text);
        var candidates = (await conn.QueryAsync<MatchCandidate>(new CommandDefinition(@"
SELECT DISTINCT c.Id, c.Code, c.Status, c.Currency FROM sales.Contracts c
WHERE c.IsDeleted=0 AND (c.Code IN @codes OR (c.ContractNumber IS NOT NULL AND LEN(c.ContractNumber) >= 4 AND CHARINDEX(UPPER(c.ContractNumber), UPPER(@text)) > 0))",
            new { codes, text }, tx, cancellationToken: ct))).ToList();

        string? reason = null;
        MatchCandidate? match = null;
        ContractRow? locked = null;
        if (candidates.Count == 0) reason = "No contract code or number found in the transfer description.";
        else if (candidates.Count > 1) reason = $"Ambiguous: matches several contracts ({string.Join(", ", candidates.Select(c => c.Code))}).";
        else
        {
            match = candidates[0];
            locked = await LoadContractAsync(conn, tx, match.Id, false, ct); // contract first, then schedules
            if (!ContractWorkflow.IsPayable(locked.Status)) reason = $"Contract {match.Code} is {locked.Status}.";
            else if (locked.Currency != currency) reason = $"Currency {currency} differs from contract currency {locked.Currency}.";
            else
            {
                var schedules = await LockSchedulesAsync(conn, tx, match.Id, ct);
                var remaining = schedules.Sum(s => s.Remaining);
                var pending = await conn.ExecuteScalarAsync<decimal>(new CommandDefinition(
                    "SELECT COALESCE(SUM(Amount),0) FROM sales.Payments WHERE ContractId=@id AND IsDeleted=0 AND Status='PENDING_CONFIRMATION'",
                    new { id = match.Id }, tx, cancellationToken: ct));
                if (r.Amount > remaining) reason = $"Amount exceeds the outstanding amount {remaining:0.##} of contract {match.Code}.";
                else if (r.Amount + pending > remaining)
                    reason = $"Amount plus payments awaiting confirmation ({pending:0.##}) exceeds the outstanding amount {remaining:0.##} of contract {match.Code}; " +
                             "check whether this transfer is one of the pending payments.";
            }
        }

        long? paymentId = null;
        string? paymentCode = null;
        if (reason is null && locked is not null)
        {
            var contract = locked;
            paymentId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.Payments (ContractId, CustomerId, Amount, Currency, PaidAt, Method, ReferenceNo, Source, ExternalTransactionId, Status, Note)
OUTPUT INSERTED.Id
VALUES (@contractId, @customerId, @Amount, @currency, @paidAt, 'BANK_TRANSFER', @ReferenceNo, 'BANK_WEBHOOK', @externalId, 'PENDING_CONFIRMATION', @Description)",
                new { contractId = contract.Id, customerId = contract.CustomerId, r.Amount, currency, paidAt = r.TransactionAt!.Value.ToUniversalTime(),
                    r.ReferenceNo, externalId, r.Description }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "PAYMENT_RECORDED", SalesEntityTypes.Payment, paymentId, null, new { source = PaymentSources.BankWebhook, externalId, r.Amount }, ct);
            var recorded = await LoadAsync(conn, tx, paymentId.Value, ct, applyScope: false);
            paymentCode = recorded.Code;
            await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.PaymentRecorded, SalesEntityTypes.Payment, paymentId.Value,
                await PaymentPayloadAsync(conn, tx, recorded, contract, ct)), ct);
            await ApplyConfirmedAsync(conn, tx, paymentId.Value, null, r.Amount, contract, ct);
        }

        var status = paymentId is null ? BankTransactionStatuses.Unmatched : BankTransactionStatuses.Matched;
        var btId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.BankTransactions (ExternalTransactionId, Amount, Currency, TransactionAt, Description, AccountNumber, ReferenceNo, PayloadJson,
  Status, MatchNote, ContractId, PaymentId)
OUTPUT INSERTED.Id
VALUES (@externalId, @Amount, @currency, @at, @Description, @AccountNumber, @ReferenceNo, @rawPayload, @status, @reason, @contractId, @paymentId)",
            new { externalId, r.Amount, currency, at = r.TransactionAt!.Value.ToUniversalTime(), r.Description, r.AccountNumber, r.ReferenceNo, rawPayload,
                status, reason, contractId = match?.Id, paymentId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "BANK_TRANSACTION_RECEIVED", SalesEntityTypes.BankTransaction, btId, null,
            new { externalId, r.Amount, status, reason, paymentId }, ct);
        if (paymentId is null)
            await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.BankTransactionUnmatched, SalesEntityTypes.BankTransaction, btId,
                new { bankTransaction = new { id = btId, externalTransactionId = externalId, amount = r.Amount, currency, description = r.Description, reason } }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Bank transaction {ExternalId} stored as {Status} (payment {PaymentId}) {Reason}", externalId, status, paymentId, reason);
        return new BankWebhookResult(status, btId, paymentId, paymentCode, match?.Id, reason, false);
    }

    private static async Task<BankWebhookResult?> FindBankTransactionAsync(IDbConnection conn, IDbTransaction? tx, string externalId, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<BankTransactionDto>(new CommandDefinition(@"
SELECT b.Id, b.Status, b.PaymentId, b.ContractId, b.MatchNote FROM sales.BankTransactions b WHERE b.ExternalTransactionId=@externalId",
            new { externalId }, tx, cancellationToken: ct));
        if (row is null) return null;
        var code = row.PaymentId is null ? null : await conn.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT Code FROM sales.Payments WHERE Id=@PaymentId", new { row.PaymentId }, tx, cancellationToken: ct));
        return new BankWebhookResult(row.Status, row.Id, row.PaymentId, code, row.ContractId, row.MatchNote, true);
    }

    private const string BankColumns = @"b.Id, b.ExternalTransactionId, b.Amount, b.Currency, b.TransactionAt, b.Description, b.AccountNumber, b.ReferenceNo,
b.Status, b.MatchNote, b.ContractId, c.Code AS ContractCode, b.PaymentId, b.ReceivedAt, b.ResolvedAt, b.ResolvedBy, b.Source, b.ImportId, b.RowVersion AS RowVersionRaw";

    /// <summary>
    /// Visibility of bank transactions (finance data): users with the ALL data scope see every transaction; other users see only
    /// transactions linked to a contract within their scope (contract owner). Unmatched / ignored transfers without a contract are
    /// therefore visible to ALL-scope users (accounting, sales management) only. Applies to list, match and ignore.
    /// </summary>
    private (string Sql, DynamicParameters Params) BankScope() => DataScopeFilter.For(_user, "c.OwnerUserId");

    public async Task<PagedResult<BankTransactionDto>> ListBankTransactionsAsync(string? status, PageRequest page, CancellationToken ct = default, string? source = null)
    {
        var (where, p) = BankScope();
        if (!string.IsNullOrWhiteSpace(status)) { where += " AND b.Status=@status"; p.Add("status", status); }
        if (!string.IsNullOrWhiteSpace(source)) { where += " AND b.Source=@source"; p.Add("source", source); }
        if (!string.IsNullOrWhiteSpace(page.Search))
        { where += " AND (b.ExternalTransactionId LIKE @s OR b.Description LIKE @s OR b.ReferenceNo LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM sales.BankTransactions b LEFT JOIN sales.Contracts c ON c.Id=b.ContractId WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<BankTransactionDto>(new CommandDefinition(
            $"SELECT {BankColumns} FROM sales.BankTransactions b LEFT JOIN sales.Contracts c ON c.Id=b.ContractId WHERE {where} ORDER BY b.ReceivedAt DESC, b.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<BankTransactionDto>(items, total, page.SafePage, page.SafePageSize);
    }

    private async Task<BankTransactionDto> LoadBankTransactionAsync(IDbConnection conn, IDbTransaction tx, long id, CancellationToken ct)
    {
        var (scope, p) = BankScope();
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<BankTransactionDto>(new CommandDefinition(
            $"SELECT {BankColumns} FROM sales.BankTransactions b WITH (UPDLOCK, ROWLOCK) LEFT JOIN sales.Contracts c ON c.Id=b.ContractId WHERE b.Id=@id AND {scope}",
            p, tx, cancellationToken: ct)) ?? throw new NotFoundException("BankTransaction", id);
    }

    /// <summary>
    /// Manual resolution of an unmatched transfer: records a payment (awaiting confirmation by a second person) on the chosen contract.
    /// </summary>
    public async Task<PaymentDto> MatchBankTransactionAsync(long id, MatchBankTransactionRequest r, CancellationToken ct = default)
    {
        new Validator().When(r.ContractId <= 0, "contractId", "contractId is required.").Max("note", r.Note, 1000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var bt = await LoadBankTransactionAsync(conn, tx, id, ct);
        if (bt.Status != BankTransactionStatuses.Unmatched)
            throw new BusinessRuleException("invalid_status_transition", $"Only UNMATCHED bank transactions can be matched (current: {bt.Status}).");
        var contract = await LoadContractAsync(conn, tx, r.ContractId, true, ct);
        if (!ContractWorkflow.IsPayable(contract.Status))
            throw new BusinessRuleException("contract_not_payable", $"Payments can only be recorded for signed contracts (current: {contract.Status}).");
        if (contract.Currency != bt.Currency)
            throw new BusinessRuleException("currency_mismatch", $"Currency {bt.Currency} differs from contract currency {contract.Currency}.");
        var schedules = await LockSchedulesAsync(conn, tx, contract.Id, ct);
        await EnsureNoOverpaymentAsync(conn, tx, contract.Id, r.PaymentScheduleId, bt.Amount, schedules, ct);
        var paymentId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.Payments (ContractId, PaymentScheduleId, CustomerId, Amount, Currency, PaidAt, Method, ReferenceNo, Source, ExternalTransactionId, Status, Note, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@contractId, @PaymentScheduleId, @customerId, @Amount, @Currency, @TransactionAt, 'BANK_TRANSFER', @ReferenceNo, @source, @ExternalTransactionId,
  'PENDING_CONFIRMATION', @note, @userId)",
            new { contractId = contract.Id, r.PaymentScheduleId, customerId = contract.CustomerId, bt.Amount, bt.Currency, bt.TransactionAt, bt.ReferenceNo,
                source = bt.Source == BankTransactionSources.Import ? PaymentSources.BankImport : PaymentSources.BankWebhook,
                bt.ExternalTransactionId, note = r.Note ?? bt.Description, userId = _user.UserId }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.BankTransactions SET Status='RESOLVED', ContractId=@contractId, PaymentId=@paymentId, ResolvedAt=SYSUTCDATETIME(), ResolvedBy=@userId,
  MatchNote=CONCAT(MatchNote, N' | Ghép thủ công') WHERE Id=@id", new { id, contractId = contract.Id, paymentId, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "BANK_TRANSACTION_MATCHED", SalesEntityTypes.BankTransaction, id, new { bt.Status }, new { contractId = contract.Id, paymentId }, ct);
        var dto = await LoadAsync(conn, tx, paymentId, ct, applyScope: false);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.PaymentRecorded, SalesEntityTypes.Payment, paymentId,
            await PaymentPayloadAsync(conn, tx, dto, contract, ct)), ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<BankTransactionDto> IgnoreBankTransactionAsync(long id, string? reason, CancellationToken ct = default)
    {
        new Validator().Required("reason", reason, 450).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var bt = await LoadBankTransactionAsync(conn, tx, id, ct);
        if (bt.Status != BankTransactionStatuses.Unmatched)
            throw new BusinessRuleException("invalid_status_transition", $"Only UNMATCHED bank transactions can be ignored (current: {bt.Status}).");
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.BankTransactions SET Status='IGNORED', MatchNote=@reason, ResolvedAt=SYSUTCDATETIME(), ResolvedBy=@userId WHERE Id=@id",
            new { id, reason = reason!.Trim(), userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "BANK_TRANSACTION_IGNORED", SalesEntityTypes.BankTransaction, id, new { bt.Status }, new { reason }, ct);
        var dto = await LoadBankTransactionAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return dto;
    }
}
