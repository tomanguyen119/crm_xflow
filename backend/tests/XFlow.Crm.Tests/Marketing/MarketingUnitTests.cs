using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Tests.Marketing;

public class SegmentRuleCompilerTests
{
    private static readonly DateTime Today = new(2026, 12, 18);

    private static SegmentRule R(string field, string op, object value) => new(field, op, JsonSerializer.SerializeToElement(value));

    private static CompiledSegment Compile(string entity, string match, params SegmentRule[] rules) =>
        SegmentRuleCompiler.Compile(new SegmentDefinition(entity, match, rules), Today);

    private static IDictionary<string, string[]> Errors(Action act)
    {
        var ex = act.Should().Throw<ValidationException>().Which;
        return ex.Errors;
    }

    [Fact]
    public void Values_only_ever_appear_as_parameters()
    {
        var hostile = "x' OR '1'='1'; DROP TABLE crm.Leads; --";
        var seg = Compile("LEAD", "ALL", R("province", "in", new[] { hostile }), R("industry", "contains", hostile), R("utmCampaign", "in", new[] { hostile }),
            R("sourceWebsite", "in", new[] { hostile }));
        seg.FromWhereSql.Should().NotContain("DROP").And.NotContain("'1'='1'").And.NotContain(hostile);
        seg.Parameters["r0"].Should().BeEquivalentTo(new[] { hostile });
        seg.Parameters["r1"].Should().Be("%x' OR '1'='1'; DROP TABLE crm.Leads; --%");
        seg.FromWhereSql.Should().Contain("IN @r0").And.Contain("LIKE @r1 ESCAPE");
        seg.Parameters["today"].Should().Be(Today);
    }

    [Fact]
    public void Like_wildcards_in_text_are_escaped()
    {
        var seg = Compile("CONTACT", "ALL", R("industry", "contains", "50%_[x]"));
        seg.Parameters["r0"].Should().Be(@"%50\%\_\[x]%");
    }

    [Fact]
    public void Unknown_fields_and_operators_are_rejected()
    {
        var e = Errors(() => Compile("LEAD", "ALL",
            R("Status; DROP TABLE crm.Leads", "in", new[] { "NEW" }),
            R("leadGrade", "in) OR (1=1", new[] { "HOT" }),
            R("leadGrade", "between", new[] { "HOT" }),
            R("l.Score", "gte", 1)));
        e.Keys.Should().BeEquivalentTo("rules[0]", "rules[1]", "rules[2]", "rules[3]");
        e["rules[0]"][0].Should().StartWith("Unknown field");
        e["rules[1]"][0].Should().Contain("is not allowed");
    }

    [Fact]
    public void Enum_values_must_match_the_whitelist_and_are_normalised()
    {
        Errors(() => Compile("LEAD", "ALL", R("leadGrade", "in", new[] { "HOT' OR 1=1 --" })))["rules[0]"][0].Should().StartWith("Invalid value");
        Errors(() => Compile("LEAD", "ALL", R("leadStatus", "in", new[] { "DUPLICATE" })))["rules[0]"][0].Should().StartWith("Invalid value");
        Errors(() => Compile("LEAD", "ALL", R("consentChannel", "eq", "FAX")))["rules[0]"][0].Should().StartWith("Invalid value");
        var seg = Compile("LEAD", "ALL", R("leadGrade", "in", new[] { "hot", "Warm", "HOT" }), R("companySize", "in", new[] { "1000+" }));
        seg.Parameters["r0"].Should().BeEquivalentTo(new[] { "HOT", "WARM" });
        seg.Parameters["r1"].Should().BeEquivalentTo(new[] { "1000+" });
    }

