using System.Text.Json;
using System.Text.Json.Serialization;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Sales;

/// <summary>Runtime options of the Sales module (bound from configuration in SalesModule).</summary>
public sealed class SalesOptions
{
    /// <summary>Sales:QuotationAutoApproveBelow – quotations with a total below this amount are approved on submit. 0 = always require approval.</summary>
    public decimal QuotationAutoApproveBelow { get; set; }
    /// <summary>Payments:BankWebhookSecret – HMAC secret shared with the bank connector. Empty = webhook disabled.</summary>
    public string? BankWebhookSecret { get; set; }
    /// <summary>Sales:CompanyName etc. – seller details printed on quotation PDFs (from configuration, never hardcoded).</summary>
    public string? CompanyName { get; set; }
    public string? CompanyAddress { get; set; }
    public string? CompanyTaxCode { get; set; }
    public string? CompanyPhone { get; set; }
    public string? CompanyEmail { get; set; }
    /// <summary>ESign:CallbackSecret – HMAC secret of e-signature status callbacks. Empty = callback endpoint disabled (503).</summary>
    public string? ESignCallbackSecret { get; set; }
}

/// <summary>Base for DTOs carrying an optimistic concurrency token.</summary>
public abstract class VersionedDto
{
    [JsonIgnore] public byte[]? RowVersionRaw { get; set; }
    public string? RowVersion => RowVersionRaw is null ? null : Convert.ToBase64String(RowVersionRaw);
}

internal static class RowVersions
{
    public static byte[] Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw ValidationException.For("rowVersion", "rowVersion is required.");
        try { return Convert.FromBase64String(value); }
        catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion is not valid base64."); }
    }
}

/// <summary>Collects field errors and throws a single ValidationException.</summary>
internal sealed class Validator
{
    private readonly Dictionary<string, List<string>> _errors = new();

    public Validator Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var l)) _errors[field] = l = new List<string>();
        l.Add(message);
        return this;
    }

    public Validator Required(string field, string? value, int maxLength = int.MaxValue)
    {
        if (string.IsNullOrWhiteSpace(value)) Add(field, $"{field} is required.");
        else if (value.Length > maxLength) Add(field, $"{field} must be at most {maxLength} characters.");
        return this;
    }

    public Validator Max(string field, string? value, int maxLength)
    {
        if (value is not null && value.Length > maxLength) Add(field, $"{field} must be at most {maxLength} characters.");
        return this;
    }

    public Validator OneOf(string field, string? value, IEnumerable<string> allowed, bool required = true)
    {
        if (value is null) { if (required) Add(field, $"{field} is required."); }
        else if (!allowed.Contains(value)) Add(field, $"{field} must be one of: {string.Join(", ", allowed)}.");
        return this;
    }

    public Validator Percent(string field, decimal? value)
    {
        if (value is < 0 or > 100) Add(field, $"{field} must be within 0..100.");
        return this;
    }

    public Validator When(bool condition, string field, string message) => condition ? Add(field, message) : this;

    public bool IsValid => _errors.Count == 0;

    public void ThrowIfInvalid()
    {
        if (_errors.Count == 0) return;
        throw new ValidationException("One or more validation errors occurred.",
            _errors.ToDictionary(k => k.Key, v => v.Value.ToArray()));
    }
}

internal static class SqlSort
{
    /// <summary>Whitelisted ORDER BY clause (column names never come from user input).</summary>
    public static string OrderBy(PageRequest p, IReadOnlyDictionary<string, string> columns, string defaultColumn)
    {
        var col = p.SortBy is not null && columns.TryGetValue(p.SortBy.ToLowerInvariant(), out var c) ? c : defaultColumn;
        return $"ORDER BY {col} {(p.SortDesc ? "DESC" : "ASC")}";
    }

    public static string Like(string? search) => "%" + (search ?? "").Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
}

internal static class JsonText
{
    public static string? Normalize(JsonElement? value, string field)
    {
        if (value is null || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (value.Value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
            throw ValidationException.For(field, $"{field} must be a JSON array or object.");
        return value.Value.GetRawText();
    }

    public static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
