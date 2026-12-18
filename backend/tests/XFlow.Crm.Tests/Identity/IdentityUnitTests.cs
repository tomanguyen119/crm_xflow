using System.Text;
using FluentAssertions;
using XFlow.Crm.Core.Identity;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Tests.Identity;

public class TotpTests
{
    // RFC 6238 Appendix B test secret (ASCII "12345678901234567890"), SHA-1, 8 digits
    private static readonly byte[] RfcKey = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void Matches_rfc6238_vectors(long unixTime, string expected)
    {
        var step = Totp.TimeStep(DateTime.UnixEpoch.AddSeconds(unixTime));
        Totp.Compute(RfcKey, step, 8).Should().Be(expected);
        Totp.Compute(RfcKey, step, 6).Should().Be(expected[^6..]);
    }

    [Fact]
    public void Base32_roundtrip()
    {
        var bytes = Enumerable.Range(0, 37).Select(i => (byte)(i * 7)).ToArray();
        Base32.Decode(Base32.Encode(bytes)).Should().Equal(bytes);
        Base32.Encode(Encoding.ASCII.GetBytes("12345678901234567890")).Should().Be("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");
        Base32.Decode("gezd gnbv-gy3t qojq gezd gnbv gy3t qojq").Should().Equal(Encoding.ASCII.GetBytes("12345678901234567890"));
    }

    [Fact]
    public void Verify_accepts_one_step_of_drift_and_rejects_more()
    {
        var secret = Totp.GenerateSecret();
        Base32.Decode(secret).Should().HaveCount(Totp.SecretBytes);
        var now = new DateTime(2026, 12, 18, 8, 0, 15, DateTimeKind.Utc);
        var step = Totp.TimeStep(now);
        var key = Base32.Decode(secret);

        Totp.Verify(secret, Totp.Compute(key, step), now).Should().Be(step);
        Totp.Verify(secret, Totp.Compute(key, step - 1), now).Should().Be(step - 1);
        Totp.Verify(secret, Totp.Compute(key, step + 1), now).Should().Be(step + 1);
        Totp.Verify(secret, Totp.Compute(key, step - 2), now).Should().BeNull();
        Totp.Verify(secret, Totp.Compute(key, step + 2), now).Should().BeNull();
        Totp.Verify(secret, "", now).Should().BeNull();
        Totp.Verify(secret, "12345", now).Should().BeNull();
        Totp.Verify(secret, "abcdef", now).Should().BeNull();
    }

    [Fact]
    public void Otpauth_uri_contains_issuer_and_secret()
    {
        var uri = Totp.BuildOtpAuthUri("xFlow AI CRM", "a@b.vn", "ABCDEF");
        uri.Should().StartWith("otpauth://totp/xFlow%20AI%20CRM:a%40b.vn?secret=ABCDEF&issuer=xFlow%20AI%20CRM");
        uri.Should().Contain("digits=6").And.Contain("period=30");
    }
}

public class PasswordPolicyTests
{
    [Theory]
    [InlineData("Abcdefghi1", true)]
    [InlineData("Mật khẩu Mạnh 2026", true)]
    [InlineData("Abcdefgh1", false)]        // 9 chars
    [InlineData("abcdefghij1", false)]      // no upper
    [InlineData("ABCDEFGHIJ1", false)]      // no lower
    [InlineData("Abcdefghijk", false)]      // no digit
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Validates_length_and_character_classes(string? password, bool valid)
    {
        PasswordPolicy.IsValid(password).Should().Be(valid);
        (PasswordPolicy.Validate(password).Count == 0).Should().Be(valid);
    }

    [Fact]
    public void Rejects_too_long() => PasswordPolicy.IsValid("Aa1" + new string('x', 200)).Should().BeFalse();
}

public class FilePolicyTests
{
    [Theory]
    [InlineData("a.pdf", "application/pdf", "application/pdf")]
    [InlineData("a.PDF", "application/octet-stream", "application/pdf")]
    [InlineData("a.docx", "", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("a.csv", "text/plain", "text/plain")]
    [InlineData("a.exe", "application/octet-stream", null)]
    [InlineData("a.pdf", "text/html", null)]
    [InlineData("noext", "application/pdf", null)]
    [InlineData("a.svg", "image/svg+xml", null)]
    public void Resolves_allowed_types(string name, string contentType, string? expected) =>
        FileTypePolicy.Resolve(name, contentType).Should().Be(expected);

    [Fact]
    public void Checks_magic_bytes()
    {
        FileTypePolicy.MatchesSignature("x.pdf", "%PDF-1.7"u8).Should().BeTrue();
        FileTypePolicy.MatchesSignature("x.pdf", "MZ\x90\0"u8).Should().BeFalse();
        FileTypePolicy.MatchesSignature("x.png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }).Should().BeTrue();
        FileTypePolicy.MatchesSignature("x.xlsx", "PK\x03\x04"u8).Should().BeTrue();
        FileTypePolicy.MatchesSignature("x.txt", "hello"u8).Should().BeTrue();
        FileTypePolicy.MatchesSignature("x.txt", new byte[] { 0x4D, 0x5A, 0x00 }).Should().BeFalse();
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\Windows\\evil.pdf", "evil.pdf")]
    [InlineData("báo giá \"Q1\".pdf", "báo giá Q1.pdf")]
    [InlineData(".htaccess", "htaccess")]
    public void Sanitizes_file_names(string input, string expected) => FileService.SanitizeFileName(input).Should().Be(expected);

    [Theory]
    [InlineData("lead/1/2026/12/abc.pdf", true)]
    [InlineData("../secret", false)]
    [InlineData("lead/../../x.pdf", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("lead\\x.pdf", false)]
    public void Storage_keys_are_traversal_safe(string key, bool valid) => LocalFileStorage.IsValidKey(key).Should().Be(valid);

    [Theory]
    [InlineData("stream: OK", "CLEAN", null)]
    [InlineData("stream: Win.Test.EICAR_HDB-1 FOUND", "INFECTED", "Win.Test.EICAR_HDB-1")]
    [InlineData("INSTREAM size limit exceeded. ERROR", "ERROR", null)]
    public void Parses_clamav_replies(string reply, string status, string? signature)
    {
        var r = ClamAvScanner.Parse(reply);
        r.Status.Should().Be(status);
        r.Signature.Should().Be(signature);
    }
}