    [Fact]
    public void Numbers_dates_and_days_are_parsed_and_range_checked()
    {
        Errors(() => Compile("LEAD", "ALL", R("leadScore", "gte", "1; SELECT 1")));
        Errors(() => Compile("LEAD", "ALL", R("leadScore", "gte", 101)));
        Errors(() => Compile("LEAD", "ALL", R("leadScore", "between", new[] { 80, 20 })))["rules[0]"][0].Should().Contain("min <= max");
        Errors(() => Compile("LEAD", "ALL", R("lastActivity", "before", "2024-01-01'; --")));
        Errors(() => Compile("LEAD", "ALL", R("lastActivity", "within_days", 0)));
        Errors(() => Compile("CUSTOMER", "ALL", R("maintenanceExpiringWithinDays", "lte", 1000)));

        var seg = Compile("LEAD", "ALL", R("leadScore", "between", new[] { 20, 80 }), R("lastActivity", "after", "2026-06-01"),
            R("lastActivity", "not_within_days", 30), R("contractExpiringWithinDays", "lte", 60));
        seg.Parameters["r0a"].Should().Be(20);
        seg.Parameters["r0b"].Should().Be(80);
        seg.Parameters["r1"].Should().Be(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        seg.Parameters["r2"].Should().Be(30);
        seg.FromWhereSql.Should().Contain("COALESCE(l.LastActivityAt, l.CreatedAt) < DATEADD(DAY, -@r2, @today)");
        seg.FromWhereSql.Should().Contain("k.EndDate <= DATEADD(DAY, @r3, @today)").And.Contain("k.CustomerId = l.CustomerId");
    }

    [Fact]
    public void Lead_only_fields_are_refused_for_contact_and_customer_segments()
    {
        foreach (var field in new[] { "leadStatus", "leadGrade", "sourceWebsite", "sourceChannel", "utmCampaign" })
            Errors(() => Compile("CUSTOMER", "ALL", R(field, "in", new[] { "HOT" })))["rules[0]"][0].Should().Contain("not available");
        Errors(() => Compile("CONTACT", "ALL", R("leadScore", "gte", 10)))["rules[0]"][0].Should().Contain("not available");
    }

    [Fact]
    public void Entity_match_and_rule_count_are_validated()
    {
        Errors(() => Compile("LEADS; --", "ALL")).Should().ContainKey("entityType");
        Errors(() => Compile("LEAD", "SOME")).Should().ContainKey("match");
        var many = Enumerable.Range(0, SegmentRuleCompiler.MaxRules + 1).Select(_ => R("leadGrade", "in", new[] { "HOT" })).ToArray();
        Errors(() => Compile("LEAD", "ALL", many)).Should().ContainKey("rules");
        Errors(() => Compile("LEAD", "ALL", R("province", "in", Array.Empty<string>())))["rules[0]"][0].Should().Contain("empty");
        Errors(() => Compile("LEAD", "ALL", R("province", "in", new[] { new string('x', 201) })));
    }

    [Fact]
    public void Match_ALL_uses_AND_and_ANY_uses_OR()
    {
        var all = Compile("LEAD", "ALL", R("leadGrade", "in", new[] { "HOT" }), R("leadScore", "gte", 50));
        all.FromWhereSql.Should().Contain("l.Grade IN @r0\n   AND l.Score >= @r1");
        var any = Compile("LEAD", "any", R("leadGrade", "in", new[] { "HOT" }), R("leadScore", "gte", 50));
        any.FromWhereSql.Should().Contain("(l.Grade IN @r0\n   OR l.Score >= @r1)");
        // base filters are always ANDed outside the user's OR group
        any.FromWhereSql.Should().Contain("WHERE l.IsDeleted = 0 AND l.Status <> 'DUPLICATE'\n  AND (");
        Compile("LEAD", "ALL").FromWhereSql.Should().NotContain(" AND (");
    }

    [Fact]
    public void Not_in_includes_missing_values_and_tags_compile_to_exists()
    {
        var seg = Compile("CONTACT", "ALL", R("province", "not_in", new[] { "Hà Nội" }), R("tags", "all_of", new[] { "VIP", "Hội thảo 2026" }),
            R("tags", "none_of", new[] { "đối thủ" }));
        seg.FromWhereSql.Should().Contain("(cu.Province IS NULL OR cu.Province NOT IN @r0)");
        seg.FromWhereSql.Should().Contain("tg.EntityType = 'CONTACT' AND tg.EntityId = ct.Id AND tg.Tag IN @r1) = @r1n");
        seg.Parameters["r1"].Should().BeEquivalentTo(new[] { "vip", "hội thảo 2026" });
        seg.Parameters["r1n"].Should().Be(2);
        seg.FromWhereSql.Should().Contain("NOT EXISTS (SELECT 1 FROM mkt.EntityTags tg");
        Errors(() => Compile("LEAD", "ALL", R("tags", "any_of", new[] { "x'; DELETE" })))["rules[0]"][0].Should().StartWith("Invalid tag");
    }

    [Fact]
    public void Consent_channel_checks_consent_address_and_unsubscribes_with_the_channel_as_parameter()
    {
        var email = Compile("LEAD", "ALL", R("consentChannel", "eq", "email"));
        email.Parameters["r0"].Should().Be("EMAIL");
        email.FromWhereSql.Should().Contain("l.MarketingConsent = 1 AND l.NormalizedEmail IS NOT NULL")
            .And.Contain("ur.Recipient = l.NormalizedEmail AND ur.Channel IN (@r0, 'ALL')");
        var sms = Compile("CUSTOMER", "ALL", R("consentChannel", "eq", "SMS"));
        sms.FromWhereSql.Should().Contain("'84' + SUBSTRING(ct.NormalizedPhone, 2, 30)");
    }

    [Fact]
    public void Every_catalog_field_compiles_for_its_entities()
    {
        foreach (var f in SegmentRuleCompiler.Fields)
            foreach (var entity in f.Entities)
                foreach (var op in f.Ops)
                {
                    object value = (f.Kind, op) switch
                    {
                        (_, "between") => new[] { 10, 20 },
                        (_, "before" or "after") => "2026-01-01",
                        (SegmentValueKind.Integer or SegmentValueKind.Days or SegmentValueKind.Date, _) => 30,
                        (SegmentValueKind.Channel, _) => "EMAIL",
                        (SegmentValueKind.EnumList, _) => new[] { f.Options![0] },
                        (_, "contains") => "abc",
                        _ => new[] { "abc" }
                    };
                    var seg = Compile(entity, "ALL", R(f.Field, op, value));
                    Regex.Matches(seg.FromWhereSql, "@[A-Za-z0-9_]+").Select(m => m.Value[1..]).Distinct()
                        .Should().OnlyContain(p => seg.Parameters.ContainsKey(p), $"{entity}.{f.Field} {op}");
                    SegmentRuleCompiler.SelectColumns(entity).Should().Contain("AS EntityId");
                }
    }
}

public class MarketingCoreTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [Fact]
    public void Tracking_tokens_round_trip_and_reject_tampering()
    {
        var click = TrackingToken.ForClick(Key, 42, 7);
        TrackingToken.Verify(Key, click).Should().Be(new TrackingToken.Parsed('c', 42, 7));
        var open = TrackingToken.ForOpen(Key, 42);
        TrackingToken.Verify(Key, open).Should().Be(new TrackingToken.Parsed('o', 42, null));
        open.Should().MatchRegex("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$");

        TrackingToken.Verify(Key.Reverse().ToArray(), click).Should().BeNull();
        var forgedPayload = TrackingToken.ForClick(Key, 43, 7).Split('.')[0] + "." + click.Split('.')[1];
        TrackingToken.Verify(Key, forgedPayload).Should().BeNull();
        TrackingToken.Verify(Key, "garbage").Should().BeNull();
        TrackingToken.Verify(Key, "a.b.c").Should().BeNull();
        TrackingToken.Verify(Key, "!!!.???").Should().BeNull();
        TrackingToken.Verify(Key, null).Should().BeNull();
    }

