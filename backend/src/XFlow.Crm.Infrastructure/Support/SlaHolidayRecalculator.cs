using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Delivery;

namespace XFlow.Crm.Infrastructure.Support;

/// <summary>
/// Moves the not-yet-reached SLA deadlines of open tickets when a public holiday is added, moved or deleted.
/// <list type="bullet">
/// <item>Tickets: business-hours policy, status not RESOLVED / WAITING_CONFIRMATION / CLOSED / WAITING_CUSTOMER (a stopped clock
///   keeps its remaining minutes in SlaResolutionRemainingMinutes and is recomputed on resume), whose response or resolution
///   deadline is still ahead and on or after the start of the earliest changed day (only days from today on count: the past is
///   never re-counted).</item>
/// <item>Each deadline keeps the SLA time left now: remaining = business minutes between now and the deadline with the calendar
///   before the change; new deadline = now + remaining with the calendar after it (<see cref="SlaCalculator.MoveDeadline"/>).
///   Consumed time and pauses are untouched; passed deadlines and breach flags are never changed.</item>
/// <item>Both calendars come from the change record (core.HolidayChanges: list after the change ± the changed date), so a deferred
///   run is exact even if more holidays were changed meanwhile. Tickets carry the calendar version they are based on
///   (SlaHolidayChangeId), which makes batches idempotent and skips deadlines computed with the new calendar already.</item>
/// <item>Up to <c>Delivery:SlaRecalcInlineLimit</c> tickets (default 200) are updated in the holiday request itself; above that, or
///   while an earlier change is still pending, the change is queued as <c>sla.recalculation_requested</c> and processed by the
///   outbox handler in batches of <c>Delivery:SlaRecalcBatchSize</c> (default 100) tickets per transaction, changes in order.</item>
/// </list>
/// </summary>
public sealed class SlaHolidayRecalculator : ISlaHolidayRecalculator
{
    public const string RecalculationRequested = "sla.recalculation_requested";
    private const string EntityType = "HOLIDAY_CHANGE";

    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly DeliveryOptions _opt;
    private readonly ILogger<SlaHolidayRecalculator> _log;

    public SlaHolidayRecalculator(IDbConnectionFactory db, IClock clock, IAuditWriter audit, IEventPublisher events, ICurrentUser user, DeliveryOptions opt,
        ILogger<SlaHolidayRecalculator> log)
    { _db = db; _clock = clock; _audit = audit; _events = events; _user = user; _opt = opt; _log = log; }

    private int InlineLimit => Math.Max(0, _opt.SlaRecalcInlineLimit);
    private int BatchSize => Math.Clamp(_opt.SlaRecalcBatchSize, 1, 1000);

    private sealed record Calendars(SlaCalculator Before, SlaCalculator After, DateTime WindowStartUtc);

    /// <summary>Calendars before/after the change, and the UTC start of the earliest changed day that is today or later (null = nothing to do).</summary>
    private Calendars? Prepare(HolidayCalendarChange change, DateTime now)
    {
        var today = DateOnly.FromDateTime(VietnamTime.Today(now));
        var days = new[] { change.AddedDate, change.RemovedDate }.Where(d => d is not null && d.Value >= today).Select(d => d!.Value).ToList();
        if (days.Count == 0) return null;
        var after = change.HolidaysAfter.ToHashSet();
        var before = after.ToHashSet();
        if (change.AddedDate is { } a) before.Remove(a);
        if (change.RemovedDate is { } r) before.Add(r);
        var windowStart = VietnamTime.StartOfDayUtc(days.Min().ToDateTime(TimeOnly.MinValue));
        return new Calendars(new SlaCalculator(new FixedHolidayCalendar(before)), new SlaCalculator(new FixedHolidayCalendar(after)), windowStart);
    }

    private sealed class Candidate
    {
        public long Id { get; set; }
        public DateTime? FirstResponseDueAt { get; set; }
        public DateTime? FirstRespondedAt { get; set; }
        public DateTime? ResolutionDueAt { get; set; }
    }

    private static string CandidateSql(bool forUpdate) => $@"
SELECT TOP (@take) t.Id, t.FirstResponseDueAt, t.FirstRespondedAt, t.ResolutionDueAt
FROM sup.Tickets t {(forUpdate ? "WITH (UPDLOCK, ROWLOCK)" : "")}
JOIN sup.SlaPolicies sp ON sp.Id = t.SlaPolicyId AND sp.BusinessHoursOnly = 1
WHERE t.IsDeleted = 0 AND t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED','WAITING_CUSTOMER')
  AND (t.SlaHolidayChangeId IS NULL OR t.SlaHolidayChangeId < @changeId)
  AND ((t.ResolutionDueAt > @now AND t.ResolutionDueAt > @windowStart)
    OR (t.FirstRespondedAt IS NULL AND t.FirstResponseDueAt > @now AND t.FirstResponseDueAt > @windowStart))
ORDER BY t.Id";

