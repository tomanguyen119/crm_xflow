using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed record AppendixItemInput(string? ItemDescription, string? OldValue, string? NewValue, decimal AmountDelta);
public sealed record AppendixRequest(string? AppendixNumber, string? Title, DateTime? EffectiveDate, string? Reason, List<AppendixItemInput>? Items, string? RowVersion);
public sealed record AppendixDecisionRequest(string? Note);

public sealed class ContractAppendixItemDto
{
    public long Id { get; set; }
    public int LineNumber { get; set; }
    public string ItemDescription { get; set; } = "";
    public string? OldValue { get; set; }
    public string NewValue { get; set; } = "";
    public decimal AmountDelta { get; set; }
}

public sealed class ContractAppendixDto : VersionedDto
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public string? ContractCode { get; set; }
    public string Currency { get; set; } = "VND";
    public string AppendixNumber { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime EffectiveDate { get; set; }
    public string Reason { get; set; } = "";
    public decimal ValueDelta { get; set; }
    public string Status { get; set; } = "";
    public DateTime? SubmittedAt { get; set; }
    public long? SubmittedBy { get; set; }
    public string? SubmittedByName { get; set; }
    public DateTime? DecidedAt { get; set; }
    public long? DecidedBy { get; set; }
    public string? DecidedByName { get; set; }
    public string? DecisionNote { get; set; }
    public DateTime CreatedAt { get; set; }
    public long? CreatedBy { get; set; }
    public string? CreatedByName { get; set; }
    public List<ContractAppendixItemDto>? Items { get; set; }
}

public interface IContractAppendixService
{
    Task<IReadOnlyList<ContractAppendixDto>> ListAsync(long contractId, CancellationToken ct = default);
    Task<ContractAppendixDto> GetAsync(long id, CancellationToken ct = default);
    Task<ContractAppendixDto> CreateAsync(long contractId, AppendixRequest r, CancellationToken ct = default);
    Task<ContractAppendixDto> UpdateAsync(long id, AppendixRequest r, CancellationToken ct = default);
    Task<ContractAppendixDto> SubmitAsync(long id, CancellationToken ct = default);
    Task<ContractAppendixDto> ApproveAsync(long id, string? note, CancellationToken ct = default);
    Task<ContractAppendixDto> RejectAsync(long id, string? note, CancellationToken ct = default);
    Task<ContractAppendixDto> CancelAsync(long id, string? reason, CancellationToken ct = default);
}

/// <summary>
/// Contract appendices (phụ lục hợp đồng): DRAFT → submit → PENDING_APPROVAL → approve | reject (approver ≠ creator/submitter, like contracts);
/// a REJECTED appendix is edited back to DRAFT; DRAFT/REJECTED/PENDING can be cancelled. An approved appendix is the legal record of the change:
/// it does not rewrite the contract lines or payment schedule (those follow their own rules); <c>ValueDelta</c> = Σ item amount deltas.
/// </summary>
public sealed class ContractAppendixService : IContractAppendixService
{
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly INotificationWriter? _notifier;
    private readonly ILogger<ContractAppendixService> _log;

    public ContractAppendixService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user,
        ILogger<ContractAppendixService> log, INotificationWriter? notifier = null)
    { _db = db; _audit = audit; _events = events; _user = user; _log = log; _notifier = notifier; }

    private const string Columns = @"a.Id, a.ContractId, c.Code AS ContractCode, c.Currency, a.AppendixNumber, a.Title, a.EffectiveDate, a.Reason, a.ValueDelta, a.Status,
a.SubmittedAt, a.SubmittedBy, su.FullName AS SubmittedByName, a.DecidedAt, a.DecidedBy, du.FullName AS DecidedByName, a.DecisionNote,
a.CreatedAt, a.CreatedBy, cu.FullName AS CreatedByName, a.RowVersion AS RowVersionRaw";
    private const string From = @"sales.ContractAppendices a JOIN sales.Contracts c ON c.Id = a.ContractId
