using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Support;

public sealed record SupportPackageRequest(string? SupportPackage, string? Reason);
public sealed record DueDateProposalRequest(DateTime ProposedDate, string Reason);
public sealed record DueDateResponseRequest(bool Accepted, string? Note);
public sealed record DueDateRecordRequest(bool Accepted, string CustomerContact, string? Note);
public sealed record ConvertToOpportunityRequest(string? Name, decimal? EstimatedValue, DateTime? ExpectedCloseDate, long? OwnerUserId, string? Note);

public sealed class ContractSupportPackageDto
{
    public long ContractId { get; set; }
    public string Code { get; set; } = "";
    public string Status { get; set; } = "";
    public string? SupportPackage { get; set; }
    public DateTime? WarrantyEndDate { get; set; }
    public DateTime? MaintenanceEndDate { get; set; }
    /// <summary>True when the contract is signed/in progress/completed and its warranty or maintenance still runs (or none is set).</summary>
    public bool CoverageActive { get; set; }
    /// <summary>Active SLA policies bound to this package.</summary>
    public int PolicyCount { get; set; }
}

public sealed class DueDateProposalDto
{
    public long Id { get; set; }
    public long TicketId { get; set; }
    public DateTime ProposedDate { get; set; }
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "";
    public string? ProposedByName { get; set; }
    public DateTime ProposedAt { get; set; }
    public string? RespondedByName { get; set; }
    public DateTime? RespondedAt { get; set; }
    public string? ResponseChannel { get; set; }
    public string? CustomerContact { get; set; }
    public string? ResponseNote { get; set; }
}

