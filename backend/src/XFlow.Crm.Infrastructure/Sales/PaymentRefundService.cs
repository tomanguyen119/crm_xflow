using System.Data;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed class PaymentRefundDto : VersionedDto
{
    public long Id { get; set; }
    public long PaymentId { get; set; }
    public string PaymentCode { get; set; } = "";
    public long ContractId { get; set; }
    public string ContractCode { get; set; } = "";
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "VND";
    public string Reason { get; set; } = "";
    public string Method { get; set; } = "";
    /// <summary>Calendar date (Vietnam) the money went back / was offset.</summary>
    public DateTime RefundedAt { get; set; }
    public string? Reference { get; set; }
    public string Status { get; set; } = "";
    public long RequestedBy { get; set; }
    public string? RequestedByName { get; set; }
    public DateTime RequestedAt { get; set; }
    public long? DecidedBy { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
}

public sealed record RequestRefundRequest(decimal Amount, string? Reason, string? Method, DateTime? RefundedAt, string? Reference);
public sealed record RefundDecisionRequest(string? Note);
public sealed record RefundQuery(string? Status, long? ContractId, long? PaymentId);

// ------------------------------ Service ------------------------------
public interface IPaymentRefundService
{
    Task<PaymentRefundDto> RequestAsync(long paymentId, RequestRefundRequest r, CancellationToken ct = default);
    Task<PaymentRefundDto> ApproveAsync(long refundId, string? note, CancellationToken ct = default);
    Task<PaymentRefundDto> RejectAsync(long refundId, string? note, CancellationToken ct = default);
    Task<PaymentRefundDto> CancelAsync(long refundId, string? note, CancellationToken ct = default);
    Task<PagedResult<PaymentRefundDto>> ListAsync(RefundQuery q, PageRequest page, CancellationToken ct = default);
    Task<PaymentRefundDto> GetAsync(long refundId, CancellationToken ct = default);
}

/// <summary>
/// Refunds / reversals of CONFIRMED payments. Request (payments.record) → approve or reject (payments.confirm, approver ≠ requester).
/// Approval runs in one transaction with the same lock order as payment recording (contract, then the payment and the refund
/// rows, then the installments): the payment's allocation is reversed (latest installment first), the payment gets
/// RefundedAmount / status REFUNDED, payment.refunded is published, and a deployment condition that is no longer met is
/// flagged (contract.deployment_condition_lost). Every request and approval checks that confirmed + pending refunds never
/// exceed the payment amount; the contract lock serialises concurrent requests and approvals on the same payment.
/// </summary>
public sealed class PaymentRefundService : IPaymentRefundService
{
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IServiceProvider _sp;
    private readonly ILogger<PaymentRefundService> _log;

    public PaymentRefundService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user, IClock clock, IServiceProvider sp,
        ILogger<PaymentRefundService> log)
    { _db = db; _audit = audit; _events = events; _user = user; _clock = clock; _sp = sp; _log = log; }

    internal const string Columns = @"r.Id, r.PaymentId, p.Code AS PaymentCode, r.ContractId, c.Code AS ContractCode, c.CustomerId, cu.Name AS CustomerName,
r.Amount, p.Currency, r.Reason, r.Method, CAST(r.RefundedAt AS DATETIME2) AS RefundedAt, r.Reference, r.Status, r.RequestedBy, rb.FullName AS RequestedByName,
r.RequestedAt, r.DecidedBy, db.FullName AS DecidedByName, r.DecidedAt, r.DecisionNote, r.RowVersion AS RowVersionRaw";

    internal const string From = @"sales.PaymentRefunds r
JOIN sales.Payments p ON p.Id = r.PaymentId
JOIN sales.Contracts c ON c.Id = r.ContractId
JOIN crm.Customers cu ON cu.Id = c.CustomerId
LEFT JOIN sec.Users rb ON rb.Id = r.RequestedBy
LEFT JOIN sec.Users db ON db.Id = r.DecidedBy";

    private static readonly Dictionary<string, string> Sort = new()
    {
        ["requestedat"] = "r.RequestedAt", ["refundedat"] = "r.RefundedAt", ["amount"] = "r.Amount", ["status"] = "r.Status", ["customername"] = "cu.Name"
    };

    /// <summary>Refunds of one payment, newest first (no scope check: the caller already loaded the payment within scope).</summary>
    internal static async Task<List<PaymentRefundDto>> ListForPaymentAsync(IDbConnection conn, IDbTransaction? tx, long paymentId, CancellationToken ct) =>
        (await conn.QueryAsync<PaymentRefundDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE r.PaymentId=@paymentId ORDER BY r.RequestedAt DESC, r.Id DESC", new { paymentId }, tx, cancellationToken: ct))).ToList();

    public async Task<PagedResult<PaymentRefundDto>> ListAsync(RefundQuery q, PageRequest page, CancellationToken ct = default)
    {
        if (q.Status is not null && !RefundStatuses.All.Contains(q.Status))
            throw ValidationException.For("status", $"status must be one of: {string.Join(", ", RefundStatuses.All)}.");
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        var where = $"c.IsDeleted=0 AND p.IsDeleted=0 AND {scope}";
        if (q.Status is not null) { where += " AND r.Status=@status"; p.Add("status", q.Status); }
        if (q.ContractId is not null) { where += " AND r.ContractId=@contractId"; p.Add("contractId", q.ContractId); }
        if (q.PaymentId is not null) { where += " AND r.PaymentId=@paymentId"; p.Add("paymentId", q.PaymentId); }
        if (!string.IsNullOrWhiteSpace(page.Search))
        { where += " AND (p.Code LIKE @s OR c.Code LIKE @s OR cu.Name LIKE @s OR r.Reference LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {From} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<PaymentRefundDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE {where} {SqlSort.OrderBy(page, Sort, "r.RequestedAt")}, r.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<PaymentRefundDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<PaymentRefundDto> GetAsync(long refundId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, refundId, true, ct);
    }

    private async Task<PaymentRefundDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long refundId, bool applyScope, CancellationToken ct)
    {
        var (scope, p) = applyScope ? DataScopeFilter.For(_user, "c.OwnerUserId") : ("1=1", new DynamicParameters());
        p.Add("refundId", refundId);
        return await conn.QuerySingleOrDefaultAsync<PaymentRefundDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE r.Id=@refundId AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("PaymentRefund", refundId);
    }

    private sealed class PaymentRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public long ContractId { get; set; }
        public decimal Amount { get; set; }
        public decimal RefundedAmount { get; set; }
        public string Currency { get; set; } = "";
        public string Status { get; set; } = "";
        public DateTime PaidAt { get; set; }
    }

    private sealed class ContractLock
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public long CustomerId { get; set; }
        public long? OwnerUserId { get; set; }
    }

    /// <summary>Contract row first (UPDLOCK, within the caller's data scope → else 404), then the payment row.</summary>
    private async Task<(ContractLock Contract, PaymentRow Payment)> LockContractAndPaymentAsync(IDbConnection conn, IDbTransaction tx, long paymentId,
        CancellationToken ct)
    {
        var contractId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT ContractId FROM sales.Payments WHERE Id=@paymentId AND IsDeleted=0", new { paymentId }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Payment", paymentId);
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("contractId", contractId);
        var contract = await conn.QuerySingleOrDefaultAsync<ContractLock>(new CommandDefinition(
            $"SELECT c.Id, c.Code, c.CustomerId, c.OwnerUserId FROM sales.Contracts c WITH (UPDLOCK, ROWLOCK) WHERE c.Id=@contractId AND c.IsDeleted=0 AND {scope}",
            p, tx, cancellationToken: ct)) ?? throw new NotFoundException("Payment", paymentId);
        var payment = await conn.QuerySingleAsync<PaymentRow>(new CommandDefinition(@"
SELECT Id, Code, ContractId, Amount, RefundedAmount, Currency, Status, PaidAt FROM sales.Payments WITH (UPDLOCK, ROWLOCK) WHERE Id=@paymentId",
            new { paymentId }, tx, cancellationToken: ct));
        return (contract, payment);
    }

    /// <summary>Confirmed + pending refunds of the payment (rows locked by the contract lock already held).</summary>
    private static Task<decimal> CommittedRefundsAsync(IDbConnection conn, IDbTransaction tx, long paymentId, CancellationToken ct) =>
        conn.ExecuteScalarAsync<decimal>(new CommandDefinition(
            "SELECT COALESCE(SUM(Amount),0) FROM sales.PaymentRefunds WHERE PaymentId=@paymentId AND Status IN ('PENDING_APPROVAL','CONFIRMED')",
            new { paymentId }, tx, cancellationToken: ct));

    public async Task<PaymentRefundDto> RequestAsync(long paymentId, RequestRefundRequest r, CancellationToken ct = default)
    {
        var today = VietnamTime.Today(_clock);
        new Validator()
            .When(r.Amount <= 0, "amount", "amount must be greater than 0.")
            .When(r.Amount > 0 && decimal.Truncate(r.Amount) != r.Amount, "amount", "amount must be a whole number of VND.")
            .Required("reason", r.Reason, 1000)
            .OneOf("method", r.Method, RefundMethods.All)
            .When(r.RefundedAt is null, "refundedAt", "refundedAt is required.")
            .When(r.RefundedAt is not null && r.RefundedAt.Value.Date > today, "refundedAt", "refundedAt cannot be in the future.")
            .Max("reference", r.Reference, 100).ThrowIfInvalid();
        if (_user.UserId is null) throw new ForbiddenException("A refund must be requested by a signed-in user.");

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (contract, payment) = await LockContractAndPaymentAsync(conn, tx, paymentId, ct);
        if (payment.Status != PaymentStatuses.Confirmed)
            throw new BusinessRuleException("payment_not_refundable", $"Only CONFIRMED payments can be refunded (current: {payment.Status}).");
        if (r.RefundedAt!.Value.Date < VietnamTime.Today(payment.PaidAt))
            throw ValidationException.For("refundedAt", "refundedAt cannot be before the payment date.");
        var committed = await CommittedRefundsAsync(conn, tx, paymentId, ct);
        var refundable = payment.Amount - committed;
        if (r.Amount > refundable)
            throw new BusinessRuleException("refund_exceeds_payment",
                $"Refund {r.Amount:0.##} exceeds what is left of payment {payment.Code}: {payment.Amount:0.##} minus confirmed and pending refunds {committed:0.##} = {refundable:0.##}.");

        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.PaymentRefunds (PaymentId, ContractId, Amount, Reason, Method, RefundedAt, Reference, Status, RequestedBy, RequestedAt)
OUTPUT INSERTED.Id
VALUES (@paymentId, @contractId, @Amount, @reason, @Method, @refundedAt, @reference, 'PENDING_APPROVAL', @userId, @now)",
            new { paymentId, contractId = contract.Id, r.Amount, reason = r.Reason!.Trim(), r.Method, refundedAt = r.RefundedAt.Value.Date,
                reference = string.IsNullOrWhiteSpace(r.Reference) ? null : r.Reference.Trim(), userId = _user.UserId, now = _clock.UtcNow }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PAYMENT_REFUND_REQUESTED", SalesEntityTypes.PaymentRefund, id, null,
            new { paymentId, contractId = contract.Id, r.Amount, r.Method, refundedAt = r.RefundedAt.Value.ToString("yyyy-MM-dd"), r.Reference, r.Reason }, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.PaymentRefundRequested, SalesEntityTypes.Payment, paymentId,
            await PayloadAsync(conn, tx, dto, contract, payment, null, ct)), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Refund {RefundId} of {Amount} requested on payment {PaymentId} (contract {ContractId}) by {UserId}",
            id, r.Amount, paymentId, contract.Id, _user.UserId);
        return dto;
    }

    /// <summary>Refund row of the request, locked after its contract and payment (same order as everywhere else).</summary>
    private async Task<(ContractLock Contract, PaymentRow Payment, PaymentRefundDto Refund)> LockForDecisionAsync(IDbConnection conn, IDbTransaction tx,
        long refundId, CancellationToken ct)
    {
        var paymentId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT PaymentId FROM sales.PaymentRefunds WHERE Id=@refundId", new { refundId }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("PaymentRefund", refundId);
        (ContractLock Contract, PaymentRow Payment) locked;
        try { locked = await LockContractAndPaymentAsync(conn, tx, paymentId, ct); }
        catch (NotFoundException) { throw new NotFoundException("PaymentRefund", refundId); }
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.PaymentRefunds WITH (UPDLOCK, ROWLOCK) WHERE Id=@refundId",
            new { refundId }, tx, cancellationToken: ct));
        var refund = await LoadAsync(conn, tx, refundId, false, ct);
        if (refund.Status != RefundStatuses.PendingApproval)
            throw new BusinessRuleException("invalid_status_transition", $"Only refunds awaiting approval can be decided (current: {refund.Status}).");
        return (locked.Contract, locked.Payment, refund);
    }

    public async Task<PaymentRefundDto> ApproveAsync(long refundId, string? note, CancellationToken ct = default)
    {
        new Validator().Max("note", note, 1000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (contract, payment, refund) = await LockForDecisionAsync(conn, tx, refundId, ct);
        if (_user.UserId is null || refund.RequestedBy == _user.UserId)
            throw new ForbiddenException("separation_of_duties", "Separation of duties: a refund must be approved by someone other than the person who requested it.");
        if (payment.Status != PaymentStatuses.Confirmed)
            throw new BusinessRuleException("payment_not_refundable", $"Only CONFIRMED payments can be refunded (current: {payment.Status}).");
        if (payment.RefundedAmount + refund.Amount > payment.Amount)
            throw new BusinessRuleException("refund_exceeds_payment",
                $"Refund {refund.Amount:0.##} exceeds what is left of payment {payment.Code} ({payment.Amount - payment.RefundedAmount:0.##}).");

        // reverse the payment's allocation: installments locked after the contract (same order as record / confirm)
        var schedules = (await conn.QueryAsync<ScheduleBalance>(new CommandDefinition(@"
SELECT Id, InstallmentNo, Amount, PaidAmount, Status FROM sales.PaymentSchedules WITH (UPDLOCK, ROWLOCK)
WHERE ContractId=@contractId ORDER BY InstallmentNo", new { contractId = contract.Id }, tx, cancellationToken: ct))).ToList();
        var allocations = (await conn.QueryAsync<AllocationBalance>(new CommandDefinition(@"
SELECT PaymentScheduleId AS ScheduleId, Amount AS Allocated, RefundedAmount AS Refunded FROM sales.PaymentAllocations WITH (UPDLOCK, ROWLOCK)
WHERE PaymentId=@paymentId", new { paymentId = payment.Id }, tx, cancellationToken: ct))).ToList();
        var plan = RefundAllocator.Reverse(schedules, allocations, refund.Amount);
        foreach (var s in plan.Schedules)
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE sales.PaymentSchedules SET PaidAmount=@NewPaidAmount, Status=@NewStatus, UpdatedAt=SYSUTCDATETIME() WHERE Id=@ScheduleId",
                s, tx, cancellationToken: ct));
        foreach (var (scheduleId, amount) in plan.AllocationReductions)
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE sales.PaymentAllocations SET RefundedAmount=RefundedAmount+@amount WHERE PaymentId=@paymentId AND PaymentScheduleId=@scheduleId",
                new { amount, paymentId = payment.Id, scheduleId }, tx, cancellationToken: ct));
        // payments without allocation history (imported data): keep a record of what was reversed from each installment
        foreach (var (scheduleId, amount) in plan.UnallocatedReversals)
            await conn.ExecuteAsync(new CommandDefinition(@"
MERGE sales.PaymentAllocations WITH (HOLDLOCK) AS t
USING (SELECT @paymentId AS PaymentId, @scheduleId AS PaymentScheduleId) AS s ON t.PaymentId = s.PaymentId AND t.PaymentScheduleId = s.PaymentScheduleId
WHEN MATCHED THEN UPDATE SET Amount = t.Amount + @amount, RefundedAmount = t.RefundedAmount + @amount
WHEN NOT MATCHED THEN INSERT (PaymentId, PaymentScheduleId, Amount, RefundedAmount) VALUES (@paymentId, @scheduleId, @amount, @amount);",
                new { amount, paymentId = payment.Id, scheduleId }, tx, cancellationToken: ct));

        var newRefunded = payment.RefundedAmount + refund.Amount;
        var fully = newRefunded >= payment.Amount;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Payments SET RefundedAmount=@newRefunded, Status=@status, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@paymentId",
            new { newRefunded, status = fully ? PaymentStatuses.Refunded : PaymentStatuses.Confirmed, userId = _user.UserId, paymentId = payment.Id },
            tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.PaymentRefunds SET Status='CONFIRMED', DecidedBy=@userId, DecidedAt=@now, DecisionNote=@note WHERE Id=@refundId",
            new { refundId, userId = _user.UserId, now = _clock.UtcNow, note = string.IsNullOrWhiteSpace(note) ? null : note.Trim() }, tx, cancellationToken: ct));

        await _audit.WriteAsync(conn, tx, "PAYMENT_REFUND_APPROVED", SalesEntityTypes.PaymentRefund, refundId, new { refund.Status },
            new { Status = RefundStatuses.Confirmed, note, reversals = plan.Schedules }, ct);
        await _audit.WriteAsync(conn, tx, "PAYMENT_REFUNDED", SalesEntityTypes.Payment, payment.Id,
            new { payment.Status, payment.RefundedAmount }, new { Status = fully ? PaymentStatuses.Refunded : PaymentStatuses.Confirmed, RefundedAmount = newRefunded, refundId }, ct);
        var dto = await LoadAsync(conn, tx, refundId, false, ct);
        payment.RefundedAmount = newRefunded;
        payment.Status = fully ? PaymentStatuses.Refunded : PaymentStatuses.Confirmed;
        await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.PaymentRefunded, SalesEntityTypes.Payment, payment.Id,
            await PayloadAsync(conn, tx, dto, contract, payment, new { fullyRefunded = fully, reversals = plan.Schedules }, ct)), ct);
        var lost = await ContractDeployment.CheckConditionLostAsync(conn, tx, _events, _audit, _sp.GetService<INotificationWriter>(), contract.Id,
            new { reason = "payment.refunded", paymentId = payment.Id, paymentCode = payment.Code, refundId, amount = refund.Amount }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Refund {RefundId} of {Amount} on payment {PaymentId} approved by {UserId}; fully refunded {Fully}; deployment condition lost {Lost}",
            refundId, refund.Amount, payment.Id, _user.UserId, fully, lost);
        return dto;
    }

    public async Task<PaymentRefundDto> RejectAsync(long refundId, string? note, CancellationToken ct = default)
    {
        new Validator().Required("note", note, 1000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (contract, payment, refund) = await LockForDecisionAsync(conn, tx, refundId, ct);
        if (_user.UserId is null || refund.RequestedBy == _user.UserId)
            throw new ForbiddenException("separation_of_duties",
                "Separation of duties: a refund must be rejected by someone other than the person who requested it; the requester can cancel it instead.");
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.PaymentRefunds SET Status='REJECTED', DecidedBy=@userId, DecidedAt=@now, DecisionNote=@note WHERE Id=@refundId",
            new { refundId, userId = _user.UserId, now = _clock.UtcNow, note = note!.Trim() }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PAYMENT_REFUND_REJECTED", SalesEntityTypes.PaymentRefund, refundId, new { refund.Status },
            new { Status = RefundStatuses.Rejected, note }, ct);
        var dto = await LoadAsync(conn, tx, refundId, false, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.PaymentRefundRejected, SalesEntityTypes.Payment, payment.Id,
            await PayloadAsync(conn, tx, dto, contract, payment, null, ct)), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Refund {RefundId} on payment {PaymentId} rejected by {UserId}", refundId, payment.Id, _user.UserId);
        return dto;
    }

    /// <summary>The requester withdraws their own pending request. No money moves, so nothing else changes.</summary>
    public async Task<PaymentRefundDto> CancelAsync(long refundId, string? note, CancellationToken ct = default)
    {
        new Validator().Max("note", note, 1000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // the requester must still see the refund within their scope
        await LoadAsync(conn, tx, refundId, true, ct);
        var (_, payment, refund) = await LockForDecisionAsync(conn, tx, refundId, ct);
        if (_user.UserId is null || refund.RequestedBy != _user.UserId)
            throw new ForbiddenException("refund_cancel_not_requester", "Only the person who requested a refund can cancel it.");
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.PaymentRefunds SET Status='CANCELLED', DecidedBy=@userId, DecidedAt=@now, DecisionNote=@note WHERE Id=@refundId",
            new { refundId, userId = _user.UserId, now = _clock.UtcNow, note = string.IsNullOrWhiteSpace(note) ? null : note.Trim() }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PAYMENT_REFUND_CANCELLED", SalesEntityTypes.PaymentRefund, refundId, new { refund.Status },
            new { Status = RefundStatuses.Cancelled, note }, ct);
        var dto = await LoadAsync(conn, tx, refundId, false, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Refund {RefundId} on payment {PaymentId} cancelled by its requester {UserId}", refundId, payment.Id, _user.UserId);
        return dto;
    }

    private static async Task<object> PayloadAsync(IDbConnection conn, IDbTransaction tx, PaymentRefundDto r, ContractLock contract, PaymentRow payment,
        object? extra, CancellationToken ct)
    {
        var customer = await SalesCrmSync.LoadCustomerAsync(conn, tx, contract.CustomerId, ct);
        var fully = payment.Status == PaymentStatuses.Refunded;
        return new
        {
            // flat fields (documented contract of payment.refunded)
            paymentId = payment.Id, refundId = r.Id, contractId = contract.Id, amount = r.Amount, fullyRefunded = fully,
            paymentCode = payment.Code, contractCode = contract.Code, customerName = customer.CustomerName, currency = payment.Currency,
            refund = new { id = r.Id, amount = r.Amount, reason = r.Reason, method = r.Method, refundedAt = r.RefundedAt, reference = r.Reference, status = r.Status,
                requestedBy = r.RequestedBy, decidedBy = r.DecidedBy, decisionNote = r.DecisionNote },
            payment = new { id = payment.Id, code = payment.Code, amount = payment.Amount, refundedAmount = payment.RefundedAmount, status = payment.Status,
                currency = payment.Currency },
            contract = new { id = contract.Id, code = contract.Code, ownerUserId = contract.OwnerUserId, customerId = contract.CustomerId },
            customer = new { id = customer.CustomerId, code = customer.CustomerCode, name = customer.CustomerName, email = customer.CustomerEmail, phone = customer.CustomerPhone },
            extra
        };
    }
}
