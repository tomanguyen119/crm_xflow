using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Delivery;

namespace XFlow.Crm.Infrastructure.Support;

public sealed record TicketListQuery(int Page = 1, int PageSize = 20, string? Search = null, string? Status = null, string? Priority = null,
    string? TicketType = null, long? CustomerId = null, long? AssigneeUserId = null, bool? SlaRiskOnly = null, bool? OpenOnly = null,
    string? ProductLine = null, string? StatusGroup = null);

public sealed record CreateTicketRequest(long? CustomerId, long? ContractId, long? ProjectId, long? ProductId, string? SoftwareVersion,
    string TicketType, string Title, string Description, string? Impact, string? Priority, string? RequesterName);

public sealed record UpdateTicketRequest(string Title, string Description, string TicketType, string Impact, string Priority, long? ProductId,
    string? SoftwareVersion, long? ContractId, long? ProjectId, string RowVersion);

public sealed record TicketStatusRequest(string Status, string? Note);
public sealed record TicketCommentRequest(string Body, bool IsInternal, long[]? MentionUserIds = null);
public sealed record ScopeDecisionRequest(string ScopeDecision, string? ScopeNote);
public sealed record SatisfactionRequest(int Score, string? Note);
public sealed record ConvertToChangeRequest(string? Title, decimal? EstimatedEffortDays, decimal? EstimatedCost, bool IsBillable, string? Kind = null);
public sealed record ConvertToProjectTaskRequest(long ProjectId, long? PhaseId, long? AssigneeUserId, DateTime? DueDate);
public sealed record SlaPolicyRequest(string Name, long? ContractId, string? ProductLine, string? TicketType, string Priority,
    int FirstResponseMinutes, int ResolutionMinutes, bool BusinessHoursOnly, int WarningPercent, bool IsActive, string? SupportPackage = null,
    string? RowVersion = null, long? ProductId = null);
/// <summary>Full update of a change request. <paramref name="Reason"/> is mandatory for REJECTED/CANCELLED and for turning billable work into free work.</summary>
public sealed record ChangeRequestUpdate(string Title, string? Description, decimal? EstimatedEffortDays, decimal? EstimatedCost, bool IsBillable, string Status,
    long? QuotationId, string? Reason = null);
public sealed record KnowledgeArticleRequest(string Title, string Body, string? ProductLine, string? Tags, bool IsPublic, string Status);

/// <summary>
/// Support desk: tickets (portal + staff), SLA by contract/product/package/product line/type/priority with business hours and pause while
/// waiting for the customer, comments, history, scope check against warranty/maintenance, change requests, knowledge base.
/// Customer users only ever see their own company's tickets and never internal comments.
/// </summary>
public sealed class SupportService
{
    private static readonly string[] Types = { "BUG", "BUSINESS_ERROR", "SUPPORT", "HOWTO", "CHANGE_REQUEST", "FEATURE_REQUEST", "INTEGRATION", "UPGRADE", "MAINTENANCE" };
    private static readonly string[] Levels = { "CRITICAL", "HIGH", "MEDIUM", "LOW" };

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IServiceProvider _sp;
    private readonly IClock _clock;
    private readonly SlaCalculator _sla;
    private readonly ILogger<SupportService> _log;

