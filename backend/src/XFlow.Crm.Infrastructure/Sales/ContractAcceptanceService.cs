using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Sales;

/// <summary>The acceptance record (biên bản nghiệm thu) of a contract; <see cref="Accepted"/> false when none was recorded yet.</summary>
public sealed class ContractAcceptanceDto
{
    public long ContractId { get; init; }
    public string ContractCode { get; init; } = "";
    public string ContractStatus { get; init; } = "";
    public bool Accepted => AcceptedAt is not null;
    public DateTime? AcceptedAt { get; init; }
    public DateTime? AcceptedDate { get; init; }
    /// <summary>PORTAL (customer approved the project's ACCEPTANCE request) or MANUAL (staff recorded minutes signed offline).</summary>
    public string? Source { get; init; }
    public string? AcceptedByName { get; init; }
    public long? AcceptedByUserId { get; init; }
    public long? AcceptedByContactId { get; init; }
    public string? AcceptedByContactName { get; init; }
    public long? ApprovalId { get; init; }
    public string? ApprovalTitle { get; init; }
    public long? ProjectId { get; init; }
    public string? ProjectCode { get; init; }
    public long? FileId { get; init; }
    public string? FileName { get; init; }
    public int? FileVersionNo { get; init; }
    public string? Note { get; init; }
    public string? RecordedByName { get; init; }
    /// <summary>Whether the current user may record a manual acceptance now (permission, status, not accepted yet).</summary>
    public bool CanRecord { get; set; }
    /// <summary>The deployment project of the contract, if any (where the portal acceptance request is sent).</summary>
    public long? DeploymentProjectId { get; init; }
}

/// <summary>Staff records an acceptance signed outside the portal: date (Vietnam calendar day), signer, the scanned minutes (required).</summary>
public sealed record ManualAcceptanceRequest(DateTime? AcceptedDate, string? AcceptedByName, long? ContactId, long? FileId, string? Note);

/// <summary>Writes the acceptance onto the contract (shared by the portal approval path and the manual path).</summary>
internal static class ContractAcceptance
{
    /// <summary>
    /// Called inside the transaction of a customer approving a project's ACCEPTANCE request: records the acceptance on the project's
    /// contract (if the project has one and it is not accepted yet), audits it and publishes contract.accepted. The customer user is matched
    /// to a contact of the company by e-mail when possible.
    /// </summary>
    public static async Task RecordFromApprovalAsync(IDbConnection c, IDbTransaction tx, IEventPublisher events, IAuditWriter audit, INotificationWriter? notifier,
        long projectId, long approvalId, long? customerUserId, DateTime nowUtc, ILogger log, CancellationToken ct)
    {
        var contractId = await c.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT ContractId FROM prj.Projects WHERE Id=@projectId", new { projectId }, tx, cancellationToken: ct));
        if (contractId is null) return;
        var approval = await c.QuerySingleAsync<(long? FileId, int? FileVersionNo, string Title)>(new CommandDefinition(
            "SELECT FileId, FileVersionNo, Title FROM prj.ProjectApprovals WHERE Id=@approvalId", new { approvalId }, tx, cancellationToken: ct));
        var who = await c.QuerySingleOrDefaultAsync<(string FullName, string? Email)>(new CommandDefinition(
            "SELECT FullName, Email FROM sec.Users WHERE Id=@customerUserId", new { customerUserId }, tx, cancellationToken: ct));
        var contactId = who.Email is null ? null : await c.ExecuteScalarAsync<long?>(new CommandDefinition(@"
SELECT TOP 1 ct.Id FROM crm.Contacts ct JOIN sales.Contracts k ON k.CustomerId = ct.CustomerId
WHERE k.Id=@contractId AND ct.IsDeleted=0 AND ct.Email=@Email ORDER BY ct.IsPrimary DESC, ct.Id", new { contractId, who.Email }, tx, cancellationToken: ct));
        var acceptedDate = VietnamTime.Today(nowUtc);
        var n = await c.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Contracts SET AcceptedAt=@nowUtc, AcceptedDate=@acceptedDate, AcceptanceSource='PORTAL', AcceptedByName=@name, AcceptedByUserId=@customerUserId,
    AcceptedByContactId=@contactId, AcceptanceApprovalId=@approvalId, AcceptanceProjectId=@projectId, AcceptanceFileId=@FileId,
    AcceptanceFileVersionNo=@FileVersionNo, AcceptanceNote=NULL, AcceptanceRecordedBy=@customerUserId, UpdatedAt=@nowUtc
WHERE Id=@contractId AND AcceptedAt IS NULL AND IsDeleted=0",
            new { nowUtc, acceptedDate, name = who.FullName, customerUserId, contactId, approvalId, projectId, approval.FileId, approval.FileVersionNo, contractId }, tx, cancellationToken: ct));
        if (n == 0)
        {
            log.LogInformation("Contract {ContractId} already has an acceptance record; portal acceptance {ApprovalId} not copied", contractId, approvalId);
            return;
        }
        await PublishAsync(c, tx, events, audit, contractId.Value, "PORTAL", approvalId, projectId, approval.FileId, acceptedDate, ct);
        var owner = await c.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT OwnerUserId FROM sales.Contracts WHERE Id=@contractId", new { contractId }, tx, cancellationToken: ct));
        if (owner is not null && notifier is not null)
            await notifier.NotifyAsync(c, tx, owner.Value, "CONTRACT_ACCEPTED", $"Khách hàng đã nghiệm thu: {approval.Title}", who.FullName,
                $"/contracts/{contractId}", "CONTRACT", contractId, ct);
        log.LogInformation("Contract {ContractId} accepted on the portal (approval {ApprovalId}, project {ProjectId})", contractId, approvalId, projectId);
    }

