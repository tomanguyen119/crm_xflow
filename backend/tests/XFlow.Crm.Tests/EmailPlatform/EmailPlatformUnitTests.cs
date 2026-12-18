using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Email;

namespace XFlow.Crm.Tests.EmailPlatform;

public class EmailPlatformUnitTests
{
    [Fact]
    public void SigV4_matches_the_AWS_test_suite_get_vanilla_vector()
    {
        // aws-sig-v4-test-suite "get-vanilla": GET / on example.amazonaws.com, 2015-08-30T12:36:00Z, us-east-1, service "service"
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://example.amazonaws.com/");
        AwsSigV4.Sign(req, Array.Empty<byte>(), "AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY", "us-east-1", "service",
            new DateTime(2015, 8, 30, 12, 36, 0, DateTimeKind.Utc));
        req.Headers.GetValues("Authorization").Single().Should().Be(
            "AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, SignedHeaders=host;x-amz-date, " +
            "Signature=5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31");
        req.Headers.GetValues("x-amz-date").Single().Should().Be("20150830T123600Z");
    }

    [Theory]
    [InlineData("TXT", "SPF_INCLUDE", "include:sendgrid.net", new[] { "v=spf1 include:_spf.google.com include:sendgrid.net ~all" }, "VERIFIED")]
    [InlineData("TXT", "SPF_INCLUDE", "include:sendgrid.net", new[] { "v=spf1 include:_spf.google.com ~all" }, "MISMATCH")]
    [InlineData("TXT", "SPF_INCLUDE", "include:sendgrid.net", new[] { "v=spf1 include:sendgrid.net ~all", "v=spf1 a ~all" }, "MISMATCH")]
    [InlineData("TXT", "SPF_INCLUDE", "include:sendgrid.net", new[] { "google-site-verification=abc" }, "MISSING")]
    [InlineData("TXT", "PREFIX", "v=DMARC1; p=none", new[] { "v=DMARC1;p=quarantine; rua=mailto:x@y.vn" }, "VERIFIED")]
    [InlineData("TXT", "PREFIX", "v=spf1", new[] { "v=spf1 mx -all" }, "VERIFIED")]
    [InlineData("TXT", "DKIM_KEY", "v=DKIM1; k=rsa; p=<key>", new[] { "v=DKIM1; k=rsa; p=MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQC" }, "VERIFIED")]
    [InlineData("TXT", "DKIM_KEY", "v=DKIM1; k=rsa; p=<key>", new[] { "v=DKIM1; k=rsa; p=" }, "MISMATCH")]
    [InlineData("CNAME", "EXACT", "abc.dkim.amazonses.com", new[] { "abc.dkim.amazonses.com" }, "VERIFIED")]
    [InlineData("CNAME", "EXACT", "abc.dkim.amazonses.com", new[] { "other.example.com" }, "MISMATCH")]
    [InlineData("TXT", "EXACT", "k=rsa; p=ABC DEF", new[] { "k=rsa;p=ABCDEF" }, "VERIFIED")]
    [InlineData("CNAME", "EXACT", "x", new string[0], "MISSING")]
    public void Dns_records_are_evaluated_against_the_expected_value(string type, string mode, string expected, string[] found, string status) =>
        SendingDomainService.Evaluate(type, mode, expected, new DnsAnswer(found)).Should().Be(status);

    [Fact]
    public void Dns_lookup_error_is_not_reported_as_missing() =>
        SendingDomainService.Evaluate("TXT", "PREFIX", "v=spf1", new DnsAnswer(Array.Empty<string>(), "DNS ServerFailure")).Should().Be("ERROR");

