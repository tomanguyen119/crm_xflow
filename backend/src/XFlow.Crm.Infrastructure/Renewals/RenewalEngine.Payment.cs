using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Infrastructure.Renewals;

/// <summary>Payment state of a renewal contract: installments (non-cancelled) and confirmed payments.</summary>
public sealed class RenewalPaymentState
{
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public int InstallmentCount { get; set; }
    public int PaidInstallmentCount { get; set; }
    public DateTime? NextDueDate { get; set; }

    /// <summary>Fully paid: every installment PAID, or (no installment schedule) confirmed payments cover a positive contract total.</summary>
    public bool FullyPaid => InstallmentCount > 0 ? PaidInstallmentCount == InstallmentCount : TotalAmount > 0 && PaidAmount >= TotalAmount;
}

/// <summary>
/// Renewal payment tracking (cases with ExtendOn = PAYMENT): acceptance / signature moves the case to AWAITING_PAYMENT,
/// the term is extended (WinAsync) once the renewal contract is fully paid.
/// </summary>
public sealed partial class RenewalEngine
{
    private static readonly JsonSerializerOptions SettingsJson = new(JsonSerializerDefaults.Web);
    private sealed record ExtensionSetting(string? ExtendOn);

    /// <summary>The configured extension trigger for new cases (core.Settings renewals.extension); the default when missing / invalid.</summary>
    public static async Task<string> LoadExtendOnAsync(IDbConnection conn, IDbTransaction? tx, CancellationToken ct, ILogger? log = null)
    {
        var json = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ValueJson FROM core.Settings WHERE [Key]=@k", new { k = RenewalExtendOn.SettingsKey }, tx, cancellationToken: ct));
        return ParseExtendOn(json, log);
    }

    internal static string ParseExtendOn(string? json, ILogger? log = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return RenewalExtendOn.Default;
        try
        {
            var v = JsonSerializer.Deserialize<ExtensionSetting>(json, SettingsJson)?.ExtendOn?.ToUpperInvariant();
            if (v is not null && RenewalExtendOn.All.Contains(v)) return v;
        }
        catch (JsonException ex)
        {
            log?.LogWarning(ex, "Invalid {Key} setting; extending renewals on {Default}", RenewalExtendOn.SettingsKey, RenewalExtendOn.Default);
            return RenewalExtendOn.Default;
        }
        log?.LogWarning("Invalid {Key} setting; extending renewals on {Default}", RenewalExtendOn.SettingsKey, RenewalExtendOn.Default);
        return RenewalExtendOn.Default;
    }

