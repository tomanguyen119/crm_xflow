using System.Text;
using FluentAssertions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Core.Security;

namespace XFlow.Crm.Tests.Core;

public class ContactNormalizerTests
{
    [Theory]
    [InlineData("0912 345 678", "0912345678")]
    [InlineData("+84 912.345.678", "0912345678")]
    [InlineData("84912345678", "0912345678")]
    [InlineData("0084-912-345-678", "0912345678")]
    [InlineData("(028) 3822 1234", "02838221234")]
    [InlineData("912345678", "0912345678")]
    [InlineData("12345", null)]
    [InlineData("", null)]
    [InlineData("+1 415 555 0100", "+14155550100")]
    public void NormalizePhone(string input, string? expected) => ContactNormalizer.NormalizePhone(input).Should().Be(expected);

    [Theory]
    [InlineData(" An.Nguyen@XFlow.VN ", "an.nguyen@xflow.vn")]
    [InlineData("not-an-email", null)]
    [InlineData("a@b", null)]
    public void NormalizeEmail(string input, string? expected) => ContactNormalizer.NormalizeEmail(input).Should().Be(expected);

    [Fact]
    public void Company_names_with_different_legal_forms_normalise_equal()
    {
        var a = ContactNormalizer.NormalizeCompanyName("Công ty TNHH Xây Dựng Hòa Bình");
        var b = ContactNormalizer.NormalizeCompanyName("CONG TY CO PHAN XAY DUNG HOA BINH");
        var c = ContactNormalizer.NormalizeCompanyName("Xây dựng Hòa Bình JSC");
        a.Should().Be("xay dung hoa binh");
        b.Should().Be(a);
        c.Should().Be(a);
    }

    [Theory]
    [InlineData("0312345678", "0312345678")]
    [InlineData("0312345678-001", "0312345678-001")]
    [InlineData("031234567", null)]
    public void NormalizeTaxCode(string input, string? expected) => ContactNormalizer.NormalizeTaxCode(input).Should().Be(expected);

    [Theory]
    [InlineData("https://www.Conbase.vn/pricing", "conbase.vn")]
    [InlineData("landcore.vn", "landcore.vn")]
    [InlineData("not a url", null)]
    public void ExtractDomain(string input, string? expected) => ContactNormalizer.ExtractDomain(input).Should().Be(expected);
}

public class LeadScorerTests
{
    [Fact]
    public void Strong_construction_lead_for_conbase_is_hot_and_explained()
    {
        var r = LeadScorer.Score(new LeadScoringInput
        {
            ProductLine = ProductLines.ConBase, Industry = "Xây dựng dân dụng", EmployeeCount = 300, RequestType = RequestTypes.Pricing,
            Needs = "Cần phần mềm quản lý dự án, dự toán và vật tư", Budget = 500_000_000, JobTitle = "Giám đốc",
            TaxCode = "0312345678", Email = "ceo@hoabinh.vn", Phone = "0912345678", Website = "hoabinh.vn", InteractionCount = 1
        });
        r.Score.Should().BeGreaterThanOrEqualTo(70);
        r.Grade.Should().Be("HOT");
        r.Qualification.Should().Be("QUALIFIED");
        r.Priority.Should().Be("HIGH");
        r.Reasons.Should().HaveCount(8).And.OnlyContain(x => x.Points <= x.MaxPoints && x.Explanation.Length > 0);
        r.Reasons.Sum(x => x.MaxPoints).Should().Be(100);
    }

    [Fact]
    public void Wrong_industry_and_no_data_is_cold()
    {
        var r = LeadScorer.Score(new LeadScoringInput { ProductLine = ProductLines.LandCore, Industry = "Nhà hàng", RequestType = RequestTypes.Discovery, Email = "abc@gmail.com" });
        r.Grade.Should().Be("COLD");
        r.Qualification.Should().Be("UNQUALIFIED");
    }

    [Fact]
    public void Support_requests_are_never_qualified_sales_leads()
    {
        var r = LeadScorer.Score(new LeadScoringInput { ProductLine = ProductLines.HrOnline, RequestType = RequestTypes.Support, EmployeeCount = 1000, Budget = 1, HasDecisionMaker = true, Phone = "0912345678", TaxCode = "0312345678", Needs = "phần mềm chấm công tính lương" });
        r.Qualification.Should().Be("UNQUALIFIED");
    }
}

public class QuotationCalculatorTests
{
    [Fact]
    public void Calculates_line_discount_header_discount_and_vat_with_vnd_rounding()
    {
        var doc = QuotationCalculator.Calculate(new[]
        {
            new PricedLineInput(1, 200_000_000m, 10, 10),   // license: 200M - 10% = 180M
            new PricedLineInput(3, 33_333_333m, 0, 8),      // services
        }, headerDiscountPercent: 5);
        doc.Lines[0].SubTotal.Should().Be(200_000_000m);
        doc.Lines[0].Discount.Should().Be(20_000_000m + 9_000_000m);
        doc.Lines[0].Vat.Should().Be(17_100_000m);
        doc.Lines[0].Total.Should().Be(188_100_000m);
        doc.Lines[1].SubTotal.Should().Be(99_999_999m);
        doc.Lines[1].Discount.Should().Be(5_000_000m);         // 4,999,999.95 rounds to 5,000,000
        doc.Lines[1].Vat.Should().Be(7_600_000m);              // 8% of 94,999,999 = 7,599,999.92 -> 7,600,000
        doc.Lines[1].Total.Should().Be(102_599_999m);
        doc.TotalAmount.Should().Be(290_699_999m);
        (doc.SubTotal - doc.DiscountAmount + doc.VatAmount).Should().Be(doc.TotalAmount);
    }

