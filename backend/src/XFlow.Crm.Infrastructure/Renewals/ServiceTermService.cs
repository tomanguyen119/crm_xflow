using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Renewals;

public interface IServiceTermService
{
    Task<IReadOnlyList<ServiceTermDto>> ListForContractAsync(long contractId, CancellationToken ct = default);
    Task<ServiceTermDto> GetAsync(long id, CancellationToken ct = default);
    Task<ServiceTermDto> CreateAsync(ServiceTermRequest r, CancellationToken ct = default);
    Task<ServiceTermDto> UpdateAsync(long id, ServiceTermRequest r, CancellationToken ct = default);
    Task<ServiceTermDto> CancelAsync(long id, CancelTermRequest r, CancellationToken ct = default);
}

/// <summary>
/// Renewable service terms of a contract (licence maintenance, hosting, support, warranty). Authorised through the contract:
/// a term is visible / editable when its contract is in the caller's data scope (same rule as GET contracts/{id}).
/// </summary>
public sealed class ServiceTermService : IServiceTermService
{
    internal const string Columns = @"t.Id, t.ContractId, c.Code AS ContractCode, c.Title AS ContractTitle, c.Status AS ContractStatus, c.OwnerUserId AS ContractOwnerUserId,
c.CustomerId, cu.Name AS CustomerName, t.TermType, t.Name, t.ProductId, pr.Name AS ProductName, pr.ProductLine, t.StartDate, t.EndDate, t.RenewalPrice,
t.VatPercent, t.Currency, t.BillingCycle, t.Status, t.Source, t.Notes, t.CancelReason, t.CancelledAt, rc.Id AS CaseId, rc.Code AS CaseCode, rc.Status AS CaseStatus,
rc.OwnerUserId AS CaseOwnerUserId, ou.FullName AS CaseOwnerName, t.CreatedAt, t.UpdatedAt, t.RowVersion AS RowVersionRaw";

    internal const string From = @"sales.ServiceTerms t JOIN sales.Contracts c ON c.Id = t.ContractId JOIN crm.Customers cu ON cu.Id = c.CustomerId
LEFT JOIN crm.Products pr ON pr.Id = t.ProductId
LEFT JOIN sales.RenewalCases rc ON rc.ServiceTermId = t.Id AND rc.TermEndDate = t.EndDate
LEFT JOIN sec.Users ou ON ou.Id = rc.OwnerUserId";

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly RenewalEngine _engine;
    private readonly ILogger<ServiceTermService> _log;

