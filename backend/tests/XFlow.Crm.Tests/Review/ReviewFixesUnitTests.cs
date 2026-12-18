using FluentAssertions;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Tests.Review;

/// <summary>Pure-logic tests for the review fixes (no database).</summary>
public class ReviewFixesUnitTests
{
    [Fact]
    public void Vietnam_calendar_day_starts_at_17_00_utc_of_the_previous_utc_day()
    {
        var utc = new DateTime(2026, 12, 17, 18, 30, 0, DateTimeKind.Utc);           // 18/12 01:30 ICT
        VietnamTime.Today(utc).Should().Be(new DateTime(2026, 12, 18));
        VietnamTime.Today(new DateTime(2026, 12, 17, 16, 59, 0, DateTimeKind.Utc)).Should().Be(new DateTime(2026, 12, 17));
        VietnamTime.StartOfTodayUtc(utc).Should().Be(new DateTime(2026, 12, 17, 17, 0, 0, DateTimeKind.Utc));
        VietnamTime.StartOfDayUtc(new DateTime(2027, 1, 1)).Should().Be(new DateTime(2026, 12, 31, 17, 0, 0, DateTimeKind.Utc));
        VietnamTime.ToLocal(utc).Should().Be(new DateTime(2026, 12, 18, 1, 30, 0));
    }
}
