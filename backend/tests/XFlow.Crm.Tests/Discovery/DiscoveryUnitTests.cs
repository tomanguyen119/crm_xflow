using System.Net;
using FluentAssertions;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Discovery;
using XFlow.Crm.Infrastructure.Discovery.Connectors;

namespace XFlow.Crm.Tests.Discovery;

public class DiscoveryUnitTests
{
    private const string Html = @"<html><head><title> Công ty  CP &amp; Đầu tư ABC </title>
<meta property=""og:description"" content=""OG text"">
<meta name='description' content='Chủ đầu tư dự án căn hộ, khu đô thị tại Đà Nẵng'>
<style>.x{background:url(a@b.css)}</style><script>var mail='hidden@script.vn'; var tel='0900000000';</script></head>
<body><!-- old: cu@comment.vn -->
<p>Liên hệ: Điện thoại: (0236) 3888 999 – Hotline 0905.123.456</p>
<p>Email: <b>KinhDoanh@ABC.com.vn</b>, logo icon@2x.png</p>
<p>Mã số thuế: 0401234567-001</p>
<p>Đơn hàng số 0123456789 ngày 01/02</p>
<a href=""tel:+84 905 123 456"">Gọi</a> <a href=""mailto:sales@abc.com.vn?subject=hi"">Mail</a>
<p>Chúng tôi đang tuyển dụng nhân sự cho 5 chi nhánh.</p></body></html>";

    [Fact]
    public void Website_analyzer_extracts_only_visibly_published_facts()
    {
        var e = WebsiteContentAnalyzer.Analyze(Html, "https://abc.com.vn/");
        e.Verified.Should().BeTrue();
        e.Title.Should().Be("Công ty CP & Đầu tư ABC");
        e.Description.Should().Be("Chủ đầu tư dự án căn hộ, khu đô thị tại Đà Nẵng");
        e.Emails.Select(x => x.Value).Should().BeEquivalentTo(new[] { "sales@abc.com.vn", "kinhdoanh@abc.com.vn" });
        e.Emails.Should().OnlyContain(x => x.SourceUrl == "https://abc.com.vn/");
        e.Phones.Select(x => x.Value).Should().BeEquivalentTo(new[] { "0905123456", "02363888999" });
        e.TaxCode!.Value.Should().Be("0401234567-001");
        e.IndustrySignals.Should().Contain("Bất động sản");
        e.NeedSignals.Should().Contain(new[] { "tuyển dụng / mở rộng nhân sự", "nhiều chi nhánh / văn phòng", "quản lý dự án" });
        // order numbers, script content and comments are never treated as contacts
        e.Phones.Select(x => x.Value).Should().NotContain(new[] { "0123456789", "0900000000" });
        e.Emails.Select(x => x.Value).Should().NotContain(new[] { "hidden@script.vn", "cu@comment.vn" });
    }

    [Theory]
    [InlineData("User-agent: *\nDisallow: /", "/", false)]
    [InlineData("User-agent: *\nDisallow: /admin", "/", true)]
    [InlineData("User-agent: *\nDisallow:", "/", true)]
    [InlineData("User-agent: xFlowCRM-Discovery\nDisallow: /\n\nUser-agent: *\nAllow: /", "/", false)]
    [InlineData("User-agent: Googlebot\nDisallow: /\n\nUser-agent: *\nAllow: /", "/", true)]
    [InlineData("User-agent: *\nDisallow: /\nAllow: /$", "/", true)]
    [InlineData("User-agent: *\nDisallow: /*.php", "/index.php", false)]
    [InlineData("", "/", true)]
    public void Robots_txt_is_honoured(string robots, string path, bool allowed) =>
        RobotsTxtPolicy.IsAllowed(robots, "xFlowCRM-Discovery", path).Should().Be(allowed);

    [Fact]
    public void Places_response_is_parsed()
    {
        const string json = @"{""places"":[{""id"":""ChIJ1"",""displayName"":{""text"":""Công ty TNHH Delta"",""languageCode"":""vi""},
""formattedAddress"":""1 Lê Lợi, Quận 1, Hồ Chí Minh"",""addressComponents"":[{""longText"":""Hồ Chí Minh"",""shortText"":""HCM"",""types"":[""administrative_area_level_1"",""political""]}],
""internationalPhoneNumber"":""+84 28 3822 1111"",""types"":[""point_of_interest"",""real_estate_agency""],""primaryType"":""real_estate_agency"",
""businessStatus"":""OPERATIONAL"",""googleMapsUri"":""https://maps.google.com/?cid=9""},{""id"":""noName""}],""nextPageToken"":""abc""}";
        var page = GooglePlacesConnector.Parse(json);
        page.NextPageToken.Should().Be("abc");
        page.BillableRequests.Should().Be(1);
        var p = page.Companies.Single();
        p.Name.Should().Be("Công ty TNHH Delta");
        p.Province.Should().Be("Hồ Chí Minh");
        p.Phone.Should().Be("+84 28 3822 1111");
        p.Website.Should().BeNull();
        p.Types[0].Should().Be("real_estate_agency");
        p.SourceUrl.Should().Be("https://maps.google.com/?cid=9");
        GooglePlacesConnector.Parse("{}").Companies.Should().BeEmpty();
    }

