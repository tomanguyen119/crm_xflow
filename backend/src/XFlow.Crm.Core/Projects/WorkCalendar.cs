namespace XFlow.Crm.Core.Projects;

/// <summary>Working-day calendar (Mon–Fri by default, optional holidays). Used for plan generation and the Gantt critical path.</summary>
public sealed class WorkCalendar
{
    private readonly Common.IHolidayCalendar _holidays;
    private readonly bool _saturdayWorking;
    public WorkCalendar(IEnumerable<DateOnly>? holidays = null, bool saturdayWorking = false)
        : this(new Common.FixedHolidayCalendar(holidays), saturdayWorking) { }

    /// <summary>Calendar backed by the administrator-maintained public holidays.</summary>
    public WorkCalendar(Common.IHolidayCalendar holidays, bool saturdayWorking = false)
    {
        _holidays = holidays;
        _saturdayWorking = saturdayWorking;
    }

    public static readonly WorkCalendar Default = new();

    public bool IsWorkingDay(DateOnly d) =>
        !_holidays.IsHoliday(d) && d.DayOfWeek != DayOfWeek.Sunday && (_saturdayWorking || d.DayOfWeek != DayOfWeek.Saturday);

    public DateOnly NextWorkingDay(DateOnly d) { while (!IsWorkingDay(d)) d = d.AddDays(1); return d; }

    /// <summary>End date of a task starting on <paramref name="start"/> lasting <paramref name="workingDays"/> (≥1) working days.</summary>
    public DateOnly AddWorkingDays(DateOnly start, int workingDays)
    {
        if (workingDays < 1) throw new ArgumentOutOfRangeException(nameof(workingDays));
        var d = NextWorkingDay(start);
        for (var i = 1; i < workingDays; i++) d = NextWorkingDay(d.AddDays(1));
        return d;
    }

    /// <summary>Number of working days in [start, end] inclusive (0 when end &lt; start).</summary>
    public int WorkingDaysBetween(DateOnly start, DateOnly end)
    {
        var n = 0;
        for (var d = start; d <= end; d = d.AddDays(1)) if (IsWorkingDay(d)) n++;
        return n;
    }
}
