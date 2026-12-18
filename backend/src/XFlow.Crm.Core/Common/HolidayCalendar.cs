namespace XFlow.Crm.Core.Common;

/// <summary>
/// Public holidays (Vietnamese calendar dates) maintained by administrators in core.PublicHolidays. Consulted by the SLA
/// business-hours clock and the project working-day calendar; no holiday date is hard-coded.
/// </summary>
public interface IHolidayCalendar
{
    bool IsHoliday(DateOnly date);
}

/// <summary>Fixed holiday set (tests, or a calendar with no holidays).</summary>
public sealed class FixedHolidayCalendar : IHolidayCalendar
{
    private readonly HashSet<DateOnly> _dates;
    public FixedHolidayCalendar(IEnumerable<DateOnly>? dates = null) => _dates = new HashSet<DateOnly>(dates ?? Array.Empty<DateOnly>());
    public static readonly FixedHolidayCalendar None = new();
    public bool IsHoliday(DateOnly date) => _dates.Contains(date);
}
