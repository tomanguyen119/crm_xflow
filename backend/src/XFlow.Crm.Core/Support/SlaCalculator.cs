namespace XFlow.Crm.Core.Support;

/// <summary>
/// Computes SLA deadlines. With business hours, time only counts Mon–Fri 08:00–17:30 local time (Asia/Ho_Chi_Minh by default).
/// All inputs/outputs are UTC.
/// </summary>
public sealed class SlaCalculator
{
    private readonly TimeZoneInfo _tz;
    private readonly TimeSpan _open, _close;
    private readonly HashSet<DateOnly> _holidays;

    public SlaCalculator(TimeZoneInfo? tz = null, TimeSpan? open = null, TimeSpan? close = null, IEnumerable<DateOnly>? holidays = null)
    {
        _tz = tz ?? FindVietnam();
        _open = open ?? new TimeSpan(8, 0, 0);
        _close = close ?? new TimeSpan(17, 30, 0);
        _holidays = new HashSet<DateOnly>(holidays ?? Array.Empty<DateOnly>());
    }

    public static TimeZoneInfo FindVietnam()
    {
        foreach (var id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { }
        return TimeZoneInfo.CreateCustomTimeZone("ICT", TimeSpan.FromHours(7), "ICT", "ICT");
    }

    private bool IsBusinessDay(DateTime local) =>
        local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !_holidays.Contains(DateOnly.FromDateTime(local));

    public DateTime AddMinutes(DateTime startUtc, int minutes, bool businessHoursOnly)
    {
        if (minutes < 0) throw new ArgumentOutOfRangeException(nameof(minutes));
        if (!businessHoursOnly) return startUtc.AddMinutes(minutes);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), _tz);
        var remaining = (double)minutes;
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
        return (int)Math.Floor(total);
    }
}

public static class TicketStatuses
{
    public const string New = "NEW", Acknowledged = "ACKNOWLEDGED", Analyzing = "ANALYZING", WaitingCustomer = "WAITING_CUSTOMER",
        InProgress = "IN_PROGRESS", WaitingTest = "WAITING_TEST", Resolved = "RESOLVED", WaitingConfirmation = "WAITING_CONFIRMATION", Closed = "CLOSED";
    public static readonly string[] All = { New, Acknowledged, Analyzing, WaitingCustomer, InProgress, WaitingTest, Resolved, WaitingConfirmation, Closed };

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
        ChangeRequestsManage = "change_requests.manage", KbManage = "kb.manage";
}

public static class SupportEvents
{
    public const string TicketCreated = "ticket.created", TicketStatusChanged = "ticket.status_changed", TicketAssigned = "ticket.assigned",
        TicketSlaWarning = "ticket.sla_warning", TicketSlaBreached = "ticket.sla_breached", TicketCustomerReplied = "ticket.customer_replied",
        TicketClosed = "ticket.closed", ChangeRequestCreated = "change_request.created";
}