    [Fact]
    public void Split_by_percent_last_installment_absorbs_rounding()
    {
        var parts = QuotationCalculator.SplitByPercent(100_000_001m, new[] { 30m, 40m, 30m });
        parts.Should().Equal(30_000_000m, 40_000_000m, 30_000_001m);
    }

    [Fact]
    public void Split_requires_100_percent() =>
        FluentActions.Invoking(() => QuotationCalculator.SplitByPercent(100, new[] { 30m, 30m })).Should().Throw<ArgumentException>();

    [Fact]
    public void Rejects_invalid_lines() =>
        FluentActions.Invoking(() => QuotationCalculator.Calculate(new[] { new PricedLineInput(0, 1, 0, 0) })).Should().Throw<ArgumentException>();
}

public class RequestSigningTests
{
    [Fact]
    public void Sign_and_verify_roundtrip_with_clock_skew_protection()
    {
        var body = Encoding.UTF8.GetBytes("{\"phone\":\"0912345678\"}");
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var ts = now.ToUnixTimeSeconds().ToString();
        var sig = RequestSigning.Sign("secret", ts, "post", "/api/integration/v1/leads", body);
        RequestSigning.Verify("secret", ts, "POST", "/api/integration/v1/leads", body, sig, now).Should().BeTrue();
        RequestSigning.Verify("secret", ts, "POST", "/api/integration/v1/leads", body, sig, now.AddSeconds(301)).Should().BeFalse();
        RequestSigning.Verify("other", ts, "POST", "/api/integration/v1/leads", body, sig, now).Should().BeFalse();
        RequestSigning.Verify("secret", ts, "POST", "/api/integration/v1/leads", Encoding.UTF8.GetBytes("{}"), sig, now).Should().BeFalse();
    }

    [Fact]
    public void Api_keys_have_lookup_prefix_and_only_hash_is_derivable()
    {
        var (key, prefix, hash) = RequestSigning.NewApiKey();
        RequestSigning.PrefixOf(key).Should().Be(prefix);
        RequestSigning.Sha256Hex(key).Should().Be(hash);
        RequestSigning.PrefixOf("garbage").Should().BeNull();
    }
}

public class WorkflowValidatorTests
{
    private const string Valid = """
    {"start":"c1","nodes":[
      {"id":"c1","type":"condition","config":{"field":"lead.grade","op":"eq","value":"HOT"},"next":"t1","else":"d1"},
      {"id":"d1","type":"delay","config":{"hours":24},"next":"c1"},
      {"id":"t1","type":"create_task","config":{"title":"Call {{lead.code}}"},"next":"end"},
      {"id":"end","type":"end"}]}
    """;

    [Fact]
    public void Valid_definition_with_delayed_loop_passes() => WorkflowValidator.Validate(WorkflowDefinition.Parse(Valid)).Should().BeEmpty();

    [Fact]
    public void Loop_without_delay_is_rejected()
    {
        var def = WorkflowDefinition.Parse("""
        {"start":"a","nodes":[
          {"id":"a","type":"create_task","config":{"title":"x"},"next":"b"},
          {"id":"b","type":"notify","config":{"title":"y"},"next":"a"}]}
        """);
        WorkflowValidator.Validate(def).Should().Contain(e => e.Contains("loop"));
    }

    [Fact]
    public void Unknown_types_missing_links_and_http_webhooks_are_rejected()
    {
        var def = WorkflowDefinition.Parse("""
        {"start":"a","nodes":[
          {"id":"a","type":"teleport","next":"b"},
          {"id":"b","type":"webhook","config":{"url":"http://insecure.example"},"next":"zzz"}]}
        """);
        var errors = WorkflowValidator.Validate(def);
        errors.Should().Contain(e => e.Contains("unknown type"));
        errors.Should().Contain(e => e.Contains("https"));
        errors.Should().Contain(e => e.Contains("not found"));
    }

    [Fact]
    public void Template_renderer_resolves_paths_and_encodes_html()
    {
        var ctx = new Dictionary<string, object?> { ["lead"] = new Dictionary<string, object?> { ["fullName"] = "<b>An</b>", ["code"] = "LD0000001" } };
        TemplateRenderer.Render("Hi {{ lead.fullName }} ({{lead.code}}) {{missing.x}}", ctx, htmlEncode: true)
            .Should().Be("Hi &lt;b&gt;An&lt;/b&gt; (LD0000001) ");
    }
}
