using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Automation;

public sealed partial class ScheduledScanner
{
    /// <summary>
    /// customer.inactive: for every distinct <c>inactiveDays</c> N of an ACTIVE customer.inactive workflow, customers (ACTIVE / PROSPECT)
    /// whose last interaction is older than N days. Last interaction = the newest of: an activity of the customer, an activity on one of
    /// its contacts or opportunities (LastActivityAt), a ticket of the customer, the customer's creation. Emitted once per customer,
    /// N and period (period k = k·N days without interaction; a new interaction starts over). Workflows only react to the N they set.
    /// </summary>
    private async Task<int> InactiveCustomersAsync(SqlConnection conn, DateTime now, CancellationToken ct)
    {
        var settings = await conn.QueryAsync<string?>(new CommandDefinition(
            "SELECT TriggerConfigJson FROM wf.Workflows WHERE TriggerEvent=@t AND Status='ACTIVE' AND IsDeleted=0", new { t = ExtTriggers.CustomerInactive }, cancellationToken: ct));
        var thresholds = settings.Select(s => TriggerConfig.Parse(s)?.InactiveDays).OfType<int>().Where(d => d is >= 1 and <= TriggerConfig.MaxInactiveDays).Distinct().ToList();
        var n = 0;
        foreach (var days in thresholds)
        {
            var rows = await conn.QueryAsync<(long Id, DateTime LastAt)>(new CommandDefinition(@"
SELECT c.Id, x.LastAt FROM crm.Customers c
CROSS APPLY (SELECT MAX(v.At) AS LastAt FROM (VALUES
    (c.CreatedAt),
    ((SELECT MAX(a.ActivityAt) FROM crm.Activities a WHERE a.CustomerId = c.Id AND a.IsDeleted = 0)),
    ((SELECT MAX(o.LastActivityAt) FROM crm.Opportunities o WHERE o.CustomerId = c.Id AND o.IsDeleted = 0)),
    ((SELECT MAX(ct.LastActivityAt) FROM crm.Contacts ct WHERE ct.CustomerId = c.Id AND ct.IsDeleted = 0)),
    ((SELECT MAX(t.CreatedAt) FROM sup.Tickets t WHERE t.CustomerId = c.Id AND t.IsDeleted = 0))) v(At)) x
WHERE c.IsDeleted = 0 AND c.Status IN ('ACTIVE','PROSPECT') AND x.LastAt < @cutoff",
                new { cutoff = now.AddDays(-days) }, cancellationToken: ct));
            foreach (var (id, lastAt) in rows)
            {
                if (ReminderBuckets.StalePeriod(lastAt, now, days) is not { } period) continue;
                var daysInactive = (int)Math.Floor((now - lastAt).TotalDays);
                if (await EmitAsync(conn, ExtTriggers.CustomerInactive, EntityTypes.Customer, id, $"{days}:{lastAt:yyyyMMddHHmm}:{period}",
                        new { inactiveDays = days, daysInactive, lastInteractionAt = lastAt, period }, ct)) n++;
            }
        }
        return n;
    }

    /// <summary>
    /// schedule.fired: each ACTIVE schedule workflow fires once per occurrence (daily / weekly / monthly at a Vietnam time). Only the
    /// latest due occurrence is emitted (no backlog after downtime) and never an occurrence from before the workflow was activated.
    /// The event's entity is SCHEDULE with the workflow id, so exactly that workflow runs.
    /// </summary>
    private async Task<int> ScheduledWorkflowsAsync(SqlConnection conn, DateTime now, CancellationToken ct)
    {
        var rows = await conn.QueryAsync<(long Id, string? TriggerConfigJson, DateTime? ApprovedAt, DateTime CreatedAt)>(new CommandDefinition(
            "SELECT Id, TriggerConfigJson, ApprovedAt, CreatedAt FROM wf.Workflows WHERE TriggerEvent=@t AND Status='ACTIVE' AND IsDeleted=0",
            new { t = ExtTriggers.Schedule }, cancellationToken: ct));
        var n = 0;
        foreach (var w in rows)
        {
            if (TriggerConfig.Parse(w.TriggerConfigJson) is not { } s || ScheduleCalculator.LatestOccurrenceUtc(s, now) is not { } occ) continue;
            if (occ < (w.ApprovedAt ?? w.CreatedAt)) continue;
            var local = VietnamTime.ToLocal(occ);
            if (await EmitAsync(conn, ExtTriggers.Schedule, EntityTypes.Schedule, w.Id, $"{local:yyyyMMddHHmm}",
                    new { workflowId = w.Id, frequency = s.Frequency, scheduledFor = local.ToString("yyyy-MM-dd HH:mm"), scheduledForUtc = occ }, ct)) n++;
        }
        return n;
    }
}
