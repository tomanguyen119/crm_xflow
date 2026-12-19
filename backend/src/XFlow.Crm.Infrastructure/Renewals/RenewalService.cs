using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Renewals;

public interface IRenewalService
{
    Task<PagedResult<RenewalCaseDto>> ListAsync(RenewalCaseQuery q, PageRequest page, CancellationToken ct = default);
    Task<PagedResult<ServiceTermDto>> ExpiringAsync(ExpiringTermQuery q, PageRequest page, CancellationToken ct = default);
    Task<RenewalCaseDto> GetAsync(long id, CancellationToken ct = default);
    Task<RenewalCaseDto> OpenForTermAsync(long termId, CancellationToken ct = default);
    Task<RenewalCaseDto> LogInteractionAsync(long id, RenewalInteractionRequest r, CancellationToken ct = default);
    Task<RenewalCaseDto> ChangeStatusAsync(long id, RenewalStatusRequest r, CancellationToken ct = default);
    Task<RenewalCaseDto> AssignOwnerAsync(long id, RenewalOwnerRequest r, CancellationToken ct = default);
    Task<RenewalCaseDto> CreateQuotationAsync(long id, RenewalQuotationCreateRequest r, CancellationToken ct = default);
}

/// <summary>Renewal cases (pipeline OPEN → CONTACTED → QUOTED → WON / LOST) and the expiring-services list.</summary>
public sealed class RenewalService : IRenewalService
{
    private const string Columns = @"rc.Id, rc.Code, rc.ServiceTermId, t.Name AS TermName, t.Status AS TermStatus, rc.TermEndDate, t.EndDate AS CurrentTermEndDate,
t.RenewalPrice, t.BillingCycle, t.Currency, rc.ContractId, c.Code AS ContractCode, c.Title AS ContractTitle, rc.CustomerId, cu.Name AS CustomerName, rc.CaseType,
t.ProductId, pr.Name AS ProductName, pr.ProductLine, rc.Status, rc.OwnerUserId, u.FullName AS OwnerName,
COALESCE(ql.Id, rc.QuotationId) AS QuotationId, COALESCE(ql.Code, q.Code) AS QuotationCode, ql.Status AS QuotationStatus, ql.TotalAmount AS QuotationTotal,
rc.RenewalContractId, rcc.Code AS RenewalContractCode, rc.ProposedPeriods, rc.ProposedMonths, rc.ProposedUnitPrice, rc.NewEndDate, rc.LastContactAt,
rc.LastResponse, rc.NextFollowUpDate, rc.LostReason, rc.ClosedAt, rc.ExpiredAt, rc.CreatedAt, rc.UpdatedAt, rc.RowVersion AS RowVersionRaw,
rc.ExtendOn, rc.AcceptedAt, rcc.Status AS RenewalContractStatus, rcc.TotalAmount AS RenewalContractTotal, pay.PaidAmount, pay.InstallmentCount,
pay.PaidInstallmentCount, pay.NextDueDate";

    private const string From = @"sales.RenewalCases rc
JOIN sales.ServiceTerms t ON t.Id = rc.ServiceTermId
JOIN sales.Contracts c ON c.Id = rc.ContractId
JOIN crm.Customers cu ON cu.Id = rc.CustomerId
LEFT JOIN crm.Products pr ON pr.Id = t.ProductId
LEFT JOIN sec.Users u ON u.Id = rc.OwnerUserId
LEFT JOIN sales.Quotations q ON q.Id = rc.QuotationId
OUTER APPLY (SELECT TOP 1 q2.Id, q2.Code, q2.Status, q2.TotalAmount FROM sales.Quotations q2
             WHERE q.Id IS NOT NULL AND q2.QuotationGroupId = q.QuotationGroupId AND q2.IsDeleted = 0 ORDER BY q2.VersionNo DESC) ql
LEFT JOIN sales.Contracts rcc ON rcc.Id = rc.RenewalContractId
OUTER APPLY (SELECT
    (SELECT COALESCE(SUM(p.Amount), 0) FROM sales.Payments p WHERE p.ContractId = rcc.Id AND p.Status = 'CONFIRMED' AND p.IsDeleted = 0) AS PaidAmount,
    (SELECT COUNT(*) FROM sales.PaymentSchedules s WHERE s.ContractId = rcc.Id AND s.Status <> 'CANCELLED') AS InstallmentCount,
    (SELECT COUNT(*) FROM sales.PaymentSchedules s WHERE s.ContractId = rcc.Id AND s.Status = 'PAID') AS PaidInstallmentCount,
    (SELECT MIN(s.DueDate) FROM sales.PaymentSchedules s WHERE s.ContractId = rcc.Id AND s.Status IN ('PENDING','PARTIAL')) AS NextDueDate
  WHERE rcc.Id IS NOT NULL) pay";