    [Fact]
    public void Variant_assignment_is_deterministic_and_follows_the_split()
    {
        var variants = new[] { new VariantAssigner.Variant("A", 70), new VariantAssigner.Variant("B", 30) };
        VariantAssigner.Assign(1, "x@kh.vn", variants).Should().Be(VariantAssigner.Assign(1, "x@kh.vn", variants));
        VariantAssigner.Assign(1, "x@kh.vn", Array.Empty<VariantAssigner.Variant>()).Should().BeNull();
        var counts = Enumerable.Range(0, 10_000).Select(i => VariantAssigner.Assign(9, $"user{i}@kh.vn", variants)).GroupBy(x => x).ToDictionary(g => g.Key!, g => g.Count());
        counts["A"].Should().BeInRange(6700, 7300);
        counts["B"].Should().BeInRange(2700, 3300);
    }

    [Fact]
    public void Link_builder_adds_missing_utm_parameters_and_rejects_unsafe_urls()
    {
        CampaignLinkBuilder.WithUtm(new Uri("https://hronline.vn/demo"), "SPRING-26", "EMAIL")
            .Should().Be("https://hronline.vn/demo?utm_source=xflow-crm&utm_medium=email&utm_campaign=SPRING-26");
        CampaignLinkBuilder.WithUtm(new Uri("https://hronline.vn/demo?a=1&utm_source=fb#form"), "c 1", "SMS")
            .Should().Be("https://hronline.vn/demo?a=1&utm_source=fb&utm_medium=sms&utm_campaign=c%201#form");
        CampaignLinkBuilder.ParseDestination("javascript:alert(1)").Should().BeNull();
        CampaignLinkBuilder.ParseDestination("ftp://x.vn/a").Should().BeNull();
        CampaignLinkBuilder.ParseDestination("https://user:pass@x.vn/").Should().BeNull();
        CampaignLinkBuilder.ParseDestination("/relative").Should().BeNull();
        CampaignLinkBuilder.ParseDestination("https://xflow.vn/pricing").Should().NotBeNull();
    }