public sealed class TicketConversionDto
{
    public long Id { get; set; }
    public long TicketId { get; set; }
    public string TicketCode { get; set; } = "";
    public string TicketTitle { get; set; } = "";
    public string TicketStatus { get; set; } = "";
    public string TargetType { get; set; } = "";
    public long TargetId { get; set; }
    public string? TargetCode { get; set; }
    public string? TargetTitle { get; set; }
    public string? TargetStatus { get; set; }
    public string? TargetKind { get; set; }
    public string? Note { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Support package of the customer's active contract, used to choose a ticket's SLA policy (see SupportService.MatchPolicyAsync).
/// The ticket's own contract wins when it carries a package and still covers the customer; otherwise the highest package among the
/// customer's active contracts (signed / in progress / completed, warranty or maintenance not expired — or no coverage dates set).
/// Returns null when no active contract has a package: the default (package-less) policies apply.
/// </summary>
internal static class SupportPackageResolver
{
    internal const string ActiveCoverageSql = @"c.IsDeleted=0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED')
  AND (c.WarrantyEndDate IS NULL AND c.MaintenanceEndDate IS NULL OR c.WarrantyEndDate >= @today OR c.MaintenanceEndDate >= @today)";

    public static Task<string?> ResolveAsync(IDbConnection c, IDbTransaction? tx, long customerId, long? contractId, DateTime today) =>
        c.ExecuteScalarAsync<string?>($@"
SELECT TOP 1 c.SupportPackage FROM sales.Contracts c
WHERE c.CustomerId=@customerId AND c.SupportPackage IS NOT NULL AND {ActiveCoverageSql}
ORDER BY CASE WHEN c.Id=@contractId THEN 0 ELSE 1 END,
  CASE c.SupportPackage WHEN 'PREMIUM' THEN 0 WHEN 'STANDARD' THEN 1 ELSE 2 END, c.SignedAt DESC, c.Id DESC",
            new { customerId, contractId, today = today.Date }, tx);
}

/// <summary>
/// Support / SLA improvements (migration 0950): support package on the contract, agreed ticket deadlines negotiated with the customer
/// (portal answer or answer recorded by staff), overdue agreed-deadline alerts, and conversion of a ticket into an upgrade
/// opportunity, linked both ways. Customer users only ever reach their own company's tickets.
/// </summary>
public sealed class SupportSlaService
{
    private static readonly string[] ClosedStatuses = { TicketStatuses.Resolved, TicketStatuses.WaitingConfirmation, TicketStatuses.Closed };

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IServiceProvider _sp;
    private readonly IClock _clock;
    private readonly ILogger<SupportSlaService> _log;

    public SupportSlaService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IServiceProvider sp, IClock clock,
        ILogger<SupportSlaService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _sp = sp; _clock = clock; _log = log; }

    private bool IsCustomer => _user.CustomerId is not null;
    private INotificationWriter? Notifier => _sp.GetService<INotificationWriter>();
    private DateTime Today => VietnamTime.Today(_clock);

    private void RequireStaff(params string[] permissions)
    {
        if (IsCustomer || permissions.Any(p => !_user.Has(p))) throw new ForbiddenException();
    }

    private sealed record TicketInfo(long Id, string Code, string Title, string Description, long CustomerId, long? ProductId, string Status,
        long? AssigneeUserId, long? RequesterUserId, string ScopeDecision, DateTime? AgreedDueDate);

    private async Task<TicketInfo> TicketAsync(SqlConnection c, IDbTransaction? tx, long id, bool forUpdate = false)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalTickets) : !_user.Has(SupportPermissions.TicketsView)) throw new ForbiddenException();
        var t = await c.QuerySingleOrDefaultAsync<TicketInfo>($@"SELECT Id, Code, Title, Description, CustomerId, ProductId, Status, AssigneeUserId, RequesterUserId,
  ScopeDecision, CAST(AgreedDueDate AS DATETIME2) AS AgreedDueDate FROM sup.Tickets {(forUpdate ? "WITH (UPDLOCK, ROWLOCK)" : "")} WHERE Id=@id AND IsDeleted=0", new { id }, tx);
        if (t is null || (IsCustomer && t.CustomerId != _user.CustomerId)) throw new NotFoundException("Ticket", id);
        return t;
    }

    // ================================================================ support package on the contract
    public async Task<ContractSupportPackageDto> GetContractPackageAsync(long contractId, CancellationToken ct = default)
    {
        RequireStaff(Permissions.ContractsView);
        await using var c = await _db.OpenAsync(ct);
        return await LoadContractAsync(c, null, contractId, false);
    }

    private async Task<ContractSupportPackageDto> LoadContractAsync(SqlConnection c, IDbTransaction? tx, long contractId, bool forUpdate)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", contractId);
        p.Add("today", Today);
        var dto = await c.QuerySingleOrDefaultAsync<ContractSupportPackageDto>($@"
SELECT c.Id AS ContractId, c.Code, c.Status, c.SupportPackage, CAST(c.WarrantyEndDate AS DATETIME2) AS WarrantyEndDate, CAST(c.MaintenanceEndDate AS DATETIME2) AS MaintenanceEndDate,
  CAST(CASE WHEN {SupportPackageResolver.ActiveCoverageSql} THEN 1 ELSE 0 END AS BIT) AS CoverageActive,
  (SELECT COUNT(*) FROM sup.SlaPolicies s WHERE s.IsActive=1 AND s.SupportPackage=c.SupportPackage) AS PolicyCount
FROM sales.Contracts c {(forUpdate ? "WITH (UPDLOCK, ROWLOCK)" : "")} WHERE c.Id=@id AND c.IsDeleted=0 AND {scope}", p, tx);
        return dto ?? throw new NotFoundException("Contract", contractId);
    }

    /// <summary>
    /// Sets (or clears) the contract's support package. Requires contracts.update and the contract's data scope; closed contracts
    /// (CANCELLED / LIQUIDATED) cannot change. New tickets — and tickets whose priority/type is changed — use the new package.
    /// </summary>
    public async Task<ContractSupportPackageDto> SetContractPackageAsync(long contractId, SupportPackageRequest r, CancellationToken ct = default)
    {
        RequireStaff(Permissions.ContractsUpdate);
        var package = string.IsNullOrWhiteSpace(r.SupportPackage) ? null : r.SupportPackage.Trim().ToUpperInvariant();
        if (package is not null && !SupportPackages.All.Contains(package)) throw ValidationException.For("supportPackage", "Invalid support package.");
        if (r.Reason is { Length: > 500 }) throw ValidationException.For("reason", "Reason is too long (max 500).");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var current = await LoadContractAsync(c, tx, contractId, true);
        if (current.Status is "CANCELLED" or "LIQUIDATED")
            throw new BusinessRuleException("contract_closed", $"Contract {current.Code} is {current.Status}; its support package can no longer change.");
        if (current.SupportPackage != package)
        {
            await c.ExecuteAsync("UPDATE sales.Contracts SET SupportPackage=@package, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@contractId",
                new { package, contractId, uid = _user.UserId }, tx);
            await _audit.WriteAsync(c, tx, "SUPPORT_PACKAGE", "CONTRACT", contractId, new { current.SupportPackage }, new { SupportPackage = package, reason = r.Reason }, ct);
            _log.LogInformation("Contract {ContractId} support package {From} -> {To}", contractId, current.SupportPackage, package);
        }
        await tx.CommitAsync(ct);
        return await LoadContractAsync(c, null, contractId, false);
    }

    // ================================================================ agreed deadline
    public async Task<IReadOnlyList<DueDateProposalDto>> ListProposalsAsync(long ticketId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await TicketAsync(c, null, ticketId);
        return (await c.QueryAsync<DueDateProposalDto>(@"
SELECT p.Id, p.TicketId, CAST(p.ProposedDate AS DATETIME2) AS ProposedDate, p.Reason, p.Status, pb.FullName AS ProposedByName, p.ProposedAt,
  rb.FullName AS RespondedByName, p.RespondedAt, p.ResponseChannel, p.CustomerContact, p.ResponseNote
FROM sup.TicketDueDateProposals p JOIN sec.Users pb ON pb.Id=p.ProposedBy LEFT JOIN sec.Users rb ON rb.Id=p.RespondedBy
WHERE p.TicketId=@ticketId ORDER BY p.ProposedAt DESC, p.Id DESC", new { ticketId })).ToList();
    }

    /// <summary>Staff propose a due date to the customer (replaces a pending proposal). The customer is notified on the portal.</summary>
    public async Task<long> ProposeAsync(long ticketId, DueDateProposalRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsManage);
        var date = r.ProposedDate.Date;
        if (date < Today) throw ValidationException.For("proposedDate", "The proposed date cannot be in the past.");
        if (date > Today.AddDays(366)) throw ValidationException.For("proposedDate", "The proposed date must be within one year.");
        if (string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Length > 1000) throw ValidationException.For("reason", "A reason for the customer is required (max 1000).");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await TicketAsync(c, tx, ticketId, true);
        if (ClosedStatuses.Contains(t.Status))
            throw new BusinessRuleException("ticket_not_open", $"Ticket {t.Code} is {t.Status}; a due date can only be agreed while it is being handled.");
        var superseded = await c.ExecuteAsync("UPDATE sup.TicketDueDateProposals SET Status='SUPERSEDED' WHERE TicketId=@ticketId AND Status='PENDING'", new { ticketId }, tx);
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.TicketDueDateProposals (TicketId, ProposedDate, Reason, ProposedBy, ProposedAt)
OUTPUT INSERTED.Id VALUES (@ticketId, @date, @reason, @uid, @now)", new { ticketId, date, reason = r.Reason.Trim(), uid = _user.UserId, now = _clock.UtcNow }, tx);
        await History(c, tx, ticketId, "DueDateProposed", t.AgreedDueDate?.ToString("yyyy-MM-dd"), date.ToString("yyyy-MM-dd"), r.Reason.Trim());
        await _audit.WriteAsync(c, tx, "DUE_DATE_PROPOSED", "TICKET", ticketId, null, new { proposalId = id, proposedDate = date, r.Reason, superseded }, ct);
        if (Notifier is { } n)
        {
            var recipients = t.RequesterUserId is { } req ? new List<long> { req }
                : (await c.QueryAsync<long>(@"SELECT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles ro ON ro.Id=ur.RoleId AND ro.Code='CUSTOMER_ADMIN'
WHERE u.CustomerId=@cust AND u.UserType='CUSTOMER' AND u.IsActive=1 AND u.IsDeleted=0", new { cust = t.CustomerId }, tx)).ToList();
            foreach (var uid in recipients.Distinct())
                await n.NotifyAsync(c, tx, uid, "PORTAL_TICKET_DUE_PROPOSED", $"Đề xuất hạn xử lý ticket {t.Code}: {date:dd/MM/yyyy}", r.Reason.Trim(),
                    $"/portal/tickets/{ticketId}", "TICKET", ticketId, ct);
        }
        await tx.CommitAsync(ct);
        _log.LogInformation("Due date {Date:yyyy-MM-dd} proposed for ticket {TicketId} (proposal {ProposalId})", date, ticketId, id);
        return id;
    }

    /// <summary>The customer accepts or declines a pending proposal on the portal (declining needs a note).</summary>
    public async Task RespondAsync(long ticketId, long proposalId, DueDateResponseRequest r, CancellationToken ct = default)
    {
        if (!IsCustomer || !_user.Has(ProjectPermissions.PortalTickets)) throw new ForbiddenException();
        if (!r.Accepted && string.IsNullOrWhiteSpace(r.Note)) throw ValidationException.For("note", "Please tell us why the date does not suit you.");
        if (r.Note is { Length: > 1000 }) throw ValidationException.For("note", "Note is too long (max 1000).");
        await ApplyResponseAsync(ticketId, proposalId, r.Accepted, "PORTAL", null, r.Note, ct);
    }

    /// <summary>Staff record the customer's answer given outside the portal (phone, meeting, e-mail): who answered is mandatory.</summary>
    public async Task RecordResponseAsync(long ticketId, long proposalId, DueDateRecordRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsManage);
        if (string.IsNullOrWhiteSpace(r.CustomerContact) || r.CustomerContact.Length > 200)
            throw ValidationException.For("customerContact", "Name the customer contact who gave the answer (max 200).");
        if (r.Note is { Length: > 1000 }) throw ValidationException.For("note", "Note is too long (max 1000).");
        await ApplyResponseAsync(ticketId, proposalId, r.Accepted, "STAFF", r.CustomerContact.Trim(), r.Note, ct);
    }

    private async Task ApplyResponseAsync(long ticketId, long proposalId, bool accepted, string channel, string? contact, string? note, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await TicketAsync(c, tx, ticketId, true);
        var p = await c.QuerySingleOrDefaultAsync<(long Id, DateTime ProposedDate, string Status)>(
            "SELECT Id, CAST(ProposedDate AS DATETIME2), Status FROM sup.TicketDueDateProposals WITH (UPDLOCK, ROWLOCK) WHERE Id=@proposalId AND TicketId=@ticketId",
            new { proposalId, ticketId }, tx);
        if (p.Id == 0) throw new NotFoundException("Due date proposal", proposalId);
        if (p.Status != DueDateProposalStatuses.Pending)
            throw new BusinessRuleException("proposal_not_pending", $"This proposal has already been answered or replaced ({p.Status}).");
        if (accepted && ClosedStatuses.Contains(t.Status))
            throw new BusinessRuleException("ticket_not_open", $"Ticket {t.Code} is {t.Status}; a due date can only be agreed while it is being handled.");
        var status = accepted ? DueDateProposalStatuses.Accepted : DueDateProposalStatuses.Declined;
        var noteText = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        await c.ExecuteAsync(@"UPDATE sup.TicketDueDateProposals SET Status=@status, RespondedBy=@uid, RespondedAt=@now, ResponseChannel=@channel, CustomerContact=@contact,
  ResponseNote=@noteText WHERE Id=@proposalId", new { status, uid = _user.UserId, now = _clock.UtcNow, channel, contact, noteText, proposalId }, tx);
        if (accepted)
        {
            await c.ExecuteAsync(@"UPDATE sup.Tickets SET AgreedDueDate=@date, AgreedDueProposalId=@proposalId, AgreedDueOverdueNotifiedFor=NULL,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@ticketId", new { date = p.ProposedDate, proposalId, ticketId, uid = _user.UserId }, tx);
            await History(c, tx, ticketId, "AgreedDueDate", t.AgreedDueDate?.ToString("yyyy-MM-dd"), p.ProposedDate.ToString("yyyy-MM-dd"),
                channel == "PORTAL" ? "Khách hàng chấp nhận trên cổng" : $"Ghi nhận đồng ý của {contact}");
        }
        else
            await History(c, tx, ticketId, "DueDateDeclined", null, p.ProposedDate.ToString("yyyy-MM-dd"), noteText);
        await _audit.WriteAsync(c, tx, accepted ? "DUE_DATE_ACCEPTED" : "DUE_DATE_DECLINED", "TICKET", ticketId, new { t.AgreedDueDate },
            new { proposalId, proposedDate = p.ProposedDate, channel, customerContact = contact, note = noteText }, ct);
        if (t.AssigneeUserId is { } a && a != _user.UserId && Notifier is { } n)
            await n.NotifyAsync(c, tx, a, accepted ? "TICKET_DUE_DATE_ACCEPTED" : "TICKET_DUE_DATE_DECLINED",
                accepted ? $"Khách hàng đồng ý hạn {p.ProposedDate:dd/MM/yyyy} cho ticket {t.Code}" : $"Khách hàng không đồng ý hạn {p.ProposedDate:dd/MM/yyyy} cho ticket {t.Code}",
                noteText, $"/tickets/{ticketId}", "TICKET", ticketId, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Due date proposal {ProposalId} of ticket {TicketId} {Status} via {Channel}", proposalId, ticketId, status, channel);
    }

    public async Task WithdrawAsync(long ticketId, long proposalId, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsManage);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await TicketAsync(c, tx, ticketId, true);
        var n = await c.ExecuteAsync("UPDATE sup.TicketDueDateProposals SET Status='WITHDRAWN', RespondedBy=@uid, RespondedAt=@now WHERE Id=@proposalId AND TicketId=@ticketId AND Status='PENDING'",
            new { proposalId, ticketId, uid = _user.UserId, now = _clock.UtcNow }, tx);
        if (n == 0)
        {
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sup.TicketDueDateProposals WHERE Id=@proposalId AND TicketId=@ticketId", new { proposalId, ticketId }, tx) == 0)
                throw new NotFoundException("Due date proposal", proposalId);
            throw new BusinessRuleException("proposal_not_pending", "Only a pending proposal can be withdrawn.");
        }
        await History(c, tx, ticketId, "DueDateWithdrawn", null, proposalId.ToString(), null);
        await _audit.WriteAsync(c, tx, "DUE_DATE_WITHDRAWN", "TICKET", ticketId, null, new { proposalId }, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Agreed deadlines that passed (Vietnam calendar day) while the ticket is still being handled: notifies the assignee (support
    /// managers when unassigned) and publishes <c>ticket.agreed_due_overdue</c> — once per agreed date.
    /// </summary>
    public async Task<int> ScanAgreedDeadlinesAsync(CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        var today = Today;
        var rows = (await c.QueryAsync<(long Id, string Code, string Title, long? AssigneeUserId, DateTime AgreedDueDate, long CustomerId)>(@"
SELECT Id, Code, Title, AssigneeUserId, CAST(AgreedDueDate AS DATETIME2), CustomerId FROM sup.Tickets
WHERE IsDeleted=0 AND AgreedDueDate IS NOT NULL AND AgreedDueDate < @today AND Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')
  AND (AgreedDueOverdueNotifiedFor IS NULL OR AgreedDueOverdueNotifiedFor <> AgreedDueDate)", new { today })).ToList();
        var published = 0;
        foreach (var t in rows)
        {
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
            var claimed = await c.ExecuteAsync(@"UPDATE sup.Tickets SET AgreedDueOverdueNotifiedFor=AgreedDueDate WHERE Id=@Id AND AgreedDueDate=@AgreedDueDate
  AND (AgreedDueOverdueNotifiedFor IS NULL OR AgreedDueOverdueNotifiedFor <> AgreedDueDate)", new { t.Id, t.AgreedDueDate }, tx);
            if (claimed == 0) { await tx.RollbackAsync(ct); continue; }
            var daysLate = (int)(today - t.AgreedDueDate.Date).TotalDays;
            await History(c, tx, t.Id, "AgreedDueOverdue", null, t.AgreedDueDate.ToString("yyyy-MM-dd"), $"{daysLate}", system: true);
            var targets = t.AssigneeUserId is { } a ? new List<long> { a } : (await SupportService.SupportManagersAsync(c, tx)).ToList();
            if (Notifier is { } n)
                foreach (var uid in targets.Distinct())
                    await n.NotifyAsync(c, tx, uid, "TICKET_AGREED_DUE_OVERDUE", $"Ticket {t.Code} đã quá hạn thống nhất với khách ({t.AgreedDueDate:dd/MM/yyyy})", t.Title,
                        $"/tickets/{t.Id}", "TICKET", t.Id, ct);
            await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.TicketAgreedDueOverdue, "TICKET", t.Id,
                new { ticketId = t.Id, agreedDueDate = t.AgreedDueDate.ToString("yyyy-MM-dd"), daysLate, assigneeUserId = t.AssigneeUserId, customerId = t.CustomerId }), ct);
            await tx.CommitAsync(ct);
            published++;
            _log.LogInformation("Agreed deadline {Date:yyyy-MM-dd} of ticket {TicketId} is overdue", t.AgreedDueDate, t.Id);
        }
        return published;
    }

    // ================================================================ conversion to upgrade opportunity / links
    /// <summary>
    /// Turns a ticket into an upgrade sale: creates an opportunity (OpportunityService rules: customer data scope, active owner,
    /// opportunity.created) and links it to the ticket. Work judged covered by the contract (IN_SCOPE) is not sold; a ticket keeps at
    /// most one live (not LOST) upgrade opportunity.
    /// </summary>
    public async Task<long> ConvertToOpportunityAsync(long ticketId, ConvertToOpportunityRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsView, Permissions.OpportunitiesCreate);
        if (r.Name is { Length: > 300 }) throw ValidationException.For("name", "Name is too long (max 300).");
        if (r.EstimatedValue is < 0) throw ValidationException.For("estimatedValue", "Estimated value cannot be negative.");
        if (r.ExpectedCloseDate is { } d && d.Date < Today) throw ValidationException.For("expectedCloseDate", "Expected close date cannot be in the past.");
        if (r.Note is { Length: > 1000 }) throw ValidationException.For("note", "Note is too long (max 1000).");
        var opps = _sp.GetRequiredService<OpportunityService>();
        var customers = _sp.GetRequiredService<CustomerService>();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await TicketAsync(c, tx, ticketId, true);
        if (t.ScopeDecision == "IN_SCOPE")
            throw new BusinessRuleException("ticket_in_scope", "The ticket is covered by the contract (IN_SCOPE); it cannot be sold as an upgrade.");
        var live = await c.ExecuteScalarAsync<string?>(@"SELECT TOP 1 o.Code FROM sup.TicketConversions x JOIN crm.Opportunities o ON o.Id=x.TargetId
WHERE x.TicketId=@ticketId AND x.TargetType='OPPORTUNITY' AND o.IsDeleted=0 AND o.Stage<>'LOST'", new { ticketId }, tx);
        if (live is not null) throw new BusinessRuleException("ticket_already_converted", $"Ticket {t.Code} is already linked to opportunity {live}.");
        var customer = await customers.GetScopedAsync(c, tx, t.CustomerId, ct);
        var owner = r.OwnerUserId ?? customer.OwnerUserId ?? _user.UserId;
        if (owner is not null) await TaskService.EnsureActiveUserAsync(c, tx, owner.Value, ct);
        var name = string.IsNullOrWhiteSpace(r.Name) ? $"Nâng cấp: {t.Title}" : r.Name.Trim();
        var needs = $"Từ ticket {t.Code}: {t.Title}\n{(string.IsNullOrWhiteSpace(r.Note) ? "" : r.Note.Trim() + "\n")}{t.Description}";
        var oppId = await opps.InsertAsync(c, tx, new OpportunityService.NewOpportunity(name, t.CustomerId, null, null, t.ProductId, OpportunityStages.New,
            r.EstimatedValue ?? 0, "VND", null, r.ExpectedCloseDate?.Date, owner, needs, null), ct);
        await c.ExecuteAsync("INSERT INTO sup.TicketConversions (TicketId, TargetType, TargetId, Note, CreatedBy) VALUES (@ticketId, 'OPPORTUNITY', @oppId, @note, @uid)",
            new { ticketId, oppId, note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(), uid = _user.UserId }, tx);
        await History(c, tx, ticketId, "Opportunity", null, oppId.ToString(), name);
        await _audit.WriteAsync(c, tx, "CONVERT_OPPORTUNITY", "TICKET", ticketId, null, new { opportunityId = oppId, name, r.EstimatedValue, ownerUserId = owner }, ct);
        if (owner is { } o && o != _user.UserId && Notifier is { } n)
            await n.NotifyAsync(c, tx, o, "OPPORTUNITY_FROM_TICKET", $"Cơ hội nâng cấp mới từ ticket {t.Code}", name, $"/opportunities/{oppId}", "OPPORTUNITY", oppId, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Ticket {TicketId} converted to opportunity {OpportunityId}", ticketId, oppId);
        return oppId;
    }

    private const string ConversionSelect = @"
SELECT x.Id, x.TicketId, t.Code AS TicketCode, t.Title AS TicketTitle, t.Status AS TicketStatus, x.TargetType, x.TargetId,
  COALESCE(o.Code, cr.Code, bg.Code) AS TargetCode, COALESCE(o.Name, cr.Title, bg.Title) AS TargetTitle, COALESCE(o.Stage, cr.Status, bg.Status) AS TargetStatus,
  cr.Kind AS TargetKind,
  x.Note, u.FullName AS CreatedByName, x.CreatedAt
FROM sup.TicketConversions x JOIN sup.Tickets t ON t.Id=x.TicketId
LEFT JOIN crm.Opportunities o ON x.TargetType='OPPORTUNITY' AND o.Id=x.TargetId
LEFT JOIN sup.ChangeRequests cr ON x.TargetType='CHANGE_REQUEST' AND cr.Id=x.TargetId
LEFT JOIN sup.Bugs bg ON x.TargetType='BUG' AND bg.Id=x.TargetId
LEFT JOIN sec.Users u ON u.Id=x.CreatedBy";

    /// <summary>Opportunities, change requests / upgrade projects and bugs created from the ticket (staff only).</summary>
    public async Task<IReadOnlyList<TicketConversionDto>> ListConversionsAsync(long ticketId, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsView);
        await using var c = await _db.OpenAsync(ct);
        await TicketAsync(c, null, ticketId);
        return (await c.QueryAsync<TicketConversionDto>($"{ConversionSelect} WHERE x.TicketId=@ticketId ORDER BY x.CreatedAt DESC, x.Id DESC", new { ticketId })).ToList();
    }

    /// <summary>Source ticket(s) of an opportunity, for its detail page (opportunity data scope applies).</summary>
    public async Task<IReadOnlyList<TicketConversionDto>> ListOpportunitySourcesAsync(long opportunityId, CancellationToken ct = default)
    {
        RequireStaff(Permissions.OpportunitiesView);
        await using var c = await _db.OpenAsync(ct);
        await _sp.GetRequiredService<OpportunityService>().GetScopedAsync(c, null, opportunityId, ct);
        return (await c.QueryAsync<TicketConversionDto>($"{ConversionSelect} WHERE x.TargetType='OPPORTUNITY' AND x.TargetId=@opportunityId AND t.IsDeleted=0",
            new { opportunityId })).ToList();
    }

    private Task History(SqlConnection c, IDbTransaction tx, long ticketId, string field, string? oldValue, string? newValue, string? note, bool system = false) =>
        c.ExecuteAsync("INSERT INTO sup.TicketHistory (TicketId, Field, OldValue, NewValue, Note, ChangedBy) VALUES (@ticketId, @field, @oldValue, @newValue, @note, @uid)",
            new { ticketId, field, oldValue, newValue, note, uid = system ? null : _user.UserId }, tx);
}
