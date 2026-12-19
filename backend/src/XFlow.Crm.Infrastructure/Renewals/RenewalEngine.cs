using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Infrastructure.Renewals;

/// <summary>A service term as the renewal engine needs it.</summary>
public sealed class TermRow
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public string ContractCode { get; set; } = "";
    public string ContractTitle { get; set; } = "";
    public string ContractStatus { get; set; } = "";
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public long? ContractOwnerUserId { get; set; }
    public long? CustomerOwnerUserId { get; set; }
    public string TermType { get; set; } = "";
    public string Name { get; set; } = "";
    public long? ProductId { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal? RenewalPrice { get; set; }
    public decimal VatPercent { get; set; }
    public string Currency { get; set; } = "VND";
    public string? BillingCycle { get; set; }
    public string Status { get; set; } = "";
    public string Source { get; set; } = "";
}

/// <summary>
/// Renewal case mechanics shared by the API service, the scheduler and the outbox handlers: idempotent case creation,
/// WON (term extension + renewal.succeeded), expiry (renewal.expired) and the terms generated from contract dates.
/// Every method runs inside the caller's transaction.
/// </summary>
public sealed partial class RenewalEngine
{
    internal const string ActiveContractStatuses = "('SIGNED','IN_PROGRESS','COMPLETED')";

    internal const string TermSelect = @"SELECT t.Id, t.ContractId, c.Code AS ContractCode, c.Title AS ContractTitle, c.Status AS ContractStatus, c.CustomerId,
cu.Name AS CustomerName, c.OwnerUserId AS ContractOwnerUserId, cu.OwnerUserId AS CustomerOwnerUserId, t.TermType, t.Name, t.ProductId, t.StartDate,
t.EndDate, t.RenewalPrice, t.VatPercent, t.Currency, t.BillingCycle, t.Status, t.Source
FROM sales.ServiceTerms t JOIN sales.Contracts c ON c.Id = t.ContractId JOIN crm.Customers cu ON cu.Id = c.CustomerId";

    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly INotificationWriter _notifier;
    private readonly ICurrentUser _user;
    private readonly ILogger<RenewalEngine> _log;

    public RenewalEngine(IAuditWriter audit, IEventPublisher events, INotificationWriter notifier, ICurrentUser user, ILogger<RenewalEngine> log)
    { _audit = audit; _events = events; _notifier = notifier; _user = user; _log = log; }

    public static Task<TermRow?> LoadTermAsync(IDbConnection conn, IDbTransaction? tx, long termId, bool forUpdate, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<TermRow?>(new CommandDefinition(
            TermSelect.Replace("FROM sales.ServiceTerms t", forUpdate ? "FROM sales.ServiceTerms t WITH (UPDLOCK, ROWLOCK)" : "FROM sales.ServiceTerms t")
            + " WHERE t.Id=@termId", new { termId }, tx, cancellationToken: ct));

    /// <summary>
    /// Generates the CONTRACT-sourced terms (maintenance / warranty dates) of signed, running or completed contracts that do not
    /// have them yet. A renewal contract that renews a term through a renewal case gets no terms of its own: the renewed term
    /// was extended instead. Set-based and idempotent (one CONTRACT term per contract and type, kept even when cancelled).
    /// </summary>
    public static async Task<int> SyncContractTermsAsync(IDbConnection conn, IDbTransaction? tx, long? contractId, CancellationToken ct)
    {
        const string common = @"
FROM sales.Contracts c
OUTER APPLY (SELECT TOP 1 i.ProductId, i.VatPercent FROM sales.ContractItems i
             WHERE i.ContractId = c.Id AND i.ItemType = 'LICENSE' AND i.ProductId IS NOT NULL ORDER BY i.LineNumber) lic
WHERE c.IsDeleted = 0 AND c.Status IN " + ActiveContractStatuses + @" AND (@contractId IS NULL OR c.Id = @contractId)
  AND NOT EXISTS (SELECT 1 FROM sales.RenewalCases rc WHERE rc.RenewalContractId = c.Id)
  AND NOT EXISTS (SELECT 1 FROM sales.RenewalCases rc JOIN sales.Quotations q0 ON q0.Id = rc.QuotationId
                  JOIN sales.Quotations q1 ON q1.QuotationGroupId = q0.QuotationGroupId WHERE q1.Id = c.QuotationId)";
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.ServiceTerms (ContractId, TermType, Name, ProductId, StartDate, EndDate, VatPercent, Currency, BillingCycle, Status, Source)
SELECT c.Id, 'LICENSE_MAINTENANCE', N'Bảo trì bản quyền phần mềm', lic.ProductId,
       CASE WHEN COALESCE(c.MaintenanceStartDate, c.StartDate) <= c.MaintenanceEndDate THEN COALESCE(c.MaintenanceStartDate, c.StartDate) ELSE c.MaintenanceEndDate END,
       c.MaintenanceEndDate, COALESCE(lic.VatPercent, 0), c.Currency, 'ANNUAL', 'ACTIVE', 'CONTRACT'" + common + @"
  AND c.MaintenanceEndDate IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM sales.ServiceTerms x WITH (UPDLOCK, HOLDLOCK) WHERE x.ContractId = c.Id AND x.TermType = 'LICENSE_MAINTENANCE' AND x.Source = 'CONTRACT');",
            new { contractId }, tx, cancellationToken: ct));
        n += await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.ServiceTerms (ContractId, TermType, Name, ProductId, StartDate, EndDate, VatPercent, Currency, BillingCycle, Status, Source)
