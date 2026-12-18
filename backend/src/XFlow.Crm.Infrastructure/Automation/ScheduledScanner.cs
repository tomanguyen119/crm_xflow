using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Automation;

public sealed class AutomationOptions
{
    public int StaleOpportunityDays { get; set; } = 7;
    public int DispatchIntervalSeconds { get; set; } = 2;
    public int ScanIntervalMinutes { get; set; } = 5;
    public int TaskOverdueLookbackDays { get; set; } = 30;
}

public sealed record ScanResult(int OpportunityStale, int PaymentOverdue, int MaintenanceExpiring, int WarrantyExpiring, int QuotationExpired, int TaskOverdue,
    int ProjectTaskOverdue = 0, int CustomerInactive = 0, int ScheduledWorkflows = 0)
{
    public int Total => OpportunityStale + PaymentOverdue + MaintenanceExpiring + WarrantyExpiring + QuotationExpired + TaskOverdue + ProjectTaskOverdue
                        + CustomerInactive + ScheduledWorkflows;
}

public interface IScheduledScanner
{
    /// <summary>Publishes time-based events (each at most once per entity and bucket) as of <paramref name="now"/> (UTC).</summary>
    Task<ScanResult> RunAsync(DateTime now, CancellationToken ct = default);
}

/// <summary>
/// Time-based triggers. Every emitted event is de-duplicated through wf.ScheduledEventMarks (EventType, EntityType, EntityId, Bucket),
/// so running the scan any number of times publishes each reminder once.
/// </summary>
public sealed partial class ScheduledScanner : IScheduledScanner
{
    private readonly IDbConnectionFactory _db;
    private readonly IEventPublisher _events;
    private readonly IAuditWriter _audit;
    private readonly AutomationOptions _opt;
    private readonly ILogger<ScheduledScanner> _log;
    private readonly INotificationWriter? _notifier;

    public ScheduledScanner(IDbConnectionFactory db, IEventPublisher events, IAuditWriter audit, AutomationOptions opt, ILogger<ScheduledScanner> log,
        INotificationWriter? notifier = null)
    { _db = db; _events = events; _audit = audit; _opt = opt; _log = log; _notifier = notifier; }

    public async Task<ScanResult> RunAsync(DateTime now, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        // reminders, due dates and expiry dates are Vietnamese calendar days (00:00–07:00 ICT is still "yesterday" in UTC)
        var today = VietnamTime.Today(now);
        var r = new ScanResult(
            await StaleOpportunitiesAsync(conn, now, ct),
            await OverduePaymentsAsync(conn, today, ct),
            await ExpiringAsync(conn, today, "MaintenanceEndDate", EventTypes.MaintenanceExpiring, ct),
            await ExpiringAsync(conn, today, "WarrantyEndDate", EventTypes.WarrantyExpiring, ct),
            await ExpiredQuotationsAsync(conn, today, ct),
            await OverdueTasksAsync(conn, now, ct),
            await OverdueProjectTasksAsync(conn, today, ct),
            await InactiveCustomersAsync(conn, now, ct),
            await ScheduledWorkflowsAsync(conn, now, ct));
        if (r.Total > 0) _log.LogInformation("Scheduler published {Count} events: {@Result}", r.Total, r);
        return r;
    }

    private async Task<int> StaleOpportunitiesAsync(SqlConnection conn, DateTime now, CancellationToken ct)
    {
        if (_opt.StaleOpportunityDays <= 0) return 0;
        var rows = await conn.QueryAsync<(long Id, DateTime LastAt)>(new CommandDefinition(@"
SELECT Id, COALESCE(LastActivityAt, UpdatedAt, CreatedAt) AS LastAt FROM crm.Opportunities
WHERE IsDeleted=0 AND Stage NOT IN ('WON','LOST') AND COALESCE(LastActivityAt, UpdatedAt, CreatedAt) < @cutoff",
            new { cutoff = now.AddDays(-_opt.StaleOpportunityDays) }, cancellationToken: ct));
        var n = 0;
        foreach (var (id, lastAt) in rows)
        {
            if (ReminderBuckets.StalePeriod(lastAt, now, _opt.StaleOpportunityDays) is not { } period) continue;
            var days = (int)(now - lastAt).TotalDays;
            if (await EmitAsync(conn, EventTypes.OpportunityStale, EntityTypes.Opportunity, id, $"{lastAt:yyyyMMddHHmm}:{period}",
                    new { daysInactive = days, lastActivityAt = lastAt, period }, ct)) n++;
        }
        return n;
    }

