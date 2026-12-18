using System.Globalization;
using System.Text.Json;

namespace XFlow.Crm.Core.Automation;

/// <summary>
/// Evaluates a workflow condition node: <c>{"field":"lead.grade","op":"in","value":["HOT","WARM"]}</c>.
/// Ops: eq, neq, in, gt, gte, lt, lte, contains, exists, not_exists. String comparison is case-insensitive;
/// numeric/date comparison is used when both sides parse.
/// </summary>
public static class ConditionEvaluator
{
    public static readonly string[] Ops = { "eq", "neq", "in", "gt", "gte", "lt", "lte", "contains", "exists", "not_exists" };

    public static bool Evaluate(IReadOnlyDictionary<string, object?> context, string field, string op, JsonElement? value)
        => Evaluate(TemplateRenderer.Resolve(context, field), op, value);

    public static bool Evaluate(object? actual, string op, JsonElement? value)
    {
        var a = Normalize(actual);
        switch (op)
        {
            case "exists": return !IsEmpty(a);
            case "not_exists": return IsEmpty(a);
            case "eq": return EqualsLoose(a, value is null ? null : Normalize(value.Value));
            case "neq": return !EqualsLoose(a, value is null ? null : Normalize(value.Value));
            case "in":
                if (value is not { ValueKind: JsonValueKind.Array } arr)
                    return value is not null && EqualsLoose(a, Normalize(value.Value));
                return arr.EnumerateArray().Any(e => EqualsLoose(a, Normalize(e)));
            case "contains":
                if (a is null || value is null) return false;
                var needle = Normalize(value.Value)?.ToString() ?? "";
                if (actual is JsonElement { ValueKind: JsonValueKind.Array } ja)
                    return ja.EnumerateArray().Any(e => EqualsLoose(Normalize(e), needle));
                if (actual is System.Collections.IEnumerable en and not string)
                    return en.Cast<object?>().Any(e => EqualsLoose(Normalize(e), needle));
                return a.ToString()!.Contains(needle, StringComparison.OrdinalIgnoreCase);
            case "gt" or "gte" or "lt" or "lte":
                var cmp = Compare(a, value is null ? null : Normalize(value.Value));
                if (cmp is null) return false;
                return op switch { "gt" => cmp > 0, "gte" => cmp >= 0, "lt" => cmp < 0, _ => cmp <= 0 };
            default:
                throw new ArgumentException($"Unknown condition operator '{op}'");
        }
    }

    private static bool IsEmpty(object? v) => v is null || (v is string s && string.IsNullOrWhiteSpace(s));

    /// <summary>Turns JsonElement / numbers / dates / bools into comparable primitives (decimal, DateTime, bool, string).</summary>
    public static object? Normalize(object? v) => v switch
    {
        null => null,
        JsonElement je => je.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => je.GetString(),
            JsonValueKind.Number => je.TryGetDecimal(out var d) ? d : je.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => je.GetRawText()
        },
        int i => (decimal)i,
        long l => (decimal)l,
        short sh => (decimal)sh,
        byte b => (decimal)b,
        double db => (decimal)db,
        float f => (decimal)f,
        DateTimeOffset dto => dto.UtcDateTime,
        DateOnly dOnly => dOnly.ToDateTime(TimeOnly.MinValue),
        _ => v
    };

    private static bool EqualsLoose(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        var c = Compare(a, b);
        if (c is not null) return c == 0;
        if (a is bool ba) return bool.TryParse(b.ToString(), out var bb) && ba == bb;
        if (b is bool bb2) return bool.TryParse(a.ToString(), out var ab) && ab == bb2;
        return string.Equals(a.ToString(), b.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static int? Compare(object? a, object? b)
    {
        if (a is null || b is null) return null;
        if (TryNumber(a, out var na) && TryNumber(b, out var nb)) return na.CompareTo(nb);
        if (TryDate(a, out var da) && TryDate(b, out var db)) return da.CompareTo(db);
        return null;
    }

    private static bool TryNumber(object v, out decimal d)
    {
        if (v is decimal dec) { d = dec; return true; }
        if (v is bool) { d = 0; return false; }
        return decimal.TryParse(v.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out d);
    }

    private static bool TryDate(object v, out DateTime d)
    {
        if (v is DateTime dt) { d = dt; return true; }
        if (v is string s && s.Length >= 8 && (s.Contains('-') || s.Contains('/')))
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d);
        d = default;
        return false;
    }
}