    public async Task<SlaRecalculationOutcome> OnHolidayChangedAsync(IDbConnection conn, IDbTransaction tx, HolidayCalendarChange change, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var cal = Prepare(change, now);
        var earlierPending = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sup.SlaHolidayRecalculations WITH (UPDLOCK, HOLDLOCK) WHERE Status='PENDING' AND HolidayChangeId < @ChangeId",
            new { change.ChangeId }, tx, cancellationToken: ct));
        if (cal is null && earlierPending == 0)
        {
            await RecordAsync(conn, tx, change.ChangeId, "DONE", false, 0, ct);
            return new SlaRecalculationOutcome(0, false);
        }

        List<Candidate> candidates = new();
        if (cal is not null && earlierPending == 0)
            candidates = (await conn.QueryAsync<Candidate>(new CommandDefinition(CandidateSql(forUpdate: true),
                new { take = InlineLimit + 1, changeId = change.ChangeId, now, windowStart = cal.WindowStartUtc }, tx, cancellationToken: ct))).ToList();

        if (earlierPending > 0 || candidates.Count > InlineLimit)
        {
            await RecordAsync(conn, tx, change.ChangeId, "PENDING", true, 0, ct);
            await _events.PublishAsync(conn, tx, new DomainEventMessage(RecalculationRequested, EntityType, change.ChangeId, new
            {
                holidayChangeId = change.ChangeId,
                addedDate = change.AddedDate?.ToString("yyyy-MM-dd"),
                removedDate = change.RemovedDate?.ToString("yyyy-MM-dd"),
                reason = earlierPending > 0 ? "an earlier holiday change is still being applied" : $"more than {InlineLimit} open tickets are affected"
            }), ct);
            await _audit.WriteAsync(conn, tx, "SLA_RECALCULATION_QUEUED", EntityType, change.ChangeId, null,
                new { change.AddedDate, change.RemovedDate, earlierPending, inlineLimit = InlineLimit }, ct);
            _log.LogInformation("SLA recalculation for holiday change {ChangeId} queued (earlier pending {Pending}, inline limit {Limit})",
                change.ChangeId, earlierPending, InlineLimit);
            return new SlaRecalculationOutcome(0, true);
        }

        var changed = await ApplyAsync(conn, tx, change.ChangeId, cal!, candidates, now, ct);
        await RecordAsync(conn, tx, change.ChangeId, "DONE", false, changed, ct);
        await _audit.WriteAsync(conn, tx, "SLA_RECALCULATED", EntityType, change.ChangeId, null,
            new { change.AddedDate, change.RemovedDate, ticketsRecalculated = changed, deferred = false }, ct);
        _log.LogInformation("Holiday change {ChangeId}: SLA deadlines of {Count} open ticket(s) recalculated", change.ChangeId, changed);
        return new SlaRecalculationOutcome(changed, false);
    }

    private static Task RecordAsync(IDbConnection conn, IDbTransaction tx, long changeId, string status, bool deferred, int count, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sup.SlaHolidayRecalculations (HolidayChangeId, Status, Deferred, TicketsRecalculated, CompletedAt)
VALUES (@changeId, @status, @deferred, @count, CASE WHEN @status='DONE' THEN SYSUTCDATETIME() END)",
            new { changeId, status, deferred, count }, tx, cancellationToken: ct));

    /// <summary>Moves the deadlines of the given (locked) tickets. Every candidate gets the change's calendar version. Returns tickets whose deadlines moved.</summary>
    private async Task<int> ApplyAsync(IDbConnection conn, IDbTransaction tx, long changeId, Calendars cal, IEnumerable<Candidate> tickets, DateTime now,
        CancellationToken ct)
    {
        var changed = 0;
        foreach (var t in tickets)
        {
            var resp = t.FirstRespondedAt is null && t.FirstResponseDueAt > now ? SlaCalculator.MoveDeadline(cal.Before, cal.After, now, t.FirstResponseDueAt.Value)
                : t.FirstResponseDueAt;
            var resol = t.ResolutionDueAt > now ? SlaCalculator.MoveDeadline(cal.Before, cal.After, now, t.ResolutionDueAt.Value) : t.ResolutionDueAt;
            var moved = resp != t.FirstResponseDueAt || resol != t.ResolutionDueAt;
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE sup.Tickets SET FirstResponseDueAt=@resp, ResolutionDueAt=@resol, SlaHolidayChangeId=@changeId WHERE Id=@Id",
                new { resp, resol, changeId, t.Id }, tx, cancellationToken: ct));
            if (!moved) continue;
            changed++;
            foreach (var (field, from, to) in new[] { ("FirstResponseDueAt", t.FirstResponseDueAt, resp), ("ResolutionDueAt", t.ResolutionDueAt, resol) })
                if (from != to)
                    await conn.ExecuteAsync(new CommandDefinition(
                        "INSERT INTO sup.TicketHistory (TicketId, Field, OldValue, NewValue, Note, ChangedBy) VALUES (@Id, @field, @from, @to, @note, @uid)",
                        new { t.Id, field, from = from?.ToString("O"), to = to?.ToString("O"), note = $"Tính lại SLA do thay đổi ngày nghỉ lễ (#{changeId})", uid = _user.UserId },
                        tx, cancellationToken: ct));
        }
        return changed;
    }

    /// <summary>
    /// Outbox path (sla.recalculation_requested): processes the change in batches, one transaction per batch, after every earlier
    /// pending change (throws so that the dispatcher retries later while one is pending). Idempotent: re-running skips tickets
    /// that already carry this calendar version. Returns the number of tickets whose deadlines moved.
    /// </summary>
    public async Task<int> ProcessQueuedAsync(long changeId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var state = await conn.QuerySingleOrDefaultAsync<(string Status, int TicketsRecalculated)>(new CommandDefinition(
            "SELECT Status, TicketsRecalculated FROM sup.SlaHolidayRecalculations WHERE HolidayChangeId=@changeId", new { changeId }, cancellationToken: ct));
        if (state.Status is null or "DONE") return 0;
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sup.SlaHolidayRecalculations WHERE Status='PENDING' AND HolidayChangeId < @changeId", new { changeId }, cancellationToken: ct)) > 0)
            throw new InvalidOperationException($"Holiday change {changeId} waits for an earlier SLA recalculation; it will be retried.");
        var change = await LoadChangeAsync(conn, changeId, ct);
        var total = 0;
        while (true)
        {
            var now = _clock.UtcNow;
            var cal = Prepare(change, now);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var batch = cal is null ? new List<Candidate>() : (await conn.QueryAsync<Candidate>(new CommandDefinition(CandidateSql(forUpdate: true),
                new { take = BatchSize, changeId, now, windowStart = cal.WindowStartUtc }, tx, cancellationToken: ct))).ToList();
            if (batch.Count == 0)
            {
                await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sup.SlaHolidayRecalculations SET Status='DONE', CompletedAt=SYSUTCDATETIME(), TicketsRecalculated=TicketsRecalculated+@total WHERE HolidayChangeId=@changeId",
                    new { changeId, total = 0 }, tx, cancellationToken: ct));
                var count = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT TicketsRecalculated FROM sup.SlaHolidayRecalculations WHERE HolidayChangeId=@changeId", new { changeId }, tx, cancellationToken: ct));
                await _audit.WriteAsync(conn, tx, "SLA_RECALCULATED", EntityType, changeId, null,
                    new { change.AddedDate, change.RemovedDate, ticketsRecalculated = count, deferred = true }, ct);
                await tx.CommitAsync(ct);
                _log.LogInformation("Holiday change {ChangeId}: SLA deadlines of {Count} open ticket(s) recalculated (queued run)", changeId, count);
                return total;
            }
            var moved = await ApplyAsync(conn, tx, changeId, cal!, batch, now, ct);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE sup.SlaHolidayRecalculations SET TicketsRecalculated=TicketsRecalculated+@moved WHERE HolidayChangeId=@changeId",
                new { changeId, moved }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            total += moved;
            _log.LogDebug("Holiday change {ChangeId}: batch of {Batch} ticket(s), {Moved} moved", changeId, batch.Count, moved);
        }
    }

    private static async Task<HolidayCalendarChange> LoadChangeAsync(IDbConnection conn, long changeId, CancellationToken ct)
    {
        var row = await conn.QuerySingleAsync<(DateTime? AddedDate, DateTime? RemovedDate, string HolidaysAfterJson)>(new CommandDefinition(
            "SELECT CAST(AddedDate AS DATETIME2), CAST(RemovedDate AS DATETIME2), HolidaysAfterJson FROM core.HolidayChanges WHERE Id=@changeId",
            new { changeId }, cancellationToken: ct));
        var after = (JsonSerializer.Deserialize<string[]>(row.HolidaysAfterJson) ?? Array.Empty<string>()).Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd")).ToList();
        return new HolidayCalendarChange(changeId, row.AddedDate is null ? null : DateOnly.FromDateTime(row.AddedDate.Value),
            row.RemovedDate is null ? null : DateOnly.FromDateTime(row.RemovedDate.Value), after);
    }
}

/// <summary>sla.recalculation_requested → <see cref="SlaHolidayRecalculator.ProcessQueuedAsync"/>.</summary>
public sealed class SlaRecalculationHandler : IDomainEventHandler
{
    private readonly SlaHolidayRecalculator _recalc;
    public SlaRecalculationHandler(SlaHolidayRecalculator recalc) => _recalc = recalc;
    public string Name => "support.sla_holiday_recalculation";
    public bool CanHandle(string eventType) => eventType == SlaHolidayRecalculator.RecalculationRequested;
    public Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct) => _recalc.ProcessQueuedAsync(evt.EntityId, ct);
}
