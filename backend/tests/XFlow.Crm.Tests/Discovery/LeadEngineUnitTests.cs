using System.Text.Json;
using FluentAssertions;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Discovery;
using XFlow.Crm.Infrastructure.Discovery.Connectors;

namespace XFlow.Crm.Tests.Discovery;

public class LeadEngineUnitTests
{
    [Theory]
    [InlineData("Hà Nội", "NORTH")]
    [InlineData("Tỉnh Bắc Giang", "NORTH")]          // former province name
    [InlineData("TP Hồ Chí Minh", "SOUTH")]
    [InlineData("tphcm", "SOUTH")]
    [InlineData("Thành phố Đà Nẵng", "CENTRAL")]
    [InlineData("Quảng Nam", "CENTRAL")]
    [InlineData("Atlantis", null)]
    public void Region_of_a_province_accepts_current_and_former_names(string province, string? region) =>
        DiscoveryRegions.RegionOf(province).Should().Be(region);

    [Fact]
    public void Region_of_an_address_uses_the_last_province_part_and_names_cover_all_units()
    {
        DiscoveryRegions.RegionOfAddress("12 Nguyễn Huệ, Quận 1, TP Hồ Chí Minh").Should().Be("SOUTH");
        DiscoveryRegions.RegionOfAddress("5 Trần Phú, Ba Đình, Hà Nội").Should().Be("NORTH");
        DiscoveryRegions.Provinces.Values.Sum(v => v.Length).Should().Be(34);
        DiscoveryRegions.ProvinceNames("SOUTH").Should().Contain(new[] { "TP. Hồ Chí Minh", "Bình Dương", "Tỉnh Đồng Nai" });
        DiscoveryRegions.ProvinceNames("WEST").Should().BeEmpty();
    }

    [Theory]
    [InlineData("Công ty TNHH Kim Thành", "TNHH")]
    [InlineData("CÔNG TY CỔ PHẦN XÂY LẮP", "CO_PHAN")]
    [InlineData("CTCP Đầu tư ABC", "CO_PHAN")]
    [InlineData("Doanh nghiệp tư nhân Minh Long", "TU_NHAN")]
    [InlineData("Hợp tác xã Nông nghiệp Phú Lộc", "HTX")]
    [InlineData("ABC Co., Ltd", "TNHH")]
    [InlineData("Kim Thành - Nhà thầu xây dựng", null)]
    public void Business_type_is_detected_only_when_the_name_states_it(string name, string? type) =>
        BusinessTypes.Detect(name).Should().Be(type);

    [Fact]
    public void Software_needs_match_whole_words_without_diacritics()
    {
        SoftwareNeedMatcher.Match(new[] { "nhà xưởng", "kế toán", "CRM" }, "Thi công NHA XUONG công nghiệp", null, "Hệ thống crm bán hàng")
            .Should().Equal("nhà xưởng", "CRM");
        SoftwareNeedMatcher.Match(new[] { "kho" }, "Chúng tôi là khoa học dữ liệu").Should().BeEmpty("a need matches whole words only");
        SoftwareNeedMatcher.Match(Array.Empty<string>(), "x").Should().BeEmpty();
    }

    [Fact]
    public void Engagement_facts_add_capped_points_with_an_explanation()
    {
        var baseInput = new LeadScoringInput { ProductLine = "HRONLINE", CompanyName = "Cty A", Phone = "0901234567" };
        var none = LeadScorer.Score(baseInput);
        var engaged = LeadScorer.Score(baseInput with { Engagement = new LeadEngagementFacts(EmailOpens: 3, LinkClicks: 1, Replies: 1, Activities: 0) });
        var capped = LeadScorer.Score(baseInput with { Engagement = new LeadEngagementFacts(10, 10, 10, 10) });

        Reason(none).Points.Should().Be(0);
        Reason(none).Explanation.Should().Be("Chưa có tương tác trước đó");
        Reason(engaged).Points.Should().Be(2 + 2 + 3);
        Reason(engaged).Explanation.Should().Contain("mở 3 email").And.Contain("nhấp 1 liên kết").And.Contain("1 lần phản hồi");
        Reason(capped).Points.Should().Be(10);
        engaged.Score.Should().BeGreaterThan(none.Score);
    }

    private static ScoreReason Reason(LeadScoreResult r) => r.Reasons.Single(x => x.Criterion == "engagement");

    [Fact]
    public void Feed_body_template_escapes_values_as_json_strings()
    {
        var body = JsonFeedConnector.FillJson("{\"q\":\"{query}\",\"page\":{page}}", new Dictionary<string, string?> { ["query"] = "a\"b\\c", ["page"] = "2" });
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("q").GetString().Should().Be("a\"b\\c");
        doc.RootElement.GetProperty("page").GetInt32().Should().Be(2);
    }

    [Fact]
    public void Ai_research_answer_must_cite_the_analysed_site_and_never_keeps_contact_data()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        const string page = "https://acme.vn/";
        var ok = DiscoveryAiResearcher.Parse("""
            Kết quả: {"products":[{"value":"Phần mềm kho","sourceUrl":"https://www.acme.vn/san-pham"},{"value":"X","sourceUrl":"https://evil.vn/"}],
             "industry":{"value":"Logistics","sourceUrl":"https://acme.vn/"},"companySize":null,"needs":[],
             "fit":{"level":"medium","explanation":"Gọi 0912 345 678 hoặc sales@acme.vn","sourceUrl":"https://acme.vn/"},"pitch":"Chào anh"}
            """, page, now);
        ok.Should().NotBeNull();
        ok!.FitLevel.Should().Be("MEDIUM");
        ok.Products.Should().ContainSingle().Which.Value.Should().Be("Phần mềm kho");
        ok.FitExplanation.Should().NotContain("0912").And.NotContain("sales@acme.vn");
        ok.SourceUrls.Should().Equal(page);

        DiscoveryAiResearcher.Parse("{\"fit\":{\"level\":\"HIGH\",\"explanation\":\"x\",\"sourceUrl\":\"https://other.vn/\"}}", page, now).Should().BeNull();
        DiscoveryAiResearcher.Parse("{\"fit\":{\"level\":\"GREAT\",\"explanation\":\"x\",\"sourceUrl\":\"https://acme.vn/\"}}", page, now).Should().BeNull();
        DiscoveryAiResearcher.Parse("no json", page, now).Should().BeNull();
        DiscoveryAiResearcher.Summary(JsonSerializer.Serialize(ok, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            .Should().Contain("Phần mềm kho").And.Contain("MEDIUM");
    }
}
