using System.Text.Json;
using System.Text.RegularExpressions;

namespace XFlow.Crm.Core.Ai;

/// <summary>A CRM record a tool returned (and the UI can link to).</summary>
public sealed record RecordRef(string EntityType, long Id, string? Code, string? Label);

/// <summary>
/// Grounding checks for agent answers: record citations written as <c>[LEAD#123]</c> are resolved only against records that a tool
/// actually returned in the conversation, and every multi-digit number in the answer is checked against tool results.
/// </summary>
public static partial class AgentGrounding
{
    public static readonly string[] CitableTypes =
        { "LEAD", "CUSTOMER", "CONTACT", "OPPORTUNITY", "QUOTATION", "CONTRACT", "TASK", "PROJECT", "PROJECT_TASK", "TICKET", "KB_ARTICLE", "USER", "MESSAGE_TEMPLATE", "AI_ACTION" };

    [GeneratedRegex(@"\[(?<type>[A-Z_]+)#(?<id>\d{1,18})\]")]
    private static partial Regex CitationRegex();

    [GeneratedRegex(@"\d[\d.,]*\d|\d")]
    private static partial Regex NumberRegex();

    /// <summary>Citation markers in the text, in order of first appearance (distinct).</summary>
    public static IReadOnlyList<(string EntityType, long Id)> ParseCitations(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<(string, long)>();
        return CitationRegex().Matches(text)
            .Select(m => (m.Groups["type"].Value, long.Parse(m.Groups["id"].Value)))
            .Where(c => CitableTypes.Contains(c.Item1))
            .Distinct().ToList();
    }

    /// <summary>Splits citations into those backed by a tool result (returned with code/label) and those that are not.</summary>
    public static (IReadOnlyList<RecordRef> Verified, IReadOnlyList<string> Unverified) ResolveCitations(string? text, IEnumerable<RecordRef> evidence)
    {
        var byKey = new Dictionary<(string, long), RecordRef>();
        foreach (var r in evidence) byKey.TryAdd((r.EntityType, r.Id), r);
        var verified = new List<RecordRef>();
        var unverified = new List<string>();
        foreach (var c in ParseCitations(text))
        {
            if (byKey.TryGetValue(c, out var r)) verified.Add(r);
            else unverified.Add($"{c.EntityType}#{c.Id}");
        }
        return (verified, unverified);
    }

    /// <summary>
    /// Numbers (two or more digits) that appear in the answer but in none of the evidence texts (tool results, the user's own
    /// question). Thousands/decimal separators are ignored on both sides, and trailing decimal zeros in evidence are tolerated.
    /// </summary>
    public static IReadOnlyList<string> UnverifiedNumbers(string? answer, IEnumerable<string> evidenceTexts)
    {
        if (string.IsNullOrWhiteSpace(answer)) return Array.Empty<string>();
        var withoutCitations = CitationRegex().Replace(answer, " ");
        var evidence = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in evidenceTexts)
            foreach (Match m in NumberRegex().Matches(t ?? ""))
                foreach (var form in EvidenceForms(m.Value)) evidence.Add(form);
        var result = new List<string>();
        foreach (Match m in NumberRegex().Matches(withoutCitations))
        {
            var digits = Digits(m.Value);
            if (digits.Length < 2) continue;
            if (!evidence.Contains(digits) && !evidence.Contains(digits.TrimStart('0')) && !result.Contains(m.Value)) result.Add(m.Value);
        }
        return result;
    }

    private static string Digits(string s) => new(s.Where(char.IsDigit).ToArray());

    private static IEnumerable<string> EvidenceForms(string raw)
    {
        var digits = Digits(raw);
        yield return digits;
        yield return digits.TrimStart('0');
        // JSON numbers use '.' as the decimal separator: 1234567.00 / 12.50 → also accept 1234567 / 125
        var dot = raw.LastIndexOf('.');
        if (dot > 0 && raw.IndexOf(',') < 0 && raw.Count(ch => ch == '.') == 1)
        {
            var intPart = Digits(raw[..dot]);
            var frac = Digits(raw[(dot + 1)..]).TrimEnd('0');
            yield return intPart;
            yield return intPart + frac;
        }
    }

    /// <summary>Collects every string and number value of a JSON document into one evidence text.</summary>
    public static string EvidenceText(JsonElement e)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(JsonElement x)
        {
            switch (x.ValueKind)
            {
                case JsonValueKind.Object: foreach (var p in x.EnumerateObject()) Walk(p.Value); break;
                case JsonValueKind.Array: foreach (var i in x.EnumerateArray()) Walk(i); break;
                case JsonValueKind.String: sb.Append(x.GetString()).Append(' '); break;
                case JsonValueKind.Number: sb.Append(x.GetRawText()).Append(' '); break;
            }
        }
        Walk(e);
        return sb.ToString();
    }
}
