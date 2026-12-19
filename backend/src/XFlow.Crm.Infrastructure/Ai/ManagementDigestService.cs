using System.Globalization;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Reporting;

namespace XFlow.Crm.Infrastructure.Ai;

/// <summary>A stored user's permissions and data scope (same rules as the access token), used to run background work as that user.</summary>
public sealed class StoredUserPrincipal : ICurrentUser
{
    private StoredUserPrincipal(long id, string name, long? dept, DataScope scope, IReadOnlySet<string> perms)
    { UserId = id; DisplayName = name; DepartmentId = dept; DataScope = scope; Permissions = perms; }

    public long? UserId { get; }
    public string? DisplayName { get; }
    public string ActorType => "SYSTEM";
    public bool IsAuthenticated => true;
    public long? DepartmentId { get; }
    public long? CustomerId => null;
    public DataScope DataScope { get; }
    public IReadOnlySet<string> Permissions { get; }
    public string? IpAddress => null;
    public string? CorrelationId => null;

    public static async Task<StoredUserPrincipal?> LoadAsync(SqlConnection c, long userId, CancellationToken ct)
    {
        var u = await c.QuerySingleOrDefaultAsync<(long Id, string FullName, string UserType, long? DepartmentId)>(new CommandDefinition(
            "SELECT Id, FullName, UserType, DepartmentId FROM sec.Users WHERE Id=@userId AND IsActive=1 AND IsDeleted=0", new { userId }, cancellationToken: ct));
        if (u.Id == 0 || u.UserType != "STAFF") return null;
        var scopes = (await c.QueryAsync<string>(new CommandDefinition(
            "SELECT r.DataScope FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=@userId", new { userId }, cancellationToken: ct))).ToList();
        var perms = (await c.QueryAsync<string>(new CommandDefinition(@"SELECT DISTINCT p.Code FROM sec.UserRoles ur JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId
JOIN sec.Permissions p ON p.Id=rp.PermissionId WHERE ur.UserId=@userId", new { userId }, cancellationToken: ct))).ToHashSet();
        var scope = scopes.Contains("ALL") ? DataScope.All : scopes.Contains("DEPARTMENT") ? DataScope.Department : DataScope.Own;
        return new StoredUserPrincipal(u.Id, u.FullName, u.DepartmentId, scope, perms);
    }
}

public sealed record InsightDto(long Id, string InsightType, DateTime ForDate, string Title, string Body, DateTime CreatedAt);

/// <summary>
/// Daily management digest: for every active staff user holding ai.agents.management and dashboard.view, the executive KPIs
/// (month to date) are computed by the reporting module AS THAT USER (their data scope), rendered as plain text without any model,
/// stored in ai.Insights (one per user and day) and delivered as a notification. Nothing is generated when there is no data.
/// </summary>
public sealed class ManagementDigestService
{
    private readonly IServiceProvider _root;
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ILogger<ManagementDigestService> _log;

    public ManagementDigestService(IServiceProvider root, IDbConnectionFactory db, IClock clock, ILogger<ManagementDigestService> log)
    { _root = root; _db = db; _clock = clock; _log = log; }

    public async Task<int> RunAsync(DateTime forDateUtc, CancellationToken ct)
    {
        var date = forDateUtc.Date;
        List<long> users;
        await using (var c = await _db.OpenAsync(ct))
            users = (await c.QueryAsync<long>(new CommandDefinition(@"
SELECT u.Id FROM sec.Users u
WHERE u.IsActive=1 AND u.IsDeleted=0 AND u.UserType='STAFF'
  AND EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN sec.Permissions p ON p.Id=rp.PermissionId
              WHERE ur.UserId=u.Id AND p.Code=@mgmt)
  AND EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN sec.Permissions p ON p.Id=rp.PermissionId
              WHERE ur.UserId=u.Id AND p.Code=@dash)
  AND NOT EXISTS (SELECT 1 FROM ai.Insights i WHERE i.UserId=u.Id AND i.InsightType='DAILY_DIGEST' AND i.ForDate=@date)",
                new { mgmt = AiPermissions.AgentManagement, dash = Permissions.DashboardView, date }, cancellationToken: ct))).ToList();
        var created = 0;
        foreach (var userId in users)
        {
            try { if (await RunForUserAsync(userId, date, ct)) created++; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Management digest failed for user {UserId}", userId);
            }
        }
        if (created > 0) _log.LogInformation("Management digest {Date:yyyy-MM-dd}: {Count} digests created", date, created);
        return created;
    }

    private async Task<bool> RunForUserAsync(long userId, DateTime date, CancellationToken ct)
    {
        StoredUserPrincipal? principal;
        await using (var c = await _db.OpenAsync(ct)) principal = await StoredUserPrincipal.LoadAsync(c, userId, ct);
        if (principal is null) return false;
        await using var scope = ActorScope.Create(_root, principal);
        var reports = scope.ServiceProvider.GetRequiredService<IReportingService>();
        var from = new DateTime(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var kpi = await reports.GetExecutiveAsync(new ReportFilter(from, date), ct);
        if (kpi.Leads.Total == 0 && kpi.Opportunities.OpenCount == 0 && kpi.Revenue.SignedContracts == 0 && kpi.Tasks.Open == 0)
            return false; // nothing to report: no digest rather than a page of zeros
        var (title, body) = Render(kpi, date);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        long id;
        try
        {
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO ai.Insights (InsightType, UserId, ForDate, Title, Body, DataJson) OUTPUT INSERTED.Id VALUES ('DAILY_DIGEST', @userId, @date, @title, @body, @data)",
                new { userId, date, title, body, data = JsonDefaults.Serialize(kpi) }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { await tx.RollbackAsync(ct); return false; }
        var notifier = scope.ServiceProvider.GetService<INotificationWriter>();
        if (notifier is not null)
        {
            var nid = await notifier.NotifyAsync(conn, tx, userId, "AI_DAILY_DIGEST", title, body, "/ai/insights", "AI_INSIGHT", id, ct);
            await conn.ExecuteAsync(new CommandDefinition("UPDATE ai.Insights SET NotificationId=@nid WHERE Id=@id", new { nid = nid == 0 ? (long?)null : nid, id }, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Plain-text digest; every figure is a field of the executive dashboard.</summary>
    public static (string Title, string Body) Render(ExecutiveDashboard k, DateTime date)
    {
        var vi = CultureInfo.GetCultureInfo("vi-VN");
        string N(decimal v) => v.ToString("N0", vi);
        string I(int v) => v.ToString("N0", vi);
        var sb = new StringBuilder();
        sb.AppendLine($"Kỳ: {k.Period.From:dd/MM/yyyy} – {k.Period.To.AddDays(-1):dd/MM/yyyy}");
        sb.AppendLine($"• Lead: tổng {I(k.Leads.Total)}, mới trong kỳ {I(k.Leads.NewInPeriod)}, đủ điều kiện {I(k.Leads.Qualified)}, HOT {I(k.Leads.Hot)}");
        sb.AppendLine($"• Cơ hội đang mở: {I(k.Opportunities.OpenCount)} – giá trị pipeline {N(k.Opportunities.PipelineValue)}, có trọng số {N(k.Opportunities.WeightedValue)}");
        sb.AppendLine($"• Doanh thu: ký {N(k.Revenue.SignedRevenue)} ({I(k.Revenue.SignedContracts)} hợp đồng), đã thu {N(k.Revenue.CollectedRevenue)}");
        if (k.Receivables is { } r)
            sb.AppendLine($"• Công nợ: còn phải thu {N(r.Outstanding)}, quá hạn {N(r.Overdue)} ({I(r.OverdueInstallments)} đợt)");
        sb.AppendLine($"• Báo giá chờ phản hồi: {I(k.QuotationsAwaitingResponse.Count)} ({N(k.QuotationsAwaitingResponse.Amount)}); hợp đồng chờ ký: {I(k.ContractsAwaitingSignature.Count)} ({N(k.ContractsAwaitingSignature.Amount)})");
        sb.AppendLine($"• Công việc: đang mở {I(k.Tasks.Open)}, quá hạn {I(k.Tasks.Overdue)}");
        sb.Append($"• Hợp đồng sắp gia hạn (dịch vụ hết hạn trong 90 ngày): {I(k.ContractsUpForRenewal)}");
        return ($"Bản tin quản trị {date:dd/MM/yyyy}", sb.ToString());
    }

    public async Task<PagedResult<InsightDto>> ListForUserAsync(long userId, PageRequest page, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM ai.Insights WHERE UserId=@userId", new { userId }, cancellationToken: ct));
        var rows = (await c.QueryAsync<InsightDto>(new CommandDefinition(@"
SELECT Id, InsightType, CAST(ForDate AS DATETIME2) AS ForDate, Title, Body, CreatedAt FROM ai.Insights WHERE UserId=@userId
ORDER BY ForDate DESC, Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", new { userId, offset = page.Offset, size = page.SafePageSize }, cancellationToken: ct))).ToList();
        return new PagedResult<InsightDto>(rows, total, page.SafePage, page.SafePageSize);
    }
}

/// <summary>Generates the daily management digest once per day after Ai:Agents:Digest:HourUtc (registered only when Workers:Enabled).</summary>
public sealed class ManagementDigestWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly AiAgentOptions _opt;
    private readonly ILogger<ManagementDigestWorker> _log;
    public ManagementDigestWorker(IServiceProvider root, AiAgentOptions opt, ILogger<ManagementDigestWorker> log) { _root = root; _opt = opt; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                var policy = await scope.ServiceProvider.GetRequiredService<AgentPolicyStore>().GetAsync(stoppingToken);
                var now = DateTime.UtcNow;
                if (policy.DigestEnabled && now.Hour >= _opt.Digest.HourUtc)
                    await scope.ServiceProvider.GetRequiredService<ManagementDigestService>().RunAsync(now, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Management digest worker iteration failed");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken); } catch (OperationCanceledException) { }
        }
    }
}