    public SupportService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IServiceProvider sp, IClock clock,
        SlaCalculator sla, ILogger<SupportService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _sp = sp; _clock = clock; _sla = sla; _log = log; }

    private bool IsCustomer => _user.CustomerId is not null;
    private INotificationWriter? Notifier => _sp.GetService<INotificationWriter>();

    private void RequireStaff(string permission) { if (IsCustomer || !_user.Has(permission)) throw new ForbiddenException(); }

    private sealed record TicketRow(long Id, string Code, long CustomerId, long? ContractId, long? ProductId, string? ProductLine, string TicketType, string Priority, string Status,
        long? AssigneeUserId, long? RequesterUserId, long? SlaPolicyId, DateTime CreatedAt, DateTime? FirstRespondedAt, DateTime? SlaPausedAt, int SlaPausedMinutes,
        DateTime? ResolutionDueAt, DateTime? FirstResponseDueAt, string Title, string ScopeDecision, DateTime? ResolvedAt, int? SlaResolutionRemainingMinutes);

    private async Task<TicketRow> LoadAsync(SqlConnection c, long id, IDbTransaction? tx = null, bool forUpdate = false)
    {
        var t = await c.QuerySingleOrDefaultAsync<TicketRow>($@"SELECT Id, Code, CustomerId, ContractId, ProductId, ProductLine, TicketType, Priority, Status, AssigneeUserId, RequesterUserId,
SlaPolicyId, CreatedAt, FirstRespondedAt, SlaPausedAt, SlaPausedMinutes, ResolutionDueAt, FirstResponseDueAt, Title, ScopeDecision, ResolvedAt,
SlaResolutionRemainingMinutes
FROM sup.Tickets {(forUpdate ? "WITH (UPDLOCK)" : "")} WHERE Id=@id AND IsDeleted=0", new { id }, tx);
        if (t is null) throw new NotFoundException("Ticket", id);
        if (IsCustomer && t.CustomerId != _user.CustomerId) throw new NotFoundException("Ticket", id);
        if (!IsCustomer && !_user.Has(SupportPermissions.TicketsView)) throw new ForbiddenException();
        return t;
    }

    // ---------------------------------------------------------------- list / get
    public async Task<PagedResult<dynamic>> ListAsync(TicketListQuery q, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalTickets) : !_user.Has(SupportPermissions.TicketsView)) throw new ForbiddenException();
        var pr = new PageRequest(q.Page, q.PageSize, q.Search);
        var p = new DynamicParameters();
        var where = new List<string> { "t.IsDeleted=0" };
        if (IsCustomer) { where.Add("t.CustomerId=@cust"); p.Add("cust", _user.CustomerId); }
        else if (q.CustomerId is not null) { where.Add("t.CustomerId=@cid"); p.Add("cid", q.CustomerId); }
        if (!string.IsNullOrWhiteSpace(q.Search)) { where.Add("(t.Title LIKE @s OR t.Code LIKE @s OR cu.Name LIKE @s)"); p.Add("s", $"%{q.Search.Trim()}%"); }
        if (q.Status is not null) { where.Add("t.Status=@status"); p.Add("status", q.Status); }
        if (q.OpenOnly == true) where.Add("t.Status <> 'CLOSED'");
        if (q.Priority is not null) { where.Add("t.Priority=@priority"); p.Add("priority", q.Priority); }
        if (q.TicketType is not null) { where.Add("t.TicketType=@type"); p.Add("type", q.TicketType); }
        if (q.AssigneeUserId is not null) { where.Add("t.AssigneeUserId=@assignee"); p.Add("assignee", q.AssigneeUserId); }
        if (q.ProductLine is not null) { where.Add("t.ProductLine=@line"); p.Add("line", q.ProductLine); }
        if (!string.IsNullOrWhiteSpace(q.StatusGroup)) where.Add(Projects.DeliveryFilters.TicketGroupSql(q.StatusGroup.Trim().ToUpperInvariant()));   // dashboard drill-down
        if (q.SlaRiskOnly == true) where.Add("t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED') AND (t.ResolutionBreached=1 OR t.ResponseBreached=1 OR t.ResolutionDueAt < DATEADD(HOUR, 4, SYSUTCDATETIME()))");
        p.Add("offset", pr.Offset); p.Add("take", pr.SafePageSize);
        var w = string.Join(" AND ", where);
        await using var c = await _db.OpenAsync(ct);
        using var g = await c.QueryMultipleAsync($@"
SELECT COUNT(*) FROM sup.Tickets t JOIN crm.Customers cu ON cu.Id=t.CustomerId WHERE {w};
SELECT t.Id, t.Code, t.CustomerId, cu.Name AS CustomerName, t.ProductLine, t.TicketType, t.Title, t.Impact, t.Priority, t.Status, t.Channel,
       t.AssigneeUserId, a.FullName AS AssigneeName, t.FirstResponseDueAt, t.ResolutionDueAt, t.FirstRespondedAt, t.ResolvedAt, t.ClosedAt,
       t.ResponseBreached, t.ResolutionBreached, t.ReopenCount, t.AgreedDueDate, t.CreatedAt, t.UpdatedAt
FROM sup.Tickets t JOIN crm.Customers cu ON cu.Id=t.CustomerId LEFT JOIN sec.Users a ON a.Id=t.AssigneeUserId
WHERE {w} ORDER BY CASE t.Priority WHEN 'CRITICAL' THEN 0 WHEN 'HIGH' THEN 1 WHEN 'MEDIUM' THEN 2 ELSE 3 END, t.CreatedAt DESC
OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY;", p);
        var total = await g.ReadSingleAsync<int>();
        return new PagedResult<dynamic>((await g.ReadAsync()).ToList(), total, pr.SafePage, pr.SafePageSize);
    }

    public async Task<object> GetAsync(long id, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAsync(c, id);
        var ticket = (IDictionary<string, object?>)await c.QuerySingleAsync(@"
SELECT t.Id, t.Code, t.CustomerId, cu.Name AS CustomerName, t.ContractId, ctr.Code AS ContractCode, t.ProjectId, pj.Code AS ProjectCode,
       t.ProductId, pr.Name AS ProductName, t.ProductLine, t.SoftwareVersion, t.TicketType, t.Title, t.Description, t.Impact, t.Priority, t.Status, t.Channel,
       t.RequesterUserId, ISNULL(rq.FullName, t.RequesterName) AS RequesterName, t.AssigneeUserId, a.FullName AS AssigneeName,
       t.SlaPolicyId, sp.Name AS SlaPolicyName, t.FirstResponseDueAt, t.ResolutionDueAt, t.FirstRespondedAt, t.ResolvedAt, t.ClosedAt,
       t.ResponseBreached, t.ResolutionBreached, t.ReopenCount, t.SupportPackage, t.AgreedDueDate, t.ScopeDecision, t.ScopeNote, t.LinkedProjectTaskId, t.SatisfactionScore, t.SatisfactionNote,
       t.CreatedAt, t.UpdatedAt, CONVERT(VARCHAR(50), CAST(t.RowVersion AS VARBINARY(8)), 2) AS RowVersionHex
FROM sup.Tickets t JOIN crm.Customers cu ON cu.Id=t.CustomerId LEFT JOIN sales.Contracts ctr ON ctr.Id=t.ContractId LEFT JOIN prj.Projects pj ON pj.Id=t.ProjectId
LEFT JOIN crm.Products pr ON pr.Id=t.ProductId LEFT JOIN sec.Users rq ON rq.Id=t.RequesterUserId LEFT JOIN sec.Users a ON a.Id=t.AssigneeUserId
LEFT JOIN sup.SlaPolicies sp ON sp.Id=t.SlaPolicyId WHERE t.Id=@id", new { id });
        ticket["rowVersion"] = Convert.ToBase64String(Convert.FromHexString((string)ticket["RowVersionHex"]!));
        ticket.Remove("RowVersionHex");
        if (IsCustomer) { ticket.Remove("ScopeNote"); ticket.Remove("SlaPolicyName"); }
        var commentRows = await c.QueryAsync(@"SELECT cm.Id, cm.AuthorUserId, u.FullName AS AuthorName, u.UserType AS AuthorType, cm.Body, cm.IsInternal, cm.CreatedAt,
  cm.MentionUserIdsCsv
FROM sup.TicketComments cm JOIN sec.Users u ON u.Id=cm.AuthorUserId WHERE cm.TicketId=@id AND cm.IsDeleted=0 AND (@cust=0 OR cm.IsInternal=0) ORDER BY cm.CreatedAt",
            new { id, cust = IsCustomer ? 1 : 0 });
        var commentFiles = await c.QueryAsync(@"SELECT f.EntityId AS CommentId, f.Id, f.FileName, f.ContentType, f.SizeBytes, f.ScanStatus FROM core.Files f
WHERE f.EntityType='TICKET_COMMENT' AND f.IsDeleted=0 AND (@cust=0 OR f.IsCustomerVisible=1)
  AND f.EntityId IN (SELECT cm.Id FROM sup.TicketComments cm WHERE cm.TicketId=@id AND cm.IsDeleted=0 AND (@cust=0 OR cm.IsInternal=0)) ORDER BY f.Id",
            new { id, cust = IsCustomer ? 1 : 0 });
        var comments = ChildRowsJson.Attach(commentRows, commentFiles, "Id", "CommentId", "AttachmentsJson");
        var history = IsCustomer
            ? await c.QueryAsync("SELECT h.Field, h.OldValue, h.NewValue, h.ChangedAt FROM sup.TicketHistory h WHERE h.TicketId=@id AND h.Field='Status' ORDER BY h.ChangedAt", new { id })
            : await c.QueryAsync("SELECT h.Id, h.Field, h.OldValue, h.NewValue, h.Note, u.FullName AS ChangedByName, h.ChangedAt FROM sup.TicketHistory h LEFT JOIN sec.Users u ON u.Id=h.ChangedBy WHERE h.TicketId=@id ORDER BY h.ChangedAt", new { id });
        var changeRequests = IsCustomer ? Enumerable.Empty<dynamic>()
            : await c.QueryAsync("SELECT Id, Code, Kind, Title, Status, EstimatedEffortDays, EstimatedCost, IsBillable FROM sup.ChangeRequests WHERE TicketId=@id AND IsDeleted=0", new { id });
        return new { ticket, comments, history, changeRequests };
    }

    // ---------------------------------------------------------------- create
    public async Task<long> CreateAsync(CreateTicketRequest r, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalTickets) : !_user.Has(SupportPermissions.TicketsManage)) throw new ForbiddenException();
        Require(Types.Contains(r.TicketType), "ticketType", "Invalid ticket type.");
        Require(!string.IsNullOrWhiteSpace(r.Title) && r.Title.Length <= 300, "title", "Title is required (max 300).");
        Require(!string.IsNullOrWhiteSpace(r.Description), "description", "Description is required.");
        var impact = r.Impact ?? "MEDIUM";
        Require(Levels.Contains(impact), "impact", "Invalid impact.");
        // customers declare impact; staff set the working priority (customer priority = impact until triaged)
        var priority = IsCustomer ? impact : r.Priority ?? impact;
        Require(Levels.Contains(priority), "priority", "Invalid priority.");
        var customerId = IsCustomer ? _user.CustomerId!.Value : r.CustomerId ?? throw ValidationException.For("customerId", "Customer is required.");

        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Customers WHERE Id=@customerId AND IsDeleted=0", new { customerId }, tx) == 0)
            throw ValidationException.For("customerId", "Customer not found.");
        if (r.ContractId is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Contracts WHERE Id=@ContractId AND CustomerId=@customerId AND IsDeleted=0", new { r.ContractId, customerId }, tx) == 0)
            throw ValidationException.For("contractId", "Contract not found for this customer.");
        if (r.ProjectId is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE Id=@ProjectId AND CustomerId=@customerId AND IsDeleted=0", new { r.ProjectId, customerId }, tx) == 0)
            throw ValidationException.For("projectId", "Project not found for this customer.");
        var productLine = r.ProductId is null ? null : await c.ExecuteScalarAsync<string?>("SELECT ProductLine FROM crm.Products WHERE Id=@ProductId", new { r.ProductId }, tx);
        // default contract: the customer's newest active contract covering the product
        var contractId = r.ContractId ?? await c.ExecuteScalarAsync<long?>(@"SELECT TOP 1 ct.Id FROM sales.Contracts ct WHERE ct.CustomerId=@customerId AND ct.IsDeleted=0
  AND ct.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND (@ProductId IS NULL OR EXISTS (SELECT 1 FROM sales.ContractItems i WHERE i.ContractId=ct.Id AND i.ProductId=@ProductId))
ORDER BY ct.SignedAt DESC", new { customerId, r.ProductId }, tx);

        var now = _clock.UtcNow;
        var package = await SupportPackageResolver.ResolveAsync(c, tx, customerId, contractId, VietnamTime.Today(_clock));
        var policy = await MatchPolicyAsync(c, tx, contractId, r.ProductId, package, productLine, r.TicketType, priority);
        var (respDue, resolDue) = policy is null ? ((DateTime?)null, (DateTime?)null)
            : (_sla.AddMinutes(now, policy.FirstResponseMinutes, policy.BusinessHoursOnly), _sla.AddMinutes(now, policy.ResolutionMinutes, policy.BusinessHoursOnly));
        var scope = await SuggestScopeAsync(c, tx, contractId, r.TicketType);
        var assignee = await PickAssigneeAsync(c, tx, productLine);

        var id = await c.ExecuteScalarAsync<long>(@"
INSERT INTO sup.Tickets (CustomerId, ContractId, ProjectId, ProductId, ProductLine, SoftwareVersion, TicketType, Title, Description, Impact, Priority, Status, Channel,
  RequesterUserId, RequesterName, AssigneeUserId, SlaPolicyId, FirstResponseDueAt, ResolutionDueAt, ScopeDecision, ScopeNote, CreatedAt, CreatedBy, SlaHolidayChangeId, SupportPackage)
OUTPUT INSERTED.Id VALUES (@customerId, @contractId, @ProjectId, @ProductId, @productLine, @SoftwareVersion, @TicketType, @Title, @Description, @impact, @priority, 'NEW', @channel,
  @requester, @RequesterName, @assignee, @policyId, @respDue, @resolDue, @scopeDecision, @scopeNote, @now, @uid, (SELECT MAX(Id) FROM core.HolidayChanges), @package)",
            new
            {
                customerId, contractId, r.ProjectId, r.ProductId, productLine, r.SoftwareVersion, r.TicketType, r.Title, r.Description, impact, priority,
                channel = IsCustomer ? "PORTAL" : "STAFF", requester = IsCustomer ? _user.UserId : null, r.RequesterName, assignee, policyId = policy?.Id,
                respDue, resolDue, scopeDecision = scope.Decision, scopeNote = scope.Note, now, uid = _user.UserId, package
            }, tx);
        await History(c, tx, id, "Status", null, "NEW", null);
        if (assignee is not null && Notifier is { } n)
            await n.NotifyAsync(c, tx, assignee.Value, "TICKET_ASSIGNED", $"Ticket mới [{priority}]: {r.Title}", null, $"/tickets/{id}", "TICKET", id, ct);
        await _audit.WriteAsync(c, tx, "CREATE", "TICKET", id, null, new { customerId, r.TicketType, priority, r.Title, supportPackage = package, slaPolicyId = policy?.Id }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.TicketCreated, "TICKET", id,
            new { ticketId = id, customerId, r.TicketType, priority, assigneeUserId = assignee, channel = IsCustomer ? "PORTAL" : "STAFF" }), ct);
        await tx.CommitAsync(ct);
        return id;
    }

    private sealed record PolicyRow(long Id, int FirstResponseMinutes, int ResolutionMinutes, bool BusinessHoursOnly, int WarningPercent);

    /// <summary>
    /// Most specific active policy for the priority: contract (32) &gt; product (16) &gt; support package (8) &gt; product line (4) &gt; ticket type (2);
    /// unset fields match anything. A policy bound to a support package only applies to tickets whose customer has that package on an active
    /// contract (<see cref="SupportPackageResolver"/>); without a package the default (package-less) policies apply.
    /// </summary>
    private static async Task<PolicyRow?> MatchPolicyAsync(SqlConnection c, IDbTransaction tx, long? contractId, long? productId, string? package, string? productLine,
        string ticketType, string priority) =>
        await c.QueryFirstOrDefaultAsync<PolicyRow>(@"
SELECT TOP 1 Id, FirstResponseMinutes, ResolutionMinutes, BusinessHoursOnly, WarningPercent FROM sup.SlaPolicies
WHERE IsActive=1 AND Priority=@priority
  AND (ContractId IS NULL OR ContractId=@contractId) AND (ProductId IS NULL OR ProductId=@productId) AND (SupportPackage IS NULL OR SupportPackage=@package)
  AND (ProductLine IS NULL OR ProductLine=@productLine) AND (TicketType IS NULL OR TicketType=@ticketType)
ORDER BY (CASE WHEN ContractId IS NOT NULL THEN 32 ELSE 0 END + CASE WHEN ProductId IS NOT NULL THEN 16 ELSE 0 END + CASE WHEN SupportPackage IS NOT NULL THEN 8 ELSE 0 END
  + CASE WHEN ProductLine IS NOT NULL THEN 4 ELSE 0 END + CASE WHEN TicketType IS NOT NULL THEN 2 ELSE 0 END) DESC, Id",
            new { contractId, productId, package, productLine, ticketType, priority }, tx);

    /// <summary>
    /// Suggests (never decides) whether work is covered: defects under active warranty/maintenance are IN_SCOPE; change/feature/upgrade
    /// requests are BILLABLE pending review; anything else stays UNDECIDED for the support lead.
    /// </summary>
    private async Task<(string Decision, string? Note)> SuggestScopeAsync(SqlConnection c, IDbTransaction tx, long? contractId, string type)
    {
        if (type is "CHANGE_REQUEST" or "FEATURE_REQUEST" or "UPGRADE" or "INTEGRATION")
            return ("BILLABLE", "Yêu cầu phát triển/thay đổi: cần đánh giá phạm vi và báo giá trước khi cam kết.");
        if (contractId is null) return ("UNDECIDED", "Không tìm thấy hợp đồng hiệu lực.");
        var cover = await c.QuerySingleAsync<(DateTime? WarrantyEnd, DateTime? MaintenanceEnd)>(
            "SELECT CAST(WarrantyEndDate AS DATETIME2), CAST(MaintenanceEndDate AS DATETIME2) FROM sales.Contracts WHERE Id=@contractId", new { contractId }, tx);
        var today = VietnamTime.Today(_clock);
        if (type is "BUG" or "BUSINESS_ERROR" or "SUPPORT" or "HOWTO" or "MAINTENANCE")
        {
            if (cover.WarrantyEnd >= today) return ("IN_SCOPE", $"Trong thời hạn bảo hành (đến {cover.WarrantyEnd:dd/MM/yyyy}).");
            if (cover.MaintenanceEnd >= today) return ("IN_SCOPE", $"Trong thời hạn bảo trì (đến {cover.MaintenanceEnd:dd/MM/yyyy}).");
            return ("BILLABLE", "Hết bảo hành và bảo trì: cần báo giá hoặc gia hạn bảo trì.");
        }
        return ("UNDECIDED", null);
    }

    /// <summary>Least-loaded active SUPPORT user (skill SUPPORT_{LINE} preferred). Returns null when no support staff exists.</summary>
    private static Task<long?> PickAssigneeAsync(SqlConnection c, IDbTransaction tx, string? productLine) =>
        c.ExecuteScalarAsync<long?>(@"
SELECT TOP 1 u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles r ON r.Id=ur.RoleId AND r.Code='SUPPORT'
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'
ORDER BY CASE WHEN EXISTS (SELECT 1 FROM sec.EmployeeSkills s WHERE s.UserId=u.Id AND s.SkillCode=CONCAT('SUPPORT_', @productLine)) THEN 0 ELSE 1 END,
  (SELECT COUNT(*) FROM sup.Tickets t WHERE t.AssigneeUserId=u.Id AND t.IsDeleted=0 AND t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')), u.Id",
            new { productLine }, tx);

    // ---------------------------------------------------------------- update / assign / status
    public async Task UpdateAsync(long id, UpdateTicketRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsManage);
        Require(Types.Contains(r.TicketType), "ticketType", "Invalid ticket type.");
        Require(Levels.Contains(r.Impact) && Levels.Contains(r.Priority), "priority", "Invalid impact/priority.");
        Require(!string.IsNullOrWhiteSpace(r.Title), "title", "Title is required.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        var productLine = r.ProductId is null ? null : await c.ExecuteScalarAsync<string?>("SELECT ProductLine FROM crm.Products WHERE Id=@ProductId", new { r.ProductId }, tx);
        var n = await c.ExecuteAsync(@"UPDATE sup.Tickets SET Title=@Title, Description=@Description, TicketType=@TicketType, Impact=@Impact, Priority=@Priority,
ProductId=@ProductId, ProductLine=@productLine, SoftwareVersion=@SoftwareVersion, ContractId=@ContractId, ProjectId=@ProjectId, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id AND RowVersion=@rv", new { id, r.Title, r.Description, r.TicketType, r.Impact, r.Priority, r.ProductId, productLine, r.SoftwareVersion, r.ContractId, r.ProjectId,
            uid = _user.UserId, rv = Convert.FromBase64String(r.RowVersion) }, tx);
        if (n == 0) throw new ConflictException("The ticket was modified by someone else. Reload and try again.");
        if (t.Priority != r.Priority || t.TicketType != r.TicketType || t.ProductId != r.ProductId)
        {
            await History(c, tx, id, "Priority", t.Priority, r.Priority, "SLA recalculated");
            await RecalculateSlaAsync(c, tx, id, t.CustomerId, r.ContractId, r.ProductId, productLine, r.TicketType, r.Priority, t.CreatedAt, t.SlaPausedMinutes);
        }
        await _audit.WriteAsync(c, tx, "UPDATE", "TICKET", id, null, r with { RowVersion = "" }, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Priority/type change: due dates are recomputed from the NEW policy (time already paused or spent resolved stays excluded via
    /// SlaPausedMinutes). Breach flags are cleared when the new deadline has not been missed (the scanner flags it again — once per
    /// deadline — if it is missed later); a ticket paused right now keeps its pause and is shifted when it resumes (its stored
    /// remaining minutes are cleared so that the resume uses the new deadline). The deadlines are based on the current holiday
    /// calendar version (SlaHolidayChangeId).
    /// </summary>
    private async Task RecalculateSlaAsync(SqlConnection c, IDbTransaction tx, long id, long customerId, long? contractId, long? productId, string? productLine, string type,
        string priority, DateTime createdAt, int pausedMinutes)
    {
        var package = await SupportPackageResolver.ResolveAsync(c, tx, customerId, contractId, VietnamTime.Today(_clock));
        var policy = await MatchPolicyAsync(c, tx, contractId, productId, package, productLine, type, priority);
        DateTime? resp = null, resol = null;
        if (policy is not null)
        {
            resp = _sla.AddMinutes(createdAt, policy.FirstResponseMinutes, policy.BusinessHoursOnly);
            resol = _sla.AddMinutes(createdAt, policy.ResolutionMinutes + pausedMinutes, policy.BusinessHoursOnly);
        }
        await c.ExecuteAsync(@"UPDATE sup.Tickets SET SlaPolicyId=@pid, FirstResponseDueAt=@resp, ResolutionDueAt=@resol, SupportPackage=@package,
  SlaHolidayChangeId = (SELECT MAX(Id) FROM core.HolidayChanges), SlaResolutionRemainingMinutes = NULL,
  ResponseBreached = CASE WHEN @resp IS NULL THEN 0 WHEN COALESCE(FirstRespondedAt, @now) > @resp THEN ResponseBreached ELSE 0 END,
  ResolutionBreached = CASE WHEN @resol IS NULL THEN 0 WHEN COALESCE(ResolvedAt, @now) > @resol THEN ResolutionBreached ELSE 0 END
WHERE Id=@id", new { id, pid = policy?.Id, resp, resol, now = _clock.UtcNow, package }, tx);
    }

    public async Task AssignAsync(long id, long assigneeUserId, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsAssign);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sec.Users WHERE Id=@assigneeUserId AND UserType='STAFF' AND IsActive=1 AND IsDeleted=0", new { assigneeUserId }, tx) == 0)
            throw ValidationException.For("assigneeUserId", "Assignee must be an active staff user.");
        await c.ExecuteAsync("UPDATE sup.Tickets SET AssigneeUserId=@assigneeUserId, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id", new { id, assigneeUserId, uid = _user.UserId }, tx);
        await History(c, tx, id, "Assignee", t.AssigneeUserId?.ToString(), assigneeUserId.ToString(), null);
        if (Notifier is { } n && assigneeUserId != _user.UserId)
            await n.NotifyAsync(c, tx, assigneeUserId, "TICKET_ASSIGNED", $"Bạn được giao ticket {t.Code}: {t.Title}", null, $"/tickets/{id}", "TICKET", id, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.TicketAssigned, "TICKET", id, new { ticketId = id, assigneeUserId }), ct);
        await tx.CommitAsync(ct);
    }

    public async Task ChangeStatusAsync(long id, TicketStatusRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsManage);
        Require(TicketStatuses.All.Contains(r.Status), "status", "Invalid status.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        await ApplyStatusAsync(c, tx, t, r.Status, r.Note, ct);
        await tx.CommitAsync(ct);
    }

    private async Task ApplyStatusAsync(SqlConnection c, IDbTransaction tx, TicketRow t, string to, string? note, CancellationToken ct)
    {
        if (t.Status == to) return;
        if (!TicketStatuses.CanTransition(t.Status, to)) throw new BusinessRuleException("invalid_transition", $"Cannot move a ticket from {t.Status} to {to}.");
        var now = _clock.UtcNow;
        var policyBh = t.SlaPolicyId is null || await c.ExecuteScalarAsync<bool>("SELECT BusinessHoursOnly FROM sup.SlaPolicies WHERE Id=@SlaPolicyId", new { t.SlaPolicyId }, tx);
        var reopen = t.Status is TicketStatuses.Closed or TicketStatuses.Resolved or TicketStatuses.WaitingConfirmation && to == TicketStatuses.InProgress;
        // The SLA clock stops while waiting for the customer and while the ticket is resolved. When it restarts, the deadline moves by
        // the time that was LEFT when it stopped, counted in the policy's own time (business minutes for business-hours policies,
        // wall-clock minutes for 24/7 policies) — never by the paused wall-clock duration. The time left is stored when the clock
        // stops (SlaResolutionRemainingMinutes), so that public holidays added or removed meanwhile do not change it; tickets
        // stopped before that column existed fall back to the business time between the stop and the stored deadline.
        DateTime? stoppedAt = t.Status == TicketStatuses.WaitingCustomer ? t.SlaPausedAt : reopen ? t.ResolvedAt : null;
        var pausedAdd = 0;
        var newDue = t.ResolutionDueAt;
        if (stoppedAt is not null && stoppedAt < now)
        {
            pausedAdd = _sla.ElapsedMinutes(stoppedAt.Value, now, policyBh);
            var remaining = t.SlaResolutionRemainingMinutes
                ?? (t.ResolutionDueAt is not null && t.ResolutionDueAt > stoppedAt ? _sla.ElapsedMinutes(stoppedAt.Value, t.ResolutionDueAt.Value, policyBh) : null);
            if (remaining is not null && t.ResolutionDueAt is not null)
                newDue = _sla.AddMinutes(now, remaining.Value, policyBh);
        }
        // time left to store: none while the clock runs; computed when it stops (or moves between stopped states after a resume
        // computation); kept as is between stopped states otherwise (RESOLVED → CLOSED)
        var fromStopped = TicketStatuses.SlaStopped.Contains(t.Status);
        int? remainingAfter = !TicketStatuses.SlaStopped.Contains(to) ? null
            : (!fromStopped || stoppedAt is not null) ? (newDue is { } d && d > now ? _sla.ElapsedMinutes(now, d, policyBh) : null)
            : t.SlaResolutionRemainingMinutes;
        await c.ExecuteAsync(@"UPDATE sup.Tickets SET Status=@to,
  FirstRespondedAt = CASE WHEN FirstRespondedAt IS NULL AND @to <> 'NEW' THEN @now ELSE FirstRespondedAt END,
  SlaPausedAt = CASE WHEN @to='WAITING_CUSTOMER' THEN @now ELSE NULL END,
  SlaPausedMinutes = SlaPausedMinutes + @pausedAdd,
  ResolutionDueAt = @newDue,
  SlaResolutionRemainingMinutes = @remainingAfter,
  SlaHolidayChangeId = CASE WHEN @dueMoved=1 THEN (SELECT MAX(Id) FROM core.HolidayChanges) ELSE SlaHolidayChangeId END,
  ResolvedAt = CASE WHEN @to IN ('RESOLVED','WAITING_CONFIRMATION') AND ResolvedAt IS NULL THEN @now WHEN @reopen=1 THEN NULL ELSE ResolvedAt END,
  ClosedAt = CASE WHEN @to='CLOSED' THEN @now WHEN @reopen=1 THEN NULL ELSE ClosedAt END,
  ReopenCount = ReopenCount + @reopen,
  UpdatedAt=@now, UpdatedBy=@uid WHERE Id=@Id",
            new
            {
                to, now, pausedAdd, reopen = reopen ? 1 : 0, t.Id, uid = _user.UserId, newDue, remainingAfter, dueMoved = newDue != t.ResolutionDueAt ? 1 : 0
            }, tx);
        if (newDue != t.ResolutionDueAt)
            await History(c, tx, t.Id, "ResolutionDueAt", t.ResolutionDueAt?.ToString("O"), newDue?.ToString("O"),
                reopen ? "SLA tiếp tục sau khi mở lại" : "SLA tiếp tục sau khi khách phản hồi");
        await History(c, tx, t.Id, "Status", t.Status, to, note);
        var notifyUser = to is TicketStatuses.WaitingCustomer or TicketStatuses.Resolved or TicketStatuses.WaitingConfirmation ? t.RequesterUserId : null;
        if (notifyUser is not null && notifyUser != _user.UserId && Notifier is { } n)
            await n.NotifyAsync(c, tx, notifyUser.Value, "PORTAL_TICKET_STATUS", $"Ticket {t.Code} chuyển sang {to}", note, $"/portal/tickets/{t.Id}", "TICKET", t.Id, ct);
        await _audit.WriteAsync(c, tx, "STATUS", "TICKET", t.Id, new { t.Status }, new { Status = to, note }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(to == TicketStatuses.Closed ? SupportEvents.TicketClosed : SupportEvents.TicketStatusChanged, "TICKET", t.Id,
            new { ticketId = t.Id, from = t.Status, to, customerId = t.CustomerId, reopened = reopen }), ct);
    }

    // ---------------------------------------------------------------- comments
    public async Task<long> AddCommentAsync(long id, TicketCommentRequest r, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalTickets) : !_user.Has(SupportPermissions.TicketsManage)) throw new ForbiddenException();
        Require(!string.IsNullOrWhiteSpace(r.Body) && r.Body.Length <= 20000, "body", "Comment is required (max 20,000 chars).");
        var isInternal = !IsCustomer && r.IsInternal;
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        if (t.Status == TicketStatuses.Closed && IsCustomer) throw new BusinessRuleException("ticket_closed", "The ticket is closed. Reopen it to continue.");
        var mentions = (r.MentionUserIds ?? Array.Empty<long>()).Distinct().ToList();
        if (mentions.Count > 20) throw ValidationException.For("mentionUserIds", "Too many mentions (max 20).");
        if (mentions.Count > 0)
        {
            var allowed = (await MentionableAsync(c, t, tx)).Select(m => m.UserId).ToHashSet();
            if (mentions.Any(m => !allowed.Contains(m)))
                throw ValidationException.For("mentionUserIds", "Chỉ có thể nhắc đến nhân viên hỗ trợ của ticket / Only the ticket's support staff can be mentioned.");
        }
        var cid = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.TicketComments (TicketId, AuthorUserId, Body, IsInternal, MentionUserIdsCsv)
OUTPUT INSERTED.Id VALUES (@id, @uid, @Body, @isInternal, @mentionsCsv)",
            new { id, uid = _user.UserId, r.Body, isInternal, mentionsCsv = mentions.Count > 0 ? string.Join(',', mentions) : null }, tx);
        if (Notifier is { } mn)
            foreach (var uid in mentions.Where(m => m != _user.UserId))
                await mn.NotifyAsync(c, tx, uid, "TICKET_MENTION", $"{_user.DisplayName} nhắc đến bạn trong ticket {t.Code}", Truncate(r.Body), $"/tickets/{id}", "TICKET", id, ct);
        await _audit.WriteAsync(c, tx, "COMMENT", "TICKET", id, null, new { commentId = cid, isInternal, mentions }, ct);
        if (!IsCustomer && !isInternal)
        {
            // a public staff reply counts as first response
            await c.ExecuteAsync("UPDATE sup.Tickets SET FirstRespondedAt=ISNULL(FirstRespondedAt, SYSUTCDATETIME()), Status=CASE WHEN Status='NEW' THEN 'ACKNOWLEDGED' ELSE Status END, UpdatedAt=SYSUTCDATETIME() WHERE Id=@id", new { id }, tx);
            if (t.Status == TicketStatuses.New) await History(c, tx, id, "Status", "NEW", "ACKNOWLEDGED", "Phản hồi đầu tiên");
            if (t.RequesterUserId is not null && Notifier is { } n)
                await n.NotifyAsync(c, tx, t.RequesterUserId.Value, "PORTAL_TICKET_REPLY", $"Phản hồi mới cho ticket {t.Code}", Truncate(r.Body), $"/portal/tickets/{id}", "TICKET", id, ct);
        }
        if (IsCustomer)
        {
            // customer answered → resume SLA if we were waiting for them
            if (t.Status == TicketStatuses.WaitingCustomer) await ApplyStatusAsync(c, tx, t, TicketStatuses.InProgress, "Khách hàng đã phản hồi", ct);
            if (t.AssigneeUserId is not null && Notifier is { } n)
                await n.NotifyAsync(c, tx, t.AssigneeUserId.Value, "TICKET_CUSTOMER_REPLY", $"Khách hàng phản hồi ticket {t.Code}", Truncate(r.Body), $"/tickets/{id}", "TICKET", id, ct);
            await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.TicketCustomerReplied, "TICKET", id, new { ticketId = id, commentId = cid }), ct);
        }
        await tx.CommitAsync(ct);
        return cid;
    }

    /// <summary>
    /// People who can be @mentioned on a ticket. Staff: active staff accounts with tickets.view (tickets are shared by the support desk).
    /// Customers: only the support staff they already see on the ticket (the assignee and staff who replied publicly).
    /// </summary>
    public async Task<IReadOnlyList<MentionableUser>> ListMentionableAsync(long id, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalTickets) : !_user.Has(SupportPermissions.TicketsView)) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        var t = await LoadAsync(c, id);
        return await MentionableAsync(c, t, null);
    }

    private async Task<List<MentionableUser>> MentionableAsync(SqlConnection c, TicketRow t, IDbTransaction? tx)
    {
        var sql = IsCustomer
            ? @"SELECT u.Id AS UserId, u.FullName, CASE WHEN u.Id=@assignee THEN 'ASSIGNEE' ELSE 'SUPPORT' END AS Role FROM sec.Users u
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'
  AND (u.Id=@assignee OR EXISTS (SELECT 1 FROM sup.TicketComments cm WHERE cm.TicketId=@id AND cm.AuthorUserId=u.Id AND cm.IsInternal=0 AND cm.IsDeleted=0))"
            : @"SELECT u.Id AS UserId, u.FullName, CASE WHEN u.Id=@assignee THEN 'ASSIGNEE' ELSE 'SUPPORT' END AS Role FROM sec.Users u
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'
  AND EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN sec.Permissions pm ON pm.Id=rp.PermissionId
              WHERE ur.UserId=u.Id AND pm.Code=@perm)";
        var rows = await c.QueryAsync<MentionableUser>(sql, new { id = t.Id, assignee = t.AssigneeUserId ?? -1, perm = SupportPermissions.TicketsView }, tx);
        return rows.OrderBy(r => r.Role == "ASSIGNEE" ? 0 : 1).ThenBy(r => r.FullName).ToList();
    }

    // ---------------------------------------------------------------- customer actions
    /// <summary>Customer confirms the fix (closes) or rejects it (reopens to IN_PROGRESS).</summary>
    public async Task CustomerConfirmAsync(long id, bool resolved, string? note, CancellationToken ct = default)
    {
        if (!IsCustomer || !_user.Has(ProjectPermissions.PortalTickets)) throw new ForbiddenException();
        if (!resolved && string.IsNullOrWhiteSpace(note)) throw ValidationException.For("note", "Please describe what is still not working.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        if (resolved && t.Status is not (TicketStatuses.Resolved or TicketStatuses.WaitingConfirmation))
            throw new BusinessRuleException("not_resolved", "The ticket has not been resolved yet.");
        if (!resolved && t.Status is not (TicketStatuses.Resolved or TicketStatuses.WaitingConfirmation or TicketStatuses.Closed))
            throw new BusinessRuleException("not_resolved", "Only resolved or closed tickets can be reopened.");
        if (!resolved)
            await c.ExecuteAsync("INSERT INTO sup.TicketComments (TicketId, AuthorUserId, Body, IsInternal) VALUES (@id, @uid, @note, 0)", new { id, uid = _user.UserId, note }, tx);
        await ApplyStatusAsync(c, tx, t, resolved ? TicketStatuses.Closed : TicketStatuses.InProgress, resolved ? "Khách hàng xác nhận đã xử lý" : "Khách hàng mở lại: " + note, ct);
        if (!resolved && t.AssigneeUserId is not null && Notifier is { } n)
            await n.NotifyAsync(c, tx, t.AssigneeUserId.Value, "TICKET_REOPENED", $"Khách hàng mở lại ticket {t.Code}", note, $"/tickets/{id}", "TICKET", id, ct);
        await tx.CommitAsync(ct);
    }

    public async Task RateAsync(long id, SatisfactionRequest r, CancellationToken ct = default)
    {
        if (!IsCustomer) throw new ForbiddenException();
        Require(r.Score is >= 1 and <= 5, "score", "Score must be 1..5.");
        await using var c = await _db.OpenAsync(ct);
        var t = await LoadAsync(c, id);
        if (t.Status != TicketStatuses.Closed) throw new BusinessRuleException("not_closed", "You can rate a ticket after it is closed.");
        await c.ExecuteAsync("UPDATE sup.Tickets SET SatisfactionScore=@Score, SatisfactionNote=@Note WHERE Id=@id", new { id, r.Score, r.Note });
    }

    // ---------------------------------------------------------------- scope / conversions
    public async Task SetScopeAsync(long id, ScopeDecisionRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.ChangeRequestsManage);
        Require(r.ScopeDecision is "UNDECIDED" or "IN_SCOPE" or "BILLABLE" or "OUT_OF_SCOPE", "scopeDecision", "Invalid scope decision.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        await c.ExecuteAsync("UPDATE sup.Tickets SET ScopeDecision=@ScopeDecision, ScopeNote=@ScopeNote, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, r.ScopeDecision, r.ScopeNote, uid = _user.UserId }, tx);
        await History(c, tx, id, "Scope", t.ScopeDecision, r.ScopeDecision, r.ScopeNote);
        await _audit.WriteAsync(c, tx, "SCOPE", "TICKET", id, new { t.ScopeDecision }, r, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Creates a change request from a ticket. Free (non-billable) work requires the ticket to be IN_SCOPE (explicit decision).</summary>
    public async Task<long> ConvertToChangeRequestAsync(long id, ConvertToChangeRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.ChangeRequestsManage);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        if (!r.IsBillable && t.ScopeDecision != "IN_SCOPE")
            throw new BusinessRuleException("scope_not_confirmed", "Mark the ticket IN_SCOPE (covered by contract) before creating a free change request.");
        var kind = r.Kind ?? ChangeRequestKinds.Change;
        Require(ChangeRequestKinds.All.Contains(kind), "kind", "Invalid change request kind.");
        var description = await c.ExecuteScalarAsync<string>("SELECT Description FROM sup.Tickets WHERE Id=@id", new { id }, tx);
        var projectId = await c.ExecuteScalarAsync<long?>("SELECT ProjectId FROM sup.Tickets WHERE Id=@id", new { id }, tx);
        var crId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.ChangeRequests (TicketId, CustomerId, ProjectId, Title, Description, EstimatedEffortDays, EstimatedCost, IsBillable, Status, CreatedBy, Kind)
OUTPUT INSERTED.Id VALUES (@id, @cust, @projectId, @title, @description, @EstimatedEffortDays, @EstimatedCost, @IsBillable, CASE WHEN @EstimatedEffortDays IS NULL THEN 'DRAFT' ELSE 'ESTIMATED' END, @uid, @kind)",
            new { id, cust = t.CustomerId, projectId, title = r.Title ?? t.Title, description, r.EstimatedEffortDays, r.EstimatedCost, r.IsBillable, uid = _user.UserId, kind }, tx);
        await c.ExecuteAsync("INSERT INTO sup.TicketConversions (TicketId, TargetType, TargetId, CreatedBy) VALUES (@id, 'CHANGE_REQUEST', @crId, @uid)", new { id, crId, uid = _user.UserId }, tx);
        await History(c, tx, id, "ChangeRequest", null, crId.ToString(), kind == ChangeRequestKinds.UpgradeProject ? "UPGRADE_PROJECT" : null);
        await _audit.WriteAsync(c, tx, "CREATE", "CHANGE_REQUEST", crId, null, new { ticketId = id, r.IsBillable, kind }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.ChangeRequestCreated, "CHANGE_REQUEST", crId, new { changeRequestId = crId, ticketId = id, customerId = t.CustomerId, r.IsBillable, kind }), ct);
        await tx.CommitAsync(ct);
        return crId;
    }

    public async Task<long> ConvertToProjectTaskAsync(long id, ConvertToProjectTaskRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsManage);
        if (!_user.Has(ProjectPermissions.Manage) && !_user.Has(ProjectPermissions.TasksUpdate)) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var t = await LoadAsync(c, id, tx, true);
        if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE Id=@ProjectId AND CustomerId=@cust AND IsDeleted=0", new { r.ProjectId, cust = t.CustomerId }, tx) == 0)
            throw ValidationException.For("projectId", "Project not found for this customer.");
        var taskId = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.ProjectTasks (ProjectId, PhaseId, SortOrder, Title, Description, AssigneeUserId, StartDate, DueDate, Priority, IsCustomerVisible, CreatedBy)
