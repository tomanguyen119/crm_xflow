using System.Globalization;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;

namespace XFlow.Crm.Core.Leads;

/// <summary>Normalises contact data so that duplicates can be detected across websites and imports.</summary>
public static partial class ContactNormalizer
{
    /// <summary>
    /// Normalises a Vietnamese phone number to the national 0xxxxxxxxx form.
    /// Accepts +84 / 84 / 0084 prefixes (with or without the trunk zero after them, e.g. "+84 (0) 912…"), spaces, dots, dashes and parentheses. Returns null when invalid.
    /// Non-VN international numbers (other country codes) are kept as +digits.
    /// </summary>
    public static string? NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var trimmed = phone.Trim();
        var hasPlus = trimmed.StartsWith('+');
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (digits.Length == 0) return null;

        // Country code written as +84 / 0084 / 84. People often keep the domestic trunk zero after it
        // ("+84 0912…", "+84 (0) 912…", "0084 0912…", "84 0912…"): that zero is not part of the number.
        string? national = null;
        if (digits.StartsWith("0084")) national = digits[4..];
        else if (digits.StartsWith("84") && (hasPlus || digits.Length == 11 || (digits.Length == 12 && digits[2] == '0'))) national = digits[2..];
        else if (hasPlus) return digits.Length is >= 8 and <= 15 ? "+" + digits : null;
        if (national is not null) digits = national.StartsWith('0') ? national : "0" + national;

        if (!digits.StartsWith('0')) digits = "0" + digits;
        // Vietnamese mobile & landline numbers are 10 digits (landline 11 with old area codes)
        return digits.Length is 10 or 11 ? digits : null;
    }

    public static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var e = email.Trim().ToLowerInvariant();
        return IsValidEmail(e) ? e : null;
    }

    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 256) return false;
        try
        {
            var addr = new MailAddress(email.Trim());
            return addr.Address.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase) && EmailDomainRegex().IsMatch(addr.Host);
        }
        catch (FormatException) { return false; }
    }

    private static readonly string[] CompanyNoise =
    {
        "cong ty", "co phan", "trach nhiem huu han", "tnhh", "mtv", "mot thanh vien", "jsc", "co ltd", "co., ltd", "ltd", "corp",
        "corporation", "company", "tap doan", "group", "doanh nghiep tu nhan", "dntn", "cty", "ctcp", "inc", "llc"
    };

    /// <summary>Lower-case, diacritic-free company name without legal-form words, for fuzzy duplicate matching.</summary>
    public static string? NormalizeCompanyName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var s = RemoveDiacritics(name).ToLowerInvariant();
        s = NonAlnumRegex().Replace(s, " ");
        foreach (var noise in CompanyNoise.OrderByDescending(n => n.Length))
            s = Regex.Replace(s, $@"\b{Regex.Escape(noise.Replace(".", " ").Replace(",", " "))}\b", " ");
        s = MultiSpaceRegex().Replace(s, " ").Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>Normalises Vietnamese tax codes: 10 digits or 10 digits + "-" + 3 digit branch suffix.</summary>
    public static string? NormalizeTaxCode(string? taxCode)
    {
        if (string.IsNullOrWhiteSpace(taxCode)) return null;
        var s = taxCode.Trim().Replace(" ", "").Replace(".", "");
        return TaxCodeRegex().IsMatch(s) ? s : null;
    }

    public static string? ExtractDomain(string? website)
    {
        if (string.IsNullOrWhiteSpace(website)) return null;
        var w = website.Trim();
        if (!w.Contains("://")) w = "http://" + w;
        if (!Uri.TryCreate(w, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host) || !uri.Host.Contains('.')) return null;
        var host = uri.Host.ToLowerInvariant();
        return host.StartsWith("www.") ? host[4..] : host;
    }

    private static readonly HashSet<string> FreeMailDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "gmail.com", "yahoo.com", "yahoo.com.vn", "hotmail.com", "outlook.com", "live.com", "icloud.com", "msn.com", "aol.com", "proton.me", "protonmail.com"
    };

    public static bool IsFreeMailDomain(string? domain) => domain is not null && FreeMailDomains.Contains(domain);

    public static string RemoveDiacritics(string text)
    {
        var normalized = text.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,}$", RegexOptions.IgnoreCase)] private static partial Regex EmailDomainRegex();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NonAlnumRegex();
    [GeneratedRegex(@"\s+")] private static partial Regex MultiSpaceRegex();
    [GeneratedRegex(@"^\d{10}(-\d{3})?$")] private static partial Regex TaxCodeRegex();
}
