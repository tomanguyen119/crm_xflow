using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace XFlow.Crm.Core.Marketing;

/// <summary>
/// Finds and rewrites the <c>href</c> attributes of <c>&lt;a&gt;</c> / <c>&lt;area&gt;</c> tags of an HTML e-mail body without re-serialising the
/// document: a small tokenizer walks tags and attributes (double-quoted, single-quoted and unquoted values, '&gt;' inside quoted values,
/// comments, script/style contents) and only the value span of each href is replaced, so every other byte of the body stays as written.
/// </summary>
public static class HtmlLinkRewriter
{
    /// <summary>One href attribute: the span of its raw value in the HTML, the quote character ('\0' = unquoted) and the HTML-decoded URL.</summary>
    public sealed record Href(int ValueStart, int ValueLength, char Quote, string Url);

    public static IReadOnlyList<Href> FindHrefs(string html)
    {
        var result = new List<Href>();
        if (string.IsNullOrEmpty(html)) return result;
        var i = 0;
        var n = html.Length;
        while (i < n)
        {
            var lt = html.IndexOf('<', i);
            if (lt < 0 || lt + 1 >= n) break;
            if (string.CompareOrdinal(html, lt, "<!--", 0, 4) == 0)
            {
                var end = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                continue;
            }
            var p = lt + 1;
            if (!char.IsAsciiLetter(html[p]))
            {
                // end tag, <!DOCTYPE>, <?xml?> or a stray '<' in text
                if (html[p] is '/' or '!' or '?')
                {
                    var gt = html.IndexOf('>', p);
                    i = gt < 0 ? n : gt + 1;
                }
                else i = p;
                continue;
            }
            var nameStart = p;
            while (p < n && (char.IsAsciiLetterOrDigit(html[p]) || html[p] is '-' or ':')) p++;
            var tagName = html[nameStart..p];
            var isLink = tagName.Equals("a", StringComparison.OrdinalIgnoreCase) || tagName.Equals("area", StringComparison.OrdinalIgnoreCase);
            p = ParseAttributes(html, p, isLink ? result : null);
            i = p;
            if (tagName.Equals("script", StringComparison.OrdinalIgnoreCase) || tagName.Equals("style", StringComparison.OrdinalIgnoreCase))
            {
                var close = html.IndexOf("</" + tagName, i, StringComparison.OrdinalIgnoreCase);
                i = close < 0 ? n : close;
            }
        }
        return result;
    }

    /// <summary>Parses the attributes of a start tag from <paramref name="p"/> (just after the tag name); returns the index after '&gt;'.</summary>
    private static int ParseAttributes(string html, int p, List<Href>? hrefs)
    {
        var n = html.Length;
        while (p < n)
        {
            while (p < n && (char.IsWhiteSpace(html[p]) || html[p] == '/')) p++;
            if (p >= n) return n;
            if (html[p] == '>') return p + 1;
            var nameStart = p;
            while (p < n && !char.IsWhiteSpace(html[p]) && html[p] is not ('=' or '>' or '/')) p++;
            if (p == nameStart) { p++; continue; }   // e.g. a stray quote
            var attr = html[nameStart..p];
            var q = p;
            while (q < n && char.IsWhiteSpace(html[q])) q++;
            if (q >= n || html[q] != '=') { p = q; continue; }   // attribute without value
            q++;
            while (q < n && char.IsWhiteSpace(html[q])) q++;
            if (q >= n) return n;
            int valueStart, valueEnd;
            var quote = '\0';
            if (html[q] is '"' or '\'')
            {
                quote = html[q];
                valueStart = q + 1;
                var close = html.IndexOf(quote, valueStart);
                valueEnd = close < 0 ? n : close;
                p = close < 0 ? n : close + 1;
            }
            else
            {
                valueStart = q;
                while (q < n && !char.IsWhiteSpace(html[q]) && html[q] != '>') q++;
                valueEnd = q;
                p = q;
            }
            if (hrefs is not null && attr.Equals("href", StringComparison.OrdinalIgnoreCase))
                hrefs.Add(new Href(valueStart, valueEnd - valueStart, quote, WebUtility.HtmlDecode(html[valueStart..valueEnd]).Trim()));
        }
        return n;
    }

