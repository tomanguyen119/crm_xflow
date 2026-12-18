using System.Security.Cryptography;
using System.Text;

namespace XFlow.Crm.Core.Security;

/// <summary>
/// HMAC request signing shared by inbound website calls and outbound CRM webhooks.
/// String to sign:  "{timestamp}\n{METHOD}\n{path}\n{hex(sha256(body))}"
/// Signature header: hex(HMAC-SHA256(secret, stringToSign)) lower-case.
/// </summary>
public static class RequestSigning
{
    public const int AllowedClockSkewSeconds = 300;

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    public static string Sha256Hex(string data) => Sha256Hex(Encoding.UTF8.GetBytes(data));

    public static string StringToSign(string timestamp, string method, string path, byte[] body) =>
        $"{timestamp}\n{method.ToUpperInvariant()}\n{path}\n{Sha256Hex(body)}";

    public static string Sign(string secret, string timestamp, string method, string path, byte[] body)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(StringToSign(timestamp, method, path, body)))).ToLowerInvariant();
    }

    public static bool Verify(string secret, string timestamp, string method, string path, byte[] body, string? signature, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(signature) || !long.TryParse(timestamp, out var ts)) return false;
        if (Math.Abs(now.ToUnixTimeSeconds() - ts) > AllowedClockSkewSeconds) return false;
        var expected = Sign(secret, timestamp, method, path, body);
        return FixedTimeEquals(expected, signature.Trim().ToLowerInvariant());
    }

    public static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>Generates a random URL-safe token of the given byte length.</summary>
    public static string RandomToken(int bytes = 32) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>API key format: xfk_{prefix(8)}_{secret(43)}. The prefix is stored in clear for lookup, the whole key only as hash.</summary>
    public static (string Key, string Prefix, string Hash) NewApiKey()
    {
        var prefix = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        var key = $"xfk_{prefix}_{RandomToken(32)}";
        return (key, prefix, Sha256Hex(key));
    }

    public static string? PrefixOf(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        var parts = apiKey.Split('_');
        return parts.Length >= 3 && parts[0] == "xfk" && parts[1].Length == 8 ? parts[1] : null;
    }
}
