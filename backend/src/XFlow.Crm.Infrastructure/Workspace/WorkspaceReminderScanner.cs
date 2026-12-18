using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Workspace;

public sealed record ReminderScanResult(int ActivityReminders, int PaymentDueReminders);

/// <summary>
/// Time-based reminders of the user workspace, de-duplicated through wf.ScheduledEventMarks like the automation scanner
/// (EventType, EntityType, EntityId, Bucket), so running the scan any number of times notifies each reminder once:
///  * activity.reminder — a PLANNED activity with ReminderMinutes: its owner is notified once the reminder time is reached (until 30
///    minutes after the start). The bucket holds the start time and the offset, so rescheduling or changing the reminder re-arms it.
///  * payment.due_soon — an unpaid installment of a signed contract due within the configured days (workspace.reminders
///    PaymentDueDays, Vietnamese calendar days): the contract owner and, if enabled, active accountants are notified once per window.
/// </summary>
public sealed class WorkspaceReminderScanner
{
    public const string ActivityReminderMark = "activity.reminder", PaymentDueMark = "payment.due_soon";
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private readonly IDbConnectionFactory _db;
    private readonly INotificationWriter _notifier;
    private readonly ILogger<WorkspaceReminderScanner> _log;

    public WorkspaceReminderScanner(IDbConnectionFactory db, INotificationWriter notifier, ILogger<WorkspaceReminderScanner> log)
    { _db = db; _notifier = notifier; _log = log; }

    public async Task<ReminderScanResult> RunAsync(DateTime now, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (settings, _, _) = await WorkspaceSettingsStore.GetAsync(conn, null, ReminderSettings.Key, new ReminderSettings(), ct);
        var r = new ReminderScanResult(await ActivityRemindersAsync(conn, now, ct), await PaymentDueAsync(conn, now, settings, ct));
        if (r.ActivityReminders + r.PaymentDueReminders > 0) _log.LogInformation("Workspace reminders sent: {@Result}", r);
        return r;
    }

    private sealed class ActivityRow
    {
        public long Id { get; set; }
        public long UserId { get; set; }
        public string Subject { get; set; } = "";
        public string ActivityType { get; set; } = "";
        public DateTime ActivityAt { get; set; }
        public int ReminderMinutes { get; set; }
        public string? Location { get; set; }
        public string EntityType { get; set; } = "";
        public long EntityId { get; set; }
    }