    public static Task<RenewalPaymentState?> PaymentStateAsync(IDbConnection conn, IDbTransaction? tx, long contractId, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<RenewalPaymentState?>(new CommandDefinition(@"
SELECT c.TotalAmount,
  (SELECT COALESCE(SUM(p.Amount), 0) FROM sales.Payments p WHERE p.ContractId = c.Id AND p.Status = 'CONFIRMED' AND p.IsDeleted = 0) AS PaidAmount,
  (SELECT COUNT(*) FROM sales.PaymentSchedules s WHERE s.ContractId = c.Id AND s.Status <> 'CANCELLED') AS InstallmentCount,
  (SELECT COUNT(*) FROM sales.PaymentSchedules s WHERE s.ContractId = c.Id AND s.Status = 'PAID') AS PaidInstallmentCount,
  (SELECT MIN(s.DueDate) FROM sales.PaymentSchedules s WHERE s.ContractId = c.Id AND s.Status IN ('PENDING','PARTIAL')) AS NextDueDate
FROM sales.Contracts c WHERE c.Id = @contractId", new { contractId }, tx, cancellationToken: ct));

    private sealed class AcceptState
    {
        public string Code { get; set; } = "";
        public string Status { get; set; } = "";
        public string ExtendOn { get; set; } = "";
        public long? OwnerUserId { get; set; }
        public long? RenewalContractId { get; set; }
    }

    /// <summary>
    /// The customer accepted the renewal quotation or signed the renewal contract. ACCEPTANCE cases are won right away (term extended);
    /// PAYMENT cases move to AWAITING_PAYMENT (linking the renewal contract) and are won only once that contract is fully paid.
    /// Idempotent. Returns true when the case was won by this call.
    /// </summary>
    public async Task<bool> AcceptAsync(IDbConnection conn, IDbTransaction tx, long caseId, long? quotationId, long? renewalContractId, string trigger,
        CancellationToken ct)
    {
        var rc = await conn.QuerySingleAsync<AcceptState>(new CommandDefinition(
            "SELECT Code, Status, ExtendOn, OwnerUserId, RenewalContractId FROM sales.RenewalCases WITH (UPDLOCK, ROWLOCK) WHERE Id=@caseId",
            new { caseId }, tx, cancellationToken: ct));
        if (rc.ExtendOn == RenewalExtendOn.Acceptance || rc.Status == RenewalStatuses.Won)
            return await WinAsync(conn, tx, caseId, quotationId, renewalContractId, trigger, ct);

        var contractId = rc.RenewalContractId ?? renewalContractId;
        if (rc.Status != RenewalStatuses.AwaitingPayment)
        {
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET Status='AWAITING_PAYMENT', AcceptedAt=COALESCE(AcceptedAt, SYSUTCDATETIME()), QuotationId=COALESCE(QuotationId, @quotationId),
  RenewalContractId=COALESCE(RenewalContractId, @renewalContractId), LostReason=NULL, ClosedAt=NULL, ClosedBy=NULL, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@caseId", new { caseId, quotationId, renewalContractId, uid = _user.UserId }, tx, cancellationToken: ct));
            await LogAsync(conn, tx, caseId, RenewalLogTypes.Accepted, $"{trigger}. Chờ thanh toán để gia hạn", rc.Status, RenewalStatuses.AwaitingPayment,
                quotationId: quotationId, ct: ct);
            await _audit.WriteAsync(conn, tx, "RENEWAL_CASE_ACCEPTED", RenewalEntityTypes.RenewalCase, caseId, new { rc.Status },
                new { Status = RenewalStatuses.AwaitingPayment, quotationId, renewalContractId = contractId, trigger }, ct);
            if (rc.OwnerUserId is { } owner)
                await _notifier.NotifyAsync(conn, tx, owner, "RENEWAL_AWAITING_PAYMENT", $"Chờ thanh toán gia hạn {rc.Code}",
                    $"{trigger}. Thời hạn dịch vụ được gia hạn khi hợp đồng gia hạn được thanh toán đủ.", $"/renewals?case={caseId}",
                    RenewalEntityTypes.RenewalCase, caseId, ct);
            _log.LogInformation("Renewal case {CaseId} accepted ({Trigger}); awaiting payment", caseId, trigger);
        }
        else if (renewalContractId is not null && rc.RenewalContractId is null)
        {
            await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.RenewalCases SET RenewalContractId=@renewalContractId, UpdatedAt=SYSUTCDATETIME() WHERE Id=@caseId",
                new { caseId, renewalContractId }, tx, cancellationToken: ct));
            await LogAsync(conn, tx, caseId, RenewalLogTypes.System, trigger, ct: ct);
        }
        return contractId is not null && await SettleAsync(conn, tx, caseId, contractId.Value, false, ct);
    }

    /// <summary>
    /// Checks the payments of the renewal contract of an AWAITING_PAYMENT case: fully paid → WON (term extended);
    /// otherwise, when <paramref name="logProgress"/>, records the payment progress on the case. Returns true when won.
    /// </summary>
    public async Task<bool> SettleAsync(IDbConnection conn, IDbTransaction tx, long caseId, long contractId, bool logProgress, CancellationToken ct)
    {
        var status = await conn.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT Status FROM sales.RenewalCases WITH (UPDLOCK, ROWLOCK) WHERE Id=@caseId", new { caseId }, tx, cancellationToken: ct));
        if (status != RenewalStatuses.AwaitingPayment) return false;
        var state = await PaymentStateAsync(conn, tx, contractId, ct);
        if (state is null) return false;
        var code = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM sales.Contracts WHERE Id=@contractId", new { contractId }, tx, cancellationToken: ct));
        if (state.FullyPaid)
            return await WinAsync(conn, tx, caseId, null, contractId, $"Đã thanh toán đủ hợp đồng gia hạn {code}", ct);
        if (logProgress)
        {
            var progress = state.InstallmentCount > 0
                ? $"Hợp đồng {code}: đã thanh toán {state.PaidInstallmentCount}/{state.InstallmentCount} đợt ({state.PaidAmount:#,0.##}/{state.TotalAmount:#,0.##})"
                : $"Hợp đồng {code}: đã thanh toán {state.PaidAmount:#,0.##}/{state.TotalAmount:#,0.##}";
            await LogAsync(conn, tx, caseId, RenewalLogTypes.Payment, progress, ct: ct);
            _log.LogInformation("Renewal case {CaseId}: payment received on contract {ContractId}, not fully paid yet", caseId, contractId);
        }
        return false;
    }
}
