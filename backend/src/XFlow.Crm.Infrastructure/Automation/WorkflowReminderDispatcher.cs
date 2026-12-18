using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>Delivers due reminders created by <c>create_reminder</c> nodes as in-app notifications (type AUTOMATION_REMINDER), each once.</summary>
public sealed class WorkflowReminderDispatcher
{
    private readonly IDbConnectionFactory _db;
    private readonly INotificationWriter? _notifier;
    private readonly ILogger<WorkflowReminderDispatcher> _log;

    public WorkflowReminderDispatcher(IDbConnectionFactory db, ILogger<WorkflowReminderDispatcher> log, INotificationWriter? notifier = null)
    { _db = db; _log = log; _notifier = notifier; }

    private sealed record Due(long Id, long UserId, string Title, string? Body, string? Link, string? EntityType, long? EntityId, bool UserActive);

    public async Task<int> DispatchDueAsync(DateTime now, int batchSize = 100, CancellationToken ct = default)
    {
        if (_notifier is null) return 0;
        await using var conn = await _db.OpenAsync(ct);
        var sent = 0;
        while (true)
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            var due = (await conn.QueryAsync<Due>(new CommandDefinition(@"
SELECT TOP (@batchSize) r.Id, r.UserId, r.Title, r.Body, r.Link, r.EntityType, r.EntityId,
    CAST(CASE WHEN u.IsActive=1 AND u.IsDeleted=0 THEN 1 ELSE 0 END AS BIT) AS UserActive
FROM wf.WorkflowReminders r WITH (UPDLOCK, READPAST, ROWLOCK) JOIN sec.Users u ON u.Id = r.UserId
WHERE r.Status='PENDING' AND r.DueAt <= @now ORDER BY r.DueAt, r.Id", new { batchSize, now }, tx, cancellationToken: ct))).ToList();
            if (due.Count == 0) { await tx.RollbackAsync(ct); return sent; }
            foreach (var r in due)
            {
                if (!r.UserActive)
                {
                    await conn.ExecuteAsync(new CommandDefinition("UPDATE wf.WorkflowReminders SET Status='FAILED', Error=N'Recipient is inactive' WHERE Id=@Id",
                        new { r.Id }, tx, cancellationToken: ct));
                    continue;
                }
                var nid = await _notifier.NotifyAsync(conn, tx, r.UserId, "AUTOMATION_REMINDER", r.Title, r.Body, r.Link, r.EntityType, r.EntityId, ct);
                await conn.ExecuteAsync(new CommandDefinition("UPDATE wf.WorkflowReminders SET Status='SENT', SentAt=@now, NotificationId=@nid WHERE Id=@Id",
                    new { r.Id, now, nid }, tx, cancellationToken: ct));
                sent++;
            }
            await tx.CommitAsync(ct);
            _log.LogInformation("Delivered {Count} workflow reminder(s)", due.Count(d => d.UserActive));
            if (due.Count < batchSize) return sent;
        }
    }
}