    [Fact]
    public void Campaign_status_flow()
    {
        CampaignStatuses.CanTransition("DRAFT", "SCHEDULED").Should().BeTrue();
        CampaignStatuses.CanTransition("SCHEDULED", "SENDING").Should().BeTrue();
        CampaignStatuses.CanTransition("SENDING", "COMPLETED").Should().BeTrue();
        CampaignStatuses.CanTransition("SENDING", "PAUSED").Should().BeTrue();
        CampaignStatuses.CanTransition("PAUSED", "SENDING").Should().BeTrue();
        CampaignStatuses.CanTransition("PAUSED", "CANCELLED").Should().BeTrue();
        CampaignStatuses.CanTransition("DRAFT", "SENDING").Should().BeFalse();
        CampaignStatuses.CanTransition("COMPLETED", "CANCELLED").Should().BeFalse();
        CampaignStatuses.CanTransition("CANCELLED", "SCHEDULED").Should().BeFalse();
        CampaignStatuses.CanTransition("SENDING", "DRAFT").Should().BeFalse();
    }

    [Fact]
    public void Tracking_warnings_point_at_missing_links_and_pixel()
    {
        var w = CampaignService.TrackingWarnings("EMAIL", "Ưu đãi {{link.promo}}", "<a href=\"{{link.demo}}\">x</a>", new[] { "demo", "pricing" });
        w.Should().HaveCount(3);
        w.Should().Contain(x => x.Contains("link.promo")).And.Contain(x => x.Contains("'pricing'")).And.Contain(x => x.Contains("openPixelUrl"));
        CampaignService.TrackingWarnings("SMS", null, "Xem {{link.demo}}", new[] { "demo" }).Should().BeEmpty();
    }

    [Fact]
    public void Tracking_warnings_with_auto_tracking_only_report_what_cannot_be_tracked()
    {
        const string body = "<a href=\"https://hronline.vn/a\">a</a> <a href=\"/relative\">r</a> <a href=\"mailto:x@y.vn\">m</a> <a href=\"tel:0912\">t</a> " +
                            "<a href=\"#top\">#</a> <a href=\"{{link.demo}}\">d</a> <a href=\"https://x.vn/?u={{email}}\">p</a>";
        var w = CampaignService.TrackingWarnings("EMAIL", null, body, new[] { "demo" }, autoTracking: true);
        w.Should().ContainSingle().Which.Should().Contain("/relative");

        var off = CampaignService.TrackingWarnings("EMAIL", null, body, new[] { "demo" }, autoTracking: false);
        off.Should().Contain(x => x.Contains("openPixelUrl")).And.Contain(x => x.Contains("automatic tracking is off"));

        CampaignService.TrackingWarnings("SMS", null, "Xem https://hronline.vn ngay", Array.Empty<string>()).Should().ContainSingle()
            .Which.Should().Contain("{{link.<key>}}");
    }
}