    public static async Task PublishAsync(IDbConnection c, IDbTransaction tx, IEventPublisher events, IAuditWriter audit, long contractId, string source,
        long? approvalId, long? projectId, long? fileId, DateTime acceptedDate, CancellationToken ct)
    {
        var dto = await c.QuerySingleAsync<ContractDto>(new CommandDefinition(
            $"SELECT {ContractService.HeaderColumns} FROM {ContractService.HeaderFrom} WHERE c.Id=@contractId", new { contractId }, tx, cancellationToken: ct));
        await audit.WriteAsync(c, tx, "CONTRACT_ACCEPTED", SalesEntityTypes.Contract, contractId, null,
            new { source, approvalId, projectId, fileId, acceptedDate = acceptedDate.ToString("yyyy-MM-dd") }, ct);
        var payload = await ContractService.EventPayloadAsync(c, tx, dto, ct,
            new { source, approvalId, projectId, fileId, acceptedDate = acceptedDate.ToString("yyyy-MM-dd") });
        await events.PublishAsync(c, tx, new DomainEventMessage(SalesEvents.ContractAccepted, SalesEntityTypes.Contract, contractId, payload), ct);
    }
}

/// <summary>
/// Contract acceptance (biên bản nghiệm thu, spec PHẦN V §2): read the record, and record an acceptance signed offline. Staff see a contract
/// through the sales data scope (owner) or through its deployment project (PM / member / ALL scope, the project access rule).
/// </summary>
public sealed class ContractAcceptanceService
{
    private static readonly string[] AcceptableStatuses = { ContractStatuses.Signed, ContractStatuses.InProgress, ContractStatuses.Completed };

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IClock _clock;
    private readonly ILogger<ContractAcceptanceService> _log;