    /// <summary>
    /// Replaces every href for which <paramref name="replace"/> returns a URL (null keeps the href unchanged). The new value is
    /// attribute-encoded and keeps the original quote character; an unquoted value is written in double quotes.
    /// </summary>
    public static string Rewrite(string html, Func<string, string?> replace)
    {
        var hrefs = FindHrefs(html);
        if (hrefs.Count == 0) return html;
        var sb = new StringBuilder(html.Length + hrefs.Count * 64);
        var last = 0;
        foreach (var h in hrefs)
        {
            var target = replace(h.Url);
            if (target is null) continue;
            var encoded = EncodeAttribute(target);
            if (h.Quote == '\0')
            {
                sb.Append(html, last, h.ValueStart - last).Append('"').Append(encoded).Append('"');
            }
            else sb.Append(html, last, h.ValueStart - last).Append(encoded);
            last = h.ValueStart + h.ValueLength;
        }
        sb.Append(html, last, html.Length - last);
        return sb.ToString();
    }

    private static string EncodeAttribute(string s) =>
        s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("'", "&#39;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>
    /// Adds the 1×1 open pixel before the last &lt;/body&gt; (appended when there is none), unless the body already contains the pixel URL.
    /// </summary>
    public static string InjectOpenPixel(string html, string pixelUrl)
    {
        if (html.Contains(pixelUrl, StringComparison.Ordinal) || html.Contains(EncodeAttribute(pixelUrl), StringComparison.Ordinal)) return html;
        var img = $"<img src=\"{EncodeAttribute(pixelUrl)}\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block;border:0;width:1px;height:1px\">";
        var body = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        return body < 0 ? html + img : html.Insert(body, img);
    }
}

/// <summary>Rules of automatic click tracking of campaign e-mails.</summary>
public static class CampaignAutoTracking
{
    /// <summary>Prefix of the LinkKey of links registered automatically from e-mail hrefs (cannot clash with user keys: ':' is not allowed there).</summary>
    public const string AutoKeyPrefix = "auto:";

    /// <summary>Stable link key of an automatically tracked URL: "auto:" + 40 hex chars of SHA-256(url).</summary>
    public static string KeyFor(string url) =>
        AutoKeyPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..40].ToLowerInvariant();

    public static bool IsAutoKey(string? key) => key is not null && key.StartsWith(AutoKeyPrefix, StringComparison.Ordinal);

    /// <summary>
    /// True when an href found in the rendered e-mail is rewritten to a click-tracking URL: an absolute http(s) URL (≤ 2000 chars, no
    /// user-info) that is not the unsubscribe link and not one of the CRM's own public URLs (unsubscribe, already tracked links, pixel).
    /// mailto:, tel:, anchors and relative links are never rewritten.
    /// </summary>
    public static bool IsTrackable(string url, string publicBaseUrl, string? unsubscribeUrl)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Contains("{{", StringComparison.Ordinal)) return false;
        if (CampaignLinkBuilder.ParseDestination(url) is null) return false;
        if (unsubscribeUrl is not null && string.Equals(url, unsubscribeUrl, StringComparison.Ordinal)) return false;
        var ownPublic = publicBaseUrl.TrimEnd('/') + "/api/public/";
        return !url.StartsWith(ownPublic, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Static hrefs of a template (no placeholder) that will be tracked automatically; used to register them as campaign links when the
    /// campaign is scheduled. Hrefs containing placeholders are registered when the message is rendered for a recipient.
    /// </summary>
    public static IReadOnlyList<string> StaticTrackableUrls(string templateBody, string publicBaseUrl) =>
        HtmlLinkRewriter.FindHrefs(templateBody).Select(h => h.Url).Where(u => IsTrackable(u, publicBaseUrl, null)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Hrefs of a template that cannot be tracked (relative or malformed links); mailto:, tel:, anchors and placeholders are fine.</summary>
    public static IReadOnlyList<string> UntrackableHrefs(string templateBody) =>
        HtmlLinkRewriter.FindHrefs(templateBody).Select(h => h.Url)
            .Where(u => u.Length > 0 && !u.Contains("{{", StringComparison.Ordinal) && !u.StartsWith('#')
                        && !u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)
                        && !u.StartsWith("sms:", StringComparison.OrdinalIgnoreCase)
                        && CampaignLinkBuilder.ParseDestination(u) is null)
            .Distinct(StringComparer.Ordinal).ToList();
}
