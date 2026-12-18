using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace XFlow.Crm.Core.Marketing;

/// <summary>
/// Finds and rewrites the <c>href</c> attributes of <c>&lt;a&gt;</c> / <c>&lt;area&gt;</c> tags of an HTML e-mail body without re-serialising the
/// document: a small tokenizer walks tags and attributes (double-quoted, single-quoted and unquoted values, '&gt;' inside quoted values,
/// comments, script/style contents) and only the value span of each href is replaced, so every other byte of the body stays as written.
/// <para>
/// Ordinary comments are skipped. Downlevel-hidden conditional comments (<c>&lt;!--[if mso]&gt; … &lt;![endif]--&gt;</c>, read by Outlook only) are
/// scanned like normal markup: there the hrefs of <c>a</c>, <c>area</c> and VML elements (<c>v:roundrect</c>, <c>v:rect</c>, …, the "bulletproof
/// button" pattern) are found too. Conditionals may nest; one without a closing <c>&lt;![endif]--&gt;</c> is treated as an ordinary comment.
/// Downlevel-revealed markers (<c>&lt;!--[if !mso]&gt;&lt;!--&gt;</c> … <c>&lt;!--&lt;![endif]--&gt;</c>) are plain comments around normal markup.
/// </para>
/// </summary>
public static class HtmlLinkRewriter
{
    /// <summary>One href attribute: the span of its raw value in the HTML, the quote character ('\0' = unquoted), the HTML-decoded URL and
    /// whether it sits inside a downlevel-hidden conditional comment.</summary>
    public sealed record Href(int ValueStart, int ValueLength, char Quote, string Url, bool InConditionalComment = false);

    private const string EndIf = "<![endif]-->";

    public static IReadOnlyList<Href> FindHrefs(string html)
    {
        var result = new List<Href>();
        if (string.IsNullOrEmpty(html)) return result;
        Scan(html, result, null);
        return result;
    }

    /// <summary>[start, end) spans of every comment (ordinary or conditional, including the markup inside a conditional).</summary>
    public static IReadOnlyList<(int Start, int End)> CommentSpans(string html)
    {
        var spans = new List<(int Start, int End)>();
        if (!string.IsNullOrEmpty(html)) Scan(html, null, spans);
        return spans;
    }

