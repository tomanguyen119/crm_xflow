using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Tests.LeadNurture;

public class LeadNurtureUnitTests
{
    private static DateTime Vn(int y, int m, int d, int h, int min = 0) =>
        DateTime.SpecifyKind(new DateTime(y, m, d, h, min, 0).AddHours(-7), DateTimeKind.Utc);

    [Fact]
    public void Company_domain_prefers_website_and_ignores_free_mail_and_shared_hosts()
    {
        LeadEnrichment.CompanyDomain("gmail.com", "thepviet.vn").Should().Be("thepviet.vn");
        LeadEnrichment.CompanyDomain("thepviet.vn", null).Should().Be("thepviet.vn");
        LeadEnrichment.CompanyDomain("gmail.com", null).Should().BeNull();
        LeadEnrichment.CompanyDomain("yahoo.com.vn", "facebook.com").Should().BeNull();
        LeadEnrichment.CompanyDomain("cty.vn", "facebook.com").Should().Be("cty.vn");
    }

    [Fact]
    public void Enrichment_log_describes_normalisation_free_mail_and_derived_domain()
    {
        var entries = LeadEnrichment.Describe("+84 912 345 678", "0912345678", "An@Gmail.com", "an@gmail.com", "Công ty TNHH Thép Việt", "thep viet",
            "gmail.com", "thepviet.vn");
        entries.Select(e => e.Step).Should().Equal(EnrichmentSteps.NormalizePhone, EnrichmentSteps.NormalizeEmail, EnrichmentSteps.NormalizeCompany,
            EnrichmentSteps.FreeMailIgnored, EnrichmentSteps.DeriveDomain);
        entries.Last().NewValue.Should().Be("thepviet.vn");

        LeadEnrichment.Describe("12", null, null, null, null, null, null, null).Single().Step.Should().Be(EnrichmentSteps.InvalidPhone);
        LeadEnrichment.Describe("0912345678", "0912345678", "a@b.vn", "a@b.vn", null, null, "b.vn", null).Select(e => e.Step)
            .Should().Equal(EnrichmentSteps.DeriveDomain);
    }

    [Fact]
    public void Duplicate_matcher_lists_reasons_and_caps_confidence()
    {
        var a = new DuplicateFacts("0912345678", "an@cty.vn", "0101234567", "cty.vn", "thep viet");
        var (reasons, confidence) = DuplicateMatcher.Compare(a, a);
        reasons.Should().Equal(DuplicateMatcher.TaxCode, DuplicateMatcher.Phone, DuplicateMatcher.Email, DuplicateMatcher.Domain, DuplicateMatcher.CompanyName);
        confidence.Should().Be(100);
        var (r2, c2) = DuplicateMatcher.Compare(a, new DuplicateFacts(null, "x@cty.vn", null, "CTY.VN", null));
        r2.Should().Equal(DuplicateMatcher.Domain);
        c2.Should().Be(20);
    }

    [Fact]
    public void Assignment_rules_match_by_product_province_and_source()
    {
        var rule = new AssignmentRuleSpec(1, "Miền Trung", 10, new[] { "HRONLINE" }, new[] { "Đà Nẵng", "Thừa Thiên Huế" }, new[] { "WEBSITE" },
            Array.Empty<string>(), AssignmentMethods.RoundRobin, null);
        AssignmentRuleMatcher.Matches(rule, new AssignmentFacts("HRONLINE", "TP. Đà Nẵng", "WEBSITE", "hronline.vn")).Should().BeTrue();
        AssignmentRuleMatcher.Matches(rule, new AssignmentFacts("HRONLINE", "Thành phố Da Nang", "WEBSITE", null)).Should().BeTrue();
        AssignmentRuleMatcher.Matches(rule, new AssignmentFacts("HRONLINE", "Tỉnh Thừa Thiên Huế", "WEBSITE", null)).Should().BeTrue();
        AssignmentRuleMatcher.Matches(rule, new AssignmentFacts("XFLOW", "Đà Nẵng", "WEBSITE", null)).Should().BeFalse();
        AssignmentRuleMatcher.Matches(rule, new AssignmentFacts("HRONLINE", "Hà Nội", "WEBSITE", null)).Should().BeFalse();
        AssignmentRuleMatcher.Matches(rule, new AssignmentFacts("HRONLINE", null, "WEBSITE", null)).Should().BeFalse();
        AssignmentRuleMatcher.Matches(rule, new AssignmentFacts("HRONLINE", "Đà Nẵng", "IMPORT", null)).Should().BeFalse();

        var any = rule with { Id = 2, Priority = 5, ProductLines = Array.Empty<string>(), Provinces = Array.Empty<string>(), SourceChannels = Array.Empty<string>(),
            SourceWebsites = new[] { "conbase.vn" } };
        AssignmentRuleMatcher.Matching(new[] { rule, any }, new AssignmentFacts("HRONLINE", "Đà Nẵng", "WEBSITE", "conbase.vn")).Select(r => r.Id).Should().Equal(2, 1);
    }

