using System.Security.Cryptography;
using System.Text;

namespace XFlow.Crm.Core.Identity;

/// <summary>RFC 4648 Base32 (no padding on encode, padding tolerated on decode) used for TOTP shared secrets.</summary>
public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    public static byte[] Decode(string input)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        var clean = input.Trim().TrimEnd('=').Replace(" ", "").Replace("-", "").ToUpperInvariant();
        var output = new List<byte>(clean.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in clean)
        {
            var v = Alphabet.IndexOf(c);
            if (v < 0) throw new FormatException($"Invalid base32 character '{c}'.");
            buffer = (buffer << 5) | v;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }
        return output.ToArray();
    }
}

/// <summary>
/// Time-based one-time passwords (RFC 6238, HMAC-SHA1, 30 s step, 6 digits by default) compatible with
/// Google Authenticator / Microsoft Authenticator. Verification accepts ±<c>window</c> steps of clock drift.
/// </summary>
public static class Totp
{
    public const int StepSeconds = 30;
    public const int DefaultDigits = 6;
    public const int SecretBytes = 20;

    public static string GenerateSecret() => Base32.Encode(RandomNumberGenerator.GetBytes(SecretBytes));

    public static long TimeStep(DateTime utc) =>
        (long)Math.Floor((utc.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds / StepSeconds);

    /// <summary>HOTP value (RFC 4226) for the given counter.</summary>
    public static string Compute(byte[] key, long counter, int digits = DefaultDigits)
    {
        Span<byte> msg = stackalloc byte[8];
        for (var i = 7; i >= 0; i--) { msg[i] = (byte)(counter & 0xFF); counter >>= 8; }
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(key, msg, hash);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        var mod = (int)Math.Pow(10, digits);
        return (binary % mod).ToString().PadLeft(digits, '0');
    }

    public static string Generate(string base32Secret, DateTime utc, int digits = DefaultDigits) =>
        Compute(Base32.Decode(base32Secret), TimeStep(utc), digits);

    /// <summary>Verifies a code within ±window steps. Returns the matched time step (for replay protection) or null.</summary>
    public static long? Verify(string base32Secret, string? code, DateTime utc, int window = 1, int digits = DefaultDigits)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        code = code.Replace(" ", "").Trim();
        if (code.Length != digits || !code.All(char.IsAsciiDigit)) return null;
        var key = Base32.Decode(base32Secret);
        var now = TimeStep(utc);
        long? matched = null;
        for (var s = now - window; s <= now + window; s++)
        {
            var candidate = Compute(key, s, digits);
            // constant-time compare; keep looping to avoid timing differences between steps
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(candidate), Encoding.ASCII.GetBytes(code)))
                matched ??= s;
        }
        return matched;
    }

    /// <summary>otpauth:// URI for authenticator apps (QR code content).</summary>
    public static string BuildOtpAuthUri(string issuer, string accountName, string base32Secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(accountName)}" +
        $"?secret={base32Secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={DefaultDigits}&period={StepSeconds}";
}