    [Fact]
    public void System_records_depend_on_the_provider()
    {
        var smtp = SendingDomainService.SystemRecords("mail.kh.vn", "SMTP", "include:_spf.mailer.vn", "s1");
        smtp.Select(r => (r.Purpose, r.Host, r.Required)).Should().BeEquivalentTo(new[]
        {
            ("SPF", "mail.kh.vn", true), ("DKIM", "s1._domainkey.mail.kh.vn", true), ("DMARC", "_dmarc.mail.kh.vn", true)
        });
        var ses = SendingDomainService.SystemRecords("kh.vn", "SES", null, null);
        ses.Should().Contain(r => r.Purpose == "SPF" && r.Value == "include:amazonses.com" && !r.Required);
        ses.Should().NotContain(r => r.Purpose == "DKIM"); // DKIM comes from the provider (Easy DKIM tokens)
        SendingDomainService.PublishValue("SPF_INCLUDE", "include:amazonses.com").Should().Be("v=spf1 include:amazonses.com ~all");
    }

    private static JsonElement Design(object blocks) => JsonSerializer.SerializeToElement(new { version = 1, blocks });

    [Fact]
    public void Designer_renders_responsive_table_html_and_plain_text_with_escaping_and_mandatory_unsubscribe()
    {
        var r = EmailDesigner.Render(Design(new object[]
        {
            new { type = "header", title = "Tin <mới>" },
            new { type = "text", text = "Chào {{fullName}},\n\nXem **ưu đãi** tại [trang này](https://xflow.vn/?e={{email}}) <script>" },
            new { type = "columns", columns = new[] { new { blocks = new object[] { new { type = "image", src = "https://xflow.vn/a.png", alt = "A" } } },
                                                      new { blocks = new object[] { new { type = "button", label = "Đăng ký", href = "{{link.demo}}" } } } } },
            new { type = "divider" },
            new { type = "footer", text = "xFlow AI" },
        }));
        r.Html.Should().StartWith("<!DOCTYPE html>").And.Contain("role=\"presentation\"").And.Contain("@media only screen")
            .And.Contain("class=\"xf-col\"").And.Contain("Tin &lt;mới&gt;").And.Contain("&lt;script&gt;").And.NotContain("<script>")
            .And.Contain("<strong>ưu đãi</strong>").And.Contain("href=\"https://xflow.vn/?e={{email}}\"").And.Contain("href=\"{{link.demo}}\"")
            .And.Contain("href=\"{{unsubscribeUrl}}\"").And.Contain("Hủy đăng ký nhận email");
        r.Text.Should().Contain("Chào {{fullName}},").And.Contain("ưu đãi").And.NotContain("**").And.Contain("trang này (https://xflow.vn/?e={{email}})")
            .And.Contain("Đăng ký: {{link.demo}}").And.Contain("Hủy đăng ký nhận email: {{unsubscribeUrl}}");
    }

    [Fact]
    public void Designer_rejects_missing_footer_bad_urls_and_nested_columns()
    {
        var act = () => EmailDesigner.Render(Design(new object[] { new { type = "text", text = "x" } }));
        act.Should().Throw<ValidationException>().Which.Errors.Should().ContainKey("design.footer");

        var bad = () => EmailDesigner.Render(Design(new object[]
        {
            new { type = "button", label = "x", href = "javascript:alert(1)" },
            new { type = "image", src = "http://x" + "/a.png", href = "ftp://x" },
            new { type = "columns", columns = new[] { new { blocks = new object[] { new { type = "footer" } } }, new { blocks = new object[0] } } },
            new { type = "footer", backgroundColor = "red" },
        }));
        var errors = bad.Should().Throw<ValidationException>().Which.Errors;
        errors.Keys.Should().Contain(new[] { "blocks[0].href", "blocks[1].href", "blocks[2].columns[0].blocks[0].type", "blocks[3].backgroundColor" });
    }