public class EmailLinkRewriterTests
{
    private const string Base = "https://crm.example.vn";
    private const string Unsub = Base + "/api/public/unsubscribe?token=abc";

    /// <summary>Rewrites like the campaign sender does, with a fake tracked URL derived from the original.</summary>
    private static string Track(string html, string? unsub = Unsub)
    {
        var map = new Dictionary<string, string>();
        foreach (var u in HtmlLinkRewriter.FindHrefs(html).Select(h => h.Url).Distinct())
            if (CampaignAutoTracking.IsTrackable(u, Base, unsub)) map[u] = $"{Base}/api/public/m/c/T{map.Count + 1}";
        return HtmlLinkRewriter.InjectOpenPixel(HtmlLinkRewriter.Rewrite(html, u => map.GetValueOrDefault(u)), Base + "/api/public/m/o/P");
    }

    [Fact]
    public void Double_and_single_quoted_and_unquoted_hrefs_are_rewritten_keeping_other_attributes()
    {
        var html = "<a class=\"btn\" href=\"https://a.vn/x\" title=\"x > y\">A</a><a href='https://b.vn/y' data-x='1'>B</a><A HREF=https://c.vn/z target=_blank>C</A>";
        var r = Track(html);
        r.Should().Contain("<a class=\"btn\" href=\"https://crm.example.vn/api/public/m/c/T1\" title=\"x > y\">A</a>");
        r.Should().Contain("<a href='https://crm.example.vn/api/public/m/c/T2' data-x='1'>B</a>");
        r.Should().Contain("<A HREF=\"https://crm.example.vn/api/public/m/c/T3\" target=_blank>C</A>");
    }

    [Fact]
    public void Query_strings_entities_and_fragments_are_kept_in_the_url_that_is_tracked()
    {
        var hrefs = HtmlLinkRewriter.FindHrefs("<a href=\"https://a.vn/p?x=1&amp;y=2#gia\">p</a><a href = \" https://a.vn/q \">q</a>");
        hrefs.Select(h => h.Url).Should().Equal("https://a.vn/p?x=1&y=2#gia", "https://a.vn/q");
        var target = CampaignLinkBuilder.WithUtm(CampaignLinkBuilder.ParseDestination(hrefs[0].Url)!, "SPRING", "EMAIL");
        target.Should().Be("https://a.vn/p?x=1&y=2&utm_source=xflow-crm&utm_medium=email&utm_campaign=SPRING#gia");
        // a replacement containing '&' or quotes is attribute-encoded
        HtmlLinkRewriter.Rewrite("<a href=\"https://a.vn\">a</a>", _ => "https://t.vn/?a=1&b=\"2\"").Should().Be("<a href=\"https://t.vn/?a=1&amp;b=&quot;2&quot;\">a</a>");
    }

    [Fact]
    public void Unsubscribe_mailto_tel_anchors_relative_and_own_links_are_not_rewritten()
    {
        var html = $"<a href=\"{Unsub}\">Hủy</a><a href=\"mailto:sale@hronline.vn\">m</a><a href=\"tel:+84912345678\">t</a><a href=\"#top\">top</a>" +
                   $"<a href=\"/pricing\">rel</a><a href=\"{Base}/api/public/m/c/abc.def\">tracked</a><a href=\"javascript:alert(1)\">js</a>" +
                   "<a href=\"https://user:pw@evil.vn/\">u</a><a name=\"x\">no href</a>";
        var r = Track(html);
        r.Should().Be(html + "<img src=\"https://crm.example.vn/api/public/m/o/P\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block;border:0;width:1px;height:1px\">");
        // another unsubscribe token (or no explicit unsubscribe URL) is still recognised as a CRM public URL
        CampaignAutoTracking.IsTrackable(Base + "/api/public/unsubscribe?token=other", Base, null).Should().BeFalse();
        CampaignAutoTracking.IsTrackable("HTTPS://CRM.EXAMPLE.VN/api/public/m/c/x", Base + "/", null).Should().BeFalse();
        CampaignAutoTracking.IsTrackable("https://hronline.vn/?a={{x}}", Base, null).Should().BeFalse();
        CampaignAutoTracking.IsTrackable("https://hronline.vn/", Base, null).Should().BeTrue();
    }