OUTPUT INSERTED.Id SELECT @ProjectId, @PhaseId, ISNULL(MAX(SortOrder),0)+1, CONCAT('[', @code, '] ', @title), @desc, @AssigneeUserId, " + VietnamTime.SqlToday + @", @DueDate,
  CASE WHEN @priority IN ('CRITICAL','HIGH') THEN 'HIGH' WHEN @priority='LOW' THEN 'LOW' ELSE 'MEDIUM' END, 1, @uid FROM prj.ProjectTasks WHERE ProjectId=@ProjectId",
            new { r.ProjectId, r.PhaseId, code = t.Code, title = t.Title, desc = $"Từ ticket {t.Code}", r.AssigneeUserId, r.DueDate, priority = t.Priority, uid = _user.UserId }, tx);
        await c.ExecuteAsync("UPDATE sup.Tickets SET LinkedProjectTaskId=@taskId, ProjectId=@ProjectId WHERE Id=@id", new { taskId, r.ProjectId, id }, tx);
        await History(c, tx, id, "ProjectTask", null, taskId.ToString(), null);
        await _audit.WriteAsync(c, tx, "LINK_TASK", "TICKET", id, null, new { taskId, r.ProjectId }, ct);
        await tx.CommitAsync(ct);
        return taskId;
    }

    public async Task<IEnumerable<dynamic>> ListChangeRequestsAsync(string? status, long? customerId, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.ChangeRequestsManage);
        await using var c = await _db.OpenAsync(ct);
        return await c.QueryAsync(@"SELECT cr.Id, cr.Code, cr.Kind, cr.TicketId, t.Code AS TicketCode, cr.CustomerId, cu.Name AS CustomerName, cr.ProjectId, cr.Title, cr.Status,
  cr.EstimatedEffortDays, cr.EstimatedCost, cr.IsBillable, cr.QuotationId, cr.CreatedAt
FROM sup.ChangeRequests cr JOIN crm.Customers cu ON cu.Id=cr.CustomerId LEFT JOIN sup.Tickets t ON t.Id=cr.TicketId
WHERE cr.IsDeleted=0 AND (@status IS NULL OR cr.Status=@status) AND (@customerId IS NULL OR cr.CustomerId=@customerId) ORDER BY cr.CreatedAt DESC", new { status, customerId });
    }

    /// <summary>
    /// Updates a change request and moves it through <see cref="ChangeRequestWorkflow"/>. Every rule is checked against the STORED
    /// state (never the request body): billable → free only in the decision phase, by a change_requests.approve holder, with a reason
    /// and a ticket judged IN_SCOPE; APPROVED only by a change_requests.approve holder (billable: approved quotation, free: IN_SCOPE);
    /// work starts only from APPROVED. Status changes publish change_request.status_changed, billing changes
    /// change_request.billing_changed; both are audited.
    /// </summary>
    public async Task UpdateChangeRequestAsync(long id, ChangeRequestUpdate r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.ChangeRequestsManage);
        Require(ChangeRequestStatuses.All.Contains(r.Status), "status", "Invalid status.");
        Require(!string.IsNullOrWhiteSpace(r.Title) && r.Title.Length <= 300, "title", "Title is required (max 300).");
        Require(r.Status != ChangeRequestStatuses.Quoted || r.QuotationId is not null, "quotationId", "Link the quotation when the change request is quoted.");
        Require(r.EstimatedEffortDays is null or >= 0 && r.EstimatedCost is null or >= 0, "estimatedCost", "Estimates cannot be negative.");
        Require(r.Reason is null || r.Reason.Length <= 1000, "reason", "Reason is too long (max 1000).");
        var reason = string.IsNullOrWhiteSpace(r.Reason) ? null : r.Reason.Trim();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var cr = await c.QuerySingleOrDefaultAsync<(long Id, string Code, long CustomerId, long? TicketId, string Status, bool IsBillable, long? QuotationId)>(
            "SELECT Id, Code, CustomerId, TicketId, Status, IsBillable, QuotationId FROM sup.ChangeRequests WITH (UPDLOCK, ROWLOCK) WHERE Id=@id AND IsDeleted=0", new { id }, tx);
        if (cr.Id == 0) throw new NotFoundException("Change request", id);
        if (ChangeRequestWorkflow.IsClosed(cr.Status))
            throw new BusinessRuleException("change_request_closed", $"Change request {cr.Code} is {cr.Status} and can no longer be changed.");
        var statusChanged = r.Status != cr.Status;
        var billingChanged = r.IsBillable != cr.IsBillable;
        if (statusChanged && !ChangeRequestWorkflow.CanTransition(cr.Status, r.Status))
            throw new BusinessRuleException("invalid_status_transition", $"A change request cannot move from {cr.Status} to {r.Status}.");
        if (statusChanged && ChangeRequestWorkflow.RequiresReason(r.Status) && reason is null)
            throw ValidationException.For("reason", $"A reason is required to set the change request to {r.Status}.");
        if (ChangeRequestWorkflow.IsCommitted(cr.Status) && (billingChanged || r.QuotationId != cr.QuotationId))
            throw new BusinessRuleException("change_request_committed", "The billing basis (billable flag, quotation) of an approved change request cannot change.");
        if (r.QuotationId is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sales.Quotations WHERE Id=@QuotationId AND CustomerId=@cust AND IsDeleted=0", new { r.QuotationId, cust = cr.CustomerId }, tx) == 0)
            throw ValidationException.For("quotationId", "Quotation not found for this customer.");
        var ticketScope = cr.TicketId is null ? null
            : await c.ExecuteScalarAsync<string?>("SELECT ScopeDecision FROM sup.Tickets WHERE Id=@TicketId", new { cr.TicketId }, tx);

        if (billingChanged)
        {
            if (!ChangeRequestWorkflow.IsDecisionPhase(cr.Status))
                throw new BusinessRuleException("billing_locked", $"Billable/free can only be changed while the change request is DRAFT or ESTIMATED (current: {cr.Status}).");
            if (!r.IsBillable)
            {
                // free work is a commercial commitment: explicit manager decision, justified, and only for work judged covered by the contract
                if (!_user.Has(SupportPermissions.ChangeRequestsApprove))
                    throw new ForbiddenException("Only a manager (change_requests.approve) can turn a billable change request into free work.");
                if (reason is null) throw ValidationException.For("reason", "A reason is required to make a change request free of charge.");
                if (cr.TicketId is not null && ticketScope != "IN_SCOPE")
                    throw new BusinessRuleException("scope_not_confirmed", "Mark the ticket IN_SCOPE (covered by contract) before making the change request free.");
            }
        }

        if (statusChanged && r.Status is ChangeRequestStatuses.Approved or ChangeRequestStatuses.InProgress)
        {
            if (r.Status == ChangeRequestStatuses.Approved && !_user.Has(SupportPermissions.ChangeRequestsApprove))
                throw new ForbiddenException("Approving a change request requires change_requests.approve.");
            if (r.IsBillable)
            {
                var qStatus = r.QuotationId is null ? null
                    : await c.ExecuteScalarAsync<string?>("SELECT Status FROM sales.Quotations WHERE Id=@QuotationId", new { r.QuotationId }, tx);
                if (qStatus is null || !ChangeRequestWorkflow.ApprovedQuotationStatuses.Contains(qStatus))
                    throw new BusinessRuleException("quotation_not_approved", "Billable change requests need an approved quotation before they are approved or started.");
            }
            else if (cr.TicketId is not null && ticketScope != "IN_SCOPE")
                throw new BusinessRuleException("scope_not_confirmed", "Free change requests can only be approved when the ticket is IN_SCOPE.");
        }

        await c.ExecuteAsync(@"UPDATE sup.ChangeRequests SET Title=@Title, Description=@Description, EstimatedEffortDays=@EstimatedEffortDays, EstimatedCost=@EstimatedCost,
IsBillable=@IsBillable, Status=@Status, QuotationId=@QuotationId,
ApprovedBy=CASE WHEN @Status='APPROVED' AND Status<>'APPROVED' THEN @uid ELSE ApprovedBy END,
ApprovedAt=CASE WHEN @Status='APPROVED' AND Status<>'APPROVED' THEN SYSUTCDATETIME() ELSE ApprovedAt END,
UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id", new { id, r.Title, r.Description, r.EstimatedEffortDays, r.EstimatedCost, r.IsBillable, r.Status, r.QuotationId, uid = _user.UserId }, tx);
        await _audit.WriteAsync(c, tx, "UPDATE", "CHANGE_REQUEST", id, new { cr.Status, cr.IsBillable, cr.QuotationId }, r, ct);
        var payload = new { changeRequestId = id, code = cr.Code, ticketId = cr.TicketId, customerId = cr.CustomerId, isBillable = r.IsBillable, quotationId = r.QuotationId, reason };
        if (billingChanged)
        {
            await _audit.WriteAsync(c, tx, r.IsBillable ? "MADE_BILLABLE" : "MADE_FREE", "CHANGE_REQUEST", id, new { cr.IsBillable }, new { r.IsBillable, reason }, ct);
            await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.ChangeRequestBillingChanged, "CHANGE_REQUEST", id,
                new { payload.changeRequestId, payload.code, payload.ticketId, payload.customerId, fromBillable = cr.IsBillable, toBillable = r.IsBillable, reason }), ct);
        }
        if (statusChanged)
        {
            await _audit.WriteAsync(c, tx, "STATUS", "CHANGE_REQUEST", id, new { cr.Status }, new { r.Status, reason }, ct);
            await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.ChangeRequestStatusChanged, "CHANGE_REQUEST", id,
                new { payload.changeRequestId, payload.code, payload.ticketId, payload.customerId, from = cr.Status, to = r.Status, payload.isBillable, payload.quotationId, reason }), ct);
            if (cr.TicketId is not null)
                await History(c, tx, cr.TicketId.Value, "ChangeRequest", $"{cr.Code}:{cr.Status}", $"{cr.Code}:{r.Status}", reason);
        }
        await tx.CommitAsync(ct);
    }

    // ---------------------------------------------------------------- SLA policies & monitoring
    public async Task<IEnumerable<dynamic>> ListPoliciesAsync(CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.TicketsView);
        await using var c = await _db.OpenAsync(ct);
        return await c.QueryAsync(@"SELECT s.*, ct.Code AS ContractCode, pr.Code AS ProductCode, pr.Name AS ProductName FROM sup.SlaPolicies s LEFT JOIN sales.Contracts ct ON ct.Id=s.ContractId
LEFT JOIN crm.Products pr ON pr.Id=s.ProductId ORDER BY s.IsActive DESC, s.Priority, s.Id");
    }

    public async Task<long> SavePolicyAsync(long? id, SlaPolicyRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.SlaManage);
        Require(!string.IsNullOrWhiteSpace(r.Name), "name", "Name is required.");
        Require(Levels.Contains(r.Priority), "priority", "Invalid priority.");
        Require(r.TicketType is null || Types.Contains(r.TicketType), "ticketType", "Invalid ticket type.");
        Require(r.FirstResponseMinutes > 0 && r.ResolutionMinutes >= r.FirstResponseMinutes, "resolutionMinutes", "Resolution time must be ≥ first response time > 0.");
        Require(r.WarningPercent is >= 10 and <= 99, "warningPercent", "Warning percent must be 10..99.");
        Require(r.SupportPackage is null || SupportPackages.All.Contains(r.SupportPackage), "supportPackage", "Invalid support package.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        if (r.ProductId is not null)
        {
            // a product policy is more specific than its product line: both may be set only when they agree
            var product = await c.QuerySingleOrDefaultAsync<(long Id, string? ProductLine)>("SELECT Id, ProductLine FROM crm.Products WHERE Id=@ProductId AND IsDeleted=0",
                new { r.ProductId }, tx);
            if (product.Id == 0) throw ValidationException.For("productId", "Product not found.");
            if (r.ProductLine is not null && product.ProductLine != r.ProductLine)
                throw ValidationException.For("productLine", "The product does not belong to this product line.");
        }
        long result;
        if (id is null)
            result = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.SlaPolicies (Name, ContractId, ProductLine, TicketType, Priority, FirstResponseMinutes, ResolutionMinutes, BusinessHoursOnly, WarningPercent, IsActive, CreatedBy, SupportPackage, ProductId)
OUTPUT INSERTED.Id VALUES (@Name, @ContractId, @ProductLine, @TicketType, @Priority, @FirstResponseMinutes, @ResolutionMinutes, @BusinessHoursOnly, @WarningPercent, @IsActive, @uid, @SupportPackage, @ProductId)",
                new { r.Name, r.ContractId, r.ProductLine, r.TicketType, r.Priority, r.FirstResponseMinutes, r.ResolutionMinutes, r.BusinessHoursOnly, r.WarningPercent, r.IsActive, uid = _user.UserId, r.SupportPackage, r.ProductId }, tx);
        else
        {
            await Concurrency.CheckAsync(c, tx, "sup.SlaPolicies", id.Value, r.RowVersion, "SLA policy", ct);
            var n = await c.ExecuteAsync(@"UPDATE sup.SlaPolicies SET Name=@Name, ContractId=@ContractId, ProductLine=@ProductLine, TicketType=@TicketType, Priority=@Priority,
FirstResponseMinutes=@FirstResponseMinutes, ResolutionMinutes=@ResolutionMinutes, BusinessHoursOnly=@BusinessHoursOnly, WarningPercent=@WarningPercent, IsActive=@IsActive,
SupportPackage=@SupportPackage, ProductId=@ProductId, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id", new { id, r.Name, r.ContractId, r.ProductLine, r.TicketType, r.Priority, r.FirstResponseMinutes, r.ResolutionMinutes, r.BusinessHoursOnly, r.WarningPercent, r.IsActive, r.SupportPackage, r.ProductId, uid = _user.UserId }, tx);
            if (n == 0) throw new NotFoundException("SLA policy", id);
            result = id.Value;
        }
        await _audit.WriteAsync(c, tx, id is null ? "CREATE" : "UPDATE", "SLA_POLICY", result, null, r, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>
    /// SLA monitoring, run by <see cref="SlaScanWorker"/> (and on demand by sla.manage holders). For the first response (until the
    /// first public reply) and for the resolution of every open ticket whose clock runs (not WAITING_CUSTOMER / resolved / closed):
    /// <list type="bullet">
    /// <item>WARNING when the policy's <c>WarningPercent</c> of the SLA time is used (business minutes for business-hours policies):
    /// notification to the assignee (support managers when unassigned) and <c>ticket.sla_warning</c>;</item>
    /// <item>ESCALATION when the deadline is missed: breach flag, notification to the assignee, escalation notification to the
    /// support managers (role SUPPORT_MANAGER; holders of sla.manage when nobody has that role), <c>ticket.sla_breached</c> and
    /// <c>ticket.sla_escalated</c>.</item>
    /// </list>
    /// Each (ticket, kind, level, deadline) is raised exactly once: the row in sup.TicketSlaAlerts is the idempotency key, so a
    /// deadline recomputed after a priority change, a pause or a reopen can warn / escalate again. Overdue agreed deadlines are
    /// scanned too (<see cref="SupportSlaService.ScanAgreedDeadlinesAsync"/>). Returns the number of events published.
    /// </summary>
    public async Task<int> ScanSlaAsync(CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        var now = _clock.UtcNow;
        var rows = (await c.QueryAsync<(long Id, string Code, string Title, long? AssigneeUserId, DateTime CreatedAt, DateTime? FirstResponseDueAt, DateTime? FirstRespondedAt,
            DateTime? ResolutionDueAt, int WarningPercent, bool BusinessHoursOnly, bool ResponseBreached, bool ResolutionBreached, long CustomerId, string Priority)>(@"
SELECT t.Id, t.Code, t.Title, t.AssigneeUserId, t.CreatedAt, t.FirstResponseDueAt, t.FirstRespondedAt, t.ResolutionDueAt, ISNULL(s.WarningPercent, 80),
       ISNULL(s.BusinessHoursOnly, CAST(1 AS BIT)), t.ResponseBreached, t.ResolutionBreached, t.CustomerId, t.Priority
FROM sup.Tickets t LEFT JOIN sup.SlaPolicies s ON s.Id=t.SlaPolicyId
WHERE t.IsDeleted=0 AND t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED','WAITING_CUSTOMER') AND t.ResolutionDueAt IS NOT NULL")).ToList();
        var published = 0;
        List<long>? managers = null;
        foreach (var t in rows)
        {
            var alerts = new List<(string Kind, bool Breach, DateTime Due, int Used)>();
            int Used(DateTime due)
            {
                var total = _sla.ElapsedMinutes(t.CreatedAt, due, t.BusinessHoursOnly);
                return total <= 0 ? 100 : (int)Math.Min(100, Math.Floor(_sla.ElapsedMinutes(t.CreatedAt, now, t.BusinessHoursOnly) * 100.0 / total));
            }
            if (t.FirstRespondedAt is null && t.FirstResponseDueAt is { } rd)
            {
                if (now > rd) { if (!t.ResponseBreached) alerts.Add(("RESPONSE", true, rd, 100)); }
                else if (Used(rd) is var u && u >= t.WarningPercent) alerts.Add(("RESPONSE", false, rd, u));
            }
            var due = t.ResolutionDueAt!.Value;
            if (now > due) { if (!t.ResolutionBreached) alerts.Add(("RESOLUTION", true, due, 100)); }
            else if (Used(due) is var u && u >= t.WarningPercent) alerts.Add(("RESOLUTION", false, due, u));

            foreach (var (kind, breach, deadline, used) in alerts)
            {
                var level = breach ? "ESCALATION" : "WARNING";
                await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
                int inserted;
                try
                {
                    inserted = await c.ExecuteAsync(@"INSERT INTO sup.TicketSlaAlerts (TicketId, Kind, Level, DueAt, UsedPercent, RaisedAt)
SELECT @Id, @kind, @level, @deadline, @used, @now
WHERE NOT EXISTS (SELECT 1 FROM sup.TicketSlaAlerts WITH (UPDLOCK, HOLDLOCK) WHERE TicketId=@Id AND Kind=@kind AND Level=@level AND DueAt=@deadline)",
                        new { t.Id, kind, level, deadline, used, now }, tx);
                }
                catch (SqlException ex) when (ex.Number is 2601 or 2627) { inserted = 0; }   // raised concurrently by another scan
                if (inserted == 0) { await tx.RollbackAsync(ct); continue; }

                await History(c, tx, t.Id, breach ? $"SlaBreach{kind}" : $"SlaWarning{kind}", null, now.ToString("O"), deadline.ToString("O"));
                if (breach)
                    await c.ExecuteAsync(kind == "RESPONSE" ? "UPDATE sup.Tickets SET ResponseBreached=1 WHERE Id=@Id" : "UPDATE sup.Tickets SET ResolutionBreached=1 WHERE Id=@Id", new { t.Id }, tx);
                managers ??= (await SupportManagersAsync(c, tx)).ToList();
                var what = kind == "RESPONSE" ? "phản hồi đầu tiên" : "xử lý";
                var notified = new List<long>();
                if (Notifier is { } n)
                {
                    var assigneeTargets = t.AssigneeUserId is { } a ? new List<long> { a } : breach ? new List<long>() : managers;
                    foreach (var uid in assigneeTargets.Distinct())
                    {
                        await n.NotifyAsync(c, tx, uid, breach ? "TICKET_SLA_BREACHED" : "TICKET_SLA_WARNING",
                            breach ? $"Ticket {t.Code} đã quá hạn SLA {what}" : $"Ticket {t.Code} đã dùng {used}% thời gian SLA {what}",
                            $"{t.Title} — hạn {VietnamTime.ToLocal(deadline):dd/MM/yyyy HH:mm}", $"/tickets/{t.Id}", "TICKET", t.Id, ct);
                        notified.Add(uid);
                    }
                    if (breach)
                        foreach (var uid in managers.Where(m => m != t.AssigneeUserId))
                        {
                            await n.NotifyAsync(c, tx, uid, "TICKET_SLA_ESCALATED", $"Báo cáo vượt cấp: ticket {t.Code} [{t.Priority}] quá hạn SLA {what}",
                                $"{t.Title} — hạn {VietnamTime.ToLocal(deadline):dd/MM/yyyy HH:mm}", $"/tickets/{t.Id}", "TICKET", t.Id, ct);
                            notified.Add(uid);
                        }
                }
                await c.ExecuteAsync("UPDATE sup.TicketSlaAlerts SET NotifiedUserIds=@ids WHERE TicketId=@Id AND Kind=@kind AND Level=@level AND DueAt=@deadline",
                    new { ids = notified.Count == 0 ? null : string.Join(',', notified.Distinct()), t.Id, kind, level, deadline }, tx);
                var payload = new { ticketId = t.Id, kind, t.Priority, assigneeUserId = t.AssigneeUserId, customerId = t.CustomerId, dueAt = deadline, usedPercent = used };
                if (breach)
                {
                    await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.TicketSlaBreached, "TICKET", t.Id, payload), ct);
                    await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.TicketSlaEscalated, "TICKET", t.Id,
                        new { payload.ticketId, kind, t.Priority, payload.assigneeUserId, payload.customerId, dueAt = deadline, managerUserIds = managers }), ct);
                    published += 2;
                }
                else
                {
                    await _events.PublishAsync(c, tx, new DomainEventMessage(SupportEvents.TicketSlaWarning, "TICKET", t.Id, payload), ct);
                    published++;
                }
                await tx.CommitAsync(ct);
                _log.LogInformation("SLA {Level} raised for ticket {TicketId} ({Kind}, due {DueAt:o}, {Used}% used)", level, t.Id, kind, deadline, used);
            }
        }
        published += await _sp.GetRequiredService<SupportSlaService>().ScanAgreedDeadlinesAsync(ct);
        if (published > 0) _log.LogInformation("SLA scan published {Count} events", published);
        return published;
    }

    /// <summary>
    /// Support managers who receive SLA escalations: active staff with the SUPPORT_MANAGER role; when nobody holds that role, the
    /// holders of sla.manage (so escalations are never lost).
    /// </summary>
    internal static async Task<IReadOnlyList<long>> SupportManagersAsync(SqlConnection c, IDbTransaction? tx)
    {
        var ids = (await c.QueryAsync<long>(@"SELECT DISTINCT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles r ON r.Id=ur.RoleId AND r.Code=@role
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'", new { role = SupportRoles.SupportManager }, tx)).ToList();
        if (ids.Count > 0) return ids;
        return (await c.QueryAsync<long>(@"SELECT DISTINCT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId
JOIN sec.Permissions p ON p.Id=rp.PermissionId AND p.Code=@perm WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'", new { perm = SupportPermissions.SlaManage }, tx)).ToList();
    }

    // ---------------------------------------------------------------- knowledge base
    public async Task<IEnumerable<dynamic>> SearchArticlesAsync(string? q, string? productLine, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalAccess) : !_user.Has(SupportPermissions.TicketsView) && !_user.Has(SupportPermissions.KbManage)) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        return await c.QueryAsync(@"SELECT TOP 100 Id, Title, LEFT(Body, 300) AS Excerpt, ProductLine, Tags, IsPublic, Status, ViewCount, UpdatedAt, CreatedAt
FROM sup.KnowledgeArticles WHERE IsDeleted=0 AND (@cust=0 OR (IsPublic=1 AND Status='PUBLISHED'))
  AND (@q IS NULL OR Title LIKE @like OR Tags LIKE @like OR Body LIKE @like) AND (@productLine IS NULL OR ProductLine=@productLine OR ProductLine IS NULL)
ORDER BY CASE WHEN Title LIKE @like THEN 0 ELSE 1 END, ViewCount DESC", new { cust = IsCustomer ? 1 : 0, q, like = $"%{q}%", productLine });
    }

    public async Task<dynamic> GetArticleAsync(long id, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        var a = await c.QuerySingleOrDefaultAsync("SELECT Id, Title, Body, ProductLine, Tags, IsPublic, Status, ViewCount, CreatedAt, UpdatedAt FROM sup.KnowledgeArticles WHERE Id=@id AND IsDeleted=0 AND (@cust=0 OR (IsPublic=1 AND Status='PUBLISHED'))",
            new { id, cust = IsCustomer ? 1 : 0 });
        if (a is null) throw new NotFoundException("Article", id);
        await c.ExecuteAsync("UPDATE sup.KnowledgeArticles SET ViewCount=ViewCount+1 WHERE Id=@id", new { id });
        return a;
    }

    public async Task<long> SaveArticleAsync(long? id, KnowledgeArticleRequest r, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.KbManage);
        Require(!string.IsNullOrWhiteSpace(r.Title) && !string.IsNullOrWhiteSpace(r.Body), "title", "Title and body are required.");
        Require(r.Status is "DRAFT" or "PUBLISHED" or "ARCHIVED", "status", "Invalid status.");
        await using var c = await _db.OpenAsync(ct);
        long result;
        if (id is null)
            result = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.KnowledgeArticles (Title, Body, ProductLine, Tags, IsPublic, Status, CreatedBy) OUTPUT INSERTED.Id
VALUES (@Title, @Body, @ProductLine, @Tags, @IsPublic, @Status, @uid)", new { r.Title, r.Body, r.ProductLine, r.Tags, r.IsPublic, r.Status, uid = _user.UserId });
        else
        {
            if (await c.ExecuteAsync(@"UPDATE sup.KnowledgeArticles SET Title=@Title, Body=@Body, ProductLine=@ProductLine, Tags=@Tags, IsPublic=@IsPublic, Status=@Status,
UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id AND IsDeleted=0", new { id, r.Title, r.Body, r.ProductLine, r.Tags, r.IsPublic, r.Status, uid = _user.UserId }) == 0)
                throw new NotFoundException("Article", id);
            result = id.Value;
        }
        await _audit.WriteAsync(c, null, id is null ? "CREATE" : "UPDATE", "KB_ARTICLE", result, null, new { r.Title, r.Status, r.IsPublic }, ct);
        return result;
    }

    public async Task DeleteArticleAsync(long id, CancellationToken ct = default)
    {
        RequireStaff(SupportPermissions.KbManage);
        await using var c = await _db.OpenAsync(ct);
        if (await c.ExecuteAsync("UPDATE sup.KnowledgeArticles SET IsDeleted=1, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id AND IsDeleted=0", new { id, uid = _user.UserId }) == 0)
            throw new NotFoundException("Article", id);
    }

    // ---------------------------------------------------------------- helpers
    private Task History(SqlConnection c, IDbTransaction tx, long ticketId, string field, string? oldValue, string? newValue, string? note) =>
        c.ExecuteAsync("INSERT INTO sup.TicketHistory (TicketId, Field, OldValue, NewValue, Note, ChangedBy) VALUES (@ticketId, @field, @oldValue, @newValue, @note, @uid)",
            new { ticketId, field, oldValue, newValue, note, uid = _user.UserId }, tx);

    private static void Require(bool ok, string field, string message) { if (!ok) throw ValidationException.For(field, message); }
    private static string Truncate(string s) => s.Length <= 300 ? s : s[..300] + "…";
}
