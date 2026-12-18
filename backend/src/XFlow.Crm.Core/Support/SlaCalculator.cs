namespace XFlow.Crm.Core.Support;

/// <summary>
/// Computes SLA deadlines. With business hours, time only counts Mon–Fri 08:00–17:30 local time (Asia/Ho_Chi_Minh by default),
/// skipping public holidays.
/// All inputs/outputs are UTC.
/// </summary>
public sealed class SlaCalculator
{
    private readonly TimeZoneInfo _tz;
    private readonly TimeSpan _open, _close;
    private readonly Common.IHolidayCalendar _holidays;

    public SlaCalculator(TimeZoneInfo? tz = null, TimeSpan? open = null, TimeSpan? close = null, IEnumerable<DateOnly>? holidays = null)
        : this(new Common.FixedHolidayCalendar(holidays), tz, open, close) { }

    /// <summary>Business-hours clock that skips the administrator-maintained public holidays (looked up on every use).</summary>
    public SlaCalculator(Common.IHolidayCalendar holidays, TimeZoneInfo? tz = null, TimeSpan? open = null, TimeSpan? close = null)
    {
        _tz = tz ?? FindVietnam();
        _open = open ?? new TimeSpan(8, 0, 0);
        _close = close ?? new TimeSpan(17, 30, 0);
        _holidays = holidays;
    }

    public static TimeZoneInfo FindVietnam() => Common.VietnamTime.Zone;

    private bool IsBusinessDay(DateTime local) =>
        local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !_holidays.IsHoliday(DateOnly.FromDateTime(local));

    public DateTime AddMinutes(DateTime startUtc, int minutes, bool businessHoursOnly) => AddMinutesExact(startUtc, minutes, businessHoursOnly);

    /// <summary>Like <see cref="AddMinutes"/> with fractional minutes (used to move a deadline without losing seconds).</summary>
    public DateTime AddMinutesExact(DateTime startUtc, double minutes, bool businessHoursOnly)
    {
        if (minutes < 0) throw new ArgumentOutOfRangeException(nameof(minutes));
        if (!businessHoursOnly) return startUtc.AddMinutes(minutes);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), _tz);
        var remaining = minutes;
        while (true)
        {
            if (!IsBusinessDay(local) || local.TimeOfDay >= _close) { local = local.Date.AddDays(1).Add(_open); continue; }
            if (local.TimeOfDay < _open) local = local.Date.Add(_open);
            var available = (local.Date.Add(_close) - local).TotalMinutes;
            if (remaining <= available)
            {
                local = local.AddMinutes(remaining);
                return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), _tz);
            }
            remaining -= available;
            local = local.Date.AddDays(1).Add(_open);
        }
    }

    /// <summary>Elapsed SLA minutes between two UTC instants (business minutes when requested).</summary>
    public int ElapsedMinutes(DateTime fromUtc, DateTime toUtc, bool businessHoursOnly)
    {
        if (toUtc <= fromUtc) return 0;
        if (!businessHoursOnly) return (int)(toUtc - fromUtc).TotalMinutes;
        return (int)Math.Floor(ElapsedMinutesExact(fromUtc, toUtc, true));
    }

    /// <summary>Elapsed SLA minutes with the fractional part.</summary>
    public double ElapsedMinutesExact(DateTime fromUtc, DateTime toUtc, bool businessHoursOnly)
    {
        if (toUtc <= fromUtc) return 0;
        if (!businessHoursOnly) return (toUtc - fromUtc).TotalMinutes;
        var a = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc), _tz);
        var b = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(toUtc, DateTimeKind.Utc), _tz);
        double total = 0;
        for (var day = a.Date; day <= b.Date; day = day.AddDays(1))
        {
            if (!IsBusinessDay(day)) continue;
            var s = day.Add(_open); var e = day.Add(_close);
            if (day == a.Date && a > s) s = a;
            if (day == b.Date && b < e) e = b;
            if (e > s) total += (e - s).TotalMinutes;
        }
        return total;
    }

    /// <summary>
    /// Moves a deadline that has not been reached yet from one holiday calendar to another, keeping the SLA time left at
    /// <paramref name="nowUtc"/>: remaining = business time between now and the deadline counted with <paramref name="before"/>,
    /// new deadline = now + remaining counted with <paramref name="after"/>. Time already consumed (and pauses) is untouched.
    /// </summary>
    public static DateTime MoveDeadline(SlaCalculator before, SlaCalculator after, DateTime nowUtc, DateTime deadlineUtc)
    {
        if (deadlineUtc <= nowUtc) return deadlineUtc;
        var moved = after.AddMinutesExact(nowUtc, before.ElapsedMinutesExact(nowUtc, deadlineUtc, true), true);
        // DATETIME2(3) storage: keep millisecond precision
        return new DateTime((moved.Ticks + TimeSpan.TicksPerMillisecond / 2) / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }
}