    [Fact]
    public void Comments_scripts_and_non_link_tags_are_left_alone()
    {
        var html = "<!-- <a href=\"https://c.vn\">x</a> --><link href=\"https://fonts.vn/a.css\"><base href=\"https://b.vn\">" +
                   "<style>a[href=\"https://s.vn\"]{}</style><p>1 < 2</p><area shape=\"rect\" href=\"https://area.vn\">";
        HtmlLinkRewriter.FindHrefs(html).Select(h => h.Url).Should().Equal("https://area.vn");
    }

    [Fact]
    public void Open_pixel_goes_before_body_end_once_and_second_pass_changes_nothing()
    {
        var html = "<html><body><p>Chào</p><a href=\"https://hronline.vn/demo?ref=a\">Demo</a></BODY></html>";
        var once = Track(html);
        once.Should().Be("<html><body><p>Chào</p><a href=\"https://crm.example.vn/api/public/m/c/T1\">Demo</a>" +
                         "<img src=\"https://crm.example.vn/api/public/m/o/P\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block;border:0;width:1px;height:1px\"></BODY></html>");
        Track(once).Should().Be(once);
        // a template that already has the pixel keeps it as the only one
        var withPixel = "<p>x</p><img src=\"https://crm.example.vn/api/public/m/o/P\" width=\"1\">";
        HtmlLinkRewriter.InjectOpenPixel(withPixel, Base + "/api/public/m/o/P").Should().Be(withPixel);
    }

    private const string Pixel = "<img src=\"https://crm.example.vn/api/public/m/o/P\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block;border:0;width:1px;height:1px\">";

    [Fact]
    public void Outlook_vml_button_inside_a_conditional_comment_is_tracked_with_the_same_link_as_its_html_twin()
    {
        const string html = "<body><!--[if mso]><v:roundrect xmlns:v=\"urn:schemas-microsoft-com:vml\" href=\"https://hronline.vn/demo\" style=\"height:40px\" arcsize=\"10%\">" +
                            "<w:anchorlock/><center>Đăng ký demo</center></v:roundrect><![endif]-->" +
                            "<!--[if !mso]><!--><a href=\"https://hronline.vn/demo\" class=\"btn\">Đăng ký demo</a><!--<![endif]--></body>";
        var hrefs = HtmlLinkRewriter.FindHrefs(html);
        hrefs.Select(h => (h.Url, h.InConditionalComment)).Should().Equal(("https://hronline.vn/demo", true), ("https://hronline.vn/demo", false));
        CampaignAutoTracking.StaticTrackableUrls(html, Base).Should().Equal("https://hronline.vn/demo");

        var r = Track(html);
        r.Should().Be("<body><!--[if mso]><v:roundrect xmlns:v=\"urn:schemas-microsoft-com:vml\" href=\"https://crm.example.vn/api/public/m/c/T1\" style=\"height:40px\" arcsize=\"10%\">" +
                      "<w:anchorlock/><center>Đăng ký demo</center></v:roundrect><![endif]-->" +
                      "<!--[if !mso]><!--><a href=\"https://crm.example.vn/api/public/m/c/T1\" class=\"btn\">Đăng ký demo</a><!--<![endif]-->" + Pixel + "</body>");
        Track(r).Should().Be(r, "a second pass changes nothing");
    }

