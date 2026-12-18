using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;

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

    [Theory]
    [InlineData("+84 0912 345 678")]
    [InlineData("+84 (0) 912 345 678")]
    [InlineData("0084 0912345678")]
    [InlineData("84 0912345678")]
    [InlineData("+84 912 345 678")]
    [InlineData("84912345678")]
    [InlineData("0912.345.678")]
    public void Phone_with_country_code_and_trunk_zero_is_one_number_for_crm_and_messaging(string input)
    {
        ContactNormalizer.NormalizePhone(input).Should().Be("0912345678");
        RecipientNormalizer.NormalizeVnPhone(input).Should().Be("84912345678");
    }

    [Fact]
    public void Landline_with_trunk_zero_after_the_country_code_normalises_and_foreign_numbers_stay_international()
    {
        ContactNormalizer.NormalizePhone("+84 (0)24 3826 1234").Should().Be("02438261234");
        ContactNormalizer.NormalizePhone("+65 6123 4567").Should().Be("+6561234567");
        RecipientNormalizer.NormalizeVnPhone("+65 6123 4567").Should().BeNull();
    }

    [Theory]
    [InlineData("Gọi lại cho tôi vào thứ hai", 0)]                       // 'ai' inside lai/hai
    [InlineData("Không có thời gian, khoảng tuần sau", 0)]              // 'kho' inside khong/khoang
    [InlineData("Cần giải pháp AI cho phòng kế toán", 1)]               // the word AI
    [InlineData("Cần phần mềm chấm công và tính lương", 3)]             // phan mem, cham cong, tinh luong (+ luong)
    public void Need_keywords_count_whole_words_only(string message, int minHits)
    {
        var points = LeadScorer.Score(new LeadScoringInput { Message = message }).Reasons.Single(r => r.Criterion == "software_need").Points;
        var lengthBonus = message.Length > 30 ? 3 : 0;
        if (minHits == 0) points.Should().Be(lengthBonus);
        else points.Should().BeGreaterThanOrEqualTo(Math.Min(15, minHits * 4 + lengthBonus));
    }

    [Fact]
    public void Decision_titles_and_budget_match_whole_words_only()
    {
        Reason(new LeadScoringInput { JobTitle = "Headquarter assistant" }, "decision_maker").Should().Be(3);
        Reason(new LeadScoringInput { JobTitle = "Phó Giám đốc" }, "decision_maker").Should().Be(8);
        Reason(new LeadScoringInput { Message = "Chi phí triển khai bao nhiêu?" }, "budget").Should().Be(5);
        Reason(new LeadScoringInput { Message = "Hỏi về chi phiếu" }, "budget").Should().Be(0);
        Reason(new LeadScoringInput { ProductLine = "CONBASE", Industry = "Xây dựng dân dụng" }, "industry_fit").Should().Be(15);
    }

    private static int Reason(LeadScoringInput i, string criterion) => LeadScorer.Score(i).Reasons.Single(r => r.Criterion == criterion).Points;

    private static DateOnly D(int month, int day) => new(2030, month, day);

    [Fact]
    public void Milestone_takes_no_working_day_and_its_successor_starts_the_same_day()
    {
        // Mon 07/01 - Wed 09/01 build (3 days) -> milestone "UAT sign-off" Thu 10/01 -> go-live Thu 10/01 - Fri 11/01
        var tasks = new[]
        {
            new ScheduleTask(1, D(1, 7), D(1, 9)),
            new ScheduleTask(2, D(1, 10), D(1, 10), IsMilestone: true),
            new ScheduleTask(3, D(1, 10), D(1, 11)),
        };
        var links = new[] { new ScheduleLink(1, 2), new ScheduleLink(2, 3) };
        var r = CriticalPath.Compute(tasks, links);
        r.ProjectEnd.Should().Be(D(1, 11), "a one-day milestone would push go-live to Fri-Mon");
        r.CriticalTaskIds.Should().BeEquivalentTo(new long[] { 1, 2, 3 });
        r.TotalFloatDays.Values.Should().OnlyContain(f => f == 0);
    }

    [Fact]
    public void Milestone_at_the_end_is_the_project_end_and_does_not_eat_float()
    {
        var tasks = new[] { new ScheduleTask(1, D(1, 7), D(1, 9)), new ScheduleTask(2, D(1, 11), D(1, 11), IsMilestone: true) };
        var r = CriticalPath.Compute(tasks, Array.Empty<ScheduleLink>());
        r.ProjectEnd.Should().Be(D(1, 11));
        r.TotalFloatDays[1].Should().Be(1, "Thursday is free between the end of the work and the Friday milestone");
        r.TotalFloatDays[2].Should().Be(0);
        // only milestones (e.g. a kick-off) - the project end is the milestone date, not the day before
        CriticalPath.Compute(new[] { new ScheduleTask(9, D(1, 8), D(1, 8), true) }, Array.Empty<ScheduleLink>()).ProjectEnd.Should().Be(D(1, 8));
    }

    [Fact]
    public void Holiday_calendar_is_used_by_sla_clock_and_work_calendar()
    {
        var holidays = new FixedHolidayCalendar(new[] { D(1, 2), D(1, 3) });
        var sla = new SlaCalculator(holidays);
        sla.AddMinutes(new DateTime(2030, 1, 1, 9, 30, 0, DateTimeKind.Utc), 120, true).Should().Be(new DateTime(2030, 1, 4, 2, 0, 0, DateTimeKind.Utc));
        var cal = new WorkCalendar(holidays);
        cal.NextWorkingDay(D(1, 2)).Should().Be(D(1, 4));
        cal.AddWorkingDays(D(1, 1), 2).Should().Be(D(1, 4));
    }
}
