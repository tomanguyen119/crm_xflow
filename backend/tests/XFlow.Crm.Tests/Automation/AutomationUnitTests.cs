using System.Text;
using System.Text.Json;
using FluentAssertions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Tests.Automation;

public class ConditionEvaluatorTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static readonly Dictionary<string, object?> Ctx = new()
    {
        ["lead"] = new Dictionary<string, object?>
        {
            ["grade"] = "HOT", ["score"] = 72, ["budget"] = 150000000m, ["email"] = "a@b.vn", ["phone"] = null,
            ["registeredAt"] = new DateTime(2026, 12, 1), ["marketingConsent"] = true
        },
        ["event"] = new Dictionary<string, object?> { ["payload"] = J("""{"daysRemaining":30,"tags":["vip","hr"]}""") },
    };

    [Theory]
    [InlineData("lead.grade", "eq", "\"hot\"", true)]
    [InlineData("lead.grade", "neq", "\"COLD\"", true)]
    [InlineData("lead.grade", "in", "[\"WARM\",\"HOT\"]", true)]
    [InlineData("lead.grade", "in", "[\"WARM\",\"COLD\"]", false)]
    [InlineData("lead.score", "gt", "70", true)]
    [InlineData("lead.score", "gte", "72", true)]
    [InlineData("lead.score", "lt", "72", false)]
    [InlineData("lead.budget", "lte", "\"150000000\"", true)]
    [InlineData("lead.email", "contains", "\"@B.VN\"", true)]
    [InlineData("lead.email", "exists", "null", true)]
    [InlineData("lead.phone", "exists", "null", false)]
    [InlineData("lead.phone", "not_exists", "null", true)]
    [InlineData("lead.missing", "not_exists", "null", true)]
    [InlineData("lead.registeredAt", "lt", "\"2026-12-02\"", true)]
    [InlineData("lead.marketingConsent", "eq", "true", true)]
    [InlineData("event.payload.daysRemaining", "gte", "0", true)]
    [InlineData("event.payload.daysRemaining", "eq", "30", true)]
    [InlineData("event.payload.tags", "contains", "\"vip\"", true)]
    [InlineData("lead.score", "gt", "\"abc\"", false)]
    public void Evaluates_operators(string field, string op, string value, bool expected) =>
        ConditionEvaluator.Evaluate(Ctx, field, op, J(value)).Should().Be(expected);

    [Fact]
    public void Unknown_operator_throws() =>
        FluentActions.Invoking(() => ConditionEvaluator.Evaluate("x", "regex", J("\"x\""))).Should().Throw<ArgumentException>();
}

public class MessagingPolicyTests
{
    [Fact]
    public void Transactional_is_allowed_without_consent_and_despite_channel_unsubscribe() =>
        MessagePolicy.Evaluate(new MessagePolicyInput("TRANSACTIONAL", false, true, false, 10, 3)).Should().BeNull();

    [Fact]
    public void Unsubscribe_from_all_blocks_even_transactional() =>
        MessagePolicy.Evaluate(new MessagePolicyInput("TRANSACTIONAL", true, false, true, 0, 3)).Should().Be(BlockReasons.Unsubscribed);

    [Theory]
    [InlineData(false, false, 0, BlockReasons.NoConsent)]
    [InlineData(true, true, 0, BlockReasons.Unsubscribed)]
    [InlineData(true, false, 3, BlockReasons.FrequencyCap)]
    [InlineData(true, false, 2, null)]
    public void Marketing_rules(bool consent, bool unsubscribed, int sentThisWeek, string? expected) =>
        MessagePolicy.Evaluate(new MessagePolicyInput("MARKETING", consent, unsubscribed, false, sentThisWeek, 3)).Should().Be(expected);

    [Theory]
    [InlineData(0, 3, false)]
    [InlineData(2, 3, false)]
    [InlineData(3, 3, true)]
    [InlineData(9, 3, true)]
    [InlineData(0, 0, true)]
    public void Frequency_cap(int sent, int cap, bool reached) => MessagePolicy.IsFrequencyCapReached(sent, cap).Should().Be(reached);