    public ServiceTermService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, IClock clock, RenewalEngine engine, ILogger<ServiceTermService> log)
    { _db = db; _audit = audit; _user = user; _clock = clock; _engine = engine; _log = log; }

    internal static void FillDays(IEnumerable<ServiceTermDto> rows, DateTime today)
    {
        foreach (var r in rows) r.DaysRemaining = (r.EndDate.Date - today).Days;
    }

    private async Task EnsureContractVisibleAsync(IDbConnection conn, IDbTransaction? tx, long contractId, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("contractId", contractId);
        var n = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM sales.Contracts c WHERE c.Id=@contractId AND c.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct));
        if (n == 0) throw new NotFoundException("Contract", contractId);
    }

    public async Task<IReadOnlyList<ServiceTermDto>> ListForContractAsync(long contractId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await EnsureContractVisibleAsync(conn, null, contractId, ct);
        var rows = (await conn.QueryAsync<ServiceTermDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE t.ContractId=@contractId ORDER BY CASE WHEN t.Status='ACTIVE' THEN 0 ELSE 1 END, t.EndDate, t.Id",
            new { contractId }, cancellationToken: ct))).ToList();
        FillDays(rows, VietnamTime.Today(_clock));
        return rows;
    }

    public async Task<ServiceTermDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, id, ct);
    }

    private async Task<ServiceTermDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", id);
        var dto = await conn.QuerySingleOrDefaultAsync<ServiceTermDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE t.Id=@id AND c.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("ServiceTerm", id);
        FillDays(new[] { dto }, VietnamTime.Today(_clock));
        return dto;
    }

    private static void Validate(ServiceTermRequest r, bool create)
    {
        var v = new Validator()
            .When(create && r.ContractId is null or <= 0, "contractId", "contractId is required.")
            .OneOf("termType", r.TermType, ServiceTermTypes.All)
            .Required("name", r.Name, 300)
            .When(r.StartDate is null, "startDate", "startDate is required.")
            .When(r.EndDate is null, "endDate", "endDate is required.")
            .When(r.StartDate is not null && r.EndDate is not null && r.EndDate.Value.Date < r.StartDate.Value.Date, "endDate", "endDate must be on or after startDate.")
            .When(r.RenewalPrice is < 0, "renewalPrice", "renewalPrice must be >= 0.")
            .When(r.RenewalPrice is not null && decimal.Round(r.RenewalPrice.Value, 2) != r.RenewalPrice.Value, "renewalPrice", "renewalPrice supports at most 2 decimals.")
            .Percent("vatPercent", r.VatPercent)
            .OneOf("billingCycle", r.BillingCycle, BillingCycles.All, required: r.TermType != ServiceTermTypes.Warranty)
            .Max("notes", r.Notes, 2000);
        v.ThrowIfInvalid();
    }

    private static async Task ValidateProductAsync(IDbConnection conn, IDbTransaction tx, long? productId, CancellationToken ct)
    {
        if (productId is null) return;
        var n = await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM crm.Products WHERE Id=@productId AND IsDeleted=0",
            new { productId }, tx, cancellationToken: ct));
        if (n == 0) throw ValidationException.For("productId", "Product not found.");
    }

    public async Task<ServiceTermDto> CreateAsync(ServiceTermRequest r, CancellationToken ct = default)
    {
        Validate(r, true);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await EnsureContractVisibleAsync(conn, tx, r.ContractId!.Value, ct);
        var contract = await conn.QuerySingleAsync<(string Status, string Currency)>(new CommandDefinition(
            "SELECT Status, Currency FROM sales.Contracts WITH (UPDLOCK, ROWLOCK) WHERE Id=@ContractId", new { r.ContractId }, tx, cancellationToken: ct));
        if (contract.Status is not (ContractStatuses.Signed or ContractStatuses.InProgress or ContractStatuses.Completed))
            throw new BusinessRuleException("contract_not_active", "Service terms can only be added to a signed, in-progress or completed contract.");
        await ValidateProductAsync(conn, tx, r.ProductId, ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.ServiceTerms (ContractId, TermType, Name, ProductId, StartDate, EndDate, RenewalPrice, VatPercent, Currency, BillingCycle, Status, Source, Notes, CreatedBy)
OUTPUT INSERTED.Id VALUES (@ContractId, @TermType, @name, @ProductId, @start, @end, @RenewalPrice, @vat, @currency, @cycle, 'ACTIVE', 'MANUAL', @notes, @uid)",
            new
            {
                r.ContractId, r.TermType, name = r.Name!.Trim(), r.ProductId, start = r.StartDate!.Value.Date, end = r.EndDate!.Value.Date, r.RenewalPrice,
                vat = r.VatPercent ?? 0, currency = contract.Currency, cycle = r.BillingCycle, notes = string.IsNullOrWhiteSpace(r.Notes) ? null : r.Notes.Trim(),
                uid = _user.UserId
            }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "SERVICE_TERM_CREATED", RenewalEntityTypes.ServiceTerm, id, null, r with { RowVersion = null }, ct);
        var dto = await LoadAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Service term {TermId} ({TermType}) created on contract {ContractId} by {UserId}", id, r.TermType, r.ContractId, _user.UserId);
        return dto;
    }

    public async Task<ServiceTermDto> UpdateAsync(long id, ServiceTermRequest r, CancellationToken ct = default)
    {
        Validate(r, false);
        var rv = RowVersions.Decode(r.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.ServiceTerms WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var before = await LoadAsync(conn, tx, id, ct);
        if (before.Status == ServiceTermStatuses.Cancelled)
            throw new BusinessRuleException("service_term_cancelled", "A cancelled service term cannot be edited.");
        if (r.TermType != before.TermType)
            throw ValidationException.For("termType", "The type of a service term cannot be changed; cancel it and add a new term.");
        await ValidateProductAsync(conn, tx, r.ProductId, ct);
        var newEnd = r.EndDate!.Value.Date;
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.ServiceTerms SET Name=@name, ProductId=@ProductId, StartDate=@start, EndDate=@end, RenewalPrice=@RenewalPrice, VatPercent=@vat,
  BillingCycle=@cycle, Notes=@notes, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id AND RowVersion=@rv",
            new
            {
                id, rv, name = r.Name!.Trim(), r.ProductId, start = r.StartDate!.Value.Date, end = newEnd, r.RenewalPrice, vat = r.VatPercent ?? 0,
                cycle = r.BillingCycle, notes = string.IsNullOrWhiteSpace(r.Notes) ? null : r.Notes.Trim(), uid = _user.UserId
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The service term was changed by someone else. Reload and try again.");
        if (newEnd != before.EndDate.Date)
            // the open renewal case follows the corrected end date (unless a case for that date already exists)
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET TermEndDate=@newEnd, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE ServiceTermId=@id AND TermEndDate=@oldEnd AND Status IN " + RenewalStatuses.ActiveSql + @"
  AND NOT EXISTS (SELECT 1 FROM sales.RenewalCases x WHERE x.ServiceTermId=@id AND x.TermEndDate=@newEnd)",
                new { id, newEnd, oldEnd = before.EndDate.Date, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "SERVICE_TERM_UPDATED", RenewalEntityTypes.ServiceTerm, id,
            new { before.Name, before.ProductId, before.StartDate, before.EndDate, before.RenewalPrice, before.VatPercent, before.BillingCycle, before.Notes },
            r with { RowVersion = null }, ct);
        var dto = await LoadAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Service term {TermId} updated by {UserId}", id, _user.UserId);
        return dto;
    }

    public async Task<ServiceTermDto> CancelAsync(long id, CancelTermRequest r, CancellationToken ct = default)
    {
        new Validator().Required("reason", r.Reason, 1000).ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.ServiceTerms WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var before = await LoadAsync(conn, tx, id, ct);
        if (before.Status == ServiceTermStatuses.Cancelled)
            throw new BusinessRuleException("service_term_cancelled", "The service term is already cancelled.");
        var reason = r.Reason!.Trim();
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.ServiceTerms SET Status='CANCELLED', CancelReason=@reason, CancelledAt=SYSUTCDATETIME(), CancelledBy=@uid, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id", new { id, reason, uid = _user.UserId }, tx, cancellationToken: ct));
        // open renewal cases of the term are closed as LOST with the same reason
        var open = (await conn.QueryAsync<(long Id, string Status)>(new CommandDefinition(
            "SELECT Id, Status FROM sales.RenewalCases WITH (UPDLOCK) WHERE ServiceTermId=@id AND Status IN " + RenewalStatuses.ActiveSql,
            new { id }, tx, cancellationToken: ct))).ToList();
        foreach (var (caseId, status) in open)
        {
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET Status='LOST', LostReason=@lost, ClosedAt=SYSUTCDATETIME(), ClosedBy=@uid, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@caseId",
                new { caseId, lost = $"Dịch vụ đã hủy: {reason}", uid = _user.UserId }, tx, cancellationToken: ct));
            await _engine.LogAsync(conn, tx, caseId, RenewalLogTypes.Lost, $"Dịch vụ đã hủy: {reason}", status, RenewalStatuses.Lost, ct: ct);
        }
        await _audit.WriteAsync(conn, tx, "SERVICE_TERM_CANCELLED", RenewalEntityTypes.ServiceTerm, id, new { before.Status },
            new { Status = ServiceTermStatuses.Cancelled, reason, closedCases = open.Select(x => x.Id).ToArray() }, ct);
        var dto = await LoadAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Service term {TermId} cancelled by {UserId}; {Cases} open renewal case(s) closed", id, _user.UserId, open.Count);
        return dto;
    }
}