public static class TicketStatuses
{
    public const string New = "NEW", Acknowledged = "ACKNOWLEDGED", Analyzing = "ANALYZING", WaitingCustomer = "WAITING_CUSTOMER",
        InProgress = "IN_PROGRESS", WaitingTest = "WAITING_TEST", Resolved = "RESOLVED", WaitingConfirmation = "WAITING_CONFIRMATION", Closed = "CLOSED";
    public static readonly string[] All = { New, Acknowledged, Analyzing, WaitingCustomer, InProgress, WaitingTest, Resolved, WaitingConfirmation, Closed };
    /// <summary>States in which the resolution SLA clock does not run.</summary>
    public static readonly string[] SlaStopped = { WaitingCustomer, Resolved, WaitingConfirmation, Closed };

    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [New] = new[] { Acknowledged, Analyzing, InProgress, WaitingCustomer, Closed },
        [Acknowledged] = new[] { Analyzing, InProgress, WaitingCustomer, Resolved, Closed },
        [Analyzing] = new[] { WaitingCustomer, InProgress, Resolved, Closed },
        [WaitingCustomer] = new[] { Analyzing, InProgress, Resolved, Closed },
        [InProgress] = new[] { WaitingCustomer, WaitingTest, Resolved },
        [WaitingTest] = new[] { InProgress, Resolved },
        [Resolved] = new[] { WaitingConfirmation, Closed, InProgress },
        [WaitingConfirmation] = new[] { Closed, InProgress },
        [Closed] = new[] { InProgress }, // reopen
    };

    public static bool CanTransition(string from, string to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);
}

public static class SupportPermissions
{
    public const string TicketsView = "tickets.view", TicketsManage = "tickets.manage", TicketsAssign = "tickets.assign", SlaManage = "sla.manage",
        ChangeRequestsManage = "change_requests.manage", KbManage = "kb.manage",
        /// <summary>Manager-level: approves change requests and is the only one who may turn billable work into free work.</summary>
        ChangeRequestsApprove = "change_requests.approve";
}

/// <summary>Change request statuses (CHECK constraint CK_ChangeRequests_Status of migration 0850).</summary>
public static class ChangeRequestStatuses
{
    public const string Draft = "DRAFT", Estimated = "ESTIMATED", Quoted = "QUOTED", Approved = "APPROVED", Rejected = "REJECTED",
        InProgress = "IN_PROGRESS", Done = "DONE", Cancelled = "CANCELLED";
    public static readonly string[] All = { Draft, Estimated, Quoted, Approved, Rejected, InProgress, Done, Cancelled };
}

