namespace XFlow.Crm.Core.Common;

/// <summary>
/// Business calendar of the company: every "today", due date, expiry date and daily limit is a calendar day in Vietnam
/// (Asia/Ho_Chi_Minh, UTC+7, no daylight saving). Instants are stored in UTC; use these helpers whenever an instant has to
/// be turned into a business day, never <c>UtcNow.Date</c> (between 00:00 and 07:00 ICT that is still yesterday).
/// </summary>
public static class VietnamTime
{
    /// <summary>Asia/Ho_Chi_Minh (IANA) or SE Asia Standard Time (Windows); a fixed UTC+7 zone when neither is installed.</summary>
    public static TimeZoneInfo Zone { get; } = FindZone();

    /// <summary>T-SQL expression for the current Vietnamese calendar date (use instead of <c>CAST(SYSUTCDATETIME() AS DATE)</c>).</summary>
    public const string SqlToday = "CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE)";

    public static TimeZoneInfo FindZone()
    {
        foreach (var id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        return TimeZoneInfo.CreateCustomTimeZone("ICT", TimeSpan.FromHours(7), "ICT", "ICT");
    }

    /// <summary>Local Vietnamese wall-clock time of a UTC instant.</summary>
    public static DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    /// <summary>The Vietnamese calendar day (time 00:00, Kind Unspecified) containing the UTC instant.</summary>
    public static DateTime Today(DateTime utcNow) => DateTime.SpecifyKind(ToLocal(utcNow).Date, DateTimeKind.Unspecified);

    public static DateTime Today(IClock clock) => Today(clock.UtcNow);

    public static DateOnly TodayDate(IClock clock) => DateOnly.FromDateTime(Today(clock.UtcNow));

    /// <summary>UTC instant at which the given Vietnamese calendar day starts (00:00 ICT).</summary>
    public static DateTime StartOfDayUtc(DateTime localDate) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDate.Date, DateTimeKind.Unspecified), Zone), DateTimeKind.Utc);

    /// <summary>UTC instant at which the Vietnamese calendar day containing <paramref name="utcNow"/> started.</summary>
    public static DateTime StartOfTodayUtc(DateTime utcNow) => StartOfDayUtc(Today(utcNow));
}
