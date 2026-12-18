using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Messaging;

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
}