LEFT JOIN sec.Users su ON su.Id = a.SubmittedBy LEFT JOIN sec.Users du ON du.Id = a.DecidedBy LEFT JOIN sec.Users cu ON cu.Id = a.CreatedBy";

    private sealed record ContractRow(long Id, string Code, string Status, long? OwnerUserId);

    private async Task<ContractRow> LoadContractAsync(IDbConnection conn, IDbTransaction? tx, long contractId, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("contractId", contractId);
        return await conn.QuerySingleOrDefaultAsync<ContractRow>(new CommandDefinition(
            $"SELECT c.Id, c.Code, c.Status, c.OwnerUserId FROM sales.Contracts c WHERE c.Id=@contractId AND c.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Contract", contractId);
    }

    private async Task<ContractAppendixDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, bool forUpdate, CancellationToken ct)
    {
        if (forUpdate)
            await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.ContractAppendices WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", id);
        var a = await conn.QuerySingleOrDefaultAsync<ContractAppendixDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE a.Id=@id AND a.IsDeleted=0 AND c.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("ContractAppendix", id);
        a.Items = (await conn.QueryAsync<ContractAppendixItemDto>(new CommandDefinition(
            "SELECT Id, LineNumber, ItemDescription, OldValue, NewValue, AmountDelta FROM sales.ContractAppendixItems WHERE AppendixId=@id ORDER BY LineNumber",
            new { id }, tx, cancellationToken: ct))).ToList();
        return a;
    }

    public async Task<IReadOnlyList<ContractAppendixDto>> ListAsync(long contractId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var c = await LoadContractAsync(conn, null, contractId, ct);
        var list = (await conn.QueryAsync<ContractAppendixDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE a.ContractId=@Id AND a.IsDeleted=0 ORDER BY a.EffectiveDate, a.Id", new { c.Id }, cancellationToken: ct))).ToList();
        var ids = list.Select(x => x.Id).ToArray();
        var items = ids.Length == 0 ? new List<(long AppendixId, ContractAppendixItemDto Item)>() : (await conn.QueryAsync<long, ContractAppendixItemDto, (long, ContractAppendixItemDto)>(
            new CommandDefinition("SELECT AppendixId, Id, LineNumber, ItemDescription, OldValue, NewValue, AmountDelta FROM sales.ContractAppendixItems WHERE AppendixId IN @ids ORDER BY LineNumber",
                new { ids }, cancellationToken: ct), (aid, item) => (aid, item), splitOn: "Id")).ToList();
        foreach (var a in list) a.Items = items.Where(i => i.Item1 == a.Id).Select(i => i.Item2).ToList();
        return list;
    }

    public async Task<ContractAppendixDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, id, false, ct);
    }

    private static void Validate(AppendixRequest r, bool update)
    {
        var v = new Validator().Required("appendixNumber", r.AppendixNumber, 50).Required("title", r.Title, 300)
            .When(r.EffectiveDate is null, "effectiveDate", "effectiveDate is required.").Required("reason", r.Reason, 2000)
            .When(r.Items is null || r.Items.Count == 0, "items", "List at least one changed item.")
            .When(r.Items is { Count: > 50 }, "items", "At most 50 changed items.")
            .When(update && string.IsNullOrWhiteSpace(r.RowVersion), "rowVersion", "rowVersion is required.");
        for (var i = 0; i < (r.Items?.Count ?? 0); i++)
        {
            var it = r.Items![i];
            v.Required($"items[{i}].itemDescription", it.ItemDescription, 500).Max($"items[{i}].oldValue", it.OldValue, 1000)
             .Required($"items[{i}].newValue", it.NewValue, 1000)
             .When(decimal.Round(it.AmountDelta, 2) != it.AmountDelta, $"items[{i}].amountDelta", "amountDelta supports at most 2 decimals.")
             .When(Math.Abs(it.AmountDelta) > 1_000_000_000_000m, $"items[{i}].amountDelta", "amountDelta is too large.");
        }
        v.ThrowIfInvalid();
    }

    private static async Task WriteItemsAsync(IDbConnection conn, IDbTransaction tx, long id, IReadOnlyList<AppendixItemInput> items, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sales.ContractAppendixItems WHERE AppendixId=@id", new { id }, tx, cancellationToken: ct));
        for (var i = 0; i < items.Count; i++)
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.ContractAppendixItems (AppendixId, LineNumber, ItemDescription, OldValue, NewValue, AmountDelta)
VALUES (@id, @no, @desc, @old, @new, @AmountDelta)",
                new { id, no = i + 1, desc = items[i].ItemDescription!.Trim(), old = string.IsNullOrWhiteSpace(items[i].OldValue) ? null : items[i].OldValue!.Trim(),
                    @new = items[i].NewValue!.Trim(), items[i].AmountDelta }, tx, cancellationToken: ct));
    }

    private static ConflictException DuplicateNumber(string number) => new($"Appendix number {number} already exists for this contract.");

    public async Task<ContractAppendixDto> CreateAsync(long contractId, AppendixRequest r, CancellationToken ct = default)
    {
        Validate(r, false);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var c = await LoadContractAsync(conn, tx, contractId, ct);
        if (!AppendixStatuses.ContractAccepts(c.Status))
            throw new BusinessRuleException("contract_not_active", $"Appendices can only be added to signed, in-progress or completed contracts (current: {c.Status}).");
        long id;
        try
        {
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.ContractAppendices (ContractId, AppendixNumber, Title, EffectiveDate, Reason, ValueDelta, CreatedBy)
OUTPUT INSERTED.Id VALUES (@cid, @number, @title, @date, @reason, @delta, @userId)",
                new { cid = c.Id, number = r.AppendixNumber!.Trim(), title = r.Title!.Trim(), date = r.EffectiveDate!.Value.Date, reason = r.Reason!.Trim(),
                    delta = r.Items!.Sum(x => x.AmountDelta), userId = _user.UserId }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { throw DuplicateNumber(r.AppendixNumber!.Trim()); }
        await WriteItemsAsync(conn, tx, id, r.Items!, ct);
        await _audit.WriteAsync(conn, tx, "CONTRACT_APPENDIX_CREATED", SalesDocumentEntityTypes.ContractAppendix, id, null, r with { RowVersion = null }, ct);
        await _audit.WriteAsync(conn, tx, "CONTRACT_APPENDIX_CREATED", SalesEntityTypes.Contract, c.Id, null, new { appendixId = id, r.AppendixNumber }, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Appendix {AppendixId} ({Number}) created on contract {ContractId} by {UserId}", id, dto.AppendixNumber, c.Id, _user.UserId);
        return dto;
    }

    public async Task<ContractAppendixDto> UpdateAsync(long id, AppendixRequest r, CancellationToken ct = default)
    {
        Validate(r, true);
        var rv = RowVersions.Decode(r.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        if (!AppendixStatuses.IsEditable(before.Status))
            throw new BusinessRuleException("appendix_not_editable", $"An appendix in status {before.Status} cannot be edited.");
        int n;
        try
        {
            n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.ContractAppendices SET AppendixNumber=@number, Title=@title, EffectiveDate=@date, Reason=@reason, ValueDelta=@delta, Status='DRAFT',
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id AND RowVersion=@rv",
                new { id, rv, number = r.AppendixNumber!.Trim(), title = r.Title!.Trim(), date = r.EffectiveDate!.Value.Date, reason = r.Reason!.Trim(),
                    delta = r.Items!.Sum(x => x.AmountDelta), userId = _user.UserId }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { throw DuplicateNumber(r.AppendixNumber!.Trim()); }
        if (n == 0) throw new ConflictException("The appendix was changed by someone else. Reload and try again.");
        await WriteItemsAsync(conn, tx, id, r.Items!, ct);
        await _audit.WriteAsync(conn, tx, "CONTRACT_APPENDIX_UPDATED", SalesDocumentEntityTypes.ContractAppendix, id,
            new { before.AppendixNumber, before.Title, before.EffectiveDate, before.Reason, before.Status, before.Items }, r with { RowVersion = null }, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    private async Task<ContractAppendixDto> TransitionAsync(long id, string action, Func<IDbConnection, IDbTransaction, ContractAppendixDto, Task> apply,
        CancellationToken ct, object? extra = null)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        await apply(conn, tx, before);
        var after = await LoadAsync(conn, tx, id, false, ct);
        await _audit.WriteAsync(conn, tx, action, SalesDocumentEntityTypes.ContractAppendix, id, new { before.Status }, new { after.Status, extra }, ct);
        await _audit.WriteAsync(conn, tx, action, SalesEntityTypes.Contract, after.ContractId, null, new { appendixId = id, after.AppendixNumber, after.Status, extra }, ct);
        if (after.Status == AppendixStatuses.Approved)
            await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesDocumentEvents.ContractAppendixApproved, SalesEntityTypes.Contract, after.ContractId, new
            {
                contract = new { id = after.ContractId, code = after.ContractCode },
                appendix = new { id = after.Id, number = after.AppendixNumber, title = after.Title, effectiveDate = after.EffectiveDate, valueDelta = after.ValueDelta,
                    currency = after.Currency, reason = after.Reason, approvedBy = after.DecidedBy, createdBy = after.CreatedBy },
                contractCode = after.ContractCode, appendixNumber = after.AppendixNumber
            }), ct);
        if (after.Status is AppendixStatuses.Approved or AppendixStatuses.Rejected && after.CreatedBy is not null && _notifier is not null)
            await _notifier.NotifyAsync(conn, tx, after.CreatedBy.Value, after.Status == AppendixStatuses.Approved ? "CONTRACT_APPENDIX_APPROVED" : "CONTRACT_APPENDIX_REJECTED",
                $"Phụ lục {after.AppendixNumber} – hợp đồng {after.ContractCode}: {(after.Status == AppendixStatuses.Approved ? "đã được duyệt" : "bị từ chối")}",
                after.DecisionNote, $"/contracts/{after.ContractId}", SalesEntityTypes.Contract, after.ContractId, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Appendix {AppendixId} {Action}: {From} -> {To} by {UserId}", id, action, before.Status, after.Status, _user.UserId);
        return after;
    }

    private Task SetStatusAsync(IDbConnection conn, IDbTransaction tx, long id, string status, string extraSet, object? extra, CancellationToken ct)
    {
        var p = new DynamicParameters(extra);
        p.Add("id", id); p.Add("status", status); p.Add("userId", _user.UserId);
        return conn.ExecuteAsync(new CommandDefinition(
            $"UPDATE sales.ContractAppendices SET Status=@status{extraSet}, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id", p, tx, cancellationToken: ct));
    }

    private static void Ensure(bool ok, string from, string to)
    {
        if (!ok) throw new BusinessRuleException("invalid_status_transition", $"Appendix cannot move from {from} to {to}.");
    }

    public Task<ContractAppendixDto> SubmitAsync(long id, CancellationToken ct = default) =>
        TransitionAsync(id, "CONTRACT_APPENDIX_SUBMITTED", async (conn, tx, a) =>
        {
            Ensure(a.Status == AppendixStatuses.Draft, a.Status, AppendixStatuses.PendingApproval);
            var contractStatus = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Status FROM sales.Contracts WHERE Id=@ContractId",
                new { a.ContractId }, tx, cancellationToken: ct));
            if (contractStatus is null || !AppendixStatuses.ContractAccepts(contractStatus))
                throw new BusinessRuleException("contract_not_active", $"The contract is {contractStatus}; the appendix cannot be submitted.");
            await SetStatusAsync(conn, tx, id, AppendixStatuses.PendingApproval,
                ", SubmittedAt=SYSUTCDATETIME(), SubmittedBy=@userId, DecidedAt=NULL, DecidedBy=NULL, DecisionNote=NULL", null, ct);
        }, ct);

    private void EnsureNotOwnWork(ContractAppendixDto a)
    {
        if (_user.UserId is null || a.CreatedBy == _user.UserId || a.SubmittedBy == _user.UserId)
            throw new ForbiddenException("separation_of_duties", "Separation of duties: an appendix must be approved by someone other than its creator or submitter.");
    }

    public Task<ContractAppendixDto> ApproveAsync(long id, string? note, CancellationToken ct = default)
    {
        new Validator().Max("note", note, 1000).ThrowIfInvalid();
        return TransitionAsync(id, "CONTRACT_APPENDIX_APPROVED", async (conn, tx, a) =>
        {
            Ensure(a.Status == AppendixStatuses.PendingApproval, a.Status, AppendixStatuses.Approved);
            EnsureNotOwnWork(a);
            await SetStatusAsync(conn, tx, id, AppendixStatuses.Approved, ", DecidedAt=SYSUTCDATETIME(), DecidedBy=@userId, DecisionNote=@note", new { note }, ct);
        }, ct, new { note });
    }

    public Task<ContractAppendixDto> RejectAsync(long id, string? note, CancellationToken ct = default)
    {
        new Validator().Required("note", note, 1000).ThrowIfInvalid();
        return TransitionAsync(id, "CONTRACT_APPENDIX_REJECTED", async (conn, tx, a) =>
        {
            Ensure(a.Status == AppendixStatuses.PendingApproval, a.Status, AppendixStatuses.Rejected);
            EnsureNotOwnWork(a);
            await SetStatusAsync(conn, tx, id, AppendixStatuses.Rejected, ", DecidedAt=SYSUTCDATETIME(), DecidedBy=@userId, DecisionNote=@note", new { note = note!.Trim() }, ct);
        }, ct, new { note });
    }

    public Task<ContractAppendixDto> CancelAsync(long id, string? reason, CancellationToken ct = default)
    {
        new Validator().Required("reason", reason, 1000).ThrowIfInvalid();
        return TransitionAsync(id, "CONTRACT_APPENDIX_CANCELLED", async (conn, tx, a) =>
        {
            Ensure(a.Status is AppendixStatuses.Draft or AppendixStatuses.Rejected or AppendixStatuses.PendingApproval, a.Status, AppendixStatuses.Cancelled);
            await SetStatusAsync(conn, tx, id, AppendixStatuses.Cancelled, ", DecisionNote=@reason", new { reason = reason!.Trim() }, ct);
        }, ct, new { reason });
    }
}
