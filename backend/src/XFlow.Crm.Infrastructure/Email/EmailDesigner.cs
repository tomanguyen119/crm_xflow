using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Email;

/// <summary>Output of the designer: responsive table-based HTML, the plain-text alternative and the normalised design JSON.</summary>
public sealed record DesignRenderResult(string Html, string Text, string DesignJson);

public sealed record MergeField(string Key, string Group, string LabelVi, string LabelEn);

/// <summary>
/// Block-based email designer. A design is JSON:
/// {"version":1,"settings":{...},"blocks":[{"type":"header"|"text"|"image"|"button"|"columns"|"divider"|"spacer"|"footer", ...}]}.
/// The footer block is mandatory, last, and always carries the {{unsubscribeUrl}} link. Text is escaped; merge fields use the
/// template syntax {{field}} and are filled at send time (values HTML-escaped by the message renderer).
/// Text formatting: blank line = new paragraph, **bold**, [label](url).
/// </summary>
public static partial class EmailDesigner
{
    public const int MaxBlocks = 60;
    private static readonly JsonSerializerOptions StoreJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly string[] BlockTypes = { "header", "text", "image", "button", "columns", "divider", "spacer", "footer" };
    private static readonly string[] ColumnBlockTypes = { "text", "image", "button", "divider", "spacer" };

    public static readonly IReadOnlyList<MergeField> MergeFields = new MergeField[]
    {
        new("fullName", "contact", "Họ tên người nhận", "Recipient full name"),
        new("email", "contact", "Email người nhận", "Recipient email"),
        new("phone", "contact", "Số điện thoại", "Phone"),
        new("companyName", "contact", "Tên công ty", "Company name"),
        new("customerName", "customer", "Tên khách hàng", "Customer name"),
        new("leadCode", "contact", "Mã lead", "Lead code"),
        new("productName", "contact", "Sản phẩm quan tâm", "Product of interest"),
        new("opportunityName", "sales", "Tên cơ hội", "Opportunity name"),
        new("quotationCode", "sales", "Mã báo giá", "Quotation code"),
        new("quotationTitle", "sales", "Tiêu đề báo giá", "Quotation title"),
        new("totalAmount", "sales", "Tổng giá trị báo giá", "Quotation total"),
        new("validUntil", "sales", "Hiệu lực báo giá đến", "Quotation valid until"),
        new("contractCode", "sales", "Số hợp đồng", "Contract number"),
        new("contractTitle", "sales", "Tên hợp đồng", "Contract title"),
        new("maintenanceEndDate", "sales", "Ngày hết hạn bảo trì", "Maintenance end date"),
        new("daysRemaining", "sales", "Số ngày còn lại", "Days remaining"),
        new("installmentName", "payment", "Đợt thanh toán", "Installment"),
        new("amount", "payment", "Số tiền", "Amount"),
        new("remainingAmount", "payment", "Số tiền còn phải trả", "Remaining amount"),
        new("currency", "payment", "Tiền tệ", "Currency"),
        new("dueDate", "payment", "Hạn thanh toán", "Due date"),
        new("projectName", "project", "Tên dự án", "Project name"),
        new("projectCode", "project", "Mã dự án", "Project code"),
        new("taskTitle", "task", "Tiêu đề lịch hẹn / công việc", "Appointment / task title"),
        new("dueAt", "task", "Thời gian hẹn", "Appointment time"),
        new("campaignName", "campaign", "Tên chiến dịch", "Campaign name"),
        new("unsubscribeUrl", "system", "Link hủy đăng ký", "Unsubscribe link"),
    };

    [GeneratedRegex(@"^#[0-9a-fA-F]{3}([0-9a-fA-F]{3})?$")] private static partial Regex ColorRegex();
    [GeneratedRegex(@"\{\{\s*[a-zA-Z0-9_.]+\s*\}\}")] private static partial Regex PlaceholderRegex();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex BoldRegex();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex LinkRegex();