    public ContractAcceptanceService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IClock clock,
        ILogger<ContractAcceptanceService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _clock = clock; _log = log; }

    private async Task EnsureVisibleAsync(IDbConnection c, IDbTransaction? tx, long contractId, CancellationToken ct)
    {
        if (_user.CustomerId is not null || _user.DataScope == DataScope.Customer) throw new ForbiddenException();
        var (scope, p) = DataScopeFilter.For(_user, "k.OwnerUserId");
        var (prjSql, prjParams) = ProjectService.StaffAccessFilter(_user, "p");
        p.AddDynamicParams(prjParams);
        p.Add("contractId", contractId);
        var ok = await c.QuerySingleOrDefaultAsync<int?>(new CommandDefinition($@"
SELECT CASE WHEN {scope} OR EXISTS (SELECT 1 FROM prj.Projects p WHERE p.ContractId = k.Id AND p.IsDeleted = 0 AND {prjSql}) THEN 1 ELSE 0 END
FROM sales.Contracts k WHERE k.Id=@contractId AND k.IsDeleted=0", p, tx, cancellationToken: ct));
        if (ok != 1) throw new NotFoundException("Contract", contractId);
    }

    private static Task<ContractAcceptanceDto> LoadAsync(IDbConnection c, IDbTransaction? tx, long contractId, CancellationToken ct) =>
        c.QuerySingleAsync<ContractAcceptanceDto>(new CommandDefinition(@"
SELECT k.Id AS ContractId, k.Code AS ContractCode, k.Status AS ContractStatus, k.AcceptedAt, CAST(k.AcceptedDate AS DATETIME2) AS AcceptedDate,
       k.AcceptanceSource AS Source, k.AcceptedByName, k.AcceptedByUserId, k.AcceptedByContactId, ct.FullName AS AcceptedByContactName,
       k.AcceptanceApprovalId AS ApprovalId, a.Title AS ApprovalTitle, k.AcceptanceProjectId AS ProjectId, ap.Code AS ProjectCode,
       k.AcceptanceFileId AS FileId, f.FileName, k.AcceptanceFileVersionNo AS FileVersionNo, k.AcceptanceNote AS Note, ru.FullName AS RecordedByName,
       (SELECT TOP 1 p.Id FROM prj.Projects p WHERE p.ContractId = k.Id AND p.IsDeleted = 0 ORDER BY p.Id) AS DeploymentProjectId
FROM sales.Contracts k
LEFT JOIN crm.Contacts ct ON ct.Id = k.AcceptedByContactId
LEFT JOIN prj.ProjectApprovals a ON a.Id = k.AcceptanceApprovalId
LEFT JOIN prj.Projects ap ON ap.Id = k.AcceptanceProjectId
LEFT JOIN core.Files f ON f.Id = k.AcceptanceFileId
LEFT JOIN sec.Users ru ON ru.Id = k.AcceptanceRecordedBy
WHERE k.Id=@contractId", new { contractId }, tx, cancellationToken: ct));

    public async Task<ContractAcceptanceDto> GetAsync(long contractId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await EnsureVisibleAsync(c, null, contractId, ct);
        var dto = await LoadAsync(c, null, contractId, ct);
        dto.CanRecord = !dto.Accepted && _user.Has(Permissions.ContractsAcceptance) && AcceptableStatuses.Contains(dto.ContractStatus);
        return dto;
    }

    /// <summary>
    /// Records an acceptance signed offline. Rules: contracts.acceptance; contract SIGNED / IN_PROGRESS / COMPLETED and not accepted yet;
    /// date not in the future (Vietnam calendar) and not before signing; the scanned minutes are a file of this contract or of its deployment
    /// project (not infected); the optional contact belongs to the contract's customer. Audited; publishes contract.accepted.
    /// </summary>
    public async Task<ContractAcceptanceDto> RecordManualAsync(long contractId, ManualAcceptanceRequest r, CancellationToken ct = default)
    {
        if (!_user.Has(Permissions.ContractsAcceptance)) throw new ForbiddenException();
        var name = r.AcceptedByName?.Trim();
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        var today = VietnamTime.Today(_clock);
        new Validator()
            .When(r.AcceptedDate is null, "acceptedDate", "Ngày nghiệm thu là bắt buộc / The acceptance date is required.")
            .When(r.AcceptedDate?.Date > today, "acceptedDate", "Ngày nghiệm thu không được ở tương lai / The acceptance date cannot be in the future.")
            .When(string.IsNullOrEmpty(name) && r.ContactId is null, "acceptedByName", "Nhập người ký nghiệm thu / Who signed the acceptance is required.")
            .When(name is { Length: > 200 }, "acceptedByName", "Tối đa 200 ký tự / At most 200 characters.")
            .When(r.FileId is null or <= 0, "fileId", "Đính kèm biên bản nghiệm thu / The signed acceptance minutes file is required.")
            .When(note is { Length: > 2000 }, "note", "Tối đa 2000 ký tự / At most 2000 characters.")
            .ThrowIfInvalid();
        var acceptedDate = r.AcceptedDate!.Value.Date;

        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await EnsureVisibleAsync(c, tx, contractId, ct);
        var k = await c.QuerySingleAsync<(string Code, string Status, long CustomerId, DateTime? SignedAt, DateTime? AcceptedAt)>(new CommandDefinition(
            "SELECT Code, Status, CustomerId, SignedAt, AcceptedAt FROM sales.Contracts WITH (UPDLOCK, ROWLOCK) WHERE Id=@contractId", new { contractId }, tx, cancellationToken: ct));
        if (k.AcceptedAt is not null)
            throw new BusinessRuleException("contract_already_accepted", "Hợp đồng đã có biên bản nghiệm thu / The contract already has an acceptance record.");
        if (!AcceptableStatuses.Contains(k.Status))
            throw new BusinessRuleException("contract_not_acceptable", $"Hợp đồng {k.Code} đang ở trạng thái {k.Status}: chỉ nghiệm thu hợp đồng đã ký / Only signed contracts can be accepted.");
        if (k.SignedAt is not null && acceptedDate < VietnamTime.ToLocal(k.SignedAt.Value).Date)
            throw ValidationException.For("acceptedDate", "Ngày nghiệm thu trước ngày ký hợp đồng / The acceptance date is before the contract was signed.");

        var file = await c.QuerySingleOrDefaultAsync<(long Id, int VersionNo, string ScanStatus)>(new CommandDefinition(@"
SELECT f.Id, f.VersionNo, f.ScanStatus FROM core.Files f
WHERE f.Id=@FileId AND f.IsDeleted=0
  AND ((f.EntityType='CONTRACT' AND f.EntityId=@contractId)
    OR (f.EntityType='PROJECT' AND EXISTS (SELECT 1 FROM prj.Projects p WHERE p.Id=f.EntityId AND p.ContractId=@contractId AND p.IsDeleted=0)))",
            new { r.FileId, contractId }, tx, cancellationToken: ct));
        if (file.Id == 0) throw ValidationException.For("fileId", "Tệp không thuộc hợp đồng hoặc dự án triển khai / The file does not belong to this contract or its deployment project.");
        if (file.ScanStatus == "INFECTED") throw new BusinessRuleException("file_infected", "Tệp bị phát hiện mã độc / The file is infected.");

        string? contactName = null;
        if (r.ContactId is not null)
        {
            contactName = await c.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT FullName FROM crm.Contacts WHERE Id=@ContactId AND CustomerId=@CustomerId AND IsDeleted=0", new { r.ContactId, k.CustomerId }, tx, cancellationToken: ct));
            if (contactName is null) throw ValidationException.For("contactId", "Người liên hệ không thuộc khách hàng / The contact does not belong to this customer.");
        }
        var projectId = await c.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT TOP 1 Id FROM prj.Projects WHERE ContractId=@contractId AND IsDeleted=0 ORDER BY Id", new { contractId }, tx, cancellationToken: ct));
        var now = _clock.UtcNow;
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Contracts SET AcceptedAt=@now, AcceptedDate=@acceptedDate, AcceptanceSource='MANUAL', AcceptedByName=@acceptedByName, AcceptedByUserId=NULL,
    AcceptedByContactId=@ContactId, AcceptanceApprovalId=NULL, AcceptanceProjectId=@projectId, AcceptanceFileId=@fileId, AcceptanceFileVersionNo=@versionNo,
    AcceptanceNote=@note, AcceptanceRecordedBy=@uid, UpdatedAt=@now, UpdatedBy=@uid
WHERE Id=@contractId",
            new { now, acceptedDate, acceptedByName = string.IsNullOrEmpty(name) ? contactName : name, r.ContactId, projectId, fileId = file.Id, versionNo = file.VersionNo,
                note, uid = _user.UserId, contractId }, tx, cancellationToken: ct));
        await ContractAcceptance.PublishAsync(c, tx, _events, _audit, contractId, "MANUAL", null, projectId, file.Id, acceptedDate, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Contract {ContractId} acceptance recorded manually by user {UserId} (date {Date:yyyy-MM-dd}, file {FileId})", contractId, _user.UserId, acceptedDate, file.Id);
        var dto = await LoadAsync(c, null, contractId, ct);
        return dto;
    }
}
