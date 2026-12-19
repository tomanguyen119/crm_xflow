using System.Net;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Core.Discovery;

/// <summary>
/// Extracts facts that are visibly published on a public HTML page: title, meta description, e-mail addresses,
/// phone numbers (tel: links or numbers next to a phone label), the tax code next to a "MST / mã số thuế" label,
/// and keyword signals about the industry and software needs. Nothing is guessed: every contact value returned
/// literally appears on the page, together with the page URL.
/// </summary>
public static partial class WebsiteContentAnalyzer
{
    public const int MaxValuesPerKind = 5;
    public const int MaxTextLength = 8000;

    private static readonly (string Industry, string[] Keywords)[] IndustryKeywords =
    {
        ("Xây dựng", new[] { "xay dung", "thi cong", "xay lap", "nha thau", "ket cau", "co dien", "mep", "kien truc", "noi that", "construction", "contractor" }),
        ("Bất động sản", new[] { "bat dong san", "dia oc", "can ho", "khu do thi", "chu dau tu", "san giao dich", "real estate", "property", "apartment" }),
        ("Sản xuất", new[] { "san xuat", "nha may", "xuong", "manufactur", "factory" }),
        ("Logistics - Vận tải", new[] { "logistics", "van tai", "giao nhan", "kho bai", "forwarding" }),
        ("Thương mại - Phân phối", new[] { "phan phoi", "thuong mai", "nha phan phoi", "ban buon", "distribution", "trading" }),
        ("Giáo dục - Đào tạo", new[] { "giao duc", "dao tao", "truong hoc", "trung tam ngoai ngu", "education", "training" }),
        ("Y tế", new[] { "benh vien", "phong kham", "y te", "duoc pham", "hospital", "clinic", "pharma" }),
        ("Công nghệ thông tin", new[] { "phan mem", "cong nghe thong tin", "giai phap cong nghe", "software", "it outsourcing" }),
        ("Khách sạn - Du lịch", new[] { "khach san", "resort", "du lich", "lu hanh", "hotel", "travel" }),
        ("Bán lẻ", new[] { "ban le", "chuoi cua hang", "sieu thi", "retail" }),
    };

    private static readonly (string Signal, string[] Keywords)[] NeedKeywords =
    {
        ("tuyển dụng / mở rộng nhân sự", new[] { "tuyen dung", "viec lam", "careers", "we are hiring" }),
        ("quản lý nhân sự", new[] { "nhan su", "human resource" }),
        ("nhiều chi nhánh / văn phòng", new[] { "chi nhanh", "van phong dai dien", "branches" }),
        ("quản lý dự án", new[] { "du an", "project" }),
        ("quản lý vật tư / kho", new[] { "vat tu", "kho hang", "warehouse" }),
        ("phân phối / đại lý", new[] { "dai ly", "nha phan phoi", "dealer" }),
        ("chuyển đổi số", new[] { "chuyen doi so", "so hoa", "digital transformation" }),
        ("quản lý / ERP", new[] { "erp", "phan mem quan ly", "he thong quan ly" }),
    };