    [Fact]
    public void Round_robin_wraps_and_least_loaded_breaks_ties()
    {
        AssignmentRuleMatcher.PickRoundRobin(new long[] { 7, 3, 5 }, null).Should().Be(3);
        AssignmentRuleMatcher.PickRoundRobin(new long[] { 7, 3, 5 }, 3).Should().Be(5);
        AssignmentRuleMatcher.PickRoundRobin(new long[] { 7, 3, 5 }, 7).Should().Be(3);
        AssignmentRuleMatcher.PickRoundRobin(new long[] { 7, 3, 5 }, 4).Should().Be(5);   // previous member left the rule
        AssignmentRuleMatcher.PickRoundRobin(Array.Empty<long>(), 4).Should().BeNull();
        AssignmentRuleMatcher.PickLeastLoaded(new[]
        {
            new MemberLoad(1, 3, null), new MemberLoad(2, 1, DateTime.UtcNow), new MemberLoad(3, 1, DateTime.UtcNow.AddDays(-1))
        }).Should().Be(3);
        AssignmentRuleMatcher.SplitList(" a, b;;A\nc ").Should().Equal("a", "b", "c");
    }

    [Fact]
    public void Schedule_moves_steps_into_the_vietnam_business_window()
    {
        var w = new NurtureWindow(8, 17, "1111100", true);
        var none = FixedHolidayCalendar.None;
        // Friday 2026-12-18 10:00 VN + 0 → unchanged
        NurtureSchedule.Due(Vn(2026, 12, 18, 10), 0, 0, w, none).Should().Be(Vn(2026, 12, 18, 10));
        // Friday 16:30 + 1h = 17:30 → Monday 08:00
        NurtureSchedule.Due(Vn(2026, 12, 18, 16, 30), 0, 1, w, none).Should().Be(Vn(2026, 12, 21, 8));
        // Thursday 06:00 VN (still Wednesday in UTC) → same Thursday 08:00
        NurtureSchedule.Align(Vn(2026, 12, 17, 6), w, none).Should().Be(Vn(2026, 12, 17, 8));
        // + 2 days from Thursday 09:00 → Saturday → Monday 08:00
        NurtureSchedule.Due(Vn(2026, 12, 17, 9), 2, 0, w, none).Should().Be(Vn(2026, 12, 21, 8));
        // a holiday on Monday is skipped when SkipHolidays
        var holidays = new FixedHolidayCalendar(new[] { new DateOnly(2026, 12, 21) });
        NurtureSchedule.Due(Vn(2026, 12, 18, 16, 30), 0, 1, w, holidays).Should().Be(Vn(2026, 12, 22, 8));
        NurtureSchedule.Due(Vn(2026, 12, 18, 16, 30), 0, 1, w with { SkipHolidays = false }, holidays).Should().Be(Vn(2026, 12, 21, 8));
        NurtureSchedule.IsInWindow(Vn(2026, 12, 19, 10), w, none).Should().BeFalse();
        NurtureSchedule.IsInWindow(Vn(2026, 12, 18, 16, 59), w, none).Should().BeTrue();
        NurtureSchedule.IsInWindow(Vn(2026, 12, 19, 10), new NurtureWindow(0, 24, "1111111", false), none).Should().BeTrue();
    }

    [Fact]
    public void Window_validation_rejects_bad_hours_and_days()
    {
        NurtureWindow.Validate(8, 17, "1111100").Should().BeEmpty();
        NurtureWindow.Validate(17, 8, "1111100").Should().ContainKey("sendWindowEndHour");
        NurtureWindow.Validate(8, 17, "0000000").Should().ContainKey("sendDays");
        NurtureWindow.Validate(8, 17, "11111").Should().ContainKey("sendDays");
        NurtureWindow.Validate(-1, 25, "1111111").Should().ContainKeys("sendWindowStartHour", "sendWindowEndHour");
    }

    [Fact]
    public void Exit_evaluator_respects_flags_and_priorities()
    {
        var all = new NurtureExitFlags(true, true, true, true, true);
        var none = new NurtureExitFlags(false, false, false, false, false);
        NurtureExitEvaluator.Evaluate(all, new NurtureExitFacts(false, false, "NURTURING", false, false, false)).Should().BeNull();
        NurtureExitEvaluator.Evaluate(all, new NurtureExitFacts(false, false, "CONVERTED", true, true, true)).Should().Be(NurtureCodes.ExitConverted);
        NurtureExitEvaluator.Evaluate(all, new NurtureExitFacts(false, false, "QUALIFIED", true, false, false)).Should().Be(NurtureCodes.ExitOpportunity);
        NurtureExitEvaluator.Evaluate(all, new NurtureExitFacts(false, false, "UNQUALIFIED", false, false, false)).Should().Be(NurtureCodes.ExitDisqualified);
        NurtureExitEvaluator.Evaluate(all, new NurtureExitFacts(false, false, "NEW", false, true, false)).Should().Be(NurtureCodes.ExitReplied);
        NurtureExitEvaluator.Evaluate(all, new NurtureExitFacts(false, false, "NEW", false, false, true)).Should().Be(NurtureCodes.ExitUnsubscribed);
        NurtureExitEvaluator.Evaluate(none, new NurtureExitFacts(false, false, "CONVERTED", true, true, true)).Should().BeNull();
        NurtureExitEvaluator.Evaluate(none, new NurtureExitFacts(true, false, "NEW", false, false, false)).Should().Be(NurtureCodes.ExitLeadDeleted);
        NurtureExitEvaluator.Evaluate(none, new NurtureExitFacts(false, true, "DUPLICATE", false, false, false)).Should().Be(NurtureCodes.ExitMerged);
    }
}