    private sealed class Ctx
    {
        public string Bg = "#f4f5f7", Content = "#ffffff", Text = "#1f2937", Link = "#2563eb", Font = "Arial, Helvetica, sans-serif";
        public int Width = 600;
        public string? Preheader;
        public readonly Dictionary<string, string[]> Errors = new();
        public void Err(string path, string msg) => Errors[path] = new[] { msg };
    }

    /// <summary>Validates and renders a design. Throws <see cref="ValidationException"/> with per-block errors.</summary>
    public static DesignRenderResult Render(JsonElement design, string language = "vi")
    {
        var ctx = new Ctx();
        if (design.ValueKind != JsonValueKind.Object) throw ValidationException.For("design", "Design must be a JSON object");
        if (design.TryGetProperty("settings", out var st) && st.ValueKind == JsonValueKind.Object)
        {
            ctx.Bg = Color(ctx, "settings.backgroundColor", Str(st, "backgroundColor"), ctx.Bg);
            ctx.Content = Color(ctx, "settings.contentColor", Str(st, "contentColor"), ctx.Content);
            ctx.Text = Color(ctx, "settings.textColor", Str(st, "textColor"), ctx.Text);
            ctx.Link = Color(ctx, "settings.linkColor", Str(st, "linkColor"), ctx.Link);
            ctx.Font = Str(st, "fontFamily") switch
            {
                "serif" => "Georgia, 'Times New Roman', serif",
                "verdana" => "Verdana, Geneva, sans-serif",
                "tahoma" => "Tahoma, Geneva, sans-serif",
                _ => ctx.Font
            };
            ctx.Preheader = Str(st, "preheader") is { Length: > 0 } ph ? ph.Trim() : null;
            if (ctx.Preheader is { Length: > 200 }) ctx.Err("settings.preheader", "Preheader is too long (max 200)");
        }
        if (!design.TryGetProperty("blocks", out var blocks) || blocks.ValueKind != JsonValueKind.Array || blocks.GetArrayLength() == 0)
            throw ValidationException.For("design.blocks", "Add at least one block");
        var list = blocks.EnumerateArray().ToList();
        if (list.Count > MaxBlocks) ctx.Err("design.blocks", $"At most {MaxBlocks} blocks");
        var footers = list.Select((b, i) => (b, i)).Where(x => Str(x.b, "type") == "footer").ToList();
        if (footers.Count == 0) ctx.Err("design.footer", "The footer block with the unsubscribe link is mandatory");
        else if (footers.Count > 1 || footers[0].i != list.Count - 1) ctx.Err("design.footer", "Exactly one footer block, as the last block");

        var html = new StringBuilder();
        var text = new StringBuilder();
        for (var i = 0; i < list.Count; i++) RenderBlock(ctx, list[i], $"blocks[{i}]", html, text, top: true, language);
        if (ctx.Errors.Count > 0) throw new ValidationException("The email design is invalid", ctx.Errors);

        var doc = Wrap(ctx, html.ToString(), language);
        var plain = Regex.Replace(text.ToString().Trim(), "\n{3,}", "\n\n");
        return new DesignRenderResult(doc, plain, JsonSerializer.Serialize(design, StoreJson));
    }

    private static string Wrap(Ctx c, string rows, string lang)
    {
        var pre = c.Preheader is null ? "" :
            $"<div style=\"display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:{c.Bg}\">{Esc(c.Preheader)}</div>";
        return "<!DOCTYPE html>\n<html lang=\"" + (lang == "en" ? "en" : "vi") + "\" xmlns=\"http://www.w3.org/1999/xhtml\"><head><meta charset=\"utf-8\">" +
               "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"x-apple-disable-message-reformatting\">" +
               "<meta name=\"format-detection\" content=\"telephone=no,address=no,email=no,date=no\"><title></title>" +
               $"<style>body{{margin:0;padding:0;}}table{{border-collapse:collapse;}}img{{border:0;outline:none;text-decoration:none;}}a{{color:{c.Link};}}" +
               $"@media only screen and (max-width:{c.Width + 20}px){{.xf-container{{width:100%!important;}}.xf-col{{display:block!important;width:100%!important;max-width:100%!important;}}" +
               ".xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head>" +
               $"<body style=\"margin:0;padding:0;background-color:{c.Bg};\">{pre}" +
               $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"background-color:{c.Bg};\"><tr><td align=\"center\" style=\"padding:24px 8px;\">" +
               $"<table role=\"presentation\" class=\"xf-container\" width=\"{c.Width}\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"width:{c.Width}px;max-width:{c.Width}px;background-color:{c.Content};font-family:{c.Font};color:{c.Text};\">" +
               rows + "</table></td></tr></table></body></html>";
    }