    public static CompanyEnrichment Analyze(string html, string pageUrl)
    {
        var title = Clean(TitleRegex().Match(html).Groups["t"].Value);
        string? description = null;
        foreach (Match m in MetaRegex().Matches(html))
        {
            var attrs = ParseAttributes(m.Value);
            var name = (attrs.GetValueOrDefault("name") ?? attrs.GetValueOrDefault("property"))?.ToLowerInvariant();
            if (name is "description" or "og:description" && attrs.TryGetValue("content", out var content) && !string.IsNullOrWhiteSpace(content))
            {
                description ??= Clean(content);
                if (name == "description") { description = Clean(content); break; }
            }
        }

        var withoutScripts = ScriptStyleRegex().Replace(html, " ");
        withoutScripts = CommentRegex().Replace(withoutScripts, " ");

        var emails = new List<SourcedValue>();
        var phones = new List<SourcedValue>();
        foreach (Match m in HrefRegex().Matches(withoutScripts))
        {
            var href = WebUtility.HtmlDecode(m.Groups["v"].Value).Trim();
            if (href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                AddEmail(emails, Uri.UnescapeDataString(href[7..].Split('?')[0]), pageUrl);
            else if (href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
                AddPhone(phones, Uri.UnescapeDataString(href[4..]), pageUrl);
        }

        var visible = WebUtility.HtmlDecode(TagRegex().Replace(withoutScripts, " "));
        visible = SpaceRegex().Replace(visible, " ");
        var plain = ContactNormalizer.RemoveDiacritics(visible);

        SourcedValue? taxCode = null;
        var taxMatch = TaxCodeRegex().Match(plain);
        if (taxMatch.Success && ContactNormalizer.NormalizeTaxCode(taxMatch.Groups["tax"].Value) is { } tax)
            taxCode = new SourcedValue(tax, pageUrl);
        var plainNoTax = TaxCodeRegex().Replace(plain, " ");

        foreach (Match m in EmailRegex().Matches(plainNoTax)) AddEmail(emails, m.Value, pageUrl);
        foreach (Match m in LabelledPhoneRegex().Matches(plainNoTax)) AddPhone(phones, m.Groups["p"].Value, pageUrl);

        var haystack = $" {ContactNormalizer.RemoveDiacritics($"{title} {description}")} {plainNoTax} ".ToLowerInvariant();
        var industries = IndustryKeywords.Where(i => i.Keywords.Any(k => haystack.Contains(k))).Select(i => i.Industry).ToList();
        var needs = NeedKeywords.Where(n => n.Keywords.Any(k => haystack.Contains(k))).Select(n => n.Signal).ToList();

        return new CompanyEnrichment
        {
            Verified = true,
            FinalUrl = pageUrl,
            Title = Truncate(title, 500),
            Description = Truncate(description, 2000),
            Emails = emails,
            Phones = phones,
            TaxCode = taxCode,
            IndustrySignals = industries,
            NeedSignals = needs,
            Text = Truncate(visible.Trim(), MaxTextLength),
        };
    }

    /// <summary>Best industry guess from website signals: the first matching industry family, or null.</summary>
    public static string? IndustryFromSignals(IReadOnlyList<string> signals) => signals.Count > 0 ? signals[0] : null;

    private static void AddEmail(List<SourcedValue> list, string raw, string url)
    {
        if (list.Count >= MaxValuesPerKind) return;
        var e = raw.Trim().Trim('.', ',', ';', ':').ToLowerInvariant();
        if (ImageSuffixRegex().IsMatch(e)) return;              // e.g. logo@2x.png
        var normalized = ContactNormalizer.NormalizeEmail(e);
        if (normalized is null || list.Any(x => x.Value == normalized)) return;
        list.Add(new SourcedValue(normalized, url));
    }

    private static void AddPhone(List<SourcedValue> list, string raw, string url)
    {
        if (list.Count >= MaxValuesPerKind) return;
        var normalized = ContactNormalizer.NormalizePhone(raw);
        if (normalized is null || list.Any(x => x.Value == normalized)) return;
        list.Add(new SourcedValue(normalized, url));
    }

    private static Dictionary<string, string> ParseAttributes(string tag)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match a in AttrRegex().Matches(tag))
            d[a.Groups["n"].Value] = WebUtility.HtmlDecode(a.Groups["dq"].Success ? a.Groups["dq"].Value : a.Groups["sq"].Success ? a.Groups["sq"].Value : a.Groups["uq"].Value);
        return d;
    }

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var v = SpaceRegex().Replace(WebUtility.HtmlDecode(s), " ").Trim();
        return v.Length == 0 ? null : v;
    }

    private static string? Truncate(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    [GeneratedRegex(@"<title[^>]*>(?<t>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex TitleRegex();
    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex MetaRegex();
    [GeneratedRegex(@"(?<n>[a-zA-Z][\w:-]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<uq>[^\s>]+))")] private static partial Regex AttrRegex();
    [GeneratedRegex(@"<(script|style|noscript|template)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex ScriptStyleRegex();
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)] private static partial Regex CommentRegex();
    [GeneratedRegex(@"href\s*=\s*[""'](?<v>[^""']+)[""']", RegexOptions.IgnoreCase)] private static partial Regex HrefRegex();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex TagRegex();
    [GeneratedRegex(@"\s+")] private static partial Regex SpaceRegex();
    [GeneratedRegex(@"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}")] private static partial Regex EmailRegex();
    [GeneratedRegex(@"\.(png|jpe?g|gif|svg|webp|css|js)$", RegexOptions.IgnoreCase)] private static partial Regex ImageSuffixRegex();
    [GeneratedRegex(@"(?:dien thoai|\bdt\b|\bd\.t\b|\btel\b|hotline|phone|\bsdt\b|mobile|di dong|lien he|\bcall\b)[^0-9+]{0,15}(?<p>\+?\(?\d[\d\s.\-()]{7,16}\d)", RegexOptions.IgnoreCase)] private static partial Regex LabelledPhoneRegex();
    [GeneratedRegex(@"(?:\bmst\b|ma so thue|ma so doanh nghiep|\bmsdn\b|tax code|tax id)\s*[:.]?\s*(?<tax>\d{10}(?:-\d{3})?)", RegexOptions.IgnoreCase)] private static partial Regex TaxCodeRegex();
}

/// <summary>Minimal robots.txt evaluator (RFC 9309): user-agent groups, Allow/Disallow, longest match wins, '*' and '$'.</summary>
public static class RobotsTxtPolicy
{
    public static bool IsAllowed(string? robotsTxt, string userAgentToken, string path)
    {
        if (string.IsNullOrWhiteSpace(robotsTxt)) return true;
        if (string.IsNullOrEmpty(path)) path = "/";

        var groups = new List<(List<string> Agents, List<(bool Allow, string Pattern)> Rules)>();
        (List<string> Agents, List<(bool, string)> Rules)? current = null;
        var lastWasAgent = false;
        foreach (var rawLine in robotsTxt.Split('\n'))
        {
            var line = rawLine.Split('#')[0].Trim();
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            var key = line[..idx].Trim().ToLowerInvariant();
            var value = line[(idx + 1)..].Trim();
            if (key == "user-agent")
            {
                if (current is null || !lastWasAgent) { current = (new List<string>(), new List<(bool, string)>()); groups.Add(current.Value); }
                current.Value.Agents.Add(value.ToLowerInvariant());
                lastWasAgent = true;
            }
            else if (key is "allow" or "disallow" && current is not null)
            {
                lastWasAgent = false;
                if (value.Length > 0) current.Value.Rules.Add((key == "allow", value));
            }
            else lastWasAgent = false;
        }

        var token = userAgentToken.ToLowerInvariant();
        var matching = groups.Where(g => g.Agents.Any(a => a != "*" && token.Contains(a))).ToList();
        if (matching.Count == 0) matching = groups.Where(g => g.Agents.Contains("*")).ToList();
        if (matching.Count == 0) return true;

        var best = (Allow: true, Length: -1);
        foreach (var (allow, pattern) in matching.SelectMany(g => g.Rules))
        {
            if (!Matches(pattern, path)) continue;
            if (pattern.Length > best.Length || (pattern.Length == best.Length && allow)) best = (allow, pattern.Length);
        }
        return best.Allow;
    }

    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var p = anchored ? pattern[..^1] : pattern;
        var regex = "^" + string.Join(".*", p.Split('*').Select(Regex.Escape)) + (anchored ? "$" : "");
        return Regex.IsMatch(path, regex);
    }
}