SELECT c.Id, 'WARRANTY', N'Bảo hành', lic.ProductId,
       CASE WHEN c.StartDate IS NOT NULL AND c.StartDate <= c.WarrantyEndDate THEN c.StartDate ELSE c.WarrantyEndDate END,
       c.WarrantyEndDate, COALESCE(lic.VatPercent, 0), c.Currency, NULL, 'ACTIVE', 'CONTRACT'" + common + @"
  AND c.WarrantyEndDate IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM sales.ServiceTerms x WITH (UPDLOCK, HOLDLOCK) WHERE x.ContractId = c.Id AND x.TermType = 'WARRANTY' AND x.Source = 'CONTRACT');",
            new { contractId }, tx, cancellationToken: ct));
        return n;
    }

    /// <summary>True when the contract already has licence maintenance running past the warranty end (no conversion needed).</summary>
    public static async Task<bool> WarrantyCoveredAsync(IDbConnection conn, IDbTransaction? tx, TermRow warranty, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(*) FROM sales.ServiceTerms WHERE ContractId=@ContractId AND TermType='LICENSE_MAINTENANCE' AND Status='ACTIVE' AND EndDate > @EndDate",
            new { warranty.ContractId, warranty.EndDate }, tx, cancellationToken: ct)) > 0;

    private static async Task<long?> DefaultOwnerAsync(IDbConnection conn, IDbTransaction? tx, TermRow t, CancellationToken ct)
    {
        foreach (var candidate in new[] { t.ContractOwnerUserId, t.CustomerOwnerUserId })
        {
            if (candidate is null) continue;
            var ok = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE Id=@candidate AND IsDeleted=0 AND IsActive=1 AND UserType='STAFF'", new { candidate }, tx, cancellationToken: ct));
            if (ok > 0) return candidate;
        }
        return null;
    }

    public async Task LogAsync(IDbConnection conn, IDbTransaction tx, long caseId, string logType, string? note = null, string? fromStatus = null,
        string? toStatus = null, string? channel = null, string? response = null, long? quotationId = null, DateTime? occurredAt = null, CancellationToken ct = default) =>
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.RenewalCaseLogs (CaseId, LogType, Channel, Response, FromStatus, ToStatus, Note, QuotationId, OccurredAt, CreatedBy)
VALUES (@caseId, @logType, @channel, @response, @fromStatus, @toStatus, @note, @quotationId, COALESCE(@occurredAt, SYSUTCDATETIME()), @uid)",
            new { caseId, logType, channel, response, fromStatus, toStatus, note, quotationId, occurredAt, uid = _user.UserId }, tx, cancellationToken: ct));

    /// <summary>Opens the renewal case of the term's current end date unless one exists (unique per term and end date).</summary>
    public async Task<(long CaseId, bool Created)> EnsureCaseAsync(IDbConnection conn, IDbTransaction tx, TermRow t, string reason, CancellationToken ct)
    {
        var existing = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT Id FROM sales.RenewalCases WITH (UPDLOCK, HOLDLOCK) WHERE ServiceTermId=@Id AND TermEndDate=@EndDate", new { t.Id, t.EndDate }, tx, cancellationToken: ct));
        if (existing is not null) return (existing.Value, false);
        var owner = await DefaultOwnerAsync(conn, tx, t, ct);
        var caseId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.RenewalCases (ServiceTermId, ContractId, CustomerId, CaseType, TermEndDate, Status, OwnerUserId, ExtendOn, CreatedBy)
OUTPUT INSERTED.Id VALUES (@Id, @ContractId, @CustomerId, @TermType, @EndDate, 'OPEN', @owner, @extendOn, @uid)",
            new { t.Id, t.ContractId, t.CustomerId, t.TermType, t.EndDate, owner, extendOn = await LoadExtendOnAsync(conn, tx, ct, _log), uid = _user.UserId },
            tx, cancellationToken: ct));
        var code = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM sales.RenewalCases WHERE Id=@caseId", new { caseId }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, caseId, RenewalLogTypes.Created, reason, null, RenewalStatuses.Open, ct: ct);
        await _audit.WriteAsync(conn, tx, "RENEWAL_CASE_CREATED", RenewalEntityTypes.RenewalCase, caseId, null,
            new { termId = t.Id, t.ContractId, t.TermType, endDate = t.EndDate.ToString("yyyy-MM-dd"), ownerUserId = owner, reason }, ct);
        if (owner is not null)
        {
            var title = t.TermType == ServiceTermTypes.Warranty
                ? $"Bảo hành HĐ {t.ContractCode} hết hạn {t.EndDate:dd/MM/yyyy}: đề xuất gói bảo trì ({code})"
                : $"Gia hạn {t.Name} - HĐ {t.ContractCode} hết hạn {t.EndDate:dd/MM/yyyy} ({code})";
            await _notifier.NotifyAsync(conn, tx, owner.Value, "RENEWAL_CASE_OPENED", title, $"Khách hàng {t.CustomerName}.",
                $"/renewals?case={caseId}", RenewalEntityTypes.RenewalCase, caseId, ct);
        }
        _log.LogInformation("Renewal case {CaseId} opened for term {TermId} ({TermType}, ends {EndDate:yyyy-MM-dd}) owner {OwnerUserId}",
            caseId, t.Id, t.TermType, t.EndDate, owner);
        return (caseId, true);
    }

    private sealed class IdEnd { public long Id { get; set; } public DateTime EndDate { get; set; } }

    private sealed class CaseState
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public long ServiceTermId { get; set; }
        public DateTime TermEndDate { get; set; }
        public string Status { get; set; } = "";
        public long? OwnerUserId { get; set; }
        public long? QuotationId { get; set; }
        public long? RenewalContractId { get; set; }
        public int? ProposedPeriods { get; set; }
        public int? ProposedMonths { get; set; }
        public decimal? ProposedUnitPrice { get; set; }
    }

    /// <summary>
    /// Marks the case WON and extends the renewed term (WARRANTY cases extend / create the licence maintenance term: the maintenance
    /// package conversion). Publishes renewal.succeeded. Idempotent: a case already WON only records the renewal contract link.
    /// </summary>
    public async Task<bool> WinAsync(IDbConnection conn, IDbTransaction tx, long caseId, long? quotationId, long? renewalContractId, string trigger, CancellationToken ct)
    {
        var rc = await conn.QuerySingleAsync<CaseState>(new CommandDefinition(@"
SELECT Id, Code, ServiceTermId, TermEndDate, Status, OwnerUserId, QuotationId, RenewalContractId, ProposedPeriods, ProposedMonths, ProposedUnitPrice
FROM sales.RenewalCases WITH (UPDLOCK, ROWLOCK) WHERE Id=@caseId", new { caseId }, tx, cancellationToken: ct));
        if (rc.Status == RenewalStatuses.Won)
        {
            if (renewalContractId is not null && rc.RenewalContractId is null)
            {
                await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.RenewalCases SET RenewalContractId=@renewalContractId, UpdatedAt=SYSUTCDATETIME() WHERE Id=@caseId",
                    new { caseId, renewalContractId }, tx, cancellationToken: ct));
                await LogAsync(conn, tx, caseId, RenewalLogTypes.System, "Hợp đồng gia hạn đã ký", ct: ct);
            }
            return false;
        }
        var term = await LoadTermAsync(conn, tx, rc.ServiceTermId, true, ct) ?? throw new NotFoundException("ServiceTerm", rc.ServiceTermId);
        var months = rc.ProposedMonths ?? BillingCycles.Months(term.BillingCycle);
        DateTime previousEnd, newEnd;
        long extendedTermId;
        if (term.TermType == ServiceTermTypes.Warranty)
        {
            // maintenance package conversion: continue (or start) licence maintenance right after the warranty
            var maint = await conn.QueryFirstOrDefaultAsync<IdEnd>(new CommandDefinition(@"
SELECT TOP 1 Id, EndDate FROM sales.ServiceTerms WITH (UPDLOCK) WHERE ContractId=@ContractId AND TermType='LICENSE_MAINTENANCE' AND Status='ACTIVE'
ORDER BY EndDate DESC", new { term.ContractId }, tx, cancellationToken: ct));
            previousEnd = maint is not null && maint.EndDate > rc.TermEndDate ? maint.EndDate : rc.TermEndDate;
            newEnd = RenewalDates.Extend(previousEnd, months);
            if (maint is { } existing)
            {
                extendedTermId = existing.Id;
                await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.ServiceTerms SET EndDate=@newEnd, RenewalPrice=COALESCE(RenewalPrice, @price), UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
                    new { id = existing.Id, newEnd, price = rc.ProposedUnitPrice, uid = _user.UserId }, tx, cancellationToken: ct));
            }
            else
            {
                extendedTermId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.ServiceTerms (ContractId, TermType, Name, ProductId, StartDate, EndDate, RenewalPrice, VatPercent, Currency, BillingCycle, Status, Source, Notes, CreatedBy)
OUTPUT INSERTED.Id VALUES (@ContractId, 'LICENSE_MAINTENANCE', N'Gói bảo trì phần mềm (chuyển từ bảo hành)', @ProductId, @start, @newEnd, @price, @VatPercent,
  @Currency, 'ANNUAL', 'ACTIVE', 'RENEWAL', @notes, @uid)",
                    new { term.ContractId, term.ProductId, start = previousEnd.AddDays(1), newEnd, price = rc.ProposedUnitPrice, term.VatPercent, term.Currency,
                        notes = $"Tạo từ hồ sơ gia hạn {rc.Code}", uid = _user.UserId }, tx, cancellationToken: ct));
            }
        }
        else
        {
            previousEnd = term.EndDate > rc.TermEndDate ? term.EndDate : rc.TermEndDate;
            newEnd = RenewalDates.Extend(previousEnd, months);
            extendedTermId = term.Id;
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.ServiceTerms SET EndDate=@newEnd, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
                new { id = term.Id, newEnd, uid = _user.UserId }, tx, cancellationToken: ct));
        }
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET Status='WON', NewEndDate=@newEnd, QuotationId=COALESCE(QuotationId, @quotationId),
  RenewalContractId=COALESCE(RenewalContractId, @renewalContractId), LostReason=NULL, ClosedAt=SYSUTCDATETIME(), ClosedBy=@uid,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@caseId",
            new { caseId, newEnd, quotationId, renewalContractId, uid = _user.UserId }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, caseId, RenewalLogTypes.Won, $"{trigger}. Thời hạn mới đến {newEnd:dd/MM/yyyy}", rc.Status, RenewalStatuses.Won,
            quotationId: quotationId ?? rc.QuotationId, ct: ct);
        await _audit.WriteAsync(conn, tx, "RENEWAL_CASE_WON", RenewalEntityTypes.RenewalCase, caseId, new { rc.Status, previousEndDate = previousEnd },
            new { Status = RenewalStatuses.Won, newEndDate = newEnd, extendedTermId, quotationId, renewalContractId, months, trigger }, ct);
        await _audit.WriteAsync(conn, tx, "SERVICE_TERM_EXTENDED", RenewalEntityTypes.ServiceTerm, extendedTermId,
            new { EndDate = previousEnd }, new { EndDate = newEnd, renewalCaseId = caseId }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(RenewalEvents.Succeeded, "CONTRACT", term.ContractId,
            Payload(term, rc.Id, rc.Code, RenewalStatuses.Won, rc.OwnerUserId, new
            {
                previousEndDate = previousEnd.ToString("yyyy-MM-dd"), newEndDate = newEnd.ToString("yyyy-MM-dd"), months, extendedTermId,
                quotationId = quotationId ?? rc.QuotationId, renewalContractId = renewalContractId ?? rc.RenewalContractId, trigger
            })), ct);
        if (rc.OwnerUserId is { } owner)
            await _notifier.NotifyAsync(conn, tx, owner, "RENEWAL_WON", $"Gia hạn thành công {rc.Code} - HĐ {term.ContractCode}",
                $"{term.Name}: thời hạn mới đến {newEnd:dd/MM/yyyy}.", $"/renewals?case={caseId}", RenewalEntityTypes.RenewalCase, caseId, ct);
        _log.LogInformation("Renewal case {CaseId} won ({Trigger}); term {TermId} extended {Previous:yyyy-MM-dd} -> {NewEnd:yyyy-MM-dd}",
            caseId, trigger, extendedTermId, previousEnd, newEnd);
        return true;
    }

    /// <summary>The case's term passed its end date without being renewed: marks the case and publishes renewal.expired.</summary>
    public async Task ExpireAsync(IDbConnection conn, IDbTransaction tx, long caseId, TermRow t, int daysOverdue, CancellationToken ct)
    {
        var rc = await conn.QuerySingleAsync<(string Code, string Status, long? OwnerUserId)>(new CommandDefinition(
            "SELECT Code, Status, OwnerUserId FROM sales.RenewalCases WITH (UPDLOCK, ROWLOCK) WHERE Id=@caseId", new { caseId }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.RenewalCases SET ExpiredAt=SYSUTCDATETIME(), UpdatedAt=SYSUTCDATETIME() WHERE Id=@caseId",
            new { caseId }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, caseId, RenewalLogTypes.Expired, $"Đã hết hạn ngày {t.EndDate:dd/MM/yyyy} mà chưa gia hạn", ct: ct);
        await _audit.WriteAsync(conn, tx, "RENEWAL_TERM_EXPIRED", RenewalEntityTypes.RenewalCase, caseId, null,
            new { termId = t.Id, endDate = t.EndDate.ToString("yyyy-MM-dd"), rc.Status }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(RenewalEvents.Expired, "CONTRACT", t.ContractId,
            Payload(t, caseId, rc.Code, rc.Status, rc.OwnerUserId, new { endDate = t.EndDate.ToString("yyyy-MM-dd"), daysOverdue }),
            CorrelationId: $"scheduler:{RenewalEvents.Expired}:{t.Id}:{t.EndDate:yyyyMMdd}"), ct);
        if (rc.OwnerUserId is { } owner && rc.Status != RenewalStatuses.Lost)
            await _notifier.NotifyAsync(conn, tx, owner, "RENEWAL_EXPIRED", $"{t.Name} - HĐ {t.ContractCode} đã hết hạn, chưa gia hạn ({rc.Code})",
                $"Khách hàng {t.CustomerName}. Hết hạn ngày {t.EndDate:dd/MM/yyyy}.", $"/renewals?case={caseId}", RenewalEntityTypes.RenewalCase, caseId, ct);
    }

    internal static object Payload(TermRow t, long caseId, string caseCode, string caseStatus, long? ownerUserId, object extra) => new
    {
        renewal = new
        {
            caseId, code = caseCode, status = caseStatus, ownerUserId, termId = t.Id, termType = t.TermType, termName = t.Name,
            endDate = t.EndDate.ToString("yyyy-MM-dd"), renewalPrice = t.RenewalPrice, billingCycle = t.BillingCycle, currency = t.Currency
        },
        contract = new { id = t.ContractId, code = t.ContractCode, title = t.ContractTitle, ownerUserId = t.ContractOwnerUserId, customerId = t.CustomerId },
        customer = new { id = t.CustomerId, name = t.CustomerName },
        extra
    };
}