    [Fact]
    public void Conditional_comments_keep_the_exclusions_and_ordinary_comments_stay_untouched()
    {
        var html = $"<!--[if mso]><a href=\"{Unsub}\">Hủy</a><a href=\"mailto:a@b.vn\">m</a><a href=\"/rel\">r</a><a href=\"#x\">x</a>" +
                   "<a href=\"https://u:p@evil.vn/\">u</a><link href=\"https://fonts.vn/a.css\"><v:rect href='https://x.vn/a'></v:rect><![endif]-->" +
                   "<!-- <a href=\"https://plain-comment.vn\">c</a> --><!--[if mso]> broken, never closed <a href=\"https://never.vn\">n</a> -->";
        HtmlLinkRewriter.FindHrefs(html).Select(h => h.Url).Should().Equal(Unsub, "mailto:a@b.vn", "/rel", "#x", "https://u:p@evil.vn/", "https://x.vn/a");
        var r = Track(html);
        r.Should().Be(html.Replace("href='https://x.vn/a'", "href='https://crm.example.vn/api/public/m/c/T1'") + Pixel);
        CampaignAutoTracking.UntrackableHrefs(html).Should().Equal("/rel", "https://u:p@evil.vn/");
    }

    [Fact]
    public void Nested_and_stray_endif_markers_are_balanced()
    {
        const string html = "<!--[if gte mso 9]><v:background><!--[if mso 16]><v:oval href=\"https://inner.vn\"/><![endif]-->" +
                            "<v:rect href=\"https://outer.vn\"/></v:background><![endif]--><![endif]-->" +
                            "<a href=\"https://after.vn\">a</a><v:rect href=\"https://vml-outside.vn\"/>";
        HtmlLinkRewriter.FindHrefs(html).Select(h => (h.Url, h.InConditionalComment))
            .Should().Equal(("https://inner.vn", true), ("https://outer.vn", true), ("https://after.vn", false));
        var spans = HtmlLinkRewriter.CommentSpans(html);
        spans.Should().ContainSingle().Which.Should().Be((0, html.IndexOf("<![endif]--><![endif]-->", StringComparison.Ordinal) + "<![endif]-->".Length));
    }

    [Fact]
    public void Pixel_is_never_injected_inside_a_conditional_comment()
    {
        const string html = "<html><body><p>x</p><!--[if mso]><table><tr><td></td></tr></table></body><![endif]--></body></html>";
        HtmlLinkRewriter.InjectOpenPixel(html, Base + "/api/public/m/o/P")
            .Should().Be("<html><body><p>x</p><!--[if mso]><table><tr><td></td></tr></table></body><![endif]-->" + Pixel + "</body></html>");
        const string onlyInside = "<p>x</p><!--[if mso]></body><![endif]-->";
        HtmlLinkRewriter.InjectOpenPixel(onlyInside, Base + "/api/public/m/o/P").Should().Be(onlyInside + Pixel);
        const string unterminated = "<p>x</p><!-- note";
        HtmlLinkRewriter.InjectOpenPixel(unterminated, Base + "/api/public/m/o/P").Should().Be(unterminated + "-->" + Pixel);
    }

    [Fact]
    public void Tracking_warnings_do_not_report_tracked_links_of_conditional_comments()
    {
        const string body = "<!--[if mso]><v:roundrect href=\"https://hronline.vn/demo\"></v:roundrect><v:rect href=\"demo.html\"></v:rect><![endif]-->" +
                            "<a href=\"https://hronline.vn/demo\">d</a>";
        CampaignService.TrackingWarnings("EMAIL", null, body, Array.Empty<string>(), autoTracking: true).Should().ContainSingle().Which.Should().Contain("demo.html");
    }

    [Fact]
    public void Auto_link_keys_are_stable_and_cannot_clash_with_marketer_keys()
    {
        var k = CampaignAutoTracking.KeyFor("https://hronline.vn/demo");
        k.Should().StartWith("auto:").And.HaveLength(45).And.Be(CampaignAutoTracking.KeyFor("https://hronline.vn/demo"));
        k.Should().NotBe(CampaignAutoTracking.KeyFor("https://hronline.vn/demo2"));
        Regex.IsMatch(k, "^[A-Za-z0-9_]{1,50}$").Should().BeFalse("marketer link keys never contain ':'");
        CampaignAutoTracking.StaticTrackableUrls("<a href=\"https://a.vn\">1</a><a href='https://a.vn'>2</a><a href=\"{{link.x}}\">3</a><a href=\"https://b.vn/?e={{email}}\">4</a>", Base)
            .Should().Equal("https://a.vn");
    }
}