    private async Task<int> OverduePaymentsAsync(SqlConnection conn, DateTime today, CancellationToken ct)
    {
        var rows = await conn.QueryAsync<(long PaymentScheduleId, long ContractId, DateTime DueDate, decimal RemainingAmount)>(new CommandDefinition(@"
SELECT PaymentScheduleId, ContractId, DueDate, RemainingAmount FROM sales.vReceivables
WHERE Status IN ('PENDING','PARTIAL') AND DueDate < @today AND RemainingAmount > 0 AND ContractStatus IN @payable",
            new { today, payable = ContractStatuses.Payable }, cancellationToken: ct));
        var n = 0;
        foreach (var r in rows)
        {
            var days = (today - r.DueDate.Date).Days;
            if (ReminderBuckets.OverdueBucket(days) is not { } bucket) continue;
            if (await EmitAsync(conn, EventTypes.PaymentOverdue, EntityTypes.PaymentSchedule, r.PaymentScheduleId, $"{r.DueDate:yyyyMMdd}:{bucket}",
                    new { daysOverdue = days, bucket, dueDate = r.DueDate.ToString("yyyy-MM-dd"), remainingAmount = r.RemainingAmount, contractId = r.ContractId }, ct)) n++;
        }
        return n;
    }

    private async Task<int> ExpiringAsync(SqlConnection conn, DateTime today, string column, string eventType, CancellationToken ct)
    {
        // column is one of two fixed names (never user input). Maintenance that has already been renewed by a signed RENEWAL contract
        // (ParentContractId = this contract) is not expiring: the renewal contract carries its own reminders.
        var renewed = column == "MaintenanceEndDate" ? @"
  AND NOT EXISTS (SELECT 1 FROM sales.Contracts r WHERE r.ParentContractId = c.Id AND r.ContractType = 'RENEWAL' AND r.IsDeleted = 0
                  AND r.Status IN ('SIGNED','IN_PROGRESS','COMPLETED'))" : "";
        var rows = await conn.QueryAsync<(long Id, DateTime EndDate)>(new CommandDefinition($@"
SELECT c.Id, c.{column} AS EndDate FROM sales.Contracts c
WHERE c.IsDeleted=0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND c.{column} IS NOT NULL
  AND c.{column} BETWEEN @from AND @to{renewed}",
            new { from = today.AddDays(-ReminderBuckets.ExpiryLookbackDays), to = today.AddDays(ReminderBuckets.ExpiryThresholds[0]) }, cancellationToken: ct));
        var n = 0;
        foreach (var (id, end) in rows)
        {
            var daysRemaining = (end.Date - today).Days;
            if (ReminderBuckets.ExpiryBucket(daysRemaining) is not { } bucket) continue;
            if (await EmitAsync(conn, eventType, EntityTypes.Contract, id, $"{end:yyyyMMdd}:{bucket}",
                    new { daysRemaining, bucket, endDate = end.ToString("yyyy-MM-dd"), kind = column == "MaintenanceEndDate" ? "MAINTENANCE" : "WARRANTY" }, ct)) n++;
        }
        return n;
    }

