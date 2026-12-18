using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>
/// Deployment project management: plan generation from product checklists, WBS, dependencies, Gantt with critical path,
/// baseline, members, staffing suggestions, comments, customer approvals and the customer data center.
/// Customer-portal callers (ICurrentUser.CustomerId set) only ever see customer-visible, non-internal data of their own company.
/// </summary>
public sealed class ProjectService : IProjectHolidayNotifier
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IServiceProvider _sp;
    private readonly IClock _clock;
    private readonly ILogger<ProjectService> _log;
    private readonly WorkCalendar _calendar;

    public ProjectService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IServiceProvider sp, IClock clock,
        IHolidayCalendar holidays, ILogger<ProjectService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _sp = sp; _clock = clock; _calendar = new WorkCalendar(holidays); _log = log; }

    private bool IsCustomer => _user.CustomerId is not null;
    private INotificationWriter? Notifier => _sp.GetService<INotificationWriter>();

    // ------------------------------------------------------------------ access
    private async Task<(long Id, long CustomerId, long? PmId, string Status, string Name, string Code)> LoadAccessibleAsync(SqlConnection c, long projectId, IDbTransaction? tx = null)
    {
        var p = await c.QuerySingleOrDefaultAsync<(long Id, long CustomerId, long? PmId, string Status, string Name, string Code)>(
            "SELECT Id, CustomerId, ProjectManagerId, Status, Name, Code FROM prj.Projects WHERE Id=@projectId AND IsDeleted=0", new { projectId }, tx);
        if (p.Id == 0) throw new NotFoundException("Project", projectId);
        if (IsCustomer)
        {
            if (p.CustomerId != _user.CustomerId) throw new NotFoundException("Project", projectId);
            return p;
        }
        if (_user.DataScope == DataScope.All || p.PmId == _user.UserId) return p;
        var member = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectMembers WHERE ProjectId=@projectId AND UserId=@uid",
            new { projectId, uid = _user.UserId }, tx);
        if (member == 0) throw new ForbiddenException("You are not a member of this project.");
        return p;
    }

    private void RequireManage()
    {
        if (IsCustomer || !_user.Has(ProjectPermissions.Manage)) throw new ForbiddenException();
    }

    private static string ScopeSql(ICurrentUser u, DynamicParameters p)
    {
        if (u.CustomerId is not null) { p.Add("scopeCustomer", u.CustomerId); return "p.CustomerId = @scopeCustomer"; }
        var (sql, sp) = StaffAccessFilter(u, "p");
        p.AddDynamicParams(sp);
        return sql;
    }

    /// <summary>Staff visibility of a project (alias <paramref name="alias"/>): ALL data scope, the project manager, or a project member.
    /// Same rule as <see cref="LoadAccessibleAsync"/>; also used for files attached to projects.</summary>
    public static (string Sql, DynamicParameters Params) StaffAccessFilter(ICurrentUser u, string alias)
    {
        var p = new DynamicParameters();
        if (u.DataScope == DataScope.All) return ("1=1", p);
        p.Add("__prjUser", u.UserId ?? -1);
        return ($"({alias}.ProjectManagerId = @__prjUser OR EXISTS (SELECT 1 FROM prj.ProjectMembers m WHERE m.ProjectId = {alias}.Id AND m.UserId = @__prjUser))", p);
    }

    // ------------------------------------------------------------------ queries
    public async Task<PagedResult<ProjectListItem>> ListAsync(ProjectListQuery q, CancellationToken ct = default)
    {
        var pr = new PageRequest(q.Page, q.PageSize, q.Search);
        var p = new DynamicParameters();
        var where = new List<string> { "p.IsDeleted = 0", ScopeSql(_user, p) };
        if (!string.IsNullOrWhiteSpace(q.Search)) { where.Add("(p.Name LIKE @s OR p.Code LIKE @s OR cu.Name LIKE @s)"); p.Add("s", $"%{q.Search.Trim()}%"); }
        if (q.Status is not null) { where.Add("p.Status = @status"); p.Add("status", q.Status); }
        if (q.CustomerId is not null) { where.Add("p.CustomerId = @customerId"); p.Add("customerId", q.CustomerId); }
        if (q.ProjectManagerId is not null) { where.Add("p.ProjectManagerId = @pm"); p.Add("pm", q.ProjectManagerId); }
        if (q.ProductLine is not null) { where.Add("p.ProductLine = @line"); p.Add("line", q.ProductLine); }
        if (q.DelayedOnly == true) where.Add($"EXISTS (SELECT 1 FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND t.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED') AND t.DueDate < {VietnamTime.SqlToday})");
        p.Add("offset", pr.Offset); p.Add("take", pr.SafePageSize);
        var w = string.Join(" AND ", where);
        await using var c = await _db.OpenAsync(ct);
        var sql = $@"
SELECT COUNT(*) FROM prj.Projects p JOIN crm.Customers cu ON cu.Id = p.CustomerId WHERE {w};
SELECT p.Id, p.Code, p.Name, p.CustomerId, cu.Name AS CustomerName, p.ContractId, ct.Code AS ContractCode, p.ProductLine, p.Status,
       CAST(p.StartDate AS DATETIME2) AS StartDate, CAST(p.PlannedEndDate AS DATETIME2) AS PlannedEndDate, p.ProjectManagerId, u.FullName AS ProjectManagerName,
       p.ProgressPercent, p.HealthStatus,
       (SELECT COUNT(*) FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND t.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED') AND t.DueDate < {VietnamTime.SqlToday}
            {(IsCustomer ? "AND t.IsCustomerVisible=1" : "")}) AS OverdueTasks,
       (SELECT COUNT(*) FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND t.IsDeleted=0 AND t.Status='WAITING_CUSTOMER') AS WaitingCustomerTasks
FROM prj.Projects p JOIN crm.Customers cu ON cu.Id = p.CustomerId
LEFT JOIN sales.Contracts ct ON ct.Id = p.ContractId
LEFT JOIN sec.Users u ON u.Id = p.ProjectManagerId
WHERE {w} ORDER BY p.CreatedAt DESC OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY;";
        using var grid = await c.QueryMultipleAsync(new CommandDefinition(sql, p, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var items = (await grid.ReadAsync<ProjectListItem>()).ToList();
        return new PagedResult<ProjectListItem>(items, total, pr.SafePage, pr.SafePageSize);
    }

    public async Task<object> GetAsync(long id, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, id);
        var project = await c.QuerySingleAsync(@"
SELECT p.Id, p.Code, p.Name, p.CustomerId, cu.Name AS CustomerName, p.ContractId, ct.Code AS ContractCode, p.ProductId, pr.Name AS ProductName, p.ProductLine,
       p.Scope, p.Status, CAST(p.StartDate AS DATETIME2) AS StartDate, CAST(p.PlannedEndDate AS DATETIME2) AS PlannedEndDate,
       CAST(p.ActualEndDate AS DATETIME2) AS ActualEndDate, p.BaselineSetAt, p.ProjectManagerId, u.FullName AS ProjectManagerName,
       u.Email AS ProjectManagerEmail, p.Budget, p.ProgressPercent, p.HealthStatus, p.CustomerSummary, p.CreatedAt,
       CAST(ct.WarrantyEndDate AS DATETIME2) AS WarrantyEndDate, CAST(ct.MaintenanceEndDate AS DATETIME2) AS MaintenanceEndDate,
       CONVERT(VARCHAR(50), CAST(p.RowVersion AS VARBINARY(8)), 2) AS RowVersionHex
FROM prj.Projects p JOIN crm.Customers cu ON cu.Id=p.CustomerId
LEFT JOIN sales.Contracts ct ON ct.Id=p.ContractId LEFT JOIN crm.Products pr ON pr.Id=p.ProductId
LEFT JOIN sec.Users u ON u.Id=p.ProjectManagerId WHERE p.Id=@id", new { id });
        var dict = (IDictionary<string, object?>)project;
        dict["rowVersion"] = HexToBase64((string)dict["RowVersionHex"]!);
        dict.Remove("RowVersionHex");
        if (IsCustomer) { dict.Remove("Budget"); dict.Remove("Scope"); }

        var phases = await c.QueryAsync(@"
SELECT ph.Id, ph.Code, ph.Name, ph.SortOrder,
       (SELECT COUNT(*) FROM prj.ProjectTasks t WHERE t.PhaseId=ph.Id AND t.IsDeleted=0 AND (@cust=0 OR t.IsCustomerVisible=1)) AS TaskCount,
       (SELECT COUNT(*) FROM prj.ProjectTasks t WHERE t.PhaseId=ph.Id AND t.IsDeleted=0 AND t.Status='DONE' AND (@cust=0 OR t.IsCustomerVisible=1)) AS DoneCount,
       (SELECT CAST(MIN(t.StartDate) AS DATETIME2) FROM prj.ProjectTasks t WHERE t.PhaseId=ph.Id AND t.IsDeleted=0) AS StartDate,
       (SELECT CAST(MAX(t.DueDate) AS DATETIME2) FROM prj.ProjectTasks t WHERE t.PhaseId=ph.Id AND t.IsDeleted=0) AS DueDate
FROM prj.ProjectPhases ph WHERE ph.ProjectId=@id ORDER BY ph.SortOrder", new { id, cust = IsCustomer ? 1 : 0 });
        var members = await c.QueryAsync(@"
SELECT m.UserId, u.FullName, u.Email, u.Title, m.ProjectRole, m.AllocationPercent FROM prj.ProjectMembers m JOIN sec.Users u ON u.Id=m.UserId
WHERE m.ProjectId=@id AND (@cust=0 OR m.ProjectRole <> 'OBSERVER') ORDER BY CASE m.ProjectRole WHEN 'PM' THEN 0 ELSE 1 END, u.FullName", new { id, cust = IsCustomer ? 1 : 0 });
        var tasks = await GetTasksAsync(c, id);
        var approvals = await c.QueryAsync(@"
SELECT a.Id, a.TaskId, a.ApprovalType, a.Title, a.Content, a.FileId, a.FileVersionNo, a.Status, a.RequestedAt, ru.FullName AS RequestedByName,
       a.RespondedAt, rsp.FullName AS RespondedByName, a.ResponseNote
FROM prj.ProjectApprovals a JOIN sec.Users ru ON ru.Id=a.RequestedBy LEFT JOIN sec.Users rsp ON rsp.Id=a.RespondedBy
WHERE a.ProjectId=@id ORDER BY a.RequestedAt DESC", new { id });
        return new { project, phases, members, tasks, approvals };
    }

    private async Task<List<ProjectTaskDto>> GetTasksAsync(SqlConnection c, long projectId, IDbTransaction? tx = null)
    {
        var rows = (await c.QueryAsync<ProjectTaskDto>(@"
SELECT t.Id, t.ProjectId, t.PhaseId, ph.Code AS PhaseCode, t.ParentTaskId, t.WbsCode, t.SortOrder, t.Title, t.Description, t.SkillCode,
       t.AssigneeUserId, u.FullName AS AssigneeName, t.ReviewerUserId, t.ApproverUserId, t.CollaboratorIdsCsv,
       CAST(t.StartDate AS DATETIME2) AS StartDate, CAST(t.DueDate AS DATETIME2) AS DueDate,
       CAST(t.BaselineStartDate AS DATETIME2) AS BaselineStartDate, CAST(t.BaselineDueDate AS DATETIME2) AS BaselineDueDate,
       CAST(t.ActualStartDate AS DATETIME2) AS ActualStartDate, CAST(t.ActualEndDate AS DATETIME2) AS ActualEndDate,
       t.Priority, t.Status, t.ProgressPercent, t.IsMilestone, t.IsCustomerVisible, t.RequiresCustomerApproval, t.ApprovalType, t.ChecklistJson,
       t.InternalNote, CONVERT(VARCHAR(50), CAST(t.RowVersion AS VARBINARY(8)), 2) AS RowVersion
FROM prj.ProjectTasks t LEFT JOIN prj.ProjectPhases ph ON ph.Id=t.PhaseId LEFT JOIN sec.Users u ON u.Id=t.AssigneeUserId
WHERE t.ProjectId=@projectId AND t.IsDeleted=0 AND (@cust=0 OR t.IsCustomerVisible=1)
ORDER BY ISNULL(ph.SortOrder, 999), t.SortOrder, t.Id", new { projectId, cust = IsCustomer ? 1 : 0 }, tx)).ToList();
        return rows.Select(r => r with
        {
            RowVersion = HexToBase64(r.RowVersion),
            InternalNote = IsCustomer ? null : r.InternalNote,
            ReviewerUserId = IsCustomer ? null : r.ReviewerUserId,
            ApproverUserId = IsCustomer ? null : r.ApproverUserId,
            CollaboratorIdsCsv = IsCustomer ? null : r.CollaboratorIdsCsv,
            SkillCode = IsCustomer ? null : r.SkillCode
        }).ToList();
    }

    public async Task<IReadOnlyList<ProjectTaskDto>> ListTasksAsync(long projectId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        return await GetTasksAsync(c, projectId);
    }

    // ------------------------------------------------------------------ create
    public async Task<long> CreateAsync(CreateProjectRequest r, CancellationToken ct = default)
    {
        RequireManage();
        Validate(!string.IsNullOrWhiteSpace(r.Name) && r.Name.Length <= 300, "name", "Name is required (max 300).");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        if (r.ContractId is not null)
        {
            // a project linked to a contract IS its deployment project: same readiness rule as contract.deployment_ready
            var (ready, reason) = await ContractDeployment.CheckReadinessAsync(c, tx, r.ContractId.Value, ct);
            if (!ready) throw new BusinessRuleException("deployment_not_ready", reason!);
        }
        var id = await CreateCoreAsync(c, tx, r, ct);
        if (r.ContractId is not null)
            await ContractDeployment.MarkInProgressAsync(c, tx, _events, _audit, r.ContractId.Value, _user.UserId, $"Dự án triển khai {id} được tạo", ct);
        await tx.CommitAsync(ct);
        return id;
    }

    private async Task<long> CreateCoreAsync(SqlConnection c, SqlTransaction tx, CreateProjectRequest r, CancellationToken ct)
    {
        var customerOk = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Customers WHERE Id=@CustomerId AND IsDeleted=0", new { r.CustomerId }, tx);
        if (customerOk == 0) throw ValidationException.For("customerId", "Customer not found.");
        if (r.ContractId is not null)
        {
            var contractCustomer = await c.ExecuteScalarAsync<long?>("SELECT CustomerId FROM sales.Contracts WHERE Id=@ContractId AND IsDeleted=0", new { r.ContractId }, tx);
            if (contractCustomer != r.CustomerId) throw ValidationException.For("contractId", "Contract not found for this customer.");
        }
        var productLine = r.ProductLine;
        if (productLine is null && r.ProductId is not null)
            productLine = await c.ExecuteScalarAsync<string?>("SELECT ProductLine FROM crm.Products WHERE Id=@ProductId", new { r.ProductId }, tx);
        var start = DateOnly.FromDateTime(r.StartDate ?? VietnamTime.Today(_clock));
        start = _calendar.NextWorkingDay(start);

        var id = await c.ExecuteScalarAsync<long>(@"
INSERT INTO prj.Projects (Name, CustomerId, ContractId, ProductId, ProductLine, Scope, Status, StartDate, ProjectManagerId, Budget, CreatedBy)
OUTPUT INSERTED.Id VALUES (@Name, @CustomerId, @ContractId, @ProductId, @productLine, @Scope, 'PENDING', @start, @ProjectManagerId, @Budget, @uid)",
            new { r.Name, r.CustomerId, r.ContractId, r.ProductId, productLine, r.Scope, start = start.ToDateTime(TimeOnly.MinValue), r.ProjectManagerId, r.Budget, uid = _user.UserId }, tx);

        var phaseIds = new Dictionary<string, long>();
        foreach (var (code, name) in StandardPhases.All)
            phaseIds[code] = await c.ExecuteScalarAsync<long>("INSERT INTO prj.ProjectPhases (ProjectId, Code, Name, SortOrder) OUTPUT INSERTED.Id VALUES (@id, @code, @name, @ord)",
                new { id, code, name, ord = StandardPhases.Order(code) }, tx);
        if (r.ProjectManagerId is not null)
            await c.ExecuteAsync("INSERT INTO prj.ProjectMembers (ProjectId, UserId, ProjectRole) VALUES (@id, @pm, 'PM')", new { id, pm = r.ProjectManagerId }, tx);

        var templateCode = r.TemplateCode ?? (productLine is null ? null : await c.ExecuteScalarAsync<string?>(
            "SELECT TOP 1 Code FROM prj.ChecklistTemplates WHERE ProductLine=@productLine AND IsActive=1 ORDER BY Id", new { productLine }, tx));
        DateOnly? plannedEnd = null;
        if (templateCode is not null)
            plannedEnd = await GeneratePlanAsync(c, tx, id, templateCode, start, phaseIds);
        if (plannedEnd is not null)
            await c.ExecuteAsync("UPDATE prj.Projects SET PlannedEndDate=@d WHERE Id=@id", new { id, d = plannedEnd.Value.ToDateTime(TimeOnly.MinValue) }, tx);

        await _audit.WriteAsync(c, tx, "CREATE", "PROJECT", id, null, new { r.Name, r.CustomerId, r.ContractId, productLine, templateCode }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectEvents.ProjectCreated, "PROJECT", id,
            new { projectId = id, r.CustomerId, r.ContractId, productLine, r.ProjectManagerId }), ct);
        return id;
    }

    /// <summary>Creates tasks from a checklist template as a finish-to-start chain on working days. Returns the planned end.</summary>
    private async Task<DateOnly?> GeneratePlanAsync(SqlConnection c, SqlTransaction tx, long projectId, string templateCode, DateOnly start, Dictionary<string, long> phaseIds)
    {
        var items = (await c.QueryAsync<(int SortOrder, string PhaseCode, string Title, string? SkillCode, int DurationDays, bool IsMilestone, bool RequiresCustomerApproval, string? ApprovalType, bool IsCustomerVisible)>(@"
SELECT i.SortOrder, i.PhaseCode, i.Title, i.SkillCode, i.DurationDays, i.IsMilestone, i.RequiresCustomerApproval, i.ApprovalType, i.IsCustomerVisible
FROM prj.ChecklistTemplateItems i JOIN prj.ChecklistTemplates t ON t.Id=i.TemplateId WHERE t.Code=@templateCode AND t.IsActive=1 ORDER BY i.SortOrder",
            new { templateCode }, tx)).ToList();
        if (items.Count == 0) throw ValidationException.For("templateCode", "Checklist template not found or empty.");

        // kickoff milestone first
        var cursor = start;
        long? previous = await c.ExecuteScalarAsync<long>(@"
INSERT INTO prj.ProjectTasks (ProjectId, PhaseId, WbsCode, SortOrder, Title, StartDate, DueDate, IsMilestone, IsCustomerVisible, CreatedBy)
OUTPUT INSERTED.Id VALUES (@projectId, @phase, '0', 0, N'Họp khởi động dự án (Kick-off)', @d, @d, 1, 1, @uid)",
            new { projectId, phase = phaseIds["KICKOFF"], d = cursor.ToDateTime(TimeOnly.MinValue), uid = _user.UserId }, tx);
        cursor = _calendar.NextWorkingDay(cursor.AddDays(1));
        var wbsByPhase = new Dictionary<string, int>();
        foreach (var it in items)
        {
            var end = _calendar.AddWorkingDays(cursor, it.DurationDays);
            wbsByPhase[it.PhaseCode] = wbsByPhase.GetValueOrDefault(it.PhaseCode) + 1;
            var wbs = $"{StandardPhases.Order(it.PhaseCode)}.{wbsByPhase[it.PhaseCode]}";
            var taskId = await c.ExecuteScalarAsync<long>(@"
INSERT INTO prj.ProjectTasks (ProjectId, PhaseId, WbsCode, SortOrder, Title, SkillCode, StartDate, DueDate, IsMilestone, IsCustomerVisible,
                              RequiresCustomerApproval, ApprovalType, CreatedBy)
OUTPUT INSERTED.Id VALUES (@projectId, @phase, @wbs, @SortOrder, @Title, @SkillCode, @s, @e, @IsMilestone, @IsCustomerVisible, @RequiresCustomerApproval, @ApprovalType, @uid)",
                new
                {
                    projectId, phase = phaseIds.GetValueOrDefault(it.PhaseCode, phaseIds["CONFIGURATION"]), wbs, it.SortOrder, it.Title, it.SkillCode,
                    s = cursor.ToDateTime(TimeOnly.MinValue), e = end.ToDateTime(TimeOnly.MinValue), it.IsMilestone, it.IsCustomerVisible,
                    it.RequiresCustomerApproval, it.ApprovalType, uid = _user.UserId
                }, tx);
            await c.ExecuteAsync("INSERT INTO prj.ProjectTaskDependencies (PredecessorId, SuccessorId, DependencyType) VALUES (@p, @s, 'FS')",
                new { p = previous, s = taskId }, tx);
            previous = taskId;
            cursor = _calendar.NextWorkingDay(end.AddDays(1));
        }
        return _calendar.AddWorkingDays(start, 1) > cursor ? start : await c.ExecuteScalarAsync<DateTime>(
            "SELECT MAX(DueDate) FROM prj.ProjectTasks WHERE ProjectId=@projectId", new { projectId }, tx) is var max ? DateOnly.FromDateTime(max) : null;
    }

    /// <summary>
    /// contract.deployment_condition_lost / _restored: tells the project manager of every (non-deleted) project created from the
    /// contract. Projects are never stopped automatically: a human decides whether to pause. Returns the number of notifications.
    /// </summary>
    public async Task<int> NotifyDeploymentConditionAsync(long contractId, bool lost, CancellationToken ct = default)
    {
        if (Notifier is not { } n) return 0;
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var projects = (await c.QueryAsync<(long Id, string Code, long PmId, string ContractCode)>(@"
SELECT p.Id, p.Code, p.ProjectManagerId, ct.Code FROM prj.Projects p JOIN sales.Contracts ct ON ct.Id=p.ContractId
WHERE p.ContractId=@contractId AND p.IsDeleted=0 AND p.ProjectManagerId IS NOT NULL", new { contractId }, tx)).ToList();
        foreach (var p in projects)
        {
            var (type, title, body) = lost
                ? ("PROJECT_DEPLOYMENT_CONDITION_LOST", $"Dự án {p.Code}: hợp đồng {p.ContractCode} không còn đủ điều kiện triển khai",
                   "Khoản thanh toán điều kiện triển khai đã được hoàn tiền. Dự án không tự dừng: hãy cùng kinh doanh/kế toán quyết định tiếp tục hay tạm dừng.")
                : ("PROJECT_DEPLOYMENT_CONDITION_RESTORED", $"Dự án {p.Code}: hợp đồng {p.ContractCode} đã đủ lại điều kiện triển khai",
                   "Đợt thanh toán điều kiện triển khai đã được thanh toán đủ trở lại.");
            await n.NotifyAsync(c, tx, p.PmId, type, title, body, $"/projects/{p.Id}", "PROJECT", p.Id, ct);
        }
        await tx.CommitAsync(ct);
        return projects.Count;
    }

    /// <summary>
    /// A new public holiday falls inside open tasks (not DONE / CANCELLED) of an active project (not COMPLETED / CANCELLED): its
    /// manager gets one notification listing up to 5 tasks. Task dates are not moved — they are commitments made by people.
    /// Runs inside the holiday transaction, so the notification exists exactly when the holiday does.
    /// </summary>
    public async Task<int> OnHolidayAddedAsync(IDbConnection conn, IDbTransaction tx, DateOnly date, string holidayName, CancellationToken ct = default)
    {
        if (Notifier is not { } n) return 0;
        var day = date.ToDateTime(TimeOnly.MinValue);
        var rows = (await conn.QueryAsync<(long ProjectId, string Code, long PmId, long TaskId, string Title)>(new CommandDefinition(@"
SELECT p.Id, p.Code, p.ProjectManagerId, t.Id, t.Title
FROM prj.Projects p JOIN prj.ProjectTasks t ON t.ProjectId = p.Id
WHERE p.IsDeleted = 0 AND p.ProjectManagerId IS NOT NULL AND p.Status NOT IN ('COMPLETED','CANCELLED')
  AND t.IsDeleted = 0 AND t.Status NOT IN ('DONE','CANCELLED')
  AND ISNULL(t.StartDate, t.DueDate) <= @day AND t.DueDate >= @day
ORDER BY p.Id, t.DueDate, t.Id", new { day }, tx, cancellationToken: ct))).ToList();
        var projects = rows.GroupBy(r => (r.ProjectId, r.Code, r.PmId)).ToList();
        foreach (var g in projects)
        {
            var tasks = g.ToList();
            var list = string.Join("; ", tasks.Take(5).Select(t => t.Title)) + (tasks.Count > 5 ? $" và {tasks.Count - 5} công việc khác" : "");
            await n.NotifyAsync(conn, tx, g.Key.PmId, "PROJECT_SCHEDULE_HOLIDAY",
                $"Dự án {g.Key.Code}: ngày nghỉ mới {date:dd/MM/yyyy} ({holidayName}) rơi vào {tasks.Count} công việc đang mở",
                $"Ngày bắt đầu/kết thúc của công việc không tự dời. Hãy xem lại kế hoạch nếu cần: {list}.",
                $"/projects/{g.Key.ProjectId}?tab=gantt", "PROJECT", g.Key.ProjectId, ct);
        }
        if (projects.Count > 0)
            _log.LogInformation("Holiday {Date} falls inside open tasks of {Projects} projects; managers notified", date, projects.Count);
        return projects.Count;
    }

    /// <summary>
    /// Idempotently creates the deployment project for a contract. Called by the contract.deployment_ready handler and by
    /// POST projects/from-contract/{id}. Both paths require deployment readiness (signed contract + deployment-trigger installment
    /// paid, see <see cref="ContractDeployment.CheckReadinessAsync"/>). The API path (<paramref name="throwWhenNotReady"/>) answers
    /// 404 / 422 <c>deployment_not_ready</c>; the event path logs and returns null.
    /// </summary>
    public async Task<long?> CreateFromContractAsync(long contractId, CancellationToken ct = default, bool throwWhenNotReady = false)
    {
        if (throwWhenNotReady) RequireManage();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var existing = await c.ExecuteScalarAsync<long?>("SELECT Id FROM prj.Projects WITH (UPDLOCK, HOLDLOCK) WHERE ContractId=@contractId AND IsDeleted=0", new { contractId }, tx);
        if (existing is not null) { await tx.CommitAsync(ct); return existing; }
        var contract = await c.QuerySingleOrDefaultAsync<(long Id, string Code, string Title, long CustomerId, string Status, string? Scope, long? OwnerUserId, DateTime? StartDate)>(
            "SELECT Id, Code, Title, CustomerId, Status, Scope, OwnerUserId, CAST(StartDate AS DATETIME2) AS StartDate FROM sales.Contracts WHERE Id=@contractId AND IsDeleted=0", new { contractId }, tx);
        if (contract.Id == 0)
        {
            if (throwWhenNotReady) throw new NotFoundException("Contract", contractId);
            _log.LogWarning("Contract {ContractId} not found for project creation", contractId); return null;
        }
        var (ready, notReady) = await ContractDeployment.CheckReadinessAsync(c, tx, contractId, ct);
        if (!ready)
        {
            if (throwWhenNotReady) throw new BusinessRuleException("deployment_not_ready", notReady!);
            _log.LogInformation("Deployment project not created: {Reason}", notReady);
            await tx.CommitAsync(ct); return null;
        }
        // main software product of the contract (licence line first)
        var product = await c.QueryFirstOrDefaultAsync<(long? ProductId, string? ProductLine)>(@"
SELECT TOP 1 i.ProductId, p.ProductLine FROM sales.ContractItems i JOIN crm.Products p ON p.Id=i.ProductId
WHERE i.ContractId=@contractId AND p.Category='SOFTWARE' ORDER BY CASE i.ItemType WHEN 'LICENSE' THEN 0 ELSE 1 END, i.LineNumber", new { contractId }, tx);
        var start = contract.StartDate is not null && contract.StartDate > _clock.UtcNow ? contract.StartDate : null;
        var opts = _sp.GetService<Delivery.DeliveryOptions>() ?? new Delivery.DeliveryOptions();
        var pm = opts.AutoAssignProjectManager ? await PickProjectManagerAsync(c, tx, product.ProductLine) : null;
        var id = await CreateCoreAsync(c, tx, new CreateProjectRequest($"Triển khai {contract.Title}", contract.CustomerId, contract.Id, product.ProductId,
            product.ProductLine, contract.Scope, start, pm?.UserId, null, null), ct);
        if (pm is not null)
        {
            await _audit.WriteAsync(c, tx, "AUTO_ASSIGN_PM", "PROJECT", id, null, new { pm.Value.UserId, pm.Value.Reason }, ct);
            if (Notifier is { } pmNote)
                await pmNote.NotifyAsync(c, tx, pm.Value.UserId, "PROJECT_ASSIGNED", $"Bạn được phân công làm PM dự án triển khai hợp đồng {contract.Code}",
                    pm.Value.Reason, $"/projects/{id}", "PROJECT", id, ct);
        }
        await ContractDeployment.MarkInProgressAsync(c, tx, _events, _audit, contractId, _user.UserId, $"Bắt đầu triển khai: dự án {id}", ct);
        if (contract.OwnerUserId is not null && Notifier is { } n)
            await n.NotifyAsync(c, tx, contract.OwnerUserId.Value, "PROJECT_CREATED", $"Đã tạo dự án triển khai cho hợp đồng {contract.Code}", null,
                $"/projects/{id}", "PROJECT", id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Deployment project {ProjectId} created for contract {Code}", id, contract.Code);
        return id;
    }

    /// <summary>
    /// Picks the project manager for an auto-created project: active staff holding the PROJECT_MANAGER role, preferring the
    /// product-line skill (e.g. HRONLINE) and then the generic PM skill by level, then the fewest active projects managed.
    /// Returns null when the company has no project manager yet (the delivery head assigns one manually).
    /// </summary>
    private static async Task<(long UserId, string Reason)?> PickProjectManagerAsync(SqlConnection c, IDbTransaction tx, string? productLine)
    {
        var row = await c.QueryFirstOrDefaultAsync<(long UserId, string FullName, int LineLevel, int PmLevel, int ActiveProjects)?>(@"
SELECT TOP 1 u.Id, u.FullName,
  ISNULL((SELECT MAX(s.Level) FROM sec.EmployeeSkills s WHERE s.UserId=u.Id AND s.SkillCode=@productLine), 0) AS LineLevel,
  ISNULL((SELECT MAX(s.Level) FROM sec.EmployeeSkills s WHERE s.UserId=u.Id AND s.SkillCode='PM'), 0) AS PmLevel,
  (SELECT COUNT(*) FROM prj.Projects p WHERE p.ProjectManagerId=u.Id AND p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED','WARRANTY')) AS ActiveProjects
FROM sec.Users u
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'
  AND EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=u.Id AND r.Code='PROJECT_MANAGER')
ORDER BY CASE WHEN EXISTS (SELECT 1 FROM sec.EmployeeSkills s WHERE s.UserId=u.Id AND s.SkillCode=@productLine) THEN 0 ELSE 1 END,
  ActiveProjects, LineLevel DESC, PmLevel DESC, u.Id", new { productLine = productLine ?? "" }, tx);
        if (row is null) return null;
        var r = row.Value;
        var reason = (r.LineLevel > 0 ? $"Kỹ năng {productLine} cấp {r.LineLevel}/5" : "Chưa có kỹ năng dòng sản phẩm")
                     + (r.PmLevel > 0 ? $", quản lý dự án cấp {r.PmLevel}/5" : "") + $", đang phụ trách {r.ActiveProjects} dự án";
        return (r.UserId, reason);
    }

    // ------------------------------------------------------------------ update project
    public async Task UpdateAsync(long id, UpdateProjectRequest r, CancellationToken ct = default)
    {
        RequireManage();
        Validate(!string.IsNullOrWhiteSpace(r.Name), "name", "Name is required.");
        Validate(r.HealthStatus is null or "GREEN" or "AMBER" or "RED", "healthStatus", "Invalid health status.");
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, id);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var n = await c.ExecuteAsync(@"
UPDATE prj.Projects SET Name=@Name, Scope=@Scope, StartDate=@StartDate, PlannedEndDate=@PlannedEndDate, ProjectManagerId=@ProjectManagerId,
       Budget=@Budget, CustomerSummary=@CustomerSummary, HealthStatus=ISNULL(@HealthStatus, HealthStatus), UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new { id, r.Name, r.Scope, r.StartDate, r.PlannedEndDate, r.ProjectManagerId, r.Budget, r.CustomerSummary, r.HealthStatus, uid = _user.UserId, rv = Base64ToBytes(r.RowVersion) }, tx);
        if (n == 0) throw new ConflictException("The project was modified by someone else. Reload and try again.");
        if (r.ProjectManagerId is not null)
            await c.ExecuteAsync(@"MERGE prj.ProjectMembers AS t USING (SELECT @id AS ProjectId, @pm AS UserId) s ON t.ProjectId=s.ProjectId AND t.UserId=s.UserId
WHEN MATCHED THEN UPDATE SET ProjectRole='PM' WHEN NOT MATCHED THEN INSERT (ProjectId, UserId, ProjectRole) VALUES (s.ProjectId, s.UserId, 'PM');", new { id, pm = r.ProjectManagerId }, tx);
        await _audit.WriteAsync(c, tx, "UPDATE", "PROJECT", id, null, r with { RowVersion = "" }, ct);
        await tx.CommitAsync(ct);
    }

    public async Task ChangeStatusAsync(long id, ProjectStatusRequest r, CancellationToken ct = default)
    {
        RequireManage();
        Validate(ProjectStatuses.IsValid(r.Status), "status", "Invalid project status.");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, id);
        if (p.Status is "COMPLETED" or "CANCELLED") throw new BusinessRuleException("project_closed", "The project is closed.");
        if (r.Status is "WARRANTY" or "COMPLETED")
        {
            var accepted = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectApprovals WHERE ProjectId=@id AND ApprovalType='ACCEPTANCE' AND Status='APPROVED'", new { id });
            if (accepted == 0) throw new BusinessRuleException("acceptance_required", "The customer has not confirmed acceptance (nghiệm thu) yet.");
        }
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync($@"UPDATE prj.Projects SET Status=@Status, ActualEndDate=CASE WHEN @Status='COMPLETED' THEN {VietnamTime.SqlToday} ELSE ActualEndDate END,
UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id", new { id, r.Status, uid = _user.UserId }, tx);
        await _audit.WriteAsync(c, tx, "STATUS", "PROJECT", id, new { p.Status }, new { r.Status, r.Note }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectEvents.ProjectStatusChanged, "PROJECT", id, new { projectId = id, from = p.Status, to = r.Status, customerId = p.CustomerId }), ct);
        await tx.CommitAsync(ct);
    }

    public async Task SetBaselineAsync(long id, CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, id);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync("UPDATE prj.ProjectTasks SET BaselineStartDate=StartDate, BaselineDueDate=DueDate WHERE ProjectId=@id AND IsDeleted=0", new { id }, tx);
        await c.ExecuteAsync("UPDATE prj.Projects SET BaselineSetAt=SYSUTCDATETIME(), UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id", new { id, uid = _user.UserId }, tx);
        await _audit.WriteAsync(c, tx, "BASELINE", "PROJECT", id, null, null, ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------ members
    private static readonly string[] MemberRoles = { "PM", "CONSULTANT", "DEVELOPER", "TESTER", "TRAINER", "DBA", "INTEGRATION", "DEVOPS", "CUSTOMER", "OBSERVER" };

    public async Task AddMemberAsync(long id, MemberRequest r, CancellationToken ct = default)
    {
        RequireManage();
        Validate(MemberRoles.Contains(r.ProjectRole), "projectRole", "Invalid project role.");
        Validate(r.AllocationPercent is >= 0 and <= 100, "allocationPercent", "Allocation must be 0..100.");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, id);
        var user = await c.QuerySingleOrDefaultAsync<(long Id, string UserType, long? CustomerId)>("SELECT Id, UserType, CustomerId FROM sec.Users WHERE Id=@UserId AND IsDeleted=0 AND IsActive=1", new { r.UserId });
        if (user.Id == 0) throw ValidationException.For("userId", "User not found.");
        if (user.UserType == "CUSTOMER" && (r.ProjectRole != "CUSTOMER" || user.CustomerId != p.CustomerId))
            throw ValidationException.For("userId", "Customer users can only join their own company's projects with role CUSTOMER.");
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(@"MERGE prj.ProjectMembers AS t USING (SELECT @id AS ProjectId, @UserId AS UserId) s ON t.ProjectId=s.ProjectId AND t.UserId=s.UserId
WHEN MATCHED THEN UPDATE SET ProjectRole=@ProjectRole, AllocationPercent=@AllocationPercent
WHEN NOT MATCHED THEN INSERT (ProjectId, UserId, ProjectRole, AllocationPercent) VALUES (@id, @UserId, @ProjectRole, @AllocationPercent);",
            new { id, r.UserId, r.ProjectRole, r.AllocationPercent }, tx);
        await _audit.WriteAsync(c, tx, "ADD_MEMBER", "PROJECT", id, null, r, ct);
        if (Notifier is { } n && user.UserType == "STAFF")
            await n.NotifyAsync(c, tx, r.UserId, "PROJECT_MEMBER", $"Bạn được thêm vào dự án {p.Code} - {p.Name}", null, $"/projects/{id}", "PROJECT", id, ct);
        await tx.CommitAsync(ct);
    }

    public async Task RemoveMemberAsync(long id, long userId, CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, id);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync("DELETE FROM prj.ProjectMembers WHERE ProjectId=@id AND UserId=@userId", new { id, userId }, tx);
        await _audit.WriteAsync(c, tx, "REMOVE_MEMBER", "PROJECT", id, new { userId }, null, ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------ tasks
    public async Task<long> CreateTaskAsync(long projectId, UpsertTaskRequest r, CancellationToken ct = default)
    {
        RequireManage();
        ValidateTask(r);
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        await EnsureTaskRefsAsync(c, projectId, r);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var sort = r.SortOrder ?? await c.ExecuteScalarAsync<int>("SELECT ISNULL(MAX(SortOrder),0)+1 FROM prj.ProjectTasks WHERE ProjectId=@projectId", new { projectId }, tx);
        var id = await c.ExecuteScalarAsync<long>(@"
INSERT INTO prj.ProjectTasks (ProjectId, PhaseId, ParentTaskId, SortOrder, Title, Description, SkillCode, AssigneeUserId, ReviewerUserId, ApproverUserId,
   CollaboratorIdsCsv, StartDate, DueDate, Priority, IsMilestone, IsCustomerVisible, RequiresCustomerApproval, ApprovalType, ChecklistJson, InternalNote, CreatedBy)
OUTPUT INSERTED.Id VALUES (@projectId, @PhaseId, @ParentTaskId, @sort, @Title, @Description, @SkillCode, @AssigneeUserId, @ReviewerUserId, @ApproverUserId,
   @CollaboratorIdsCsv, @StartDate, @DueDate, @priority, @IsMilestone, @IsCustomerVisible, @RequiresCustomerApproval, @ApprovalType, @ChecklistJson, @InternalNote, @uid)",
            new
            {
                projectId, r.PhaseId, r.ParentTaskId, sort, r.Title, r.Description, r.SkillCode, r.AssigneeUserId, r.ReviewerUserId, r.ApproverUserId,
                r.CollaboratorIdsCsv, r.StartDate, DueDate = r.IsMilestone ? r.StartDate ?? r.DueDate : r.DueDate, priority = r.Priority ?? "MEDIUM", r.IsMilestone,
                r.IsCustomerVisible, r.RequiresCustomerApproval, r.ApprovalType, r.ChecklistJson, r.InternalNote, uid = _user.UserId
            }, tx);
        await RecalculateAsync(c, tx, projectId);
        await _audit.WriteAsync(c, tx, "CREATE", "PROJECT_TASK", id, null, new { projectId, r.Title, r.AssigneeUserId }, ct);
        if (r.AssigneeUserId is not null && r.AssigneeUserId != _user.UserId && Notifier is { } n)
            await n.NotifyAsync(c, tx, r.AssigneeUserId.Value, "PROJECT_TASK_ASSIGNED", $"Công việc mới: {r.Title}", null, $"/projects/{projectId}?task={id}", "PROJECT_TASK", id, ct);
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task UpdateTaskAsync(long projectId, long taskId, UpsertTaskRequest r, CancellationToken ct = default)
    {
        RequireManage();
        ValidateTask(r);
        if (r.ParentTaskId == taskId) throw ValidationException.For("parentTaskId", "A task cannot be its own parent.");
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        await EnsureTaskRefsAsync(c, projectId, r);
        var oldAssignee = await c.ExecuteScalarAsync<long?>("SELECT AssigneeUserId FROM prj.ProjectTasks WHERE Id=@taskId AND ProjectId=@projectId AND IsDeleted=0", new { taskId, projectId });
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var n = await c.ExecuteAsync(@"
UPDATE prj.ProjectTasks SET PhaseId=@PhaseId, ParentTaskId=@ParentTaskId, SortOrder=ISNULL(@SortOrder, SortOrder), Title=@Title, Description=@Description,
   SkillCode=@SkillCode, AssigneeUserId=@AssigneeUserId, ReviewerUserId=@ReviewerUserId, ApproverUserId=@ApproverUserId, CollaboratorIdsCsv=@CollaboratorIdsCsv,
   StartDate=@StartDate, DueDate=@DueDate, Priority=ISNULL(@Priority, Priority), IsMilestone=@IsMilestone, IsCustomerVisible=@IsCustomerVisible,
   RequiresCustomerApproval=@RequiresCustomerApproval, ApprovalType=@ApprovalType, ChecklistJson=@ChecklistJson, InternalNote=@InternalNote,
   UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@taskId AND ProjectId=@projectId AND IsDeleted=0 AND (@rv IS NULL OR RowVersion=@rv)",
            new
            {
                taskId, projectId, r.PhaseId, r.ParentTaskId, r.SortOrder, r.Title, r.Description, r.SkillCode, r.AssigneeUserId, r.ReviewerUserId, r.ApproverUserId,
                r.CollaboratorIdsCsv, r.StartDate, r.DueDate, r.Priority, r.IsMilestone, r.IsCustomerVisible, r.RequiresCustomerApproval, r.ApprovalType,
                r.ChecklistJson, r.InternalNote, uid = _user.UserId, rv = r.RowVersion is null ? null : Base64ToBytes(r.RowVersion)
            }, tx);
        if (n == 0) throw new ConflictException("The task was modified by someone else or does not exist.");
        await RecalculateAsync(c, tx, projectId);
        await _audit.WriteAsync(c, tx, "UPDATE", "PROJECT_TASK", taskId, null, r with { RowVersion = null }, ct);
        if (r.AssigneeUserId is not null && r.AssigneeUserId != oldAssignee && r.AssigneeUserId != _user.UserId && Notifier is { } nw)
            await nw.NotifyAsync(c, tx, r.AssigneeUserId.Value, "PROJECT_TASK_ASSIGNED", $"Bạn được giao công việc: {r.Title}", null, $"/projects/{projectId}?task={taskId}", "PROJECT_TASK", taskId, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteTaskAsync(long projectId, long taskId, CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var children = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectTasks WHERE ParentTaskId=@taskId AND IsDeleted=0", new { taskId }, tx);
        if (children > 0) throw new BusinessRuleException("has_subtasks", "Delete the sub-tasks first.");
        var n = await c.ExecuteAsync("UPDATE prj.ProjectTasks SET IsDeleted=1, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@taskId AND ProjectId=@projectId AND IsDeleted=0",
            new { taskId, projectId, uid = _user.UserId }, tx);
        if (n == 0) throw new NotFoundException("Task", taskId);
        await c.ExecuteAsync("DELETE FROM prj.ProjectTaskDependencies WHERE PredecessorId=@taskId OR SuccessorId=@taskId", new { taskId }, tx);
        await RecalculateAsync(c, tx, projectId);
        await _audit.WriteAsync(c, tx, "DELETE", "PROJECT_TASK", taskId, null, null, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Status/progress update. Assignees, reviewers and approvers may update their own tasks with projects.tasks.update.</summary>
    public async Task UpdateTaskProgressAsync(long projectId, long taskId, TaskProgressRequest r, CancellationToken ct = default)
    {
        if (IsCustomer) throw new ForbiddenException();
        Validate(r.Status is null || ProjectTaskStatuses.All.Contains(r.Status), "status", "Invalid task status.");
        Validate(r.ProgressPercent is null or >= 0 and <= 100, "progressPercent", "Progress must be 0..100.");
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        var t = await c.QuerySingleOrDefaultAsync<(long Id, long? AssigneeUserId, long? ReviewerUserId, long? ApproverUserId, string Status, string Title, bool RequiresCustomerApproval)>(
            "SELECT Id, AssigneeUserId, ReviewerUserId, ApproverUserId, Status, Title, RequiresCustomerApproval FROM prj.ProjectTasks WHERE Id=@taskId AND ProjectId=@projectId AND IsDeleted=0", new { taskId, projectId });
        if (t.Id == 0) throw new NotFoundException("Task", taskId);
        var involved = _user.UserId is { } me && (t.AssigneeUserId == me || t.ReviewerUserId == me || t.ApproverUserId == me);
        if (!_user.Has(ProjectPermissions.Manage) && !(involved && _user.Has(ProjectPermissions.TasksUpdate))) throw new ForbiddenException();
        if (r.Status == ProjectTaskStatuses.Done && t.RequiresCustomerApproval)
        {
            var approved = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectApprovals WHERE TaskId=@taskId AND Status='APPROVED'", new { taskId });
            if (approved == 0) throw new BusinessRuleException("customer_approval_required", "This task requires the customer's confirmation before it can be completed.");
        }
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync($@"
UPDATE prj.ProjectTasks SET
  Status = ISNULL(@Status, Status),
  ProgressPercent = CASE WHEN @Status='DONE' THEN 100 ELSE ISNULL(@ProgressPercent, ProgressPercent) END,
  ChecklistJson = ISNULL(@ChecklistJson, ChecklistJson),
  ActualStartDate = CASE WHEN ActualStartDate IS NULL AND (@Status IN ('IN_PROGRESS','IN_REVIEW','DONE') OR @ProgressPercent > 0) THEN {VietnamTime.SqlToday} ELSE ActualStartDate END,
  ActualEndDate = CASE WHEN @Status='DONE' THEN {VietnamTime.SqlToday} WHEN @Status IS NOT NULL THEN NULL ELSE ActualEndDate END,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@taskId", new { taskId, r.Status, r.ProgressPercent, r.ChecklistJson, uid = _user.UserId }, tx);
        await RecalculateAsync(c, tx, projectId);
        await _audit.WriteAsync(c, tx, "PROGRESS", "PROJECT_TASK", taskId, new { t.Status }, r, ct);
        await tx.CommitAsync(ct);
    }

    public async Task AddDependencyAsync(long projectId, DependencyRequest r, CancellationToken ct = default)
    {
        RequireManage();
        var type = r.Type ?? "FS";
        Validate(type is "FS" or "SS" or "FF" or "SF", "type", "Dependency type must be FS, SS, FF or SF.");
        Validate(r.LagDays is >= -365 and <= 365, "lagDays", "Lag must be within ±365 days.");
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        var inProject = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectTasks WHERE ProjectId=@projectId AND IsDeleted=0 AND Id IN (@a, @b)",
            new { projectId, a = r.PredecessorId, b = r.SuccessorId });
        if (inProject != 2) throw ValidationException.For("predecessorId", "Both tasks must belong to this project.");
        var links = (await c.QueryAsync<ScheduleLink>(@"SELECT d.PredecessorId, d.SuccessorId, d.DependencyType AS Type, d.LagDays FROM prj.ProjectTaskDependencies d
JOIN prj.ProjectTasks t ON t.Id=d.SuccessorId WHERE t.ProjectId=@projectId", new { projectId })).ToList();
        if (CriticalPath.WouldCreateCycle(links, r.PredecessorId, r.SuccessorId))
            throw new BusinessRuleException("dependency_cycle", "This dependency would create a cycle.");
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync("INSERT INTO prj.ProjectTaskDependencies (PredecessorId, SuccessorId, DependencyType, LagDays) VALUES (@PredecessorId, @SuccessorId, @type, @LagDays)",
            new { r.PredecessorId, r.SuccessorId, type, r.LagDays }, tx);
        await _audit.WriteAsync(c, tx, "ADD_DEPENDENCY", "PROJECT", projectId, null, r, ct);
        await tx.CommitAsync(ct);
    }

    public async Task RemoveDependencyAsync(long projectId, long predecessorId, long successorId, CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        await c.ExecuteAsync(@"DELETE d FROM prj.ProjectTaskDependencies d JOIN prj.ProjectTasks t ON t.Id=d.SuccessorId
WHERE t.ProjectId=@projectId AND d.PredecessorId=@predecessorId AND d.SuccessorId=@successorId", new { projectId, predecessorId, successorId });
    }

    /// <summary>Recomputes project progress (duration-weighted over leaf tasks) and health (delays on critical path → RED).</summary>
    private static async Task RecalculateAsync(SqlConnection c, IDbTransaction tx, long projectId)
    {
        await c.ExecuteAsync($@"
WITH leaf AS (
  SELECT t.ProgressPercent, t.Status, t.DueDate,
         CAST(CASE WHEN t.StartDate IS NULL OR t.DueDate IS NULL THEN 1 ELSE DATEDIFF(DAY, t.StartDate, t.DueDate) + 1 END AS DECIMAL(18,2)) AS W
  FROM prj.ProjectTasks t
  WHERE t.ProjectId=@projectId AND t.IsDeleted=0 AND t.Status <> 'CANCELLED'
    AND NOT EXISTS (SELECT 1 FROM prj.ProjectTasks ch WHERE ch.ParentTaskId=t.Id AND ch.IsDeleted=0))
UPDATE prj.Projects SET
  ProgressPercent = ISNULL((SELECT CAST(SUM(W * ProgressPercent) / NULLIF(SUM(W),0) AS DECIMAL(5,2)) FROM leaf), 0),
  HealthStatus = CASE
     WHEN (SELECT COUNT(*) FROM leaf WHERE Status<>'DONE' AND DueDate < DATEADD(DAY,-5,{VietnamTime.SqlToday})) > 0 THEN 'RED'
     WHEN (SELECT COUNT(*) FROM leaf WHERE Status<>'DONE' AND DueDate < {VietnamTime.SqlToday}) > 0 THEN 'AMBER'
     ELSE 'GREEN' END
WHERE Id=@projectId", new { projectId }, tx);
        // parent tasks roll up their children
        await c.ExecuteAsync(@"
UPDATE p SET ProgressPercent = x.Avg FROM prj.ProjectTasks p
CROSS APPLY (SELECT CAST(AVG(CAST(ch.ProgressPercent AS DECIMAL(5,2))) AS INT) AS Avg FROM prj.ProjectTasks ch WHERE ch.ParentTaskId=p.Id AND ch.IsDeleted=0 AND ch.Status<>'CANCELLED') x
WHERE p.ProjectId=@projectId AND p.IsDeleted=0 AND x.Avg IS NOT NULL", new { projectId }, tx);
    }

    // ------------------------------------------------------------------ gantt
    public async Task<GanttData> GetGanttAsync(long projectId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        var tasks = (await GetTasksAsync(c, projectId)).Where(t => t.Status != "CANCELLED").ToList();
        var visibleIds = tasks.Select(t => t.Id).ToHashSet();
        var links = (await c.QueryAsync<GanttLink>(@"SELECT d.PredecessorId, d.SuccessorId, d.DependencyType AS Type, d.LagDays FROM prj.ProjectTaskDependencies d
JOIN prj.ProjectTasks t ON t.Id=d.SuccessorId WHERE t.ProjectId=@projectId AND t.IsDeleted=0", new { projectId }))
            .Where(l => visibleIds.Contains(l.PredecessorId) && visibleIds.Contains(l.SuccessorId)).ToList();
        var scheduled = tasks.Where(t => t.StartDate is not null || t.DueDate is not null).ToList();
        CriticalPathResult? cp = null;
        if (scheduled.Count > 0)
        {
            try
            {
                cp = CriticalPath.Compute(
                    scheduled.Select(t => new ScheduleTask(t.Id, DateOnly.FromDateTime(t.StartDate ?? t.DueDate!.Value), DateOnly.FromDateTime(t.DueDate ?? t.StartDate!.Value),
                        t.IsMilestone)).ToList(),
                    links.Select(l => new ScheduleLink(l.PredecessorId, l.SuccessorId, l.Type, l.LagDays)).ToList(), _calendar);
            }
            catch (InvalidOperationException ex) { _log.LogWarning(ex, "Critical path not computed for project {ProjectId}", projectId); }
        }
        var today = VietnamTime.Today(_clock);
        var bars = scheduled.Select(t =>
        {
            var start = t.StartDate ?? t.DueDate!.Value;
            var end = t.DueDate ?? t.StartDate!.Value;
            var delayed = t.Status != "DONE" && (end < today || (t.BaselineDueDate is not null && end > t.BaselineDueDate));
            return new GanttBar(t.Id, t.ParentTaskId, t.PhaseCode, t.Title, start, end, t.BaselineStartDate, t.BaselineDueDate, t.ProgressPercent, t.Status,
                t.IsMilestone, cp?.CriticalTaskIds.Contains(t.Id) ?? false, cp?.TotalFloatDays.GetValueOrDefault(t.Id) ?? 0, delayed, t.AssigneeName);
        }).ToList();
        return new GanttData(bars, links, bars.Count > 0 ? bars.Min(b => b.Start) : null, bars.Count > 0 ? bars.Max(b => b.End) : null,
            bars.Where(b => b.BaselineEnd is not null).Select(b => b.BaselineEnd).Max(), bars.Count(b => b.IsCritical), bars.Count(b => b.IsDelayed));
    }

    // ------------------------------------------------------------------ staffing
    /// <summary>
    /// Ranks staff for a skill: level (40%), experience (20%), availability = fewer open project tasks (30%), fewer active projects (10%).
    /// A suggestion only — the project manager decides the assignment.
    /// </summary>
    public async Task<IReadOnlyList<StaffSuggestion>> SuggestStaffAsync(string skillCode, int minLevel = 1, CancellationToken ct = default)
    {
        if (IsCustomer || !_user.Has(ProjectPermissions.View)) throw new ForbiddenException();
        Validate(!string.IsNullOrWhiteSpace(skillCode), "skillCode", "Skill is required.");
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<(long UserId, string FullName, string SkillCode, int Level, decimal? Years, int OpenTasks, int ActiveProjects)>(@"
SELECT u.Id, u.FullName, s.SkillCode, s.Level, s.YearsOfExperience,
  (SELECT COUNT(*) FROM prj.ProjectTasks t WHERE t.AssigneeUserId=u.Id AND t.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED')) AS OpenTasks,
  (SELECT COUNT(DISTINCT m.ProjectId) FROM prj.ProjectMembers m JOIN prj.Projects p ON p.Id=m.ProjectId
     WHERE m.UserId=u.Id AND p.IsDeleted=0 AND p.Status NOT IN ('COMPLETED','CANCELLED','WARRANTY')) AS ActiveProjects
FROM sec.EmployeeSkills s JOIN sec.Users u ON u.Id=s.UserId
WHERE s.SkillCode=@skillCode AND s.Level >= @minLevel AND u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'", new { skillCode, minLevel })).ToList();
        if (rows.Count == 0) return Array.Empty<StaffSuggestion>();
        var maxTasks = Math.Max(1, rows.Max(r => r.OpenTasks));
        var maxProjects = Math.Max(1, rows.Max(r => r.ActiveProjects));
        return rows.Select(r =>
        {
            var score = 0.4 * r.Level / 5.0 + 0.2 * Math.Min(1.0, (double)(r.Years ?? 0) / 10.0)
                        + 0.3 * (1 - (double)r.OpenTasks / maxTasks) + 0.1 * (1 - (double)r.ActiveProjects / maxProjects);
            var reason = $"Trình độ {r.Level}/5" + (r.Years is not null ? $", {r.Years} năm kinh nghiệm" : "") + $", đang có {r.OpenTasks} công việc mở, {r.ActiveProjects} dự án đang chạy";
            return new StaffSuggestion(r.UserId, r.FullName, r.SkillCode, r.Level, r.Years, r.OpenTasks, r.ActiveProjects, Math.Round(score * 100, 1), reason);
        }).OrderByDescending(s => s.Score).ToList();
    }

    // ------------------------------------------------------------------ comments
    /// <summary>
    /// Discussion of a project, or of one task (<paramref name="taskId"/>). Customers only see public comments that are general or on a
    /// customer-visible task, and only the customer-visible attachments of those (internal comments' files never reach them).
    /// </summary>
    public async Task<IEnumerable<dynamic>> ListCommentsAsync(long projectId, long? taskId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        return await c.QueryAsync(@"
SELECT cm.Id, cm.TaskId, cm.ParentId, cm.AuthorUserId, u.FullName AS AuthorName, u.UserType AS AuthorType, cm.Body, cm.IsInternal, cm.CreatedAt, cm.EditedAt,
  cm.MentionUserIdsCsv,
  (SELECT f.Id, f.FileName, f.ContentType, f.SizeBytes, f.ScanStatus FROM core.Files f
    WHERE f.EntityType='PROJECT_COMMENT' AND f.EntityId=cm.Id AND f.IsDeleted=0 AND (@cust=0 OR f.IsCustomerVisible=1) ORDER BY f.Id FOR JSON PATH) AS AttachmentsJson
FROM prj.ProjectComments cm JOIN sec.Users u ON u.Id=cm.AuthorUserId
LEFT JOIN prj.ProjectTasks t ON t.Id=cm.TaskId
WHERE cm.ProjectId=@projectId AND cm.IsDeleted=0 AND (@taskId IS NULL OR cm.TaskId=@taskId)
  AND (@cust=0 OR (cm.IsInternal=0 AND (cm.TaskId IS NULL OR t.IsCustomerVisible=1)))
ORDER BY cm.CreatedAt", new { projectId, taskId, cust = IsCustomer ? 1 : 0 });
    }

    /// <summary>
    /// People who can be @mentioned in this project's discussion: the PM and the project members (active staff accounts).
    /// Customers only get the team shown to them on the portal (observers are hidden), so they cannot reach anyone else.
    /// </summary>
    public async Task<IReadOnlyList<MentionableUser>> ListMentionableAsync(long projectId, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalAccess) : !_user.Has(ProjectPermissions.View)) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        return await MentionableAsync(c, projectId, null);
    }

    private async Task<List<MentionableUser>> MentionableAsync(SqlConnection c, long projectId, IDbTransaction? tx)
    {
        var rows = await c.QueryAsync<MentionableUser>(@"
SELECT u.Id AS UserId, u.FullName, x.ProjectRole AS Role
FROM (SELECT m.UserId, m.ProjectRole FROM prj.ProjectMembers m WHERE m.ProjectId=@projectId AND (@cust=0 OR m.ProjectRole <> 'OBSERVER')
      UNION SELECT p.ProjectManagerId, 'PM' FROM prj.Projects p WHERE p.Id=@projectId AND p.ProjectManagerId IS NOT NULL) x
JOIN sec.Users u ON u.Id=x.UserId
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'", new { projectId, cust = IsCustomer ? 1 : 0 }, tx);
        // a user can be both PM and member: keep one entry, PM first
        return rows.GroupBy(r => r.UserId).Select(g => g.OrderBy(r => r.Role == "PM" ? 0 : 1).First())
            .OrderBy(r => r.Role == "PM" ? 0 : 1).ThenBy(r => r.FullName).ToList();
    }

    public async Task<long> AddCommentAsync(long projectId, CommentRequest r, CancellationToken ct = default)
    {
        Validate(!string.IsNullOrWhiteSpace(r.Body) && r.Body.Length <= 20000, "body", "Comment is required (max 20,000 chars).");
        if (IsCustomer && !_user.Has(ProjectPermissions.PortalAccess)) throw new ForbiddenException();
        if (!IsCustomer && !_user.Has(ProjectPermissions.View)) throw new ForbiddenException();
        var isInternal = !IsCustomer && r.IsInternal;
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        if (r.TaskId is not null)
        {
            var ok = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectTasks WHERE Id=@TaskId AND ProjectId=@projectId AND IsDeleted=0 AND (@cust=0 OR IsCustomerVisible=1)",
                new { r.TaskId, projectId, cust = IsCustomer ? 1 : 0 });
            if (ok == 0) throw ValidationException.For("taskId", "Task not found in this project.");
        }
        if (r.ParentId is not null)
        {
            // a reply belongs to a comment of the same project (and, for customers, one they can see)
            var ok = await c.ExecuteScalarAsync<int>(@"SELECT COUNT(*) FROM prj.ProjectComments cm LEFT JOIN prj.ProjectTasks t ON t.Id=cm.TaskId
WHERE cm.Id=@ParentId AND cm.ProjectId=@projectId AND cm.IsDeleted=0 AND (@cust=0 OR (cm.IsInternal=0 AND (cm.TaskId IS NULL OR t.IsCustomerVisible=1)))",
                new { r.ParentId, projectId, cust = IsCustomer ? 1 : 0 });
            if (ok == 0) throw ValidationException.For("parentId", "Comment to reply to not found in this project.");
        }
        // mentions: only people of this project the author can see (customers: the team shown on the portal)
        var mentionable = await MentionableAsync(c, projectId, null);
        var mentionableIds = mentionable.Select(m => m.UserId).ToHashSet();
        var mentions = (r.MentionUserIds ?? Array.Empty<long>()).Distinct().ToList();
        if (mentions.Count > 20) throw ValidationException.For("mentionUserIds", "Too many mentions (max 20).");
        if (mentions.Any(m => !mentionableIds.Contains(m)))
            throw ValidationException.For("mentionUserIds", "Chỉ có thể nhắc đến thành viên của dự án / Only project members can be mentioned.");
        var memberIds = (await c.QueryAsync<long>("SELECT UserId FROM prj.ProjectMembers WHERE ProjectId=@projectId UNION SELECT ProjectManagerId FROM prj.Projects WHERE Id=@projectId AND ProjectManagerId IS NOT NULL", new { projectId })).ToHashSet();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.ProjectComments (ProjectId, TaskId, ParentId, AuthorUserId, Body, IsInternal, MentionUserIdsCsv)
OUTPUT INSERTED.Id VALUES (@projectId, @TaskId, @ParentId, @uid, @Body, @isInternal, @mentions)",
            new { projectId, r.TaskId, r.ParentId, uid = _user.UserId, r.Body, isInternal, mentions = mentions.Count > 0 ? string.Join(',', mentions) : null }, tx);
        var notifier = Notifier;
        if (notifier is not null)
        {
            var link = $"/projects/{projectId}?tab=comments";
            var mentionTitle = $"{_user.DisplayName} nhắc đến bạn trong dự án {p.Code}";
            foreach (var uid in mentions.Where(m => m != _user.UserId))
                await notifier.NotifyAsync(c, tx, uid, "PROJECT_MENTION", mentionTitle, Truncate(r.Body, 300), link, "PROJECT", projectId, ct);
            if (IsCustomer)
            {
                // customer message → the rest of the internal team is notified
                var others = memberIds.Where(m => m != _user.UserId && !mentions.Contains(m)).DefaultIfEmpty(-1).ToList();
                var staff = await c.QueryAsync<long>("SELECT Id FROM sec.Users WHERE Id IN @ids AND UserType='STAFF'", new { ids = others }, tx);
                foreach (var uid in staff)
                    await notifier.NotifyAsync(c, tx, uid, "PROJECT_CUSTOMER_MESSAGE", $"Khách hàng gửi trao đổi mới trên dự án {p.Code}", Truncate(r.Body, 300), link, "PROJECT", projectId, ct);
            }
        }
        await _audit.WriteAsync(c, tx, "COMMENT", "PROJECT", projectId, null, new { commentId = id, r.TaskId, r.ParentId, isInternal, mentions }, ct);
        if (IsCustomer)
            await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectEvents.CustomerCommented, "PROJECT", projectId, new { projectId, commentId = id }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Comment {CommentId} added to project {ProjectId} (task {TaskId}, internal {Internal}, {Mentions} mentions)", id, projectId, r.TaskId, isInternal, mentions.Count);
        return id;
    }

    // ------------------------------------------------------------------ approvals
    public async Task<long> RequestApprovalAsync(long projectId, ApprovalRequest r, CancellationToken ct = default)
    {
        RequireManage();
        var types = new[] { "SURVEY", "BUSINESS_DOCUMENT", "CONFIGURATION", "TEST_RESULT", "TRAINING", "UAT", "ACCEPTANCE", "HANDOVER", "OTHER" };
        Validate(types.Contains(r.ApprovalType), "approvalType", "Invalid approval type.");
        Validate(!string.IsNullOrWhiteSpace(r.Title), "title", "Title is required.");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        string? fileHash = null; int? fileVersion = null;
        if (r.FileId is not null)
        {
            // the document to approve must be a file of this project that the customer can open
            var f = await c.QuerySingleOrDefaultAsync<(string Sha256, int VersionNo, bool IsCustomerVisible)>(
                "SELECT Sha256, VersionNo, IsCustomerVisible FROM core.Files WHERE Id=@FileId AND EntityType='PROJECT' AND EntityId=@projectId AND IsDeleted=0",
                new { r.FileId, projectId });
            if (f.Sha256 is null) throw ValidationException.For("fileId", "File not found on this project.");
            if (!f.IsCustomerVisible)
                throw new BusinessRuleException("file_not_customer_visible",
                    "Tệp cần phê duyệt phải được chia sẻ với khách hàng / The file to approve must be shared with the customer (isCustomerVisible).");
            fileHash = f.Sha256; fileVersion = f.VersionNo;
        }
        if (r.TaskId is not null)
        {
            var ok = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectTasks WHERE Id=@TaskId AND ProjectId=@projectId AND IsDeleted=0", new { r.TaskId, projectId });
            if (ok == 0) throw ValidationException.For("taskId", "Task not found.");
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{r.ApprovalType}\n{r.Title}\n{r.Content}\n{fileHash}"))).ToLowerInvariant();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.ProjectApprovals (ProjectId, TaskId, ApprovalType, Title, Content, FileId, FileVersionNo, RequestedBy, ContentHash)
OUTPUT INSERTED.Id VALUES (@projectId, @TaskId, @ApprovalType, @Title, @Content, @FileId, @fileVersion, @uid, @hash)",
            new { projectId, r.TaskId, r.ApprovalType, r.Title, r.Content, r.FileId, fileVersion, uid = _user.UserId, hash }, tx);
        if (r.TaskId is not null)
            await c.ExecuteAsync("UPDATE prj.ProjectTasks SET Status='WAITING_CUSTOMER', UpdatedAt=SYSUTCDATETIME() WHERE Id=@TaskId AND Status NOT IN ('DONE','CANCELLED')", new { r.TaskId }, tx);
        if (Notifier is { } n)
        {
            var customerUsers = await c.QueryAsync<long>(@"SELECT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles ro ON ro.Id=ur.RoleId
WHERE u.CustomerId=@cid AND u.IsActive=1 AND u.IsDeleted=0 AND ro.Code='CUSTOMER_ADMIN'", new { cid = p.CustomerId }, tx);
            foreach (var uid in customerUsers)
                await n.NotifyAsync(c, tx, uid, "PORTAL_APPROVAL_REQUESTED", $"Yêu cầu xác nhận: {r.Title}", null, $"/portal/projects/{projectId}/approvals", "PROJECT", projectId, ct);
        }
        await _audit.WriteAsync(c, tx, "REQUEST_APPROVAL", "PROJECT", projectId, null, new { approvalId = id, r.ApprovalType, r.Title, hash }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectEvents.ApprovalRequested, "PROJECT", projectId, new { projectId, approvalId = id, r.ApprovalType, customerId = p.CustomerId }), ct);
        await tx.CommitAsync(ct);
        return id;
    }

    /// <summary>Customer (portal.approve) approves or rejects. Stores who, when, from which IP, the note and the content hash shown.</summary>
    public async Task RespondApprovalAsync(long projectId, long approvalId, ApprovalResponse r, CancellationToken ct = default)
    {
        if (!IsCustomer || !_user.Has(ProjectPermissions.PortalApprove)) throw new ForbiddenException("Only the customer's authorised representative can confirm.");
        if (!r.Approve && string.IsNullOrWhiteSpace(r.Note)) throw ValidationException.For("note", "Please give a reason when rejecting.");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var a = await c.QuerySingleOrDefaultAsync<(long Id, long? TaskId, string ApprovalType, string Status, long RequestedBy, string Title)>(
            "SELECT Id, TaskId, ApprovalType, Status, RequestedBy, Title FROM prj.ProjectApprovals WITH (UPDLOCK) WHERE Id=@approvalId AND ProjectId=@projectId", new { approvalId, projectId }, tx);
        if (a.Id == 0) throw new NotFoundException("Approval", approvalId);
        if (a.Status != "PENDING") throw new BusinessRuleException("approval_closed", "This request has already been answered.");
        var status = r.Approve ? "APPROVED" : "REJECTED";
        await c.ExecuteAsync(@"UPDATE prj.ProjectApprovals SET Status=@status, RespondedBy=@uid, RespondedAt=SYSUTCDATETIME(), ResponseNote=@Note, ResponseIp=@ip WHERE Id=@approvalId",
            new { status, uid = _user.UserId, r.Note, ip = _user.IpAddress, approvalId }, tx);
        if (a.TaskId is not null)
            await c.ExecuteAsync("UPDATE prj.ProjectTasks SET Status=@s, UpdatedAt=SYSUTCDATETIME() WHERE Id=@TaskId AND Status='WAITING_CUSTOMER'",
                new { a.TaskId, s = r.Approve ? "IN_REVIEW" : "IN_PROGRESS" }, tx);
        if (r.Approve && a.ApprovalType == "ACCEPTANCE")
            await c.ExecuteAsync("UPDATE prj.Projects SET Status='ACCEPTANCE', UpdatedAt=SYSUTCDATETIME() WHERE Id=@projectId AND Status NOT IN ('GO_LIVE','WARRANTY','COMPLETED','CANCELLED')", new { projectId }, tx);
        if (Notifier is { } n)
            await n.NotifyAsync(c, tx, a.RequestedBy, "PROJECT_APPROVAL_RESPONDED", $"Khách hàng đã {(r.Approve ? "xác nhận" : "từ chối")}: {a.Title}", r.Note,
                $"/projects/{projectId}?tab=approvals", "PROJECT", projectId, ct);
        await _audit.WriteAsync(c, tx, r.Approve ? "CUSTOMER_APPROVE" : "CUSTOMER_REJECT", "PROJECT_APPROVAL", approvalId, null, new { r.Note, ip = _user.IpAddress }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(r.Approve && a.ApprovalType == "ACCEPTANCE" ? ProjectEvents.ProjectAccepted : ProjectEvents.ApprovalResponded,
            "PROJECT", projectId, new { projectId, approvalId, a.ApprovalType, status, customerId = p.CustomerId }), ct);
        await tx.CommitAsync(ct);
    }

    public async Task CancelApprovalAsync(long projectId, long approvalId, CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        var n = await c.ExecuteAsync("UPDATE prj.ProjectApprovals SET Status='CANCELLED' WHERE Id=@approvalId AND ProjectId=@projectId AND Status='PENDING'", new { approvalId, projectId });
        if (n == 0) throw new BusinessRuleException("approval_closed", "Only pending requests can be cancelled.");
    }

    // ------------------------------------------------------------------ customer data center
    private static readonly string[] DataCategories = { "EMPLOYEES", "DEPARTMENTS", "MATERIALS", "PROJECTS", "PRODUCTS", "CUSTOMERS", "FORMS", "OTHER" };

    /// <summary>Registers an uploaded file (core.Files, EntityType PROJECT, uploaded through the files API) as a data submission.</summary>
    public async Task<long> SubmitDataAsync(long projectId, long fileId, string category, string title, string? note, CancellationToken ct = default)
    {
        if (IsCustomer ? !_user.Has(ProjectPermissions.PortalAccess) : !_user.Has(ProjectPermissions.TasksUpdate) && !_user.Has(ProjectPermissions.Manage)) throw new ForbiddenException();
        Validate(DataCategories.Contains(category), "category", "Invalid category.");
        Validate(!string.IsNullOrWhiteSpace(title), "title", "Title is required.");
        await using var c = await _db.OpenAsync(ct);
        var p = await LoadAccessibleAsync(c, projectId);
        // A portal user may only submit a file that a user of their own customer uploaded to this project through the portal
        // (such uploads are customer-visible by construction). Staff files are never re-classified: an internal file id –
        // sequential and guessable – is answered with 404 so its existence is not revealed.
        var file = await c.QuerySingleOrDefaultAsync<(long Id, string ScanStatus)>(@"
SELECT f.Id, f.ScanStatus FROM core.Files f
WHERE f.Id=@fileId AND f.EntityType='PROJECT' AND f.EntityId=@projectId AND f.IsDeleted=0
  AND (@cust=0 OR (f.IsCustomerVisible=1 AND EXISTS (SELECT 1 FROM sec.Users u WHERE u.Id=f.CreatedBy AND u.UserType='CUSTOMER' AND u.CustomerId=@customerId)))",
            new { fileId, projectId, cust = IsCustomer ? 1 : 0, customerId = _user.CustomerId });
        if (file.Id == 0)
        {
            if (IsCustomer)
            {
                _log.LogWarning("Portal user {UserId} tried to submit file {FileId} that is not their own upload on project {ProjectId}", _user.UserId, fileId, projectId);
                throw new NotFoundException("File", fileId);
            }
            throw ValidationException.For("fileId", "Upload the file to this project first.");
        }
        if (file.ScanStatus == "INFECTED") throw new BusinessRuleException("file_infected", "The file failed the virus scan.");
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.DataSubmissions (ProjectId, FileId, Category, Title, Note, SubmittedBy)
OUTPUT INSERTED.Id VALUES (@projectId, @fileId, @category, @title, @note, @uid)", new { projectId, fileId, category, title, note, uid = _user.UserId }, tx);
        if (IsCustomer && Notifier is { } n)
        {
            var team = await c.QueryAsync<long>(@"SELECT m.UserId FROM prj.ProjectMembers m JOIN sec.Users u ON u.Id=m.UserId WHERE m.ProjectId=@projectId AND u.UserType='STAFF'
UNION SELECT ProjectManagerId FROM prj.Projects WHERE Id=@projectId AND ProjectManagerId IS NOT NULL", new { projectId }, tx);
            foreach (var uid in team)
                await n.NotifyAsync(c, tx, uid, "PROJECT_DATA_SUBMITTED", $"Khách hàng gửi dữ liệu: {title}", note, $"/projects/{projectId}?tab=data", "PROJECT", projectId, ct);
        }
        await _audit.WriteAsync(c, tx, "SUBMIT_DATA", "PROJECT", projectId, null, new { submissionId = id, fileId, category, title }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectEvents.DataSubmitted, "PROJECT", projectId, new { projectId, submissionId = id, category, customerId = p.CustomerId }), ct);
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task<IEnumerable<dynamic>> ListDataSubmissionsAsync(long projectId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        return await c.QueryAsync(@"
SELECT d.Id, d.FileId, f.FileName, f.ContentType, f.SizeBytes, f.VersionNo, f.ScanStatus, d.Category, d.Title, d.Note, d.Status, d.ReviewNote,
       rv.FullName AS ReviewedByName, d.ReviewedAt, sb.FullName AS SubmittedByName, d.SubmittedAt
FROM prj.DataSubmissions d JOIN core.Files f ON f.Id=d.FileId JOIN sec.Users sb ON sb.Id=d.SubmittedBy LEFT JOIN sec.Users rv ON rv.Id=d.ReviewedBy
WHERE d.ProjectId=@projectId AND d.IsDeleted=0 ORDER BY d.SubmittedAt DESC", new { projectId });
    }

    public async Task ReviewDataAsync(long projectId, long submissionId, DataReviewRequest r, CancellationToken ct = default)
    {
        if (IsCustomer || !(_user.Has(ProjectPermissions.Manage) || _user.Has(ProjectPermissions.TasksUpdate))) throw new ForbiddenException();
        Validate(r.Status is "IN_REVIEW" or "NEEDS_INFO" or "VALID" or "PROCESSED" or "REJECTED", "status", "Invalid review status.");
        Validate(r.Status is not ("NEEDS_INFO" or "REJECTED") || !string.IsNullOrWhiteSpace(r.ReviewNote), "reviewNote", "Please explain what is missing or wrong.");
        await using var c = await _db.OpenAsync(ct);
        await LoadAccessibleAsync(c, projectId);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var submittedBy = await c.ExecuteScalarAsync<long?>("SELECT SubmittedBy FROM prj.DataSubmissions WHERE Id=@submissionId AND ProjectId=@projectId AND IsDeleted=0", new { submissionId, projectId }, tx);
        if (submittedBy is null) throw new NotFoundException("Data submission", submissionId);
        await c.ExecuteAsync("UPDATE prj.DataSubmissions SET Status=@Status, ReviewNote=@ReviewNote, ReviewedBy=@uid, ReviewedAt=SYSUTCDATETIME() WHERE Id=@submissionId",
            new { r.Status, r.ReviewNote, uid = _user.UserId, submissionId }, tx);
        if (Notifier is { } n)
            await n.NotifyAsync(c, tx, submittedBy.Value, "PORTAL_DATA_REVIEWED", $"Dữ liệu đã được cập nhật trạng thái: {r.Status}", r.ReviewNote, $"/portal/projects/{projectId}/data", "PROJECT", projectId, ct);
        await _audit.WriteAsync(c, tx, "REVIEW_DATA", "PROJECT", projectId, null, new { submissionId, r.Status, r.ReviewNote }, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<IEnumerable<dynamic>> ListTemplatesAsync(CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        return await c.QueryAsync(@"SELECT t.Id, t.Code, t.Name, t.ProductLine, t.IsActive,
 (SELECT i.Id, i.SortOrder, i.PhaseCode, i.Title, i.SkillCode, i.DurationDays, i.IsMilestone, i.RequiresCustomerApproval, i.ApprovalType, i.IsCustomerVisible
  FROM prj.ChecklistTemplateItems i WHERE i.TemplateId=t.Id ORDER BY i.SortOrder FOR JSON PATH) AS ItemsJson
FROM prj.ChecklistTemplates t ORDER BY t.ProductLine, t.Code");
    }

    public sealed record TemplateItemInput(string PhaseCode, string Title, string? SkillCode, int DurationDays, bool IsMilestone, bool RequiresCustomerApproval, string? ApprovalType, bool IsCustomerVisible = true);
    public sealed record TemplateInput(string Code, string Name, string ProductLine, bool IsActive, IReadOnlyList<TemplateItemInput> Items);

    /// <summary>Creates or replaces a checklist template (items fully replaced). Existing projects are not affected.</summary>
    public async Task<long> SaveTemplateAsync(TemplateInput t, CancellationToken ct = default)
    {
        if (IsCustomer || !_user.Has(ProjectPermissions.TemplatesManage)) throw new ForbiddenException();
        Validate(!string.IsNullOrWhiteSpace(t.Code) && t.Code.Length <= 50, "code", "Code is required.");
        Validate(t.Items.Count is > 0 and <= 300, "items", "Template needs 1..300 items.");
        Validate(t.Items.All(i => StandardPhases.All.Any(p => p.Code == i.PhaseCode) && i.DurationDays > 0 && !string.IsNullOrWhiteSpace(i.Title)), "items", "Each item needs a valid phase, title and duration > 0.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var id = await c.ExecuteScalarAsync<long>(@"
MERGE prj.ChecklistTemplates AS x USING (SELECT @Code AS Code) s ON x.Code=s.Code
WHEN MATCHED THEN UPDATE SET Name=@Name, ProductLine=@ProductLine, IsActive=@IsActive, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHEN NOT MATCHED THEN INSERT (Code, Name, ProductLine, IsActive, CreatedBy) VALUES (@Code, @Name, @ProductLine, @IsActive, @uid)
OUTPUT INSERTED.Id;", new { t.Code, t.Name, t.ProductLine, t.IsActive, uid = _user.UserId }, tx);
        await c.ExecuteAsync("DELETE FROM prj.ChecklistTemplateItems WHERE TemplateId=@id", new { id }, tx);
        var order = 0;
        foreach (var i in t.Items)
            await c.ExecuteAsync(@"INSERT INTO prj.ChecklistTemplateItems (TemplateId, SortOrder, PhaseCode, Title, SkillCode, DurationDays, IsMilestone, RequiresCustomerApproval, ApprovalType, IsCustomerVisible)
VALUES (@id, @ord, @PhaseCode, @Title, @SkillCode, @DurationDays, @IsMilestone, @RequiresCustomerApproval, @ApprovalType, @IsCustomerVisible)",
                new { id, ord = ++order, i.PhaseCode, i.Title, i.SkillCode, i.DurationDays, i.IsMilestone, i.RequiresCustomerApproval, i.ApprovalType, i.IsCustomerVisible }, tx);
        await _audit.WriteAsync(c, tx, "SAVE", "CHECKLIST_TEMPLATE", id, null, new { t.Code, items = t.Items.Count }, ct);
        await tx.CommitAsync(ct);
        return id;
    }

    // ------------------------------------------------------------------ helpers
    private static void ValidateTask(UpsertTaskRequest r)
    {
        Validate(!string.IsNullOrWhiteSpace(r.Title) && r.Title.Length <= 300, "title", "Title is required (max 300).");
        Validate(r.Priority is null or "HIGH" or "MEDIUM" or "LOW", "priority", "Invalid priority.");
        Validate(r.StartDate is null || r.DueDate is null || r.DueDate >= r.StartDate, "dueDate", "Due date must be on or after the start date.");
        Validate(!r.RequiresCustomerApproval || r.IsCustomerVisible, "isCustomerVisible", "Tasks requiring customer approval must be visible to the customer.");
    }

    private static async Task EnsureTaskRefsAsync(SqlConnection c, long projectId, UpsertTaskRequest r)
    {
        if (r.PhaseId is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectPhases WHERE Id=@PhaseId AND ProjectId=@projectId", new { r.PhaseId, projectId }) == 0)
            throw ValidationException.For("phaseId", "Phase not found in this project.");
        if (r.ParentTaskId is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.ProjectTasks WHERE Id=@ParentTaskId AND ProjectId=@projectId AND IsDeleted=0", new { r.ParentTaskId, projectId }) == 0)
            throw ValidationException.For("parentTaskId", "Parent task not found in this project.");
        foreach (var (field, uid) in new[] { ("assigneeUserId", r.AssigneeUserId), ("reviewerUserId", r.ReviewerUserId), ("approverUserId", r.ApproverUserId) })
            if (uid is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sec.Users WHERE Id=@uid AND UserType='STAFF' AND IsActive=1 AND IsDeleted=0", new { uid }) == 0)
                throw ValidationException.For(field, "User not found or not an active staff member.");
    }

    private static void Validate(bool ok, string field, string message) { if (!ok) throw ValidationException.For(field, message); }
    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
    internal static string HexToBase64(string hex) => string.IsNullOrEmpty(hex) ? "" : Convert.ToBase64String(Convert.FromHexString(hex));
    internal static byte[] Base64ToBytes(string b64)
    {
        try { return Convert.FromBase64String(b64); }
        catch (FormatException) { throw ValidationException.For("rowVersion", "Invalid rowVersion."); }
    }
}
