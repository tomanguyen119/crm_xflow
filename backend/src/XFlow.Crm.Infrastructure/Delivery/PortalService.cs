using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Delivery;

public sealed record PortalProject(long Id, string Code, string Name, string? ProductLine, string Status, decimal ProgressPercent, string HealthStatus,
    DateTime? StartDate, DateTime? PlannedEndDate, string? CustomerSummary, string? ProjectManagerName);
public sealed record PortalApproval(long Id, long ProjectId, string ProjectName, string ApprovalType, string Title, DateTime RequestedAt);
public sealed record PortalContract(long Id, string Code, string? ContractNumber, string Title, string Status, DateTime? WarrantyEndDate,
    DateTime? MaintenanceEndDate);
public sealed record PortalReceivable(long PaymentScheduleId, string ContractCode, string InstallmentName, decimal RemainingAmount, DateTime? DueDate, bool IsOverdue);
public sealed record PortalDashboard(string CustomerName, IReadOnlyList<PortalProject> Projects, IReadOnlyList<PortalApproval> PendingApprovals,
    int OpenTickets, int TicketsWaitingForYou, IReadOnlyList<PortalContract> Contracts, IReadOnlyList<PortalReceivable> OpenReceivables);

/// <summary>Read model of the customer portal home page. Always scoped to the signed-in portal user's own company.</summary>
public sealed class PortalService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    public PortalService(IDbConnectionFactory db, ICurrentUser user) { _db = db; _user = user; }

    public long RequireCustomer() =>
        _user.CustomerId is { } id && _user.Has(ProjectPermissions.PortalAccess)
            ? id
            : throw new ForbiddenException("Chỉ dành cho tài khoản khách hàng / Customer portal accounts only.");

    public async Task<PortalDashboard> GetDashboardAsync(CancellationToken ct = default)
    {
        var customerId = RequireCustomer();
        await using var c = await _db.OpenAsync(ct);
        var name = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Name FROM crm.Customers WHERE Id=@customerId", new { customerId }, cancellationToken: ct)) ?? "";
        var projects = (await c.QueryAsync<PortalProject>(new CommandDefinition(@"
SELECT p.Id, p.Code, p.Name, p.ProductLine, p.Status, p.ProgressPercent, p.HealthStatus, p.StartDate, p.PlannedEndDate, p.CustomerSummary, u.FullName AS ProjectManagerName
FROM prj.Projects p LEFT JOIN sec.Users u ON u.Id = p.ProjectManagerId
WHERE p.CustomerId=@customerId AND p.IsDeleted=0 AND p.Status <> 'CANCELLED' ORDER BY p.CreatedAt DESC", new { customerId }, cancellationToken: ct))).AsList();
        var approvals = (await c.QueryAsync<PortalApproval>(new CommandDefinition(@"
SELECT a.Id, a.ProjectId, p.Name AS ProjectName, a.ApprovalType, a.Title, a.RequestedAt
FROM prj.ProjectApprovals a JOIN prj.Projects p ON p.Id = a.ProjectId
WHERE p.CustomerId=@customerId AND p.IsDeleted=0 AND a.Status='PENDING' ORDER BY a.RequestedAt", new { customerId }, cancellationToken: ct))).AsList();
        var tickets = await c.QuerySingleAsync<(int Open, int Waiting)>(new CommandDefinition(@"
SELECT ISNULL(SUM(CASE WHEN Status <> 'CLOSED' THEN 1 ELSE 0 END),0),
       ISNULL(SUM(CASE WHEN Status IN ('WAITING_CUSTOMER','WAITING_CONFIRMATION') THEN 1 ELSE 0 END),0)
FROM sup.Tickets WHERE CustomerId=@customerId AND IsDeleted=0", new { customerId }, cancellationToken: ct));
        var contracts = (await c.QueryAsync<PortalContract>(new CommandDefinition(@"
SELECT Id, Code, ContractNumber, Title, Status, WarrantyEndDate, MaintenanceEndDate FROM sales.Contracts
WHERE CustomerId=@customerId AND IsDeleted=0 AND Status NOT IN ('DRAFT','PENDING_APPROVAL','CANCELLED') ORDER BY CreatedAt DESC", new { customerId }, cancellationToken: ct))).AsList();
        var receivables = (await c.QueryAsync<PortalReceivable>(new CommandDefinition(@"
SELECT PaymentScheduleId, ContractCode, InstallmentName, RemainingAmount, DueDate, CAST(IsOverdue AS BIT) AS IsOverdue FROM sales.vReceivables
WHERE CustomerId=@customerId AND Status IN ('PENDING','PARTIAL') ORDER BY DueDate", new { customerId }, cancellationToken: ct))).AsList();
        return new PortalDashboard(name, projects, approvals, tickets.Open, tickets.Waiting, contracts, receivables);
    }
}