    private async Task<int> ExpiredQuotationsAsync(SqlConnection conn, DateTime today, CancellationToken ct)
    {
        var ids = await conn.QueryAsync<long>(new CommandDefinition(
            "SELECT Id FROM sales.Quotations WHERE IsDeleted=0 AND Status='SENT' AND ValidUntil IS NOT NULL AND ValidUntil < @today", new { today }, cancellationToken: ct));
        var n = 0;
        foreach (var id in ids)
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            var validUntil = await conn.QueryFirstOrDefaultAsync<DateTime?>(new CommandDefinition(@"
UPDATE sales.Quotations SET Status='EXPIRED', UpdatedAt=SYSUTCDATETIME(), UpdatedBy=NULL
OUTPUT INSERTED.ValidUntil WHERE Id=@id AND Status='SENT' AND IsDeleted=0", new { id }, tx, cancellationToken: ct));
            if (validUntil is null) { await tx.RollbackAsync(ct); continue; }
            await _audit.WriteAsync(conn, tx, "EXPIRE", EntityTypes.Quotation, id, new { Status = "SENT" }, new { Status = "EXPIRED" }, ct);
            if (await EmitInTxAsync(conn, tx, EventTypes.QuotationExpired, EntityTypes.Quotation, id, $"{validUntil:yyyyMMdd}",
                    new { validUntil = validUntil.Value.ToString("yyyy-MM-dd"), previousStatus = "SENT" }, ct)) n++;
            await tx.CommitAsync(ct);
        }
        return n;
    }

    private async Task<int> OverdueTasksAsync(SqlConnection conn, DateTime now, CancellationToken ct)
    {
        var rows = await conn.QueryAsync<(long Id, DateTime DueAt, long? AssigneeUserId)>(new CommandDefinition(@"
SELECT Id, DueAt, AssigneeUserId FROM crm.Tasks
WHERE IsDeleted=0 AND Status IN ('OPEN','IN_PROGRESS') AND DueAt < @now AND DueAt >= @lookback",
            new { now, lookback = now.AddDays(-_opt.TaskOverdueLookbackDays) }, cancellationToken: ct));
        var n = 0;
        foreach (var (id, due, assignee) in rows)
            if (await EmitAsync(conn, EventTypes.TaskOverdue, EntityTypes.Task, id, $"{due:yyyyMMddHHmm}",
                    new { dueAt = due, hoursOverdue = (int)(now - due).TotalHours, assigneeUserId = assignee }, ct)) n++;
        return n;
    }

    /// <summary>
    /// project.task_overdue: open tasks (not DONE / CANCELLED) of running projects (not COMPLETED / CANCELLED / ON_HOLD) whose due date
    /// (Vietnamese calendar day) has passed. Emitted once per task and overdue bucket (1, 7, 15, 30, 60, 90 days; the bucket key carries
    /// the due date, so moving the deadline starts over). The event's entity is the PROJECT (workflow context: project, customer...);
    /// the dedupe mark is per PROJECT_TASK. The assignee and the project manager get a PROJECT_TASK_OVERDUE notification in the same transaction.
    /// </summary>
    private async Task<int> OverdueProjectTasksAsync(SqlConnection conn, DateTime today, CancellationToken ct)
    {
        var rows = await conn.QueryAsync<(long TaskId, long ProjectId, string ProjectCode, string Title, DateTime DueDate, long? AssigneeUserId, long? PmId, string Status)>(
            new CommandDefinition(@"
SELECT t.Id, p.Id, p.Code, t.Title, CAST(t.DueDate AS DATETIME2), t.AssigneeUserId, p.ProjectManagerId, t.Status
FROM prj.ProjectTasks t JOIN prj.Projects p ON p.Id = t.ProjectId
WHERE t.IsDeleted=0 AND p.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED') AND p.Status NOT IN ('COMPLETED','CANCELLED','ON_HOLD')
  AND t.DueDate IS NOT NULL AND t.DueDate < @today", new { today }, cancellationToken: ct));
        var n = 0;
        foreach (var r in rows)
        {
            var days = (today - r.DueDate.Date).Days;
            if (ReminderBuckets.OverdueBucket(days) is not { } bucket) continue;
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            var emitted = await EmitInTxAsync(conn, tx, ProjectEvents.TaskOverdue, "PROJECT_TASK", r.TaskId, $"{r.DueDate:yyyyMMdd}:{bucket}",
                new
                {
                    projectId = r.ProjectId, taskId = r.TaskId, title = r.Title, dueDate = r.DueDate.ToString("yyyy-MM-dd"), daysOverdue = days, bucket,
                    status = r.Status, assigneeUserId = r.AssigneeUserId, projectManagerId = r.PmId
                }, ct, eventEntityType: EntityTypes.Project, eventEntityId: r.ProjectId);
            if (!emitted) { await tx.RollbackAsync(ct); continue; }
            if (_notifier is not null)
                foreach (var uid in new[] { r.AssigneeUserId, r.PmId }.OfType<long>().Distinct())
                    await _notifier.NotifyAsync(conn, tx, uid, "PROJECT_TASK_OVERDUE",
                        $"Dự án {r.ProjectCode}: công việc \"{r.Title}\" trễ hạn {days} ngày",
                        $"Hạn hoàn thành {r.DueDate:dd/MM/yyyy}. Hãy cập nhật tiến độ hoặc điều chỉnh kế hoạch.",
                        $"/projects/{r.ProjectId}?tab=tasks&task={r.TaskId}", "PROJECT_TASK", r.TaskId, ct);
            await tx.CommitAsync(ct);
            n++;
        }
        return n;
    }

    private async Task<bool> EmitAsync(SqlConnection conn, string eventType, string entityType, long entityId, string bucket, object payload, CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var emitted = await EmitInTxAsync(conn, tx, eventType, entityType, entityId, bucket, payload, ct);
        if (emitted) await tx.CommitAsync(ct); else await tx.RollbackAsync(ct);
        return emitted;
    }

    private async Task<bool> EmitInTxAsync(SqlConnection conn, SqlTransaction tx, string eventType, string entityType, long entityId, string bucket,
        object payload, CancellationToken ct, string? eventEntityType = null, long? eventEntityId = null)
    {
        var markId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(@"
IF NOT EXISTS (SELECT 1 FROM wf.ScheduledEventMarks WITH (UPDLOCK, HOLDLOCK) WHERE EventType=@eventType AND EntityType=@entityType AND EntityId=@entityId AND Bucket=@bucket)
    INSERT INTO wf.ScheduledEventMarks (EventType, EntityType, EntityId, Bucket) OUTPUT INSERTED.Id VALUES (@eventType, @entityType, @entityId, @bucket);",
            new { eventType, entityType, entityId, bucket }, tx, cancellationToken: ct));
        if (markId is null) return false;
        var eventId = await _events.PublishAsync(conn, tx, new DomainEventMessage(eventType, eventEntityType ?? entityType, eventEntityId ?? entityId, payload,
            CorrelationId: $"scheduler:{eventType}:{entityId}:{bucket}"), ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE wf.ScheduledEventMarks SET DomainEventId=@eventId WHERE Id=@markId",
            new { eventId, markId }, tx, cancellationToken: ct));
        return true;
    }
}
