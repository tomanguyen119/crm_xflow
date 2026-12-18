using System.Net;
using System.Text;
using FluentAssertions;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;

namespace XFlow.Crm.Tests.Integration;

/// <summary>Pure unit tests (no database) for the integration hub rules and the documented signing test vector.</summary>
public class IntegrationRulesTests
{
    // Test vector published in docs/INTEGRATION_GUIDE.md §3 and used by the sdk/ snippets. Keep in sync.
    private const string VectorSecret = "xfs_test_secret_do_not_use";
    private const string VectorTimestamp = "1767225600";
    private const string VectorPath = "/api/integration/v1/leads";
    private const string VectorBody = "{\"fullName\":\"Nguyễn Văn An\",\"phone\":\"0912345678\",\"email\":\"an@example.vn\"}";
    private const string VectorBodySha256 = "c62b90910446a72408766c909b1111661c67d4a01ebb5c2c1f375381cb3c56ba";
    private const string VectorSignature = "ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6";

    [Fact]
    public void Documented_signing_test_vector_matches_RequestSigning()
    {
        var body = Encoding.UTF8.GetBytes(VectorBody);
        RequestSigning.Sha256Hex(body).Should().Be(VectorBodySha256);
        RequestSigning.StringToSign(VectorTimestamp, "post", VectorPath, body)
            .Should().Be($"{VectorTimestamp}\nPOST\n{VectorPath}\n{VectorBodySha256}");
        RequestSigning.Sign(VectorSecret, VectorTimestamp, "POST", VectorPath, body).Should().Be(VectorSignature);
        RequestSigning.Verify(VectorSecret, VectorTimestamp, "POST", VectorPath, body, VectorSignature.ToUpperInvariant(),
            DateTimeOffset.FromUnixTimeSeconds(1767225600 + 60)).Should().BeTrue();
    }

    [Fact]
    public void Sdk_and_guide_publish_the_same_test_vector()
    {
        var root = FindRepoRoot();
        foreach (var file in new[] { "docs/INTEGRATION_GUIDE.md", "sdk/typescript/xflow-crm-client.test.mjs", "sdk/php/verify_vector.php", "sdk/csharp/XFlowCrmClient.cs" })
        {
            var text = File.ReadAllText(Path.Combine(root, file));
            text.Should().Contain(VectorSignature, file);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "sdk"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repository root with sdk/ not found");
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7", true)]
    [InlineData("203.0.113.7", "203.0.113.8", false)]
    [InlineData("10.0.0.0/8", "10.255.1.2", true)]
    [InlineData("10.0.0.0/8; 192.168.1.0/24", "192.168.2.1", false)]
    [InlineData("2001:db8::/32", "2001:db8:1::5", true)]
    [InlineData("203.0.113.7", "::ffff:203.0.113.7", true)]
    [InlineData("", "1.2.3.4", true)]
    public void Ip_allowlist_matches_ips_and_cidrs(string list, string ip, bool expected) =>
        IpAllowlist.Parse(list).IsAllowed(IPAddress.Parse(ip)).Should().Be(expected);

    [Fact]
    public void Ip_allowlist_reports_invalid_entries()
    {
        IpAllowlist.Parse("10.0.0.0/33, abc, 1.2.3.4", out var invalid);
        invalid.Should().BeEquivalentTo("10.0.0.0/33", "abc");
    }

    [Fact]
    public void Sanitizer_redacts_secret_fields_recursively_but_keeps_business_fields()
    {
        var s = PayloadSanitizer.Sanitize("{\"phone\":\"0901\",\"password\":\"x\",\"nested\":[{\"api_key\":\"k\",\"shipping\":\"hn\",\"otp\":\"1\"}]}");
        s.Should().Contain("0901").And.Contain("shipping").And.Contain("hn").And.NotContain("\"x\"").And.NotContain("\"k\"").And.NotContain("\"1\"");
        PayloadSanitizer.Sanitize("not json").Should().Contain("raw");
    }

    [Fact]
    public void Status_mapping_never_exposes_internal_codes()
    {
        SyncStatusMapper.FromLeadStatus("DUPLICATE").Should().BeNull();
        SyncStatusMapper.FromLeadStatus("NEW").Should().Be("received");
        SyncStatusMapper.FromOpportunityStage("QUOTE_SENT").Should().Be("proposal");
        SyncStatusMapper.FromOpportunityStage("AWAITING_SIGNATURE").Should().Be("contract_pending");
        SyncStatusMapper.FixedStatusFor("contract.deployment_ready").Should().Be("deployment");
        foreach (var label in SyncStatusMapper.Labels.Keys) SyncStatusMapper.Labels[label].Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Retry_policy_follows_documented_backoff()
    {
        Enumerable.Range(1, 7).Select(SyncRetryPolicy.DelayAfter).Should().Equal(
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1),
            TimeSpan.FromHours(6), TimeSpan.FromHours(6), TimeSpan.FromHours(6));
        SyncRetryPolicy.MaxAttempts.Should().Be(8);
    }

    [Fact]
    public void Validator_maps_payload_to_intake_command()
    {
        var p = new InboundLeadPayload { FullName = " An ", Email = "AN@Example.vn", Utm = new InboundUtm { Source = "zalo" }, UtmSource = "ignored", MarketingConsent = true, ConsentText = "Đồng ý" };
        InboundLeadValidator.Validate(p, DateTimeOffset.UtcNow).Should().BeEmpty();
        var cmd = InboundLeadValidator.ToCommand(p, "DEMO", 7, "xflow", "XFLOW", 3);
        cmd.FullName.Should().Be("An");
        cmd.UtmSource.Should().Be("zalo");
        cmd.ProductLine.Should().Be("XFLOW");
        cmd.SourceChannel.Should().Be("WEBSITE");
        cmd.SourceWebsite.Should().Be("xflow");
        cmd.SourceApplicationId.Should().Be(7);
        cmd.DefaultOwnerUserId.Should().Be(3);
        cmd.MarketingConsent.Should().BeTrue();
    }

    [Theory]
    [InlineData("abc", true)]
    [InlineData("order-2026:01_x.y", true)]
    [InlineData("", false)]
    [InlineData("~rej-1", false)]
    [InlineData("has space", false)]
    public void Idempotency_key_format(string key, bool valid) => IdempotencyKeys.IsValid(key).Should().Be(valid);
}