    [Theory]
    [InlineData("0912 345 678", "84912345678")]
    [InlineData("+84 912345678", "84912345678")]
    [InlineData("84912345678", "84912345678")]
    [InlineData("912345678", "84912345678")]
    [InlineData("12345", null)]
    [InlineData("+1 415 555 0100", null)]
    public void Normalizes_vn_phone(string raw, string? expected) => RecipientNormalizer.NormalizeVnPhone(raw).Should().Be(expected);

    [Theory]
    [InlineData(" An.Nguyen@Example.VN ", "an.nguyen@example.vn")]
    [InlineData("not-an-email", null)]
    [InlineData("a@b", null)]
    public void Normalizes_email(string raw, string? expected) => RecipientNormalizer.NormalizeEmail(raw).Should().Be(expected);

    [Fact]
    public void Unsubscribe_token_roundtrip_and_tamper_detection()
    {
        var key = Encoding.UTF8.GetBytes("0123456789abcdef0123456789abcdef");
        var token = UnsubscribeToken.Create(key, "EMAIL", "a@b.vn");
        UnsubscribeToken.Verify(key, token).Should().Be(("EMAIL", "a@b.vn"));
        UnsubscribeToken.Verify(Encoding.UTF8.GetBytes("another-key-another-key-another-k"), token).Should().BeNull();
        var forged = UnsubscribeToken.Create(key, "EMAIL", "x@y.vn").Split('.')[0] + "." + token.Split('.')[1];
        UnsubscribeToken.Verify(key, forged).Should().BeNull();
        UnsubscribeToken.Verify(key, "garbage").Should().BeNull();
    }
}

public class TemplateRenderingTests
{
    [Fact]
    public void Email_values_are_html_encoded_but_template_markup_is_kept()
    {
        var t = new MessageTemplateRow(1, "X", "EMAIL", "TRANSACTIONAL", "vi", "X", "Chào {{fullName}}", "<p>Chào <b>{{fullName}}</b> – {{amount}}</p>", null, true);
        var r = MessageRenderer.Render(t, new Dictionary<string, object?> { ["fullName"] = "<script>x</script>", ["amount"] = 1500000m });
        r.Body.Should().Be("<p>Chào <b>&lt;script&gt;x&lt;/script&gt;</b> – 1.500.000</p>");
        r.Subject.Should().Be("Chào <script>x</script>");
    }

    [Fact]
    public void Zalo_body_renders_to_zns_template_data()
    {
        var data = MessageRenderer.RenderZaloData("""{"customer_name":"{{customerName}}","contract":"{{contract.code}}"}""",
            new Dictionary<string, object?> { ["customerName"] = "Công ty A", ["contract"] = new Dictionary<string, object?> { ["code"] = "HD000001" } });
        data.Should().BeEquivalentTo(new Dictionary<string, string> { ["customer_name"] = "Công ty A", ["contract"] = "HD000001" });
    }
}

public class ReminderBucketTests
{
    [Theory]
    [InlineData(120, null)]
    [InlineData(90, 90)]
    [InlineData(75, 90)]
    [InlineData(45, 60)]
    [InlineData(30, 30)]
    [InlineData(8, 30)]
    [InlineData(7, 7)]
    [InlineData(1, 7)]
    [InlineData(0, 0)]
    [InlineData(-3, 0)]
    [InlineData(-7, -7)]
    [InlineData(-20, -7)]
    [InlineData(-31, null)]
    public void Expiry_bucket(int daysRemaining, int? bucket) => ReminderBuckets.ExpiryBucket(daysRemaining).Should().Be(bucket);

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, 1)]
    [InlineData(6, 1)]
    [InlineData(10, 7)]
    [InlineData(45, 30)]
    [InlineData(400, 90)]
    public void Overdue_bucket(int days, int? bucket) => ReminderBuckets.OverdueBucket(days).Should().Be(bucket);

    [Fact]
    public void Stale_period()
    {
        var now = new DateTime(2026, 12, 18);
        ReminderBuckets.StalePeriod(now.AddDays(-6), now, 7).Should().BeNull();
        ReminderBuckets.StalePeriod(now.AddDays(-7), now, 7).Should().Be(1);
        ReminderBuckets.StalePeriod(now.AddDays(-15), now, 7).Should().Be(2);
    }
}