/// <summary>
/// Change request state machine. DRAFT/ESTIMATED are the decision phase (estimate, scope); billable work is QUOTED with a
/// quotation; APPROVED needs a change_requests.approve holder (billable: an approved/sent/accepted quotation; free: the ticket
/// judged IN_SCOPE); work starts (IN_PROGRESS) only from APPROVED. REJECTED can be revised (→ DRAFT); DONE and CANCELLED are final.
/// </summary>
public static class ChangeRequestWorkflow
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [ChangeRequestStatuses.Draft] = new[] { ChangeRequestStatuses.Estimated, ChangeRequestStatuses.Quoted, ChangeRequestStatuses.Approved, ChangeRequestStatuses.Rejected, ChangeRequestStatuses.Cancelled },
        [ChangeRequestStatuses.Estimated] = new[] { ChangeRequestStatuses.Draft, ChangeRequestStatuses.Quoted, ChangeRequestStatuses.Approved, ChangeRequestStatuses.Rejected, ChangeRequestStatuses.Cancelled },
        [ChangeRequestStatuses.Quoted] = new[] { ChangeRequestStatuses.Estimated, ChangeRequestStatuses.Approved, ChangeRequestStatuses.Rejected, ChangeRequestStatuses.Cancelled },
        [ChangeRequestStatuses.Approved] = new[] { ChangeRequestStatuses.InProgress, ChangeRequestStatuses.Cancelled },
        [ChangeRequestStatuses.InProgress] = new[] { ChangeRequestStatuses.Done, ChangeRequestStatuses.Cancelled },
        [ChangeRequestStatuses.Rejected] = new[] { ChangeRequestStatuses.Draft, ChangeRequestStatuses.Cancelled },
        [ChangeRequestStatuses.Done] = Array.Empty<string>(),
        [ChangeRequestStatuses.Cancelled] = Array.Empty<string>(),
    };

    /// <summary>Quotation statuses that count as an approved price for billable work.</summary>
    public static readonly string[] ApprovedQuotationStatuses = { "APPROVED", "SENT", "ACCEPTED" };

    public static bool CanTransition(string from, string to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);
    public static IReadOnlyList<string> Next(string from) => Allowed.TryGetValue(from, out var next) ? next : Array.Empty<string>();

    /// <summary>Billability (and the free-work decision) can only change before the CR is quoted or approved.</summary>
    public static bool IsDecisionPhase(string status) => status is ChangeRequestStatuses.Draft or ChangeRequestStatuses.Estimated;

    public static bool IsClosed(string status) => status is ChangeRequestStatuses.Done or ChangeRequestStatuses.Cancelled;

    /// <summary>Once approved the commercial basis (billable flag, quotation) is frozen.</summary>
    public static bool IsCommitted(string status) => status is ChangeRequestStatuses.Approved or ChangeRequestStatuses.InProgress;

    public static bool RequiresReason(string to) => to is ChangeRequestStatuses.Rejected or ChangeRequestStatuses.Cancelled;
}

public static class SupportEvents
{
    public const string TicketCreated = "ticket.created", TicketStatusChanged = "ticket.status_changed", TicketAssigned = "ticket.assigned",
        TicketSlaWarning = "ticket.sla_warning", TicketSlaBreached = "ticket.sla_breached", TicketCustomerReplied = "ticket.customer_replied",
        TicketClosed = "ticket.closed", TicketSlaEscalated = "ticket.sla_escalated", TicketAgreedDueOverdue = "ticket.agreed_due_overdue",
        ChangeRequestCreated = "change_request.created",
        ChangeRequestStatusChanged = "change_request.status_changed", ChangeRequestBillingChanged = "change_request.billing_changed";
}

/// <summary>Maintenance / support package of a contract (CK_Contracts_SupportPackage, migration 0950), lowest to highest.</summary>
public static class SupportPackages
{
    public const string Basic = "BASIC", Standard = "STANDARD", Premium = "PREMIUM";
    public static readonly string[] All = { Basic, Standard, Premium };
    public static int Rank(string? package) => package is null ? -1 : Array.IndexOf(All, package);
}

/// <summary>Kinds of change request created from a ticket (CK_ChangeRequests_Kind, migration 0950).</summary>
public static class ChangeRequestKinds
{
    public const string Change = "CHANGE", UpgradeProject = "UPGRADE_PROJECT";
    public static readonly string[] All = { Change, UpgradeProject };
}

/// <summary>Agreed-deadline proposal statuses (CK_TicketDueDateProposals_Status, migration 0950).</summary>
public static class DueDateProposalStatuses
{
    public const string Pending = "PENDING", Accepted = "ACCEPTED", Declined = "DECLINED", Withdrawn = "WITHDRAWN", Superseded = "SUPERSEDED";
}

/// <summary>Role whose holders receive SLA breach escalations (migration 0950).</summary>
public static class SupportRoles
{
    public const string SupportManager = "SUPPORT_MANAGER";
}