    private static void RenderBlock(Ctx c, JsonElement b, string path, StringBuilder html, StringBuilder text, bool top, string lang)
    {
        if (b.ValueKind != JsonValueKind.Object) { c.Err(path, "Block must be an object"); return; }
        var type = Str(b, "type");
        if (type is null || !BlockTypes.Contains(type)) { c.Err(path + ".type", "Unknown block type"); return; }
        if (!top && !ColumnBlockTypes.Contains(type)) { c.Err(path + ".type", "Columns may only contain text, image, button, divider and spacer blocks"); return; }
        var align = Str(b, "align") switch { "center" => "center", "right" => "right", _ => "left" };
        string Row(string inner, string padding = "16px 32px") => top
            ? $"<tr><td class=\"xf-pad\" align=\"{align}\" style=\"padding:{padding};\">{inner}</td></tr>"
            : $"<div style=\"padding:8px 0;text-align:{align};\">{inner}</div>";

        switch (type)
        {
            case "header":
            {
                var title = Str(b, "title")?.Trim();
                var logo = Str(b, "logoUrl")?.Trim();
                if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(logo)) c.Err(path + ".title", "Header needs a title or a logo");
                if (!string.IsNullOrEmpty(logo)) Url(c, path + ".logoUrl", logo, image: true);
                var bg = Color(c, path + ".backgroundColor", Str(b, "backgroundColor"), "#1d4ed8");
                var fg = Color(c, path + ".textColor", Str(b, "textColor"), "#ffffff");
                var inner = new StringBuilder();
                if (!string.IsNullOrEmpty(logo))
                    inner.Append($"<img src=\"{Attr(logo)}\" alt=\"{Attr(Str(b, "logoAlt") ?? title ?? "")}\" height=\"40\" style=\"display:inline-block;height:40px;width:auto;border:0;\">");
                if (!string.IsNullOrEmpty(title))
                    inner.Append($"<div style=\"font-size:22px;line-height:30px;font-weight:bold;color:{fg};{(logo is { Length: > 0 } ? "margin-top:8px;" : "")}\">{Esc(title)}</div>");
                html.Append($"<tr><td class=\"xf-pad\" align=\"{align}\" style=\"padding:24px 32px;background-color:{bg};\">{inner}</td></tr>");
                if (!string.IsNullOrEmpty(title)) text.Append(title).Append("\n\n");
                break;
            }
            case "text":
            {
                var t = Str(b, "text") ?? "";
                if (string.IsNullOrWhiteSpace(t)) c.Err(path + ".text", "Text is empty");
                if (t.Length > 10000) c.Err(path + ".text", "Text is too long (max 10000)");
                var size = Int(b, "fontSize") is { } fs && fs is >= 11 and <= 32 ? fs : 15;
                var color = Color(c, path + ".color", Str(b, "color"), c.Text);
                var paragraphs = Regex.Split(t.Replace("\r\n", "\n").Trim(), @"\n\s*\n");
                var inner = string.Concat(paragraphs.Select(p =>
                    $"<p style=\"margin:0 0 12px 0;font-size:{size}px;line-height:{Math.Round(size * 1.6)}px;color:{color};\">{Inline(c, path + ".text", p, color)}</p>"));
                html.Append(Row(inner));
                text.Append(PlainInline(t.Trim())).Append("\n\n");
                break;
            }
            case "image":
            {
                var src = Str(b, "src")?.Trim() ?? "";
                if (src.Length == 0) c.Err(path + ".src", "Image URL is required"); else Url(c, path + ".src", src, image: true);
                var href = Str(b, "href")?.Trim();
                if (!string.IsNullOrEmpty(href)) Url(c, path + ".href", href, image: false);
                var max = top ? c.Width : c.Width / 2;
                var w = Int(b, "width") is { } iw && iw is >= 20 && iw <= max ? iw : max - (top ? 64 : 16);
                var alt = Str(b, "alt") ?? "";
                var img = $"<img class=\"xf-img\" src=\"{Attr(src)}\" alt=\"{Attr(alt)}\" width=\"{w}\" style=\"display:block;width:{w}px;max-width:100%;height:auto;border:0;{(align == "center" ? "margin:0 auto;" : align == "right" ? "margin-left:auto;" : "")}\">";
                html.Append(Row(string.IsNullOrEmpty(href) ? img : $"<a href=\"{Attr(href)}\" target=\"_blank\">{img}</a>"));
                if (alt.Length > 0) text.Append('[').Append(alt).Append(']').Append(string.IsNullOrEmpty(href) ? "" : $" {href}").Append("\n\n");
                break;
            }
            case "button":
            {
                var label = Str(b, "label")?.Trim() ?? "";
                var href = Str(b, "href")?.Trim() ?? "";
                if (label.Length == 0) c.Err(path + ".label", "Button label is required");
                if (label.Length > 100) c.Err(path + ".label", "Button label is too long (max 100)");
                if (href.Length == 0) c.Err(path + ".href", "Button link is required"); else Url(c, path + ".href", href, image: false);
                var bg = Color(c, path + ".backgroundColor", Str(b, "backgroundColor"), "#2563eb");
                var fg = Color(c, path + ".textColor", Str(b, "textColor"), "#ffffff");
                var btn = $"<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"display:inline-table;\"><tr><td align=\"center\" bgcolor=\"{bg}\" style=\"border-radius:6px;background-color:{bg};\">" +
                          $"<a href=\"{Attr(href)}\" target=\"_blank\" style=\"display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:{fg};text-decoration:none;border-radius:6px;\">{Esc(label)}</a></td></tr></table>";
                html.Append(Row(btn));
                text.Append(label).Append(": ").Append(href).Append("\n\n");
                break;
            }
            case "columns":
            {
                if (!b.TryGetProperty("columns", out var cols) || cols.ValueKind != JsonValueKind.Array || cols.GetArrayLength() is < 2 or > 3)
                { c.Err(path + ".columns", "Columns block needs 2 or 3 columns"); break; }
                var n = cols.GetArrayLength();
                var pct = 100 / n;
                var cells = new StringBuilder();
                var ci = 0;
                foreach (var col in cols.EnumerateArray())
                {
                    var inner = new StringBuilder();
                    if (col.ValueKind == JsonValueKind.Object && col.TryGetProperty("blocks", out var cb) && cb.ValueKind == JsonValueKind.Array)
                    {
                        var bi = 0;
                        foreach (var x in cb.EnumerateArray()) RenderBlock(c, x, $"{path}.columns[{ci}].blocks[{bi++}]", inner, text, top: false, lang);
                    }
                    cells.Append($"<td class=\"xf-col\" width=\"{pct}%\" valign=\"top\" style=\"width:{pct}%;padding:0 8px;\">{inner}</td>");
                    ci++;
                }
                html.Append($"<tr><td class=\"xf-pad\" style=\"padding:8px 24px;\"><table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr>{cells}</tr></table></td></tr>");
                break;
            }
            case "divider":
            {
                var color = Color(c, path + ".color", Str(b, "color"), "#e5e7eb");
                var line = $"<div style=\"border-top:1px solid {color};font-size:1px;line-height:1px;\">&nbsp;</div>";
                html.Append(top ? $"<tr><td class=\"xf-pad\" style=\"padding:8px 32px;\">{line}</td></tr>" : line);
                text.Append("----------\n\n");
                break;
            }
            case "spacer":
            {
                var h = Int(b, "height") is { } sh && sh is >= 4 and <= 120 ? sh : 24;
                html.Append(top ? $"<tr><td style=\"height:{h}px;line-height:{h}px;font-size:1px;\">&nbsp;</td></tr>" : $"<div style=\"height:{h}px;line-height:{h}px;font-size:1px;\">&nbsp;</div>");
                break;
            }
            case "footer":
            {
                var t = Str(b, "text")?.Trim() ?? "";
                if (t.Length > 2000) c.Err(path + ".text", "Footer text is too long (max 2000)");
                var label = Str(b, "unsubscribeLabel")?.Trim();
                if (string.IsNullOrEmpty(label)) label = lang == "en" ? "Unsubscribe" : "Hủy đăng ký nhận email";
                var bg = Color(c, path + ".backgroundColor", Str(b, "backgroundColor"), "#f9fafb");
                var lines = string.IsNullOrEmpty(t) ? "" : string.Join("<br>", t.Replace("\r\n", "\n").Split('\n').Select(l => Inline(c, path + ".text", l, "#6b7280")));
                html.Append($"<tr><td class=\"xf-pad\" align=\"center\" style=\"padding:20px 32px;background-color:{bg};font-size:12px;line-height:18px;color:#6b7280;\">" +
                            (lines.Length > 0 ? $"<p style=\"margin:0 0 8px 0;\">{lines}</p>" : "") +
                            $"<p style=\"margin:0;\"><a href=\"{{{{unsubscribeUrl}}}}\" target=\"_blank\" style=\"color:#6b7280;text-decoration:underline;\">{Esc(label)}</a></p></td></tr>");
                text.Append("----------\n");
                if (t.Length > 0) text.Append(PlainInline(t)).Append('\n');
                text.Append(label).Append(": {{unsubscribeUrl}}\n");
                break;
            }
        }
    }

    /// <summary>Escapes text and applies **bold** and [label](url) (URL validated); placeholders are kept as-is.</summary>
    private static string Inline(Ctx c, string path, string s, string color)
    {
        var links = new List<string>();
        var withTokens = LinkRegex().Replace(s, m =>
        {
            var url = m.Groups[2].Value;
            Url(c, path, url, image: false);
            links.Add($"<a href=\"{Attr(url)}\" target=\"_blank\" style=\"color:{c.Link};text-decoration:underline;\">{Esc(m.Groups[1].Value)}</a>");
            return $"\u0001{links.Count - 1}\u0001";
        });
        var esc = Esc(withTokens);
        esc = BoldRegex().Replace(esc, "<strong>$1</strong>");
        esc = esc.Replace("\n", "<br>");
        return Regex.Replace(esc, "\u0001(\\d+)\u0001", m => links[int.Parse(m.Groups[1].Value)]);
    }

    private static string PlainInline(string s) => LinkRegex().Replace(BoldRegex().Replace(s, "$1"), "$1 ($2)");

    private static void Url(Ctx c, string path, string url, bool image)
    {
        if (url.Length > 2000) { c.Err(path, "URL is too long"); return; }
        if (PlaceholderRegex().Match(url) is { Success: true, Index: 0 } m && m.Length == url.Length) return; // e.g. {{link.demo}}
        var probe = PlaceholderRegex().Replace(url, "x");
        if (!Uri.TryCreate(probe, UriKind.Absolute, out var u)
            || !(u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp || (!image && u.Scheme == Uri.UriSchemeMailto) || (!image && u.Scheme == "tel")))
            c.Err(path, image ? "Image URL must be an absolute http(s) URL" : "Link must be an absolute http(s), mailto: or tel: URL, or a merge field such as {{link.demo}}");
    }

    private static string Color(Ctx c, string path, string? v, string fallback)
    {
        if (string.IsNullOrWhiteSpace(v)) return fallback;
        if (!ColorRegex().IsMatch(v.Trim())) { c.Err(path, "Colour must be #rgb or #rrggbb"); return fallback; }
        return v.Trim();
    }

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    private static string Attr(string s) => Esc(s).Replace("'", "&#39;");

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
}