public class WorkflowConfigValidatorTests
{
    private static WorkflowDefinition D(string json) => WorkflowDefinition.Parse(json);

    [Fact]
    public void Seeded_style_definition_is_valid() =>
        WorkflowConfigValidator.Validate(D("""
            {"start":"c1","nodes":[
             {"id":"c1","type":"condition","config":{"field":"lead.grade","op":"in","value":["HOT","WARM"]},"next":"u1","else":"end"},
             {"id":"u1","type":"update_field","config":{"field":"lead.priority","value":"HIGH"},"next":"a1"},
             {"id":"a1","type":"assign_owner","config":{"role":"SALES_STAFF"},"next":"end"},
             {"id":"end","type":"end"}]}
            """), "lead.created").Should().BeEmpty();

    [Fact]
    public void Rejects_unsafe_and_malformed_nodes()
    {
        var errors = WorkflowConfigValidator.Validate(D("""
            {"start":"c1","nodes":[
             {"id":"c1","type":"condition","config":{"field":"lead.grade","op":"like","value":"H%"},"next":"u1"},
             {"id":"u1","type":"update_field","config":{"field":"opportunity.stage","value":"WON"},"next":"z1"},
             {"id":"z1","type":"send_zalo","config":{"to":"lead.phone","template":"X","purpose":"MARKETING"},"next":"w1"},
             {"id":"w1","type":"webhook","config":{"url":"http://insecure.example.com"},"next":"end"},
             {"id":"end","type":"end"}]}
            """), "lead.unknown");
        errors.Should().Contain(e => e.Contains("unknown condition op"));
        errors.Should().Contain(e => e.Contains("'opportunity.stage' is not allowed"));
        errors.Should().Contain(e => e.Contains("Zalo ZNS only allows TRANSACTIONAL"));
        errors.Should().Contain(e => e.Contains("https"));
        errors.Should().Contain(e => e.Contains("Unknown trigger event"));
    }

    [Fact]
    public void Rejects_loop_without_delay() =>
        WorkflowConfigValidator.Validate(D("""
            {"start":"a","nodes":[{"id":"a","type":"notify","config":{"user":"lead.ownerUserId","title":"x"},"next":"b"},
             {"id":"b","type":"notify","config":{"user":"lead.ownerUserId","title":"y"},"next":"a"}]}
            """)).Should().Contain(e => e.Contains("loop"));
}

public class WorkflowRunLimitKeyTests
{
    [Fact]
    public void Campaign_events_are_limited_per_lead_then_contact_then_recipient()
    {
        WorkflowRunLimitKey.For("CAMPAIGN", 7, """{"campaignId":7,"recipientId":90,"leadId":12,"contactId":5}""").Should().Be("LEAD:12");
        WorkflowRunLimitKey.For("CAMPAIGN", 7, """{"campaignId":7,"recipientId":90,"leadId":null,"contactId":5}""").Should().Be("CONTACT:5");
        WorkflowRunLimitKey.For("CAMPAIGN", 7, """{"campaignId":7,"recipientId":90}""").Should().Be("CAMPAIGN_RECIPIENT:90");
        WorkflowRunLimitKey.For("CAMPAIGN", 7, """{"campaignId":7}""").Should().Be("CAMPAIGN:7");
        WorkflowRunLimitKey.For("CAMPAIGN", 7, "not json").Should().Be("CAMPAIGN:7");
        WorkflowRunLimitKey.For("CAMPAIGN", 7, null).Should().Be("CAMPAIGN:7");
    }

    [Fact]
    public void Other_events_keep_the_per_entity_limit()
    {
        WorkflowRunLimitKey.For("LEAD", 12, """{"leadId":99,"contactId":5}""").Should().Be("LEAD:12");
        WorkflowRunLimitKey.For("CONTRACT", 3, null).Should().Be("CONTRACT:3");
    }
}