    private async Task<int> ActivityRemindersAsync(SqlConnection conn, DateTime now, CancellationToken ct)
    {
        var rows = await conn.QueryAsync<ActivityRow>(new CommandDefinition(@"
SELECT a.Id, a.UserId, a.Subject, a.ActivityType, a.ActivityAt, a.ReminderMinutes, a.Location, a.EntityType, a.EntityId
FROM crm.Activities a JOIN sec.Users u ON u.Id = a.UserId AND u.IsActive = 1 AND u.IsDeleted = 0
WHERE a.IsDeleted = 0 AND a.Status = 'PLANNED' AND a.ReminderMinutes IS NOT NULL
  AND a.ActivityAt >= @graceStart AND a.ActivityAt <= @horizon AND DATEADD(MINUTE, -a.ReminderMinutes, a.ActivityAt) <= @now",
            new { now, graceStart = now.AddMinutes(-30), horizon = now.AddDays(8) }, cancellationToken: ct));
        var n = 0;
        foreach (var a in rows)
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            if (!await MarkAsync(conn, tx, ActivityReminderMark, "ACTIVITY", a.Id, $"{a.ActivityAt:yyyyMMddHHmm}:{a.ReminderMinutes}", ct))
            { await tx.RollbackAsync(ct); continue; }
            var local = VietnamTime.ToLocal(a.ActivityAt);
            var minutes = (int)Math.Round((a.ActivityAt - now).TotalMinutes);
            var when = minutes > 0 ? $"sau {minutes} phút" : "đã đến giờ";
            await _notifier.NotifyAsync(conn, tx, a.UserId, NotificationTypeCatalog.ActivityReminder,
                $"Nhắc lịch: {a.Subject} lúc {local.ToString("HH:mm dd/MM/yyyy", Vi)}",
                $"{TypeLabel(a.ActivityType)} bắt đầu {when}." + (string.IsNullOrWhiteSpace(a.Location) ? "" : $" Địa điểm: {a.Location}."),
                $"/activities?date={local:yyyy-MM-dd}&activity={a.Id}", "ACTIVITY", a.Id, ct);
            await tx.CommitAsync(ct);
            n++;
        }
        return n;
    }

    private static string TypeLabel(string type) => type switch
    {
        "CALL" => "Cuộc gọi", "MEETING" => "Cuộc họp", "DEMO" => "Buổi demo", "CONSULT" => "Buổi tư vấn", "APPOINTMENT" => "Lịch hẹn",
        "EMAIL" => "Việc gửi e-mail", "FOLLOWUP" => "Việc theo dõi", _ => "Hoạt động"
    };

    /// <summary>The reminder window of an installment due in <paramref name="daysUntil"/> days: the smallest configured value ≥ it (null = not yet).</summary>
    public static int? DueWindow(IReadOnlyList<int> days, int daysUntil) =>
        daysUntil < 0 ? null : days.Where(d => d >= daysUntil).OrderBy(d => d).Cast<int?>().FirstOrDefault();

    private async Task<int> PaymentDueAsync(SqlConnection conn, DateTime now, ReminderSettings settings, CancellationToken ct)
    {
        var days = settings.Normalized().PaymentDueDays;
        if (days.Count == 0) return 0;
        var today = VietnamTime.Today(now);
        var rows = await conn.QueryAsync<(long PaymentScheduleId, long ContractId, string ContractCode, string CustomerName, string? InstallmentName,
            DateTime DueDate, decimal RemainingAmount, long? OwnerUserId)>(new CommandDefinition(@"
SELECT PaymentScheduleId, ContractId, ContractCode, CustomerName, InstallmentName, DueDate, RemainingAmount, OwnerUserId FROM sales.vReceivables
WHERE Status IN ('PENDING','PARTIAL') AND RemainingAmount > 0 AND ContractStatus IN @payable AND DueDate >= @today AND DueDate <= @until",
            new { today, until = today.AddDays(days.Max()), payable = ContractStatuses.Payable }, cancellationToken: ct));
        var accountants = settings.NotifyAccountants
            ? (await conn.QueryAsync<long>(new CommandDefinition(@"
SELECT DISTINCT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId = u.Id JOIN sec.Roles r ON r.Id = ur.RoleId
WHERE r.Code = 'ACCOUNTANT' AND u.IsActive = 1 AND u.IsDeleted = 0 AND u.UserType = 'STAFF'", cancellationToken: ct))).ToList()
            : new List<long>();
        var n = 0;
        foreach (var r in rows)
        {
            var daysUntil = (r.DueDate.Date - today).Days;
            if (DueWindow(days, daysUntil) is not { } window) continue;
            var recipients = accountants.Concat(r.OwnerUserId is { } o ? new[] { o } : Array.Empty<long>()).Distinct().ToList();
            if (recipients.Count == 0) continue;
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            if (!await MarkAsync(conn, tx, PaymentDueMark, "PAYMENT_SCHEDULE", r.PaymentScheduleId, $"{r.DueDate:yyyyMMdd}:{window}", ct))
            { await tx.RollbackAsync(ct); continue; }
            var when = daysUntil == 0 ? "đến hạn hôm nay" : $"đến hạn sau {daysUntil} ngày";
            foreach (var uid in recipients)
                await _notifier.NotifyAsync(conn, tx, uid, NotificationTypeCatalog.PaymentDueSoon,
                    $"Hợp đồng {r.ContractCode}: đợt thanh toán {when}",
                    $"{r.CustomerName} – {r.InstallmentName ?? "đợt thanh toán"}: còn phải thu {r.RemainingAmount.ToString("N0", Vi)} đ, hạn {r.DueDate:dd/MM/yyyy}.",
                    $"/contracts/{r.ContractId}", "CONTRACT", r.ContractId, ct);
            await tx.CommitAsync(ct);
            n++;
        }
        return n;
    }

    private static async Task<bool> MarkAsync(SqlConnection conn, SqlTransaction tx, string eventType, string entityType, long entityId, string bucket, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<long?>(new CommandDefinition(@"
IF NOT EXISTS (SELECT 1 FROM wf.ScheduledEventMarks WITH (UPDLOCK, HOLDLOCK) WHERE EventType=@eventType AND EntityType=@entityType AND EntityId=@entityId AND Bucket=@bucket)
    INSERT INTO wf.ScheduledEventMarks (EventType, EntityType, EntityId, Bucket) OUTPUT INSERTED.Id VALUES (@eventType, @entityType, @entityId, @bucket);",
            new { eventType, entityType, entityId, bucket }, tx, cancellationToken: ct)) is not null;
}

/// <summary>Runs the workspace reminder scan every ReminderScanIntervalMinutes (actor: scheduler).</summary>
public sealed class WorkspaceReminderWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly WorkspaceOptions _opt;
    private readonly IClock _clock;
    private readonly ILogger<WorkspaceReminderWorker> _log;

    public WorkspaceReminderWorker(IServiceProvider root, WorkspaceOptions opt, IClock clock, ILogger<WorkspaceReminderWorker> log)
    { _root = root; _opt = opt; _clock = clock; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromMinutes(Math.Max(1, _opt.ReminderScanIntervalMinutes));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                await scope.ServiceProvider.GetRequiredService<WorkspaceReminderScanner>().RunAsync(_clock.UtcNow, stoppingToken);
                // reminders to customers (Zalo ZNS / SMS, opt-in per contact) run on the same schedule
                if (scope.ServiceProvider.GetService<Messaging.ZaloSms.CustomerReminderService>() is { } customerReminders)
                    await customerReminders.RunAsync(_clock.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Workspace reminder scan failed"); }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
