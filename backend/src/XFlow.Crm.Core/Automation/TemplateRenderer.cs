using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XFlow.Crm.Core.Automation;

/// <summary>Renders {{path.to.value}} placeholders from a JSON-like context. HTML-encodes values when requested.</summary>
public static partial class TemplateRenderer
{
    public static string Render(string template, IReadOnlyDictionary<string, object?> context, bool htmlEncode = false) =>
        PlaceholderRegex().Replace(template, m =>
        {
            var value = Resolve(context, m.Groups[1].Value.Trim());
            var s = Format(value);
            return htmlEncode ? WebUtility.HtmlEncode(s) : s;
        });

    public static object? Resolve(IReadOnlyDictionary<string, object?> context, string path)
    {
        var parts = path.Split('.');
        object? current = context;
        foreach (var p in parts)
        {
            current = current switch
            {
                IReadOnlyDictionary<string, object?> d => d.TryGetValue(p, out var v) ? v : FindCaseInsensitive(d, p),
                IDictionary<string, object?> d2 => d2.TryGetValue(p, out var v2) ? v2 : null,
                JsonElement { ValueKind: JsonValueKind.Object } je => je.TryGetProperty(p, out var jp) ? jp : null,
                _ => null
            };
            if (current is null) return null;
        }
        return current;
    }

    private static object? FindCaseInsensitive(IReadOnlyDictionary<string, object?> d, string key) =>
        d.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    public static string Format(object? value) => value switch
    {
        null => "",
        decimal dec => dec.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")),
        DateTime dt => dt.ToString("dd/MM/yyyy HH:mm"),
        JsonElement { ValueKind: JsonValueKind.String } je => je.GetString() ?? "",
        JsonElement je => je.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : je.GetRawText(),
        _ => value.ToString() ?? ""
    };

    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}")] private static partial Regex PlaceholderRegex();
}