    [Fact]
    public void Fit_evaluation_explains_score_and_never_invents_contacts()
    {
        var company = new DiscoveredCompany { ExternalId = "1", Name = "Công ty Delta", Types = new[] { "real_estate_agency" }, BusinessStatus = "OPERATIONAL", Address = "x" };
        var eval = DiscoveryFit.Evaluate(new CampaignFitContext("LANDCORE", new[] { "Bất động sản" }, new[] { "TP. Hồ Chí Minh" }),
            company, null, phone: "0283822111", email: null, website: null, taxCode: null, province: "Hồ Chí Minh");
        eval.IndustryGuess.Should().Be("Bất động sản");
        eval.Reasons.Single(r => r.Criterion == "industry_fit").Points.Should().Be(15);
        eval.Reasons.Single(r => r.Criterion == "request_intent").Explanation.Should().Contain("chủ động");
        eval.Reasons.Single(r => r.Criterion == "campaign_province").Explanation.Should().Contain("thuộc khu vực mục tiêu");
        eval.SuggestedPitch.Should().Contain("LandCore").And.Contain("Công ty Delta").And.NotContain("@");
        eval.Confidence.Should().Be(0.7m);
        DiscoveryFit.NormalizeProvince("Thành phố Hồ Chí Minh").Should().Be("ho chi minh");
        DiscoveryFit.NormalizeProvince("Tỉnh Bắc Ninh").Should().Be("bac ninh");
    }

    [Fact]
    public void Network_guard_blocks_private_addresses()
    {
        foreach (var ip in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.1.1", "169.254.169.254", "100.64.0.1", "::1", "fd00::1", "fe80::1", "0.0.0.0" })
            DnsNetworkGuard.IsPublic(IPAddress.Parse(ip)).Should().BeFalse(ip);
        DnsNetworkGuard.IsPublic(IPAddress.Parse("8.8.8.8")).Should().BeTrue();
        WebsiteAnalyzerConnector.IsCompanyDomain("https://www.facebook.com/acme").Should().BeFalse();
        WebsiteAnalyzerConnector.IsCompanyDomain("acme.vn").Should().BeTrue();
    }

    [Fact]
    public async Task Website_connector_skips_social_pages_and_private_hosts()
    {
        var connector = new WebsiteAnalyzerConnector(new NoHttp(), new DnsNetworkGuard(), Microsoft.Extensions.Logging.Abstractions.NullLogger<WebsiteAnalyzerConnector>.Instance);
        var settings = new DiscoverySourceSettings("WEBSITE_ANALYZER", true, new Dictionary<string, string?>(), new Dictionary<string, string>());
        (await connector.EnrichAsync(new DiscoveredCompany { ExternalId = "1", Name = "x", Website = "https://facebook.com/x" }, settings, default))
            .Verified.Should().BeFalse();
        var local = await connector.EnrichAsync(new DiscoveredCompany { ExternalId = "1", Name = "x", Website = "http://127.0.0.1/" }, settings, default);
        local.Verified.Should().BeFalse();
        local.Note.Should().Contain("public");
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("no HTTP call expected");
    }

    [Fact]
    public void Queries_are_keyword_by_province_and_schedule_is_computed()
    {
        var c = new CampaignRow { ProductLine = "HRONLINE", KeywordsJson = "[\"công ty may mặc\",\"nhà máy\"]", ProvincesJson = "[\"Bắc Ninh\",\"Hải Phòng\"]", SourceCodesCsv = "GOOGLE_PLACES" };
        DiscoveryRunner.BuildQueries(c).Select(q => q.TextQuery).Should().Equal("công ty may mặc Bắc Ninh", "công ty may mặc Hải Phòng", "nhà máy Bắc Ninh", "nhà máy Hải Phòng");
        var industriesOnly = new CampaignRow { ProductLine = "HRONLINE", IndustriesJson = "[\"Dệt may\"]", SourceCodesCsv = "GOOGLE_PLACES" };
        DiscoveryRunner.BuildQueries(industriesOnly).Single().TextQuery.Should().Be("Dệt may");

        var tz = new DiscoveryOptions().ResolveTimeZone();
        var from = new DateTime(2026, 3, 2, 3, 0, 0, DateTimeKind.Utc); // Monday 10:00 in Vietnam
        DiscoverySchedule.NextRun("CRON", "0 8 * * 1-5", null, from, tz).Should().Be(new DateTime(2026, 3, 3, 1, 0, 0, DateTimeKind.Utc));
        DiscoverySchedule.NextRun("INTERVAL", null, 60, from, tz).Should().Be(from.AddHours(1));
        DiscoverySchedule.NextRun("MANUAL", null, null, from, tz).Should().BeNull();
    }
}
