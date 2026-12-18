using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed record PaymentProofRequest(long PaymentScheduleId, decimal Amount, DateTime? PaidAt, string? ReferenceNo, string? Note);
public sealed record ProofUpload(string FileName, string? ContentType, long Length, Func<Stream> OpenStream);
public sealed record RecordFromProofRequest(long? PaymentScheduleId, decimal? Amount, string? Method, string? Note);
public sealed record PaymentProofQuery(long? ContractId, string? Status, long? PaymentId);

public sealed class PaymentProofDto
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public string? ContractCode { get; set; }
    public long PaymentScheduleId { get; set; }
    public int InstallmentNo { get; set; }
    public string? InstallmentName { get; set; }
    public long CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "VND";
    public DateTime PaidAt { get; set; }
    public string? ReferenceNo { get; set; }
    public string? Note { get; set; }
    public string Status { get; set; } = "";
    public long? PaymentId { get; set; }
    public string? PaymentCode { get; set; }
    public string? RejectReason { get; set; }
    public string? SubmittedByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public string? ProcessedByName { get; set; }
    public int FileCount { get; set; }
}

public interface IPaymentProofService
{
    /// <summary>Portal: the signed-in customer sends a transfer receipt (1–5 files, virus-scanned) for one of their open installments.</summary>
    Task<PaymentProofDto> SubmitFromPortalAsync(PaymentProofRequest r, IReadOnlyList<ProofUpload> files, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentProofDto>> ListMineAsync(CancellationToken ct = default);
    Task<PagedResult<PaymentProofDto>> ListAsync(PaymentProofQuery q, PageRequest page, CancellationToken ct = default);
    Task<PaymentProofDto> GetAsync(long id, CancellationToken ct = default);
    /// <summary>Staff: records a PENDING_CONFIRMATION payment from the proof through <see cref="IPaymentService.RecordAsync"/> (a second person confirms).</summary>
    Task<PaymentProofDto> RecordPaymentAsync(long id, RecordFromProofRequest r, CancellationToken ct = default);
    Task<PaymentProofDto> RejectAsync(long id, string? reason, CancellationToken ct = default);
}

public sealed class PaymentProofService : IPaymentProofService
{
    public const int MaxFiles = 5;
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IPaymentService _payments;
    private readonly FileService _files;
    private readonly INotificationWriter? _notifier;
    private readonly ILogger<PaymentProofService> _log;

    public PaymentProofService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user, IClock clock, IPaymentService payments,
        FileService files, ILogger<PaymentProofService> log, INotificationWriter? notifier = null)
    { _db = db; _audit = audit; _events = events; _user = user; _clock = clock; _payments = payments; _files = files; _log = log; _notifier = notifier; }

    private const string Columns = @"pp.Id, pp.ContractId, c.Code AS ContractCode, pp.PaymentScheduleId, ps.InstallmentNo, ps.Name AS InstallmentName, pp.CustomerId,
cu.Name AS CustomerName, pp.Amount, c.Currency, pp.PaidAt, pp.ReferenceNo, pp.Note, pp.Status, pp.PaymentId, p.Code AS PaymentCode, pp.RejectReason,
su.FullName AS SubmittedByName, pp.CreatedAt, pp.ProcessedAt, pu.FullName AS ProcessedByName,
(SELECT COUNT(*) FROM core.Files f WHERE f.EntityType='PAYMENT_PROOF' AND f.EntityId=pp.Id AND f.IsDeleted=0) AS FileCount";
    private const string From = @"sales.PaymentProofs pp JOIN sales.Contracts c ON c.Id = pp.ContractId JOIN crm.Customers cu ON cu.Id = pp.CustomerId
JOIN sales.PaymentSchedules ps ON ps.Id = pp.PaymentScheduleId LEFT JOIN sales.Payments p ON p.Id = pp.PaymentId
LEFT JOIN sec.Users su ON su.Id = pp.SubmittedBy LEFT JOIN sec.Users pu ON pu.Id = pp.ProcessedBy";

    private long RequireCustomer() =>
        _user.CustomerId is { } id && _user.Has(ProjectPermissions.PortalAccess)
            ? id
            : throw new ForbiddenException("Chỉ dành cho tài khoản khách hàng / Customer portal accounts only.");

