using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.CustomerSuccess;

// ------------------------------ DTOs ------------------------------
public sealed class InstalledProductDto
{
    public long Id { get; set; }
    public long CustomerId { get; set; }
    public long ProductId { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public long? ModuleId { get; set; }
    public string? ModuleName { get; set; }
    public string ProductLine { get; set; } = "";
    public string LicenseType { get; set; } = "";
    public string ItemType { get; set; } = "";
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public int? ActiveUsers { get; set; }
    public DateTime? ActiveUsersUpdatedAt { get; set; }
    /// <summary>API (pushed by the product through the usage API) or MANUAL.</summary>
    public string? ActiveUsersSource { get; set; }
    public long ContractId { get; set; }
    public string ContractCode { get; set; } = "";
    public string ContractStatus { get; set; } = "";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public DateTime? GoLiveDate { get; set; }
    public string Status { get; set; } = "";
}

public sealed record Customer360Header(long Id, string Code, string Name, string Status, long? OwnerUserId, string? OwnerName);

public sealed record C360Quotation(long Id, string Code, int VersionNo, string Title, string Status, DateTime IssueDate, DateTime? ValidUntil, decimal TotalAmount, string Currency);
public sealed record C360Contract(long Id, string Code, string? ContractNumber, string Title, string ContractType, string Status, decimal TotalAmount, decimal PaidAmount,
    string Currency, DateTime? SignedAt, DateTime? StartDate, DateTime? EndDate);
public sealed record C360Sales(int QuotationCount, decimal OpenQuotationValue, IReadOnlyList<C360Quotation> Quotations,
    int ContractCount, decimal SignedContractValue, IReadOnlyList<C360Contract> Contracts);

public sealed record C360Installment(long Id, long ContractId, string ContractCode, int InstallmentNo, string Name, decimal Amount, decimal PaidAmount,
    decimal RemainingAmount, DateTime? DueDate, string Status, bool IsOverdue, int? DaysOverdue);
public sealed record C360Payment(long Id, string Code, long ContractId, string ContractCode, decimal Amount, decimal RefundedAmount, string Currency, DateTime PaidAt, string Method, string Status);
public sealed record C360Finance(decimal TotalReceivable, decimal Paid, decimal Remaining, decimal OverdueAmount, int OverdueCount,
    IReadOnlyList<C360Installment> OpenInstallments, IReadOnlyList<C360Payment> RecentPayments);

/// <summary>A warranty or maintenance period of a signed contract. State: ACTIVE, EXPIRING (within the configured window), EXPIRED, UPCOMING.</summary>
public sealed record C360Service(long ContractId, string ContractCode, string ContractTitle, string Kind, DateTime? StartDate, DateTime EndDate, int DaysRemaining, string State);

public sealed record C360Project(long Id, string Code, string Name, string Status, decimal ProgressPercent, string HealthStatus, DateTime? PlannedEndDate,
    DateTime? ActualEndDate, bool IsLate, string? ProjectManagerName);
public sealed record C360Projects(int Total, int Active, int Late, IReadOnlyList<C360Project> Items);

/// <summary>SLA state: BREACHED, PAUSED (waiting for the customer), ON_TRACK, MET (resolved within SLA), NONE (no SLA policy).</summary>
public sealed record C360Ticket(long Id, string Code, string Title, string TicketType, string Priority, string Status, DateTime CreatedAt, DateTime? ResolutionDueAt,
    string SlaState, int? SatisfactionScore);
public sealed record C360Tickets(int Open, int SlaBreached, decimal? CsatAverage, int CsatResponses, IReadOnlyList<C360Ticket> Items);

/// <summary>Customer 360: every section is present only when the caller holds its permission (null otherwise); rows follow the caller's data scope.</summary>
public sealed record Customer360Dto(Customer360Header Customer, CustomerHealthDto? Health, C360Sales? Sales, C360Finance? Finance,
    IReadOnlyList<InstalledProductDto> InstalledProducts, IReadOnlyList<C360Service>? Services, C360Projects? Projects, C360Tickets? Tickets);

public sealed record ActiveUsersInput(int? ActiveUsers, string? RowVersion);

/// <summary>Customer 360 aggregate (one request) and the installed base API.</summary>
public sealed class Customer360Service
{
    private const int ListCap = 20;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly CustomerHealthService _health;
    private readonly ILogger<Customer360Service> _log;