    private static readonly Dictionary<string, string> Sort = new()
    {
        ["code"] = "rc.Id", ["termenddate"] = "rc.TermEndDate", ["status"] = "rc.Status", ["customername"] = "cu.Name", ["createdat"] = "rc.CreatedAt",
        ["casetype"] = "rc.CaseType", ["nextfollowupdate"] = "rc.NextFollowUpDate"
    };

    private static readonly Dictionary<string, string> TermSort = new()
    {
        ["enddate"] = "t.EndDate", ["customername"] = "cu.Name", ["termtype"] = "t.TermType", ["renewalprice"] = "t.RenewalPrice", ["contractcode"] = "c.Id"
    };

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IQuotationService _quotations;
    private readonly RenewalEngine _engine;
    private readonly ILogger<RenewalService> _log;

    public RenewalService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, IClock clock, IQuotationService quotations, RenewalEngine engine,
        ILogger<RenewalService> log)
    { _db = db; _audit = audit; _user = user; _clock = clock; _quotations = quotations; _engine = engine; _log = log; }

    private DateTime Today => VietnamTime.Today(_clock);

    // ------------------------------ queries ------------------------------
    public async Task<PagedResult<RenewalCaseDto>> ListAsync(RenewalCaseQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = RenewalScope.For(_user);
        var where = $"c.IsDeleted = 0 AND {scope}";
        if (!string.IsNullOrWhiteSpace(q.Status)) { where += " AND rc.Status = @status"; p.Add("status", q.Status); }
        if (q.ActiveOnly) where += " AND rc.Status IN " + RenewalStatuses.ActiveSql;
        if (!string.IsNullOrWhiteSpace(q.CaseType)) { where += " AND rc.CaseType = @caseType"; p.Add("caseType", q.CaseType); }
        if (q.OwnerUserId is not null) { where += " AND rc.OwnerUserId = @owner"; p.Add("owner", q.OwnerUserId); }
        if (!string.IsNullOrWhiteSpace(q.ProductLine)) { where += " AND pr.ProductLine = @line"; p.Add("line", q.ProductLine); }
        if (q.WindowDays is { } w) { where += " AND rc.TermEndDate <= @windowEnd"; p.Add("windowEnd", Today.AddDays(Math.Clamp(w, 0, 3650))); }
        if (q.CustomerId is not null) { where += " AND rc.CustomerId = @customerId"; p.Add("customerId", q.CustomerId); }
        if (q.ContractId is not null) { where += " AND rc.ContractId = @contractId"; p.Add("contractId", q.ContractId); }
        if (!string.IsNullOrWhiteSpace(page.Search))
        { where += " AND (rc.Code LIKE @s OR c.Code LIKE @s OR c.Title LIKE @s OR cu.Name LIKE @s OR t.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        var order = page.SortBy is null ? "ORDER BY CASE WHEN rc.Status IN ('WON','LOST') THEN 1 ELSE 0 END, rc.TermEndDate, rc.Id" : SqlSort.OrderBy(page, Sort, "rc.TermEndDate");
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {From} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<RenewalCaseDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE {where} {order} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        FillDays(items);
        return new PagedResult<RenewalCaseDto>(items, total, page.SafePage, page.SafePageSize);
    }

    private void FillDays(IEnumerable<RenewalCaseDto> rows)
    {
        var today = Today;
        foreach (var r in rows)
        {
            r.DaysRemaining = ((r.TermEndDate ?? today) - today).Days;
            r.PaymentStatus = RenewalPaymentStatuses.Of(r, today);
        }
    }

    public async Task<PagedResult<ServiceTermDto>> ExpiringAsync(ExpiringTermQuery q, PageRequest page, CancellationToken ct = default)
    {
        new Validator().When(q.WindowDays is < 1 or > 730, "windowDays", "windowDays must be within 1..730.")
            .OneOf("termType", q.TermType, ServiceTermTypes.All, required: false).ThrowIfInvalid();
        var (scope, p) = RenewalScope.For(_user);
        await using var conn = await _db.OpenAsync(ct);
        var policy = await RenewalSettingsService.LoadPolicyAsync(conn, null, ct, _log);
        var where = $"t.Status = 'ACTIVE' AND c.IsDeleted = 0 AND c.Status IN {RenewalEngine.ActiveContractStatuses} AND t.EndDate <= @to AND t.EndDate >= @from AND {scope}";
        p.Add("to", Today.AddDays(q.WindowDays));
        p.Add("from", q.IncludeExpired ? Today.AddDays(-policy.LookbackDays) : Today);
        if (!string.IsNullOrWhiteSpace(q.TermType)) { where += " AND t.TermType = @termType"; p.Add("termType", q.TermType); }
        if (q.OwnerUserId is not null) { where += " AND COALESCE(rc.OwnerUserId, c.OwnerUserId) = @owner"; p.Add("owner", q.OwnerUserId); }
        if (!string.IsNullOrWhiteSpace(q.ProductLine)) { where += " AND pr.ProductLine = @line"; p.Add("line", q.ProductLine); }
        if (q.CustomerId is not null) { where += " AND c.CustomerId = @customerId"; p.Add("customerId", q.CustomerId); }
        if (q.CaseStatus == "NONE") where += " AND rc.Id IS NULL";
        else if (!string.IsNullOrWhiteSpace(q.CaseStatus)) { where += " AND rc.Status = @caseStatus"; p.Add("caseStatus", q.CaseStatus); }
        if (!string.IsNullOrWhiteSpace(page.Search))
        { where += " AND (c.Code LIKE @s OR c.Title LIKE @s OR cu.Name LIKE @s OR t.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        var order = page.SortBy is null ? "ORDER BY t.EndDate, t.Id" : SqlSort.OrderBy(page, TermSort, "t.EndDate");
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {ServiceTermService.From} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<ServiceTermDto>(new CommandDefinition(
            $"SELECT {ServiceTermService.Columns} FROM {ServiceTermService.From} WHERE {where} {order} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        ServiceTermService.FillDays(items, Today);
        return new PagedResult<ServiceTermDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<RenewalCaseDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, id, true, ct);
    }

    private async Task<RenewalCaseDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, bool withLogs, CancellationToken ct, bool forUpdate = false)
    {
        if (forUpdate)
            await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.RenewalCases WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var (scope, p) = RenewalScope.For(_user);
        p.Add("id", id);
        var dto = await conn.QuerySingleOrDefaultAsync<RenewalCaseDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE rc.Id=@id AND c.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("RenewalCase", id);
        FillDays(new[] { dto });
        if (withLogs)
            dto.Logs = (await conn.QueryAsync<RenewalLogDto>(new CommandDefinition(@"
SELECT l.Id, l.LogType, l.Channel, l.Response, l.FromStatus, l.ToStatus, l.Note, l.QuotationId, l.OccurredAt, l.CreatedBy, u.FullName AS CreatedByName
FROM sales.RenewalCaseLogs l LEFT JOIN sec.Users u ON u.Id = l.CreatedBy WHERE l.CaseId=@id ORDER BY l.OccurredAt DESC, l.Id DESC",
                new { id }, tx, cancellationToken: ct))).ToList();
        return dto;
    }

    private static void EnsureActive(RenewalCaseDto c)
    {
        if (!RenewalWorkflow.IsActive(c.Status))
            throw new BusinessRuleException("renewal_case_closed", $"The renewal case is {c.Status}; reopen it first.");
    }

    // ------------------------------ commands ------------------------------
    public async Task<RenewalCaseDto> OpenForTermAsync(long termId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (scope, p) = DataScopeFilterForContract();
        p.Add("termId", termId);
        var visible = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM sales.ServiceTerms t JOIN sales.Contracts c ON c.Id=t.ContractId JOIN crm.Customers cu ON cu.Id=c.CustomerId WHERE t.Id=@termId AND c.IsDeleted=0 AND {scope}",
            p, tx, cancellationToken: ct));
        if (visible == 0) throw new NotFoundException("ServiceTerm", termId);
        var term = await RenewalEngine.LoadTermAsync(conn, tx, termId, true, ct) ?? throw new NotFoundException("ServiceTerm", termId);
        if (term.Status == ServiceTermStatuses.Cancelled)
            throw new BusinessRuleException("service_term_cancelled", "The service term is cancelled.");
        if (term.ContractStatus is not (ContractStatuses.Signed or ContractStatuses.InProgress or ContractStatuses.Completed))
            throw new BusinessRuleException("contract_not_active", "Renewal cases can only be opened for signed, in-progress or completed contracts.");
        var (caseId, created) = await _engine.EnsureCaseAsync(conn, tx, term, "Mở thủ công", ct);
        var dto = await LoadAsync(conn, tx, caseId, true, ct);
        await tx.CommitAsync(ct);
        if (created) _log.LogInformation("Renewal case {CaseId} opened manually for term {TermId} by {UserId}", caseId, termId, _user.UserId);
        return dto;
    }

    private (string, DynamicParameters) DataScopeFilterForContract() => RenewalScope.For(_user, withCase: false);

    public async Task<RenewalCaseDto> LogInteractionAsync(long id, RenewalInteractionRequest r, CancellationToken ct = default)
    {
        var kind = r.Kind?.ToUpperInvariant();
        var now = _clock.UtcNow;
        var v = new Validator()
            .OneOf("kind", kind, new[] { RenewalLogTypes.Contact, RenewalLogTypes.Response })
            .OneOf("channel", r.Channel, RenewalChannels.All, required: kind == RenewalLogTypes.Contact)
            .OneOf("response", r.Response, RenewalResponses.All, required: kind == RenewalLogTypes.Response)
            .Max("note", r.Note, 2000)
            .When(r.OccurredAt is not null && r.OccurredAt.Value.ToUniversalTime() > now.AddMinutes(5), "occurredAt", "occurredAt cannot be in the future.")
            .When(r.NextFollowUpDate is not null && r.NextFollowUpDate.Value.Date < Today, "nextFollowUpDate", "nextFollowUpDate cannot be in the past.");
        v.ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, false, ct, forUpdate: true);
        EnsureActive(before);
        var at = r.OccurredAt?.ToUniversalTime() ?? now;
        var toStatus = kind == RenewalLogTypes.Contact && before.Status == RenewalStatuses.Open ? RenewalStatuses.Contacted : before.Status;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET Status=@toStatus,
  LastContactAt = CASE WHEN @isContact = 1 AND (LastContactAt IS NULL OR LastContactAt < @at) THEN @at ELSE LastContactAt END,
  LastResponse = COALESCE(@response, LastResponse), NextFollowUpDate = COALESCE(@next, NextFollowUpDate), UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id",
            new { id, toStatus, isContact = kind == RenewalLogTypes.Contact, at, r.Response, next = r.NextFollowUpDate?.Date, uid = _user.UserId }, tx, cancellationToken: ct));
        await _engine.LogAsync(conn, tx, id, kind!, string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(),
            toStatus != before.Status ? before.Status : null, toStatus != before.Status ? toStatus : null, r.Channel, r.Response, occurredAt: at, ct: ct);
        await _audit.WriteAsync(conn, tx, kind == RenewalLogTypes.Contact ? "RENEWAL_CONTACT_LOGGED" : "RENEWAL_RESPONSE_LOGGED", RenewalEntityTypes.RenewalCase, id,
            new { before.Status }, new { Status = toStatus, kind, r.Channel, r.Response, occurredAt = at, r.NextFollowUpDate }, ct);
        var dto = await LoadAsync(conn, tx, id, true, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Renewal case {CaseId}: {Kind} logged by {UserId}", id, kind, _user.UserId);
        return dto;
    }

    public async Task<RenewalCaseDto> ChangeStatusAsync(long id, RenewalStatusRequest r, CancellationToken ct = default)
    {
        new Validator().OneOf("status", r.Status, RenewalStatuses.ManualTargets)
            .When(r.Status == RenewalStatuses.Lost && string.IsNullOrWhiteSpace(r.Reason), "reason", "A lost reason is required.")
            .Max("reason", r.Reason, 1000).ThrowIfInvalid();
        var target = r.Status!;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, false, ct, forUpdate: true);
        RenewalWorkflow.EnsureTransition(before.Status, target);
        if (target == RenewalStatuses.Open && before.TermStatus == ServiceTermStatuses.Cancelled)
            throw new BusinessRuleException("service_term_cancelled", "The service term is cancelled; the renewal case cannot be reopened.");
        var reason = string.IsNullOrWhiteSpace(r.Reason) ? null : r.Reason.Trim();
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET Status=@target,
  LostReason = CASE WHEN @target='LOST' THEN @reason ELSE NULL END,
  ClosedAt = CASE WHEN @target='LOST' THEN SYSUTCDATETIME() ELSE NULL END,
  ClosedBy = CASE WHEN @target='LOST' THEN @uid ELSE NULL END,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id", new { id, target, reason, uid = _user.UserId }, tx, cancellationToken: ct));
        var logType = target == RenewalStatuses.Lost ? RenewalLogTypes.Lost : before.Status == RenewalStatuses.Lost ? RenewalLogTypes.Reopened : RenewalLogTypes.Status;
        await _engine.LogAsync(conn, tx, id, logType, reason, before.Status, target, ct: ct);
        await _audit.WriteAsync(conn, tx, $"RENEWAL_CASE_{logType}", RenewalEntityTypes.RenewalCase, id, new { before.Status, before.LostReason },
            new { Status = target, reason }, ct);
        var dto = await LoadAsync(conn, tx, id, true, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Renewal case {CaseId}: {From} -> {To} by {UserId}", id, before.Status, target, _user.UserId);
        return dto;
    }

    public async Task<RenewalCaseDto> AssignOwnerAsync(long id, RenewalOwnerRequest r, CancellationToken ct = default)
    {
        if (_user.DataScope == DataScope.Own)
            throw new ForbiddenException("Only managers (department or company data scope) can reassign renewal cases.");
        new Validator().When(r.OwnerUserId is null or <= 0, "ownerUserId", "ownerUserId is required.").ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, false, ct, forUpdate: true);
        EnsureActive(before);
        var name = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT FullName FROM sec.Users WHERE Id=@OwnerUserId AND IsDeleted=0 AND IsActive=1 AND UserType='STAFF'", new { r.OwnerUserId }, tx, cancellationToken: ct));
        if (name is null) throw ValidationException.For("ownerUserId", "Owner user not found.");
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.RenewalCases SET OwnerUserId=@OwnerUserId, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, r.OwnerUserId, uid = _user.UserId }, tx, cancellationToken: ct));
        await _engine.LogAsync(conn, tx, id, RenewalLogTypes.Owner, $"Chuyển cho {name}", ct: ct);
        await _audit.WriteAsync(conn, tx, "RENEWAL_CASE_REASSIGNED", RenewalEntityTypes.RenewalCase, id, new { before.OwnerUserId }, new { r.OwnerUserId }, ct);
        var dto = await LoadAsync(conn, tx, id, true, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    /// <summary>
    /// Creates a real DRAFT RENEWAL quotation (QuotationService) for the term: one line = renewal price per billing cycle × periods
    /// (licence maintenance / warranty without a price: licence net × the product's annual maintenance rate). A WARRANTY case offers
    /// the maintenance package that follows the warranty. The case moves to QUOTED and remembers the proposed extension.
    /// </summary>
    public async Task<RenewalCaseDto> CreateQuotationAsync(long id, RenewalQuotationCreateRequest r, CancellationToken ct = default)
    {
        var periods = r.Periods ?? 1;
        new Validator().When(periods is < 1 or > 10, "periods", "periods must be within 1..10.")
            .When(r.ValidUntil is not null && r.ValidUntil.Value.Date < Today, "validUntil", "validUntil cannot be in the past.")
            .Max("note", r.Note, 2000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, false, ct, forUpdate: true);
        EnsureActive(before);
        if (before.QuotationId is not null && before.QuotationStatus is not (QuotationStatuses.Declined or QuotationStatuses.Expired or QuotationStatuses.Rejected))
            throw new BusinessRuleException("renewal_quotation_exists",
                $"Renewal quotation {before.QuotationCode} ({before.QuotationStatus}) is still open; revise that quotation instead.");
        var term = await RenewalEngine.LoadTermAsync(conn, tx, before.ServiceTermId, true, ct) ?? throw new NotFoundException("ServiceTerm", before.ServiceTermId);
        if (term.ContractStatus is not (ContractStatuses.Signed or ContractStatuses.InProgress or ContractStatuses.Completed))
            throw new BusinessRuleException("contract_not_active", "A renewal quotation can only be created for a signed, in-progress or completed contract.");

        var isWarranty = term.TermType == ServiceTermTypes.Warranty;
        var cycle = isWarranty ? BillingCycles.Annual : term.BillingCycle;
        var cycleMonths = BillingCycles.Months(cycle);
        var months = cycleMonths * periods;
        if (months > 120) throw ValidationException.For("periods", "The renewal may cover at most 120 months.");
        var unitPrice = term.RenewalPrice ?? await LicenceMaintenanceFeeAsync(conn, tx, term, cycleMonths, ct);
        var start = before.TermEndDate!.Value.AddDays(1);
        if (isWarranty)
        {
            // the maintenance package continues any (shorter) maintenance already bought
            var maintEnd = await conn.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
                "SELECT MAX(EndDate) FROM sales.ServiceTerms WHERE ContractId=@ContractId AND TermType='LICENSE_MAINTENANCE' AND Status='ACTIVE'",
                new { term.ContractId }, tx, cancellationToken: ct));
            if (maintEnd is not null && maintEnd.Value >= start) start = maintEnd.Value.AddDays(1);
        }
        var end = start.AddMonths(months).AddDays(-1);
        var what = isWarranty ? $"Gói bảo trì phần mềm sau bảo hành" : $"Gia hạn {term.Name}";
        var item = new QuotationItemRequest(term.ProductId, null, ServiceTermTypes.ItemType(term.TermType),
            $"{what} ({start:dd/MM/yyyy} - {end:dd/MM/yyyy}), theo hợp đồng {term.ContractCode}", null, periods, BillingCycles.Unit(cycle), unitPrice, 0, term.VatPercent);
        var owner = before.OwnerUserId ?? term.ContractOwnerUserId ?? _user.UserId;
        var activeOwner = owner is null ? 0 : await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sec.Users WHERE Id=@owner AND IsDeleted=0 AND IsActive=1 AND UserType='STAFF'", new { owner }, tx, cancellationToken: ct));
        var request = new QuotationRequest(term.CustomerId, null, null, QuotationTypes.Renewal,
            $"{what} - {term.ContractCode} ({before.Code})", term.Currency, null, r.ValidUntil?.Date ?? Today.AddDays(30), 0,
            $"Thời hạn dịch vụ từ {start:dd/MM/yyyy} đến {end:dd/MM/yyyy}.", string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(),
            activeOwner > 0 ? owner : _user.UserId, new List<QuotationItemRequest> { item }, null);
        // authorised through the renewal case (scoped above), like the contract renewal quotation
        var quotationId = await _quotations.CreateInTransactionAsync(conn, tx, request, term.ContractId, ct, enforceScope: false);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET Status='QUOTED', QuotationId=@quotationId, ProposedPeriods=@periods, ProposedMonths=@months, ProposedUnitPrice=@unitPrice,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, quotationId, periods, months, unitPrice, uid = _user.UserId }, tx, cancellationToken: ct));
        await _engine.LogAsync(conn, tx, id, RenewalLogTypes.Quotation, $"{periods} × {BillingCycles.Unit(cycle)} ({months} tháng), đơn giá {unitPrice:#,0.##} {term.Currency}",
            before.Status != RenewalStatuses.Quoted ? before.Status : null, before.Status != RenewalStatuses.Quoted ? RenewalStatuses.Quoted : null,
            quotationId: quotationId, ct: ct);
        await _audit.WriteAsync(conn, tx, "RENEWAL_QUOTATION_CREATED", RenewalEntityTypes.RenewalCase, id, new { before.Status, before.QuotationId },
            new { Status = RenewalStatuses.Quoted, quotationId, periods, months, unitPrice }, ct);
        var dto = await LoadAsync(conn, tx, id, true, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Renewal quotation {QuotationId} created for case {CaseId} ({Months} months) by {UserId}", quotationId, id, months, _user.UserId);
        return dto;
    }

    /// <summary>Licence maintenance fee for one billing cycle when the term has no renewal price: Σ licence net × annual rate × months / 12.</summary>
    private static async Task<decimal> LicenceMaintenanceFeeAsync(IDbConnection conn, IDbTransaction tx, TermRow term, int months, CancellationToken ct)
    {
        if (term.TermType is not (ServiceTermTypes.LicenseMaintenance or ServiceTermTypes.Warranty))
            throw new BusinessRuleException("renewal_price_missing", "Set the renewal price of the service term before creating a renewal quotation.");
        var lines = (await conn.QueryAsync<(long ProductId, string Name, decimal? Rate, decimal Net)>(new CommandDefinition(@"
SELECT i.ProductId, p.Name, p.DefaultMaintenanceRatePercent, i.LineSubTotal - i.LineDiscount
FROM sales.ContractItems i JOIN crm.Products p ON p.Id = i.ProductId
WHERE i.ContractId=@ContractId AND i.ItemType='LICENSE' AND i.ProductId IS NOT NULL", new { term.ContractId }, tx, cancellationToken: ct))).ToList();
        if (lines.Count == 0)
            throw new BusinessRuleException("renewal_price_missing", "The contract has no licence lines; set the renewal price of the service term.");
        var missing = lines.Where(l => l.Rate is null or <= 0).Select(l => l.Name).Distinct().ToList();
        if (missing.Count > 0)
            throw new BusinessRuleException("maintenance_rate_missing",
                $"Set the default maintenance rate of: {string.Join(", ", missing)} (or the renewal price of the term) before creating a renewal quotation.");
        return lines.Sum(l => RenewalPricing.MaintenanceFee(l.Net, l.Rate!.Value, months, term.Currency));
    }
}
