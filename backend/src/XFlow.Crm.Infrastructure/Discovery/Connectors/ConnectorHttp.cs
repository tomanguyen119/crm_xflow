using System.Globalization;
using System.Text.Json;
using XFlow.Crm.Core.Discovery;

namespace XFlow.Crm.Infrastructure.Discovery.Connectors;

/// <summary>Helpers shared by the HTTP API connectors (JSON paths, provider error messages, base URL checks).</summary>
internal static class ConnectorHttp
{
    /// <summary>Follows a dot path ("data.items", "result.0.name"); empty path = the element itself.</summary>
    public static JsonElement? Path(JsonElement e, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return e;
        var cur = e;
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (cur.ValueKind == JsonValueKind.Object && cur.TryGetProperty(part, out var next)) cur = next;
            else if (cur.ValueKind == JsonValueKind.Array && int.TryParse(part, out var i) && i >= 0 && i < cur.GetArrayLength()) cur = cur[i];
            else return null;
        }
        return cur;
    }

    /// <summary>String value at a path (numbers are converted invariantly); null when missing or blank.</summary>
    public static string? Str(JsonElement e, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var v = Path(e, path);
        if (v is not { } x) return null;
        var s = x.ValueKind switch
        {
            JsonValueKind.String => x.GetString(),
            JsonValueKind.Number => x.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    public static int? Int(JsonElement e, string? path) =>
        Str(e, path) is { } s && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 && d <= int.MaxValue ? (int)d : null;

    /// <summary>Best-effort error text from common provider error shapes ({error:{message}}, {error:"..."}, {message}, {desc}, {errors:[{message}]}).</summary>
    public static string? ErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            return Str(r, "error.message") ?? Str(r, "error.detail") ?? Str(r, "error") ?? Str(r, "message") ?? Str(r, "desc")
                   ?? Str(r, "errors.0.message") ?? Str(r, "detail") ?? Str(r, "title");
        }
        catch (JsonException)
        {
            return body.Length <= 200 ? body.Trim() : body[..200].Trim();
        }
    }

    /// <summary>Returns null when the base URL is an absolute https URL (http allowed only for localhost), else a reason.</summary>
    public static string? CheckBaseUrl(string? baseUrl, string label)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return $"{label} (config 'baseUrl') is not configured.";
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "https" && !(u.Scheme == "http" && u.IsLoopback)))
            return $"{label} must be an absolute https:// URL.";
        return null;
    }

    public static string Combine(string baseUrl, string path) => baseUrl.TrimEnd('/') + "/" + path.TrimStart('/');

    /// <summary>Replaces {name} placeholders with URL-encoded values.</summary>
    public static string Fill(string template, IReadOnlyDictionary<string, string?> values)
    {
        var s = template;
        foreach (var (k, v) in values) s = s.Replace("{" + k + "}", Uri.EscapeDataString(v ?? ""), StringComparison.OrdinalIgnoreCase);
        return s;
    }

    public static async Task<(int Status, string Body)> SendAsync(HttpClient client, HttpRequestMessage req, string sourceCode, string providerLabel, CancellationToken ct)
    {
        HttpResponseMessage res;
        try
        {
            res = await client.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new DiscoverySourceException(sourceCode, $"{providerLabel} is unreachable: {ex.Message}", ex);
        }
        using (res)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            return ((int)res.StatusCode, body);
        }
    }

    public static DiscoverySourceException HttpError(string sourceCode, string providerLabel, int status, string body)
    {
        var msg = ErrorMessage(body) ?? "request failed";
        var hint = status switch
        {
            401 or 403 => " (kiểm tra API key / quyền truy cập)",
            429 => " (vượt hạn mức của nhà cung cấp)",
            _ => "",
        };
        return new DiscoverySourceException(sourceCode, $"{providerLabel} error {status}: {msg}{hint}", httpStatus: status);
    }
}