    [Fact]
    public void SendGrid_signature_is_ECDSA_over_timestamp_and_body()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var body = Encoding.UTF8.GetBytes("[{\"event\":\"delivered\"}]");
        const string ts = "1700000000";
        var sig = Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(ts).Concat(body).ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        EmailWebhookService.VerifySendGrid(pub, sig, ts, body).Should().BeTrue();
        EmailWebhookService.VerifySendGrid(pub, sig, "1700000001", body).Should().BeFalse();
        EmailWebhookService.VerifySendGrid(pub, "not-base64!", ts, body).Should().BeFalse();
    }

    [Fact]
    public void Mailgun_signature_is_hex_hmac_of_timestamp_and_token()
    {
        var sig = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("key-1"), Encoding.UTF8.GetBytes("1700000000tok"))).ToLowerInvariant();
        EmailWebhookService.VerifyMailgun("key-1", "1700000000", "tok", sig).Should().BeTrue();
        EmailWebhookService.VerifyMailgun("key-2", "1700000000", "tok", sig).Should().BeFalse();
    }

    [Fact]
    public void Provider_events_are_normalised()
    {
        var sg = EmailWebhookService.ParseSendGrid(Encoding.UTF8.GetBytes("""
            [{"email":"A@kh.vn","event":"bounce","type":"blocked","sg_event_id":"e1","sg_message_id":"abc.filter001.1","xflow_id":"42","reason":"mailbox full","timestamp":1700000000},
             {"email":"a@kh.vn","event":"bounce","type":"bounce","sg_event_id":"e2","sg_message_id":"abc.filter001.1"},
             {"email":"a@kh.vn","event":"spamreport","sg_event_id":"e3"}]
            """));
        sg.Select(e => e.Type).Should().Equal("SOFT_BOUNCE", "HARD_BOUNCE", "COMPLAINT");
        sg[0].LogId.Should().Be(42); sg[0].ProviderMessageId.Should().Be("abc"); sg[0].Detail.Should().Be("mailbox full");

        var ses = EmailWebhookService.ParseSes("sns-1", """
            {"eventType":"Bounce","mail":{"messageId":"m-1","tags":{"xflow_id":["7"]},"destination":["b@kh.vn"]},
             "bounce":{"bounceType":"Permanent","bounceSubType":"General","bouncedRecipients":[{"emailAddress":"b@kh.vn","diagnosticCode":"550 5.1.1"}]}}
            """);
        ses.Single().Should().Match<EmailEvent>(e => e.Type == "HARD_BOUNCE" && e.LogId == 7 && e.ProviderMessageId == "m-1" && e.EventKey == "sns-1:b@kh.vn");

        using var mg = JsonDocument.Parse("""
            {"signature":{},"event-data":{"id":"ev1","event":"failed","severity":"temporary","recipient":"c@kh.vn","user-variables":{"xflow_id":"9"},
             "message":{"headers":{"message-id":"<x@mg.kh.vn>"}},"delivery-status":{"code":452,"description":"try later"},"timestamp":1700000000.5}}
            """);
        EmailWebhookService.ParseMailgun(mg.RootElement).Single().Should().Match<EmailEvent>(e =>
            e.Type == "SOFT_BOUNCE" && e.LogId == 9 && e.ProviderMessageId == "x@mg.kh.vn" && e.Detail == "452 try later");
    }

    [Fact]
    public void Sns_string_to_sign_follows_the_documented_field_order()
    {
        using var doc = JsonDocument.Parse("""{"Type":"Notification","MessageId":"m","TopicArn":"arn:aws:sns:x","Message":"hi","Timestamp":"t","SignatureVersion":"1"}""");
        EmailWebhookService.SnsStringToSign(doc.RootElement).Should().Be("Message\nhi\nMessageId\nm\nTimestamp\nt\nTopicArn\narn:aws:sns:x\nType\nNotification\n");
    }

    [Fact]
    public void Ai_answer_is_parsed_from_json_and_checked_against_the_block_count()
    {
        var (s, t) = EmailAiComposer.ParseAnswer("Here:\n```json\n{\"subject\":\"Chào {{fullName}}\",\"texts\":[\"a\",\"b\"]}\n```", 2);
        s.Should().Be("Chào {{fullName}}"); t.Should().Equal("a", "b");
        EmailAiComposer.ParseAnswer("{\"subject\":\"x\",\"texts\":[\"a\"]}", 2).Texts.Should().BeNull();
        EmailAiComposer.ParseAnswer("no json", null).Should().Be(((string?)null, (List<string>?)null));
    }
}