    public Customer360Service(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, CustomerHealthService health, ILogger<Customer360Service> log)
    { _db = db; _user = user; _audit = audit; _health = health; _log = log; }

    internal const string InstalledSelect = @"
SELECT cp.Id, cp.CustomerId, cp.ProductId, p.Code AS ProductCode, p.Name AS ProductName, cp.ModuleId, m.Name AS ModuleName, cp.ProductLine, cp.LicenseType,
       cp.ItemType, cp.Quantity, cp.Unit, cp.ActiveUsers, cp.ActiveUsersUpdatedAt, cp.ActiveUsersSource, cp.ContractId, c.Code AS ContractCode, c.Status AS ContractStatus,
       CAST(cp.StartDate AS DATETIME2) AS StartDate, CAST(cp.EndDate AS DATETIME2) AS EndDate, CAST(cp.GoLiveDate AS DATETIME2) AS GoLiveDate, cp.Status
FROM cs.CustomerProducts cp
JOIN crm.Products p ON p.Id = cp.ProductId
LEFT JOIN crm.ProductModules m ON m.Id = cp.ModuleId
JOIN sales.Contracts c ON c.Id = cp.ContractId";

    private async Task<Customer360Header> LoadCustomerAsync(Microsoft.Data.SqlClient.SqlConnection conn, long customerId, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        p.Add("id", customerId);
        return await conn.QuerySingleOrDefaultAsync<Customer360Header>(new CommandDefinition($@"
SELECT cu.Id, cu.Code, cu.Name, cu.Status, cu.OwnerUserId, u.FullName AS OwnerName
FROM crm.Customers cu LEFT JOIN sec.Users u ON u.Id = cu.OwnerUserId
WHERE cu.Id = @id AND cu.IsDeleted = 0 AND {scope}", p, cancellationToken: ct)) ?? throw new NotFoundException("Customer", customerId);
    }

    public async Task<IReadOnlyList<InstalledProductDto>> InstalledProductsAsync(long customerId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await LoadCustomerAsync(conn, customerId, ct);
        return await InstalledAsync(conn, customerId, ct);
    }

    private static async Task<IReadOnlyList<InstalledProductDto>> InstalledAsync(Microsoft.Data.SqlClient.SqlConnection conn, long customerId, CancellationToken ct) =>
        (await conn.QueryAsync<InstalledProductDto>(new CommandDefinition(
            $"{InstalledSelect} WHERE cp.CustomerId = @customerId ORDER BY CASE cp.Status WHEN 'ACTIVE' THEN 0 ELSE 1 END, p.ProductLine, p.Name, m.Name, cp.Id",
            new { customerId }, cancellationToken: ct))).ToList();

    /// <summary>Records the active users of an installed product (licence usage). Customer must be in the caller's scope.</summary>
    public async Task<InstalledProductDto> SetActiveUsersAsync(long id, ActiveUsersInput input, CancellationToken ct = default)
    {
        if (input.ActiveUsers is < 0 or > 1_000_000) throw ValidationException.For("activeUsers", "activeUsers must be between 0 and 1,000,000.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(long CustomerId, int? ActiveUsers, byte[] RowVersion)>(new CommandDefinition(
            "SELECT CustomerId, ActiveUsers, RowVersion FROM cs.CustomerProducts WITH (UPDLOCK, ROWLOCK) WHERE Id = @id", new { id }, tx, cancellationToken: ct));
        if (row.RowVersion is null) throw new NotFoundException("InstalledProduct", id);
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        p.Add("cid", row.CustomerId);
        if (await conn.ExecuteScalarAsync<int?>(new CommandDefinition($"SELECT 1 FROM crm.Customers cu WHERE cu.Id = @cid AND cu.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct)) is null)
            throw new NotFoundException("InstalledProduct", id);
        if (!string.IsNullOrWhiteSpace(input.RowVersion))
        {
            byte[] rv;
            try { rv = Convert.FromBase64String(input.RowVersion); } catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion is not valid base64."); }
            if (!rv.SequenceEqual(row.RowVersion)) throw new ConflictException("The installed product was changed by someone else; reload and try again.");
        }
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE cs.CustomerProducts SET ActiveUsers = @users, ActiveUsersUpdatedAt = SYSUTCDATETIME(), ActiveUsersUpdatedBy = @uid, ActiveUsersSource = 'MANUAL',
  ActiveUsersMeasuredAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @uid
WHERE Id = @id;
INSERT INTO cs.CustomerProductUsage (CustomerProductId, ActiveUsers, MeasuredAt, Source, RecordedBy) VALUES (@id, @users, SYSUTCDATETIME(), 'MANUAL', @uid);",
            new { id, users = input.ActiveUsers, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "INSTALLED_PRODUCT_USAGE", "CUSTOMER", row.CustomerId, new { installedProductId = id, activeUsers = row.ActiveUsers },
            new { installedProductId = id, activeUsers = input.ActiveUsers }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Installed product {Id} active users set to {Users} by {UserId}", id, input.ActiveUsers, _user.UserId);
        return await conn.QuerySingleAsync<InstalledProductDto>(new CommandDefinition($"{InstalledSelect} WHERE cp.Id = @id", new { id }, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ 360
    public async Task<Customer360Dto> GetAsync(long customerId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var customer = await LoadCustomerAsync(conn, customerId, ct);
        var today = VietnamTime.Today(DateTime.UtcNow);
        var settings = await CustomerHealthService.LoadSettingsAsync(conn, null, ct);

        CustomerHealthDto? health = null;
        if (_user.Has(CustomerSuccessPermissions.View)) health = await _health.GetAsync(customerId, ct);

        var sales = _user.Has(Permissions.QuotationsView) || _user.Has(Permissions.ContractsView) ? await SalesAsync(conn, customerId, ct) : null;
        var finance = _user.Has(Permissions.ReceivablesView) || _user.Has(Permissions.PaymentsView) ? await FinanceAsync(conn, customerId, today, ct) : null;
        var installed = await InstalledAsync(conn, customerId, ct);
        var services = _user.Has(Permissions.ContractsView) ? await ServicesAsync(conn, customerId, today, settings.ExpiringWithinDays, ct) : null;
        var projects = _user.Has(ProjectPermissions.View) ? await ProjectsAsync(conn, customerId, ct) : null;
        var tickets = _user.Has(SupportPermissions.TicketsView) ? await TicketsAsync(conn, customerId, settings, ct) : null;
        return new Customer360Dto(customer, health, sales, finance, installed, services, projects, tickets);
    }

    private async Task<C360Sales> SalesAsync(Microsoft.Data.SqlClient.SqlConnection conn, long customerId, CancellationToken ct)
    {
        IReadOnlyList<C360Quotation> quotes = Array.Empty<C360Quotation>();
        int qCount = 0; decimal openValue = 0;
        if (_user.Has(Permissions.QuotationsView))
        {
            var (scope, p) = DataScopeFilter.For(_user, "q.OwnerUserId");
            p.Add("customerId", customerId);
            var where = $"q.CustomerId = @customerId AND q.IsDeleted = 0 AND {scope}";
            (qCount, openValue) = await conn.QuerySingleAsync<(int, decimal)>(new CommandDefinition($@"
SELECT COUNT(*), COALESCE(SUM(CASE WHEN q.Status IN ('DRAFT','PENDING_APPROVAL','APPROVED','SENT') THEN q.TotalAmount ELSE 0 END), 0)
FROM sales.Quotations q WHERE {where}", p, cancellationToken: ct));
            quotes = (await conn.QueryAsync<C360Quotation>(new CommandDefinition($@"
SELECT TOP {ListCap} q.Id, q.Code, q.VersionNo, q.Title, q.Status, CAST(q.IssueDate AS DATETIME2) AS IssueDate, CAST(q.ValidUntil AS DATETIME2) AS ValidUntil,
       q.TotalAmount, q.Currency
FROM sales.Quotations q WHERE {where} ORDER BY q.IssueDate DESC, q.Id DESC", p, cancellationToken: ct))).ToList();
        }
        IReadOnlyList<C360Contract> contracts = Array.Empty<C360Contract>();
        int cCount = 0; decimal signedValue = 0;
        if (_user.Has(Permissions.ContractsView))
        {
            var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
            p.Add("customerId", customerId);
            var where = $"c.CustomerId = @customerId AND c.IsDeleted = 0 AND {scope}";
            (cCount, signedValue) = await conn.QuerySingleAsync<(int, decimal)>(new CommandDefinition($@"
SELECT COUNT(*), COALESCE(SUM(CASE WHEN c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED','LIQUIDATED') THEN c.TotalAmount ELSE 0 END), 0)
FROM sales.Contracts c WHERE {where}", p, cancellationToken: ct));
            contracts = (await conn.QueryAsync<C360Contract>(new CommandDefinition($@"
SELECT TOP {ListCap} c.Id, c.Code, c.ContractNumber, c.Title, c.ContractType, c.Status, c.TotalAmount,
       (SELECT COALESCE(SUM(ps.PaidAmount), 0) FROM sales.PaymentSchedules ps WHERE ps.ContractId = c.Id) AS PaidAmount, c.Currency, c.SignedAt,
       CAST(c.StartDate AS DATETIME2) AS StartDate, CAST(c.EndDate AS DATETIME2) AS EndDate
FROM sales.Contracts c WHERE {where} ORDER BY c.CreatedAt DESC, c.Id DESC", p, cancellationToken: ct))).ToList();
        }
        return new C360Sales(qCount, openValue, quotes, cCount, signedValue, contracts);
    }

    private sealed class ReceivableRow
    {
        public long PaymentScheduleId { get; set; }
        public long ContractId { get; set; }
        public string ContractCode { get; set; } = "";
        public int InstallmentNo { get; set; }
        public string InstallmentName { get; set; } = "";
        public decimal Amount { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal RemainingAmount { get; set; }
        public DateTime? DueDate { get; set; }
        public string Status { get; set; } = "";
        public bool IsOverdue { get; set; }
    }

    private async Task<C360Finance> FinanceAsync(Microsoft.Data.SqlClient.SqlConnection conn, long customerId, DateTime today, CancellationToken ct)
    {
        // same rows and scope as GET receivables (sales.vReceivables, contract owner)
        var (scope, p) = DataScopeFilter.For(_user, "v.OwnerUserId");
        p.Add("customerId", customerId);
        var rows = (await conn.QueryAsync<ReceivableRow>(new CommandDefinition($@"
SELECT v.PaymentScheduleId, v.ContractId, v.ContractCode, v.InstallmentNo, v.InstallmentName, v.Amount, v.PaidAmount, v.RemainingAmount,
       CAST(v.DueDate AS DATETIME2) AS DueDate, v.Status, CAST(v.IsOverdue AS BIT) AS IsOverdue
FROM sales.vReceivables v WHERE v.CustomerId = @customerId AND {scope}", p, cancellationToken: ct))).ToList();
        var open = rows.Where(r => r.RemainingAmount > 0 && r.Status is "PENDING" or "PARTIAL")
            .OrderByDescending(r => r.IsOverdue).ThenBy(r => r.DueDate ?? DateTime.MaxValue).ThenBy(r => r.ContractId).ThenBy(r => r.InstallmentNo)
            .Take(ListCap)
            .Select(r => new C360Installment(r.PaymentScheduleId, r.ContractId, r.ContractCode, r.InstallmentNo, r.InstallmentName, r.Amount, r.PaidAmount,
                r.RemainingAmount, r.DueDate, r.Status, r.IsOverdue, r.IsOverdue && r.DueDate is { } d ? (today - d.Date).Days : null)).ToList();
        IReadOnlyList<C360Payment> payments = Array.Empty<C360Payment>();
        if (_user.Has(Permissions.PaymentsView))
        {
            var (ps, pp) = DataScopeFilter.For(_user, "c.OwnerUserId");
            pp.Add("customerId", customerId);
            payments = (await conn.QueryAsync<C360Payment>(new CommandDefinition($@"
SELECT TOP {ListCap} p.Id, p.Code, p.ContractId, c.Code AS ContractCode, p.Amount, p.RefundedAmount, p.Currency, p.PaidAt, p.Method, p.Status
FROM sales.Payments p JOIN sales.Contracts c ON c.Id = p.ContractId
WHERE p.CustomerId = @customerId AND p.IsDeleted = 0 AND {ps} ORDER BY p.PaidAt DESC, p.Id DESC", pp, cancellationToken: ct))).ToList();
        }
        var overdue = rows.Where(r => r.IsOverdue).ToList();
        return new C360Finance(rows.Sum(r => r.Amount), rows.Sum(r => r.PaidAmount), rows.Sum(r => r.RemainingAmount),
            overdue.Sum(r => r.RemainingAmount), overdue.Count, open, payments);
    }

    private sealed class ServiceRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public DateTime? StartDate { get; set; }
        public DateTime? WarrantyEndDate { get; set; }
        public DateTime? MaintenanceStartDate { get; set; }
        public DateTime? MaintenanceEndDate { get; set; }
    }

    private async Task<IReadOnlyList<C360Service>> ServicesAsync(Microsoft.Data.SqlClient.SqlConnection conn, long customerId, DateTime today, int expiringDays, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("customerId", customerId);
        var rows = await conn.QueryAsync<ServiceRow>(new CommandDefinition($@"
SELECT c.Id, c.Code, c.Title, CAST(c.StartDate AS DATETIME2) AS StartDate, CAST(c.WarrantyEndDate AS DATETIME2) AS WarrantyEndDate,
       CAST(c.MaintenanceStartDate AS DATETIME2) AS MaintenanceStartDate, CAST(c.MaintenanceEndDate AS DATETIME2) AS MaintenanceEndDate
FROM sales.Contracts c
WHERE c.CustomerId = @customerId AND c.IsDeleted = 0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND {scope}
  AND (c.WarrantyEndDate IS NOT NULL OR c.MaintenanceEndDate IS NOT NULL)", p, cancellationToken: ct));
        var list = new List<C360Service>();
        foreach (var r in rows)
        {
            if (r.WarrantyEndDate is { } w) list.Add(Service(r, "WARRANTY", r.StartDate, w, today, expiringDays));
            if (r.MaintenanceEndDate is { } m) list.Add(Service(r, "MAINTENANCE", r.MaintenanceStartDate, m, today, expiringDays));
        }
        return list.OrderBy(s => s.State == "EXPIRED" ? 1 : 0).ThenBy(s => s.EndDate).ToList();
    }

    private static C360Service Service(ServiceRow r, string kind, DateTime? start, DateTime end, DateTime today, int expiringDays)
    {
        var days = (end.Date - today.Date).Days;
        var state = days < 0 ? "EXPIRED" : start is { } s && s.Date > today.Date ? "UPCOMING" : days <= expiringDays ? "EXPIRING" : "ACTIVE";
        return new C360Service(r.Id, r.Code, r.Title, kind, start, end, days, state);
    }

    private async Task<C360Projects> ProjectsAsync(Microsoft.Data.SqlClient.SqlConnection conn, long customerId, CancellationToken ct)
    {
        // project access rule: ALL data scope, the project manager or a project member
        var (scope, p) = ProjectService.StaffAccessFilter(_user, "p");
        p.Add("customerId", customerId);
        var items = (await conn.QueryAsync<C360Project>(new CommandDefinition($@"
SELECT p.Id, p.Code, p.Name, p.Status, p.ProgressPercent, p.HealthStatus, CAST(p.PlannedEndDate AS DATETIME2) AS PlannedEndDate,
       CAST(p.ActualEndDate AS DATETIME2) AS ActualEndDate, CAST(CASE WHEN {DeliveryFilters.ProjectLate} THEN 1 ELSE 0 END AS BIT) AS IsLate,
       u.FullName AS ProjectManagerName
FROM prj.Projects p LEFT JOIN sec.Users u ON u.Id = p.ProjectManagerId
WHERE p.CustomerId = @customerId AND p.IsDeleted = 0 AND {scope}
ORDER BY CASE WHEN p.Status IN ('COMPLETED','CANCELLED') THEN 1 ELSE 0 END, p.CreatedAt DESC", p, cancellationToken: ct))).ToList();
        return new C360Projects(items.Count, items.Count(x => x.Status is not ("COMPLETED" or "CANCELLED")), items.Count(x => x.IsLate), items.Take(ListCap).ToList());
    }

    private static async Task<C360Tickets> TicketsAsync(Microsoft.Data.SqlClient.SqlConnection conn, long customerId, HealthSettings s, CancellationToken ct)
    {
        // tickets are visible to every holder of tickets.view (support desk rule, no data scope)
        const string breached = "(t.ResponseBreached = 1 OR t.ResolutionBreached = 1 OR " + DeliveryFilters.TicketSlaOverdue + ")";
        var csatSince = DateTime.UtcNow.AddDays(-s.CsatLookbackDays);
        var head = await conn.QuerySingleAsync<(int Open, int Breached, decimal? Csat, int CsatCount)>(new CommandDefinition($@"
SELECT
  (SELECT COUNT(*) FROM sup.Tickets t WHERE t.CustomerId = @customerId AND t.IsDeleted = 0 AND t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')),
  (SELECT COUNT(*) FROM sup.Tickets t WHERE t.CustomerId = @customerId AND t.IsDeleted = 0 AND t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED') AND {breached}),
  (SELECT CAST(AVG(CAST(t.SatisfactionScore AS DECIMAL(6,2))) AS DECIMAL(4,2)) FROM sup.Tickets t WHERE t.CustomerId = @customerId AND t.IsDeleted = 0
     AND t.SatisfactionScore IS NOT NULL AND COALESCE(t.ClosedAt, t.ResolvedAt, t.UpdatedAt, t.CreatedAt) >= @csatSince),
  (SELECT COUNT(*) FROM sup.Tickets t WHERE t.CustomerId = @customerId AND t.IsDeleted = 0
     AND t.SatisfactionScore IS NOT NULL AND COALESCE(t.ClosedAt, t.ResolvedAt, t.UpdatedAt, t.CreatedAt) >= @csatSince)",
            new { customerId, csatSince }, cancellationToken: ct));
        var items = (await conn.QueryAsync<C360Ticket>(new CommandDefinition($@"
SELECT TOP {ListCap} t.Id, t.Code, t.Title, t.TicketType, t.Priority, t.Status, t.CreatedAt, t.ResolutionDueAt,
  CASE WHEN {breached} THEN 'BREACHED'
       WHEN t.SlaPolicyId IS NULL AND t.ResolutionDueAt IS NULL THEN 'NONE'
       WHEN t.Status IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED') THEN 'MET'
       WHEN t.Status = 'WAITING_CUSTOMER' THEN 'PAUSED'
       ELSE 'ON_TRACK' END AS SlaState,
  CAST(t.SatisfactionScore AS INT) AS SatisfactionScore
FROM sup.Tickets t WHERE t.CustomerId = @customerId AND t.IsDeleted = 0
ORDER BY CASE WHEN t.Status IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED') THEN 1 ELSE 0 END, t.CreatedAt DESC", new { customerId }, cancellationToken: ct))).ToList();
        return new C360Tickets(head.Open, head.Breached, head.Csat, head.CsatCount, items);
    }
}