    private sealed record ScheduleRow(long Id, long ContractId, string ContractCode, long CustomerId, string ContractStatus, string Status, decimal Amount, decimal PaidAmount, long? OwnerUserId);

    public async Task<PaymentProofDto> SubmitFromPortalAsync(PaymentProofRequest r, IReadOnlyList<ProofUpload> files, CancellationToken ct = default)
    {
        var customerId = RequireCustomer();
        new Validator().When(r.PaymentScheduleId <= 0, "paymentScheduleId", "paymentScheduleId is required.")
            .When(r.Amount <= 0, "amount", "amount must be greater than 0.")
            .When(decimal.Round(r.Amount, 2) != r.Amount, "amount", "amount supports at most 2 decimals.")
            .When(r.PaidAt is null, "paidAt", "paidAt is required.")
            .When(r.PaidAt is not null && r.PaidAt.Value.ToUniversalTime() > _clock.UtcNow.AddDays(1), "paidAt", "paidAt cannot be in the future.")
            .Max("referenceNo", r.ReferenceNo, 100).Max("note", r.Note, 1000)
            .When(files.Count == 0, "files", "Attach the transfer receipt (at least one file).")
            .When(files.Count > MaxFiles, "files", $"At most {MaxFiles} files.").ThrowIfInvalid();

        long id;
        ScheduleRow? s;
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            s = await conn.QuerySingleOrDefaultAsync<ScheduleRow>(new CommandDefinition(@"
SELECT ps.Id, ps.ContractId, c.Code AS ContractCode, c.CustomerId, c.Status AS ContractStatus, ps.Status, ps.Amount, ps.PaidAmount, c.OwnerUserId
FROM sales.PaymentSchedules ps JOIN sales.Contracts c ON c.Id = ps.ContractId WHERE ps.Id=@PaymentScheduleId AND c.IsDeleted=0",
                new { r.PaymentScheduleId }, tx, cancellationToken: ct));
            // another customer's installment reads as not found
            if (s is null || s.CustomerId != customerId) throw new NotFoundException("PaymentSchedule", r.PaymentScheduleId);
            if (!ContractWorkflow.IsPayable(s.ContractStatus) || s.Status is not (ScheduleStatuses.Pending or ScheduleStatuses.Partial))
                throw new BusinessRuleException("installment_not_open", "This installment is not open for payment.");
            if (r.Amount > s.Amount - s.PaidAmount)
                throw new BusinessRuleException("overpayment", $"The amount exceeds the outstanding amount of the installment ({s.Amount - s.PaidAmount:0.##}).");
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.PaymentProofs (ContractId, PaymentScheduleId, CustomerId, Amount, PaidAt, ReferenceNo, Note, SubmittedBy)
OUTPUT INSERTED.Id VALUES (@ContractId, @scheduleId, @customerId, @Amount, @paidAt, @ref, @note, @userId)",
                new { s.ContractId, scheduleId = s.Id, customerId, r.Amount, paidAt = r.PaidAt!.Value.ToUniversalTime(),
                    @ref = string.IsNullOrWhiteSpace(r.ReferenceNo) ? null : r.ReferenceNo.Trim(), note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(),
                    userId = _user.UserId }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }

        try
        {
            foreach (var f in files)
                await _files.UploadAsync(new FileUploadCommand(SalesDocumentEntityTypes.PaymentProof, id, "PAYMENT_PROOF", f.FileName, f.ContentType, f.Length,
                    f.OpenStream, null, true), ct);
        }
        catch
        {
            // a refused file (type, size, virus) discards the whole submission
            await using var c0 = await _db.OpenAsync(CancellationToken.None);
            await c0.ExecuteAsync(new CommandDefinition("UPDATE sales.PaymentProofs SET IsDeleted=1 WHERE Id=@id", new { id }, cancellationToken: CancellationToken.None));
            await c0.ExecuteAsync(new CommandDefinition("UPDATE core.Files SET IsDeleted=1 WHERE EntityType='PAYMENT_PROOF' AND EntityId=@id", new { id }, cancellationToken: CancellationToken.None));
            throw;
        }

        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await _audit.WriteAsync(conn, tx, "PAYMENT_PROOF_SUBMITTED", SalesDocumentEntityTypes.PaymentProof, id, null,
                new { s.ContractId, paymentScheduleId = s.Id, r.Amount, r.PaidAt, r.ReferenceNo, files = files.Count }, ct);
            var customerName = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Name FROM crm.Customers WHERE Id=@customerId", new { customerId }, tx, cancellationToken: ct));
            await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesDocumentEvents.PaymentProofSubmitted, SalesEntityTypes.Contract, s.ContractId, new
            {
                contract = new { id = s.ContractId, code = s.ContractCode, ownerUserId = s.OwnerUserId },
                proof = new { id, paymentScheduleId = s.Id, amount = r.Amount, paidAt = r.PaidAt, referenceNo = r.ReferenceNo },
                customer = new { id = customerId, name = customerName }, contractCode = s.ContractCode, customerName
            }), ct);
            if (s.OwnerUserId is not null && _notifier is not null)
                await _notifier.NotifyAsync(conn, tx, s.OwnerUserId.Value, "PAYMENT_PROOF_SUBMITTED",
                    $"{customerName} gửi chứng từ thanh toán hợp đồng {s.ContractCode}",
                    $"Số tiền {QuotationPdfRenderer.FormatMoney(r.Amount, "VND", "vi")}{(string.IsNullOrWhiteSpace(r.ReferenceNo) ? "" : $", tham chiếu {r.ReferenceNo}")}. Kiểm tra và ghi nhận thanh toán.",
                    $"/contracts/{s.ContractId}", SalesEntityTypes.Contract, s.ContractId, ct);
            await tx.CommitAsync(ct);
        }
        _log.LogInformation("Payment proof {ProofId} submitted from the portal for installment {ScheduleId} by {UserId}", id, s.Id, _user.UserId);
        await using var c2 = await _db.OpenAsync(ct);
        return await LoadAsync(c2, null, id, "1=1", new DynamicParameters(), ct);
    }

    private static async Task<PaymentProofDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, string scope, DynamicParameters p, CancellationToken ct)
    {
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<PaymentProofDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE pp.Id=@id AND pp.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("PaymentProof", id);
    }

    public async Task<IReadOnlyList<PaymentProofDto>> ListMineAsync(CancellationToken ct = default)
    {
        var customerId = RequireCustomer();
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<PaymentProofDto>(new CommandDefinition(
            $"SELECT TOP 200 {Columns} FROM {From} WHERE pp.CustomerId=@customerId AND pp.IsDeleted=0 ORDER BY pp.Id DESC", new { customerId }, cancellationToken: ct))).ToList();
    }

    public async Task<PagedResult<PaymentProofDto>> ListAsync(PaymentProofQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        var where = $"pp.IsDeleted=0 AND {scope}";
        if (q.ContractId is not null) { where += " AND pp.ContractId=@contractId"; p.Add("contractId", q.ContractId); }
        if (q.PaymentId is not null) { where += " AND pp.PaymentId=@paymentId"; p.Add("paymentId", q.PaymentId); }
        if (!string.IsNullOrWhiteSpace(q.Status)) { where += " AND pp.Status=@status"; p.Add("status", q.Status); }
        if (!string.IsNullOrWhiteSpace(page.Search))
        { where += " AND (c.Code LIKE @s OR cu.Name LIKE @s OR pp.ReferenceNo LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {From} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<PaymentProofDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE {where} ORDER BY pp.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<PaymentProofDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<PaymentProofDto> GetAsync(long id, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, id, scope, p, ct);
    }

    public async Task<PaymentProofDto> RecordPaymentAsync(long id, RecordFromProofRequest r, CancellationToken ct = default)
    {
        new Validator().When(r.Amount is <= 0, "amount", "amount must be greater than 0.").Max("note", r.Note, 1000).ThrowIfInvalid();
        PaymentProofDto proof;
        // claim the proof first (SUBMITTED → RECORDED) so two people cannot record it twice
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
            await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.PaymentProofs WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
            proof = await LoadAsync(conn, tx, id, scope, p, ct);
            if (proof.Status != PaymentProofStatuses.Submitted)
                throw new BusinessRuleException("invalid_status_transition", $"Only submitted proofs can be recorded (current: {proof.Status}).");
            await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.PaymentProofs SET Status='RECORDED', ProcessedAt=SYSUTCDATETIME(), ProcessedBy=@userId WHERE Id=@id",
                new { id, userId = _user.UserId }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
        PaymentDto payment;
        try
        {
            var note = string.IsNullOrWhiteSpace(r.Note) ? $"Theo chứng từ khách gửi #{proof.Id}{(proof.Note is null ? "" : ": " + proof.Note)}" : r.Note.Trim();
            payment = await _payments.RecordAsync(new RecordPaymentRequest(proof.ContractId, r.PaymentScheduleId ?? proof.PaymentScheduleId, r.Amount ?? proof.Amount,
                proof.PaidAt, r.Method ?? PaymentMethods.BankTransfer, proof.ReferenceNo, note.Length > 1000 ? note[..1000] : note), ct);
        }
        catch
        {
            await using var c0 = await _db.OpenAsync(CancellationToken.None);
            await c0.ExecuteAsync(new CommandDefinition("UPDATE sales.PaymentProofs SET Status='SUBMITTED', ProcessedAt=NULL, ProcessedBy=NULL WHERE Id=@id AND PaymentId IS NULL",
                new { id }, cancellationToken: CancellationToken.None));
            throw;
        }
        await using var conn2 = await _db.OpenAsync(ct);
        await using var tx2 = await conn2.BeginTransactionAsync(ct);
        await conn2.ExecuteAsync(new CommandDefinition("UPDATE sales.PaymentProofs SET PaymentId=@pid WHERE Id=@id", new { id, pid = payment.Id }, tx2, cancellationToken: ct));
        await _audit.WriteAsync(conn2, tx2, "PAYMENT_PROOF_RECORDED", SalesDocumentEntityTypes.PaymentProof, id, new { proof.Status },
            new { Status = PaymentProofStatuses.Recorded, paymentId = payment.Id, payment.Amount }, ct);
        await _audit.WriteAsync(conn2, tx2, "PAYMENT_PROOF_LINKED", SalesEntityTypes.Payment, payment.Id, null, new { proofId = id }, ct);
        await tx2.CommitAsync(ct);
        _log.LogInformation("Payment {PaymentId} recorded from proof {ProofId} by {UserId}", payment.Id, id, _user.UserId);
        return await LoadAsync(conn2, null, id, "1=1", new DynamicParameters(), ct);
    }

    public async Task<PaymentProofDto> RejectAsync(long id, string? reason, CancellationToken ct = default)
    {
        new Validator().Required("reason", reason, 500).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.PaymentProofs WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var proof = await LoadAsync(conn, tx, id, scope, p, ct);
        if (proof.Status != PaymentProofStatuses.Submitted)
            throw new BusinessRuleException("invalid_status_transition", $"Only submitted proofs can be rejected (current: {proof.Status}).");
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.PaymentProofs SET Status='REJECTED', RejectReason=@reason, ProcessedAt=SYSUTCDATETIME(), ProcessedBy=@userId WHERE Id=@id",
            new { id, reason = reason!.Trim(), userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "PAYMENT_PROOF_REJECTED", SalesDocumentEntityTypes.PaymentProof, id, new { proof.Status }, new { Status = PaymentProofStatuses.Rejected, reason }, ct);
        var submitter = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT SubmittedBy FROM sales.PaymentProofs WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        if (submitter is not null && _notifier is not null)
            await _notifier.NotifyAsync(conn, tx, submitter.Value, "PAYMENT_PROOF_REJECTED", $"Chứng từ thanh toán hợp đồng {proof.ContractCode} chưa được chấp nhận",
                reason!.Trim(), "/portal", SalesDocumentEntityTypes.PaymentProof, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Payment proof {ProofId} rejected by {UserId}", id, _user.UserId);
        return await LoadAsync(conn, null, id, "1=1", new DynamicParameters(), ct);
    }
}