    private static void Scan(string html, List<Href>? hrefs, List<(int Start, int End)>? comments)
    {
        var i = 0;
        var n = html.Length;
        var open = new Stack<int>();   // start index of each conditional comment we are inside
        while (i < n)
        {
            var lt = html.IndexOf('<', i);
            if (lt < 0 || lt + 1 >= n) break;
            if (string.CompareOrdinal(html, lt, "<!--", 0, 4) == 0)
            {
                var cond = ConditionalOpenEnd(html, lt);
                if (cond > 0)
                {
                    if (StartsWith(html, cond, "<!-->") || StartsWith(html, cond, "<!-- -->"))
                    {
                        // downlevel-revealed opener <!--[if !mso]><!--> : an ordinary comment, the markup after it is normal HTML
                        var e = html.IndexOf("-->", cond, StringComparison.Ordinal) + 3;
                        comments?.Add((lt, e));
                        i = e;
                        continue;
                    }
                    if (HasMatchingEndIf(html, cond))
                    {
                        open.Push(lt);
                        i = cond;
                        continue;
                    }
                }
                var end = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                var after = end < 0 ? n : end + 3;
                comments?.Add((lt, after));
                i = after;
                continue;
            }
            if (open.Count > 0 && StartsWith(html, lt, EndIf))
            {
                var start = open.Pop();
                i = lt + EndIf.Length;
                if (open.Count == 0) comments?.Add((start, i));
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
            var inConditional = open.Count > 0;
            var isLink = tagName.Equals("a", StringComparison.OrdinalIgnoreCase) || tagName.Equals("area", StringComparison.OrdinalIgnoreCase)
                         || (inConditional && tagName.StartsWith("v:", StringComparison.OrdinalIgnoreCase));
            p = ParseAttributes(html, p, isLink ? hrefs : null, inConditional);
            i = p;
            if (tagName.Equals("script", StringComparison.OrdinalIgnoreCase) || tagName.Equals("style", StringComparison.OrdinalIgnoreCase))
            {
                var close = html.IndexOf("</" + tagName, i, StringComparison.OrdinalIgnoreCase);
                i = close < 0 ? n : close;
            }
        }
        // an unterminated conditional cannot occur (checked when it opened); nothing left open to report
    }

    private static bool StartsWith(string html, int at, string token) =>
        at + token.Length <= html.Length && string.Compare(html, at, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>At "&lt;!--[if …]&gt;": the index after "]&gt;"; otherwise -1.</summary>
    private static int ConditionalOpenEnd(string html, int lt)
    {
        var p = lt + 4;
        if (!StartsWith(html, p, "[if") || p + 3 >= html.Length || !(char.IsWhiteSpace(html[p + 3]) || html[p + 3] == '!')) return -1;
        var close = html.IndexOf("]>", p + 3, StringComparison.Ordinal);
        if (close < 0) return -1;
        // the condition itself never contains markup or a comment end
        var condition = html.AsSpan(p, close - p);
        if (condition.IndexOfAny('<', '>') >= 0 || condition.Contains("--".AsSpan(), StringComparison.Ordinal)) return -1;
        return close + 2;
    }

    /// <summary>True when the conditional whose content starts at <paramref name="from"/> is closed (nested conditionals balanced).</summary>
    private static bool HasMatchingEndIf(string html, int from)
    {
        var depth = 1;
        var i = from;
        while (i < html.Length)
        {
            var lt = html.IndexOf('<', i);
            if (lt < 0) return false;
            if (StartsWith(html, lt, EndIf))
            {
                if (--depth == 0) return true;
                i = lt + EndIf.Length;
                continue;
            }
            if (StartsWith(html, lt, "<!--"))
            {
                var c = ConditionalOpenEnd(html, lt);
                if (c > 0 && !StartsWith(html, c, "<!-->") && !StartsWith(html, c, "<!-- -->")) { depth++; i = c; continue; }
                var e = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                if (e < 0) return false;
                i = e + 3;
                continue;
            }
            i = lt + 1;
        }
        return false;
    }

    /// <summary>Parses the attributes of a start tag from <paramref name="p"/> (just after the tag name); returns the index after '&gt;'.</summary>
    private static int ParseAttributes(string html, int p, List<Href>? hrefs, bool inConditional)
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
                hrefs.Add(new Href(valueStart, valueEnd - valueStart, quote, WebUtility.HtmlDecode(html[valueStart..valueEnd]).Trim(), inConditional));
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
    /// Adds the 1×1 open pixel before the last &lt;/body&gt; that is not inside a comment (appended when there is none), unless the body already
    /// contains the pixel URL. It is therefore never placed inside a conditional comment (it would only load in Outlook).
    /// </summary>
    public static string InjectOpenPixel(string html, string pixelUrl)
    {
        if (html.Contains(pixelUrl, StringComparison.Ordinal) || html.Contains(EncodeAttribute(pixelUrl), StringComparison.Ordinal)) return html;
        var img = $"<img src=\"{EncodeAttribute(pixelUrl)}\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block;border:0;width:1px;height:1px\">";
        var comments = CommentSpans(html);
        var body = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        while (body >= 0 && comments.Any(c => body >= c.Start && body < c.End))
            body = body == 0 ? -1 : html.LastIndexOf("</body", body - 1, StringComparison.OrdinalIgnoreCase);
        if (body >= 0) return html.Insert(body, img);
        // no </body> outside comments: append, after an unterminated comment would swallow it otherwise
        var open = comments.Count > 0 && comments[^1].End >= html.Length && !html.EndsWith("-->", StringComparison.Ordinal);
        return open ? html + "-->" + img : html + img;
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
