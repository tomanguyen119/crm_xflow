using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Marketing;

/// <summary>Audience entity a segment selects. Every row of a segment is one person (lead, contact, or a customer's primary contact).</summary>
public static class SegmentEntities
{
    public const string Lead = "LEAD", Contact = "CONTACT", Customer = "CUSTOMER";
    public static readonly string[] All = { Lead, Contact, Customer };
}

public static class SegmentOps
{
    public const string In = "in", NotIn = "not_in", Eq = "eq", Contains = "contains", Gte = "gte", Lte = "lte", Between = "between",
        Before = "before", After = "after", WithinDays = "within_days", NotWithinDays = "not_within_days",
        AnyOf = "any_of", AllOf = "all_of", NoneOf = "none_of";
}

/// <summary>One rule of a segment definition: { "field": "leadGrade", "op": "in", "value": ["HOT","WARM"] }.</summary>
public sealed record SegmentRule(string? Field, string? Op, JsonElement Value);

/// <summary>Segment definition: entity type, how rules combine (ALL = AND, ANY = OR) and the rules.</summary>
public sealed record SegmentDefinition(string? EntityType, string? Match, IReadOnlyList<SegmentRule>? Rules);

/// <summary>Compiled segment: a FROM/WHERE fragment over fixed aliases and its parameters. User input only ever appears in Parameters.</summary>
public sealed record CompiledSegment(string EntityType, string FromWhereSql, IReadOnlyDictionary<string, object?> Parameters);

public enum SegmentValueKind { EnumList, TextList, Text, Integer, Date, Days, Channel, TagList }

/// <summary>Whitelisted segment field (metadata is exposed to the UI by GET marketing/segments/meta).</summary>
public sealed record SegmentFieldMeta(string Field, string Label, SegmentValueKind Kind, IReadOnlyList<string> Ops, IReadOnlyList<string> Entities,
    IReadOnlyList<string>? Options = null, int? Min = null, int? Max = null);

/// <summary>
/// Compiles a whitelisted JSON segment definition to parameterised SQL. Field names and operators are looked up in a fixed
/// catalog and mapped to SQL written here; values are validated (enums against the CHECK-constraint values, numbers and dates
/// parsed, text length-limited) and passed only as parameters. Anything unknown is rejected with a ValidationException.
/// Aliases: LEAD → l (crm.Leads), CONTACT → ct (crm.Contacts), CUSTOMER → cu (crm.Customers) + ct (its primary contact);
/// cu is the related customer for leads/contacts (LEFT JOIN).
/// </summary>
public static class SegmentRuleCompiler
{
    public const int MaxRules = 30, MaxListItems = 200, MaxTextLength = 200, MaxDays = 3650;
    public static readonly string[] Matches = { "ALL", "ANY" };
    public static readonly string[] ConsentChannels = { "EMAIL", "SMS", "ZALO" };
    public static readonly string[] SegmentLeadStatuses = LeadStatuses.All.Where(s => s != LeadStatuses.Duplicate).ToArray();

    private static readonly string[] AllEntities = SegmentEntities.All;
    private static readonly string[] LeadOnly = { SegmentEntities.Lead };

    public static readonly IReadOnlyList<SegmentFieldMeta> Fields = new[]
    {
        new SegmentFieldMeta("productLine", "Dòng sản phẩm", SegmentValueKind.EnumList, new[] { SegmentOps.In, SegmentOps.NotIn }, AllEntities, ProductLines.All),
        new SegmentFieldMeta("industry", "Ngành nghề", SegmentValueKind.TextList, new[] { SegmentOps.In, SegmentOps.NotIn, SegmentOps.Contains }, AllEntities),
        new SegmentFieldMeta("companySize", "Quy mô công ty", SegmentValueKind.EnumList, new[] { SegmentOps.In, SegmentOps.NotIn }, AllEntities, CrmCodes.CompanySizes),
        new SegmentFieldMeta("province", "Tỉnh/thành", SegmentValueKind.TextList, new[] { SegmentOps.In, SegmentOps.NotIn }, AllEntities),
        new SegmentFieldMeta("leadStatus", "Trạng thái lead", SegmentValueKind.EnumList, new[] { SegmentOps.In, SegmentOps.NotIn }, LeadOnly, SegmentLeadStatuses),
        new SegmentFieldMeta("leadGrade", "Xếp hạng lead", SegmentValueKind.EnumList, new[] { SegmentOps.In, SegmentOps.NotIn }, LeadOnly, CrmCodes.Grades),
        new SegmentFieldMeta("leadScore", "Điểm lead", SegmentValueKind.Integer, new[] { SegmentOps.Gte, SegmentOps.Lte, SegmentOps.Between }, LeadOnly, null, 0, 100),
        new SegmentFieldMeta("sourceWebsite", "Website nguồn", SegmentValueKind.TextList, new[] { SegmentOps.In, SegmentOps.NotIn }, LeadOnly),
        new SegmentFieldMeta("sourceChannel", "Kênh nguồn", SegmentValueKind.EnumList, new[] { SegmentOps.In, SegmentOps.NotIn }, LeadOnly, CrmCodes.SourceChannels),
        new SegmentFieldMeta("utmCampaign", "UTM campaign", SegmentValueKind.TextList, new[] { SegmentOps.In, SegmentOps.NotIn }, LeadOnly),
        new SegmentFieldMeta("tags", "Thẻ", SegmentValueKind.TagList, new[] { SegmentOps.AnyOf, SegmentOps.AllOf, SegmentOps.NoneOf }, AllEntities),
        new SegmentFieldMeta("lastActivity", "Hoạt động gần nhất", SegmentValueKind.Date,
            new[] { SegmentOps.Before, SegmentOps.After, SegmentOps.WithinDays, SegmentOps.NotWithinDays }, AllEntities, null, 1, MaxDays),
        new SegmentFieldMeta("consentChannel", "Đồng ý nhận tin qua kênh", SegmentValueKind.Channel, new[] { SegmentOps.Eq }, AllEntities, ConsentChannels),
        new SegmentFieldMeta("customerStatus", "Trạng thái khách hàng", SegmentValueKind.EnumList, new[] { SegmentOps.In, SegmentOps.NotIn }, AllEntities, CrmCodes.CustomerStatuses),
        new SegmentFieldMeta("contractExpiringWithinDays", "Hợp đồng hết hạn trong N ngày", SegmentValueKind.Days, new[] { SegmentOps.Lte }, AllEntities, null, 0, 730),
        new SegmentFieldMeta("maintenanceExpiringWithinDays", "Bảo trì hết hạn trong N ngày", SegmentValueKind.Days, new[] { SegmentOps.Lte }, AllEntities, null, 0, 730),
    };

    private static readonly Dictionary<string, SegmentFieldMeta> ByName = Fields.ToDictionary(f => f.Field, StringComparer.Ordinal);
    private static readonly Regex TagRegex = new(@"^[\p{L}\p{N}][\p{L}\p{N} _\-\.]{0,49}$", RegexOptions.Compiled);

    public static bool IsValidTag(string? tag) => tag is not null && TagRegex.IsMatch(tag);

    /// <summary>Normalises a tag (trim, collapse spaces, lower-case). Returns null when invalid.</summary>
    public static string? NormalizeTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = Regex.Replace(tag.Trim(), @"\s+", " ").ToLowerInvariant();
        return IsValidTag(t) ? t : null;
    }

    /// <summary>Parses a definition from JSON ({ entityType, match, rules }).</summary>
    public static SegmentDefinition Parse(string json)
    {
        var def = JsonSerializer.Deserialize<SegmentDefinition>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return def ?? throw ValidationException.For("definition", "Segment definition is required");
    }

    /// <summary>Validates and compiles the definition. <paramref name="today"/> (UTC date) anchors relative-day rules.</summary>
    public static CompiledSegment Compile(SegmentDefinition def, DateTime today)
    {
        var errors = new Dictionary<string, string[]>();
        var entity = def.EntityType?.Trim().ToUpperInvariant();
        if (entity is null || !SegmentEntities.All.Contains(entity))
        {
            errors["entityType"] = new[] { "entityType must be LEAD, CONTACT or CUSTOMER" };
            throw new ValidationException("Segment definition is invalid", errors);
        }
        var match = string.IsNullOrWhiteSpace(def.Match) ? "ALL" : def.Match.Trim().ToUpperInvariant();
        if (!Matches.Contains(match)) errors["match"] = new[] { "match must be ALL or ANY" };
        var rules = def.Rules ?? Array.Empty<SegmentRule>();
        if (rules.Count > MaxRules) errors["rules"] = new[] { $"At most {MaxRules} rules are allowed" };

        var p = new Dictionary<string, object?>(StringComparer.Ordinal) { ["today"] = today.Date };
        var clauses = new List<string>();
        for (var i = 0; i < rules.Count && i < MaxRules; i++)
        {
            var key = $"rules[{i}]";
            try { clauses.Add(CompileRule(entity, rules[i], i, p)); }
            catch (RuleException ex) { errors[key] = new[] { ex.Message }; }
        }
        if (errors.Count > 0) throw new ValidationException("Segment definition is invalid", errors);

        var sb = new StringBuilder(BaseFrom(entity));
        if (clauses.Count > 0)
            sb.Append("\n  AND (").Append(string.Join(match == "ALL" ? "\n   AND " : "\n   OR ", clauses)).Append(')');
        return new CompiledSegment(entity, sb.ToString(), p);
    }

    /// <summary>Uniform output columns of an audience row (used by preview and materialisation).</summary>
    public static string SelectColumns(string entity) => entity switch
    {
        SegmentEntities.Lead => "'LEAD' AS EntityType, l.Id AS EntityId, l.Id AS LeadId, l.ContactId AS ContactId, l.CustomerId AS CustomerId, " +
                                "l.FullName AS FullName, l.Email AS Email, l.Phone AS Phone, l.MarketingConsent AS MarketingConsent, " +
                                "l.CompanyName AS CompanyName, l.OwnerUserId AS OwnerUserId",
        SegmentEntities.Contact => "'CONTACT' AS EntityType, ct.Id AS EntityId, CAST(NULL AS BIGINT) AS LeadId, ct.Id AS ContactId, ct.CustomerId AS CustomerId, " +
                                   "ct.FullName AS FullName, ct.Email AS Email, ct.Phone AS Phone, ct.MarketingConsent AS MarketingConsent, " +
                                   "cu.Name AS CompanyName, cu.OwnerUserId AS OwnerUserId",
        _ => "'CUSTOMER' AS EntityType, cu.Id AS EntityId, CAST(NULL AS BIGINT) AS LeadId, ct.Id AS ContactId, cu.Id AS CustomerId, " +
             "ct.FullName AS FullName, ct.Email AS Email, ct.Phone AS Phone, CAST(COALESCE(ct.MarketingConsent, 0) AS BIT) AS MarketingConsent, " +
             "cu.Name AS CompanyName, cu.OwnerUserId AS OwnerUserId"
    };

    /// <summary>Stable ordering column for samples / snapshots.</summary>
    public static string OrderBy(string entity) => entity switch
    {
        SegmentEntities.Lead => "l.Id", SegmentEntities.Contact => "ct.Id", _ => "cu.Id"
    };

    private static string BaseFrom(string entity) => entity switch
    {
        // duplicates point at their original lead; they are never an audience of their own
        SegmentEntities.Lead => "FROM crm.Leads l\nLEFT JOIN crm.Customers cu ON cu.Id = l.CustomerId AND cu.IsDeleted = 0\nWHERE l.IsDeleted = 0 AND l.Status <> 'DUPLICATE'",
        SegmentEntities.Contact => "FROM crm.Contacts ct\nLEFT JOIN crm.Customers cu ON cu.Id = ct.CustomerId AND cu.IsDeleted = 0\nWHERE ct.IsDeleted = 0",
        _ => "FROM crm.Customers cu\nOUTER APPLY (SELECT TOP 1 c2.Id, c2.FullName, c2.Email, c2.NormalizedEmail, c2.Phone, c2.NormalizedPhone, c2.MarketingConsent, c2.LastActivityAt, c2.CreatedAt\n" +
             "             FROM crm.Contacts c2 WHERE c2.CustomerId = cu.Id AND c2.IsDeleted = 0 ORDER BY c2.IsPrimary DESC, c2.Id) ct\nWHERE cu.IsDeleted = 0"
    };

    private sealed class RuleException : Exception { public RuleException(string m) : base(m) { } }

    private static string CompileRule(string entity, SegmentRule rule, int index, Dictionary<string, object?> p)
    {
        if (string.IsNullOrWhiteSpace(rule.Field) || !ByName.TryGetValue(rule.Field.Trim(), out var meta))
            throw new RuleException($"Unknown field '{Clip(rule.Field)}'");
        if (!meta.Entities.Contains(entity)) throw new RuleException($"Field '{meta.Field}' is not available for {entity} segments");
        var op = rule.Op?.Trim().ToLowerInvariant();
        if (op is null || !meta.Ops.Contains(op)) throw new RuleException($"Operator '{Clip(rule.Op)}' is not allowed for '{meta.Field}' (allowed: {string.Join(", ", meta.Ops)})");
        var name = $"r{index}";

        string Param(object? value) { p[name] = value; return "@" + name; }
        string Param2(string suffix, object? value) { p[name + suffix] = value; return "@" + name + suffix; }

        string? customerIdExpr = entity switch { SegmentEntities.Lead => "l.CustomerId", SegmentEntities.Contact => "ct.CustomerId", _ => "cu.Id" };

        switch (meta.Field)
        {
            case "productLine":
            {
                var v = Param(EnumList(rule.Value, meta.Options!));
                var customerHas = $"EXISTS (SELECT 1 FROM sales.Contracts k JOIN sales.ContractItems ki ON ki.ContractId = k.Id JOIN crm.Products pr ON pr.Id = ki.ProductId " +
                                  $"WHERE k.CustomerId = {customerIdExpr} AND k.IsDeleted = 0 AND k.Status NOT IN ('DRAFT','CANCELLED') AND pr.ProductLine IN {v}) " +
                                  $"OR EXISTS (SELECT 1 FROM crm.Leads lx WHERE lx.CustomerId = {customerIdExpr} AND lx.IsDeleted = 0 AND lx.ProductLine IN {v})";
                var expr = entity == SegmentEntities.Lead ? $"l.ProductLine IN {v}" : $"({customerHas})";
                return op == SegmentOps.In ? expr : entity == SegmentEntities.Lead ? $"(l.ProductLine IS NULL OR l.ProductLine NOT IN {v})" : $"NOT {expr}";
            }
            case "industry":
            {
                var col = entity == SegmentEntities.Lead ? "COALESCE(cu.Industry, l.Industry)" : "cu.Industry";
                if (op == SegmentOps.Contains) return $"{col} LIKE {Param("%" + EscapeLike(Text(rule.Value)) + "%")} ESCAPE '\\'";
                return InList(col, op, Param(TextList(rule.Value)));
            }
            case "companySize":
                return InList(entity == SegmentEntities.Lead ? "COALESCE(cu.CompanySize, l.CompanySize)" : "cu.CompanySize", op, Param(EnumList(rule.Value, meta.Options!)));
            case "province":
                return InList(entity == SegmentEntities.Lead ? "COALESCE(cu.Province, l.Province)" : "cu.Province", op, Param(TextList(rule.Value)));
            case "leadStatus":
                return InList("l.Status", op, Param(EnumList(rule.Value, meta.Options!)));
            case "leadGrade":
                return InList("l.Grade", op, Param(EnumList(rule.Value, meta.Options!)));
            case "sourceChannel":
                return InList("l.SourceChannel", op, Param(EnumList(rule.Value, meta.Options!)));
            case "sourceWebsite":
                return InList("l.SourceWebsite", op, Param(TextList(rule.Value).Select(s => s.ToLowerInvariant()).ToArray()));
            case "utmCampaign":
                return InList("l.UtmCampaign", op, Param(TextList(rule.Value)));
            case "leadScore":
            {
                if (op == SegmentOps.Between)
                {
                    var (a, b) = IntPair(rule.Value, meta.Min!.Value, meta.Max!.Value);
                    return $"l.Score BETWEEN {Param2("a", a)} AND {Param2("b", b)}";
                }
                var n = Int(rule.Value, meta.Min!.Value, meta.Max!.Value);
                return $"l.Score {(op == SegmentOps.Gte ? ">=" : "<=")} {Param(n)}";
            }
            case "tags":
            {
                var tags = TagList(rule.Value);
                var idCol = entity switch { SegmentEntities.Lead => "l.Id", SegmentEntities.Contact => "ct.Id", _ => "cu.Id" };
                var v = Param(tags);
                var sub = $"SELECT 1 FROM mkt.EntityTags tg WHERE tg.EntityType = '{entity}' AND tg.EntityId = {idCol} AND tg.Tag IN {v}";
                return op switch
                {
                    SegmentOps.AnyOf => $"EXISTS ({sub})",
                    SegmentOps.NoneOf => $"NOT EXISTS ({sub})",
                    _ => $"(SELECT COUNT(DISTINCT tg.Tag) FROM mkt.EntityTags tg WHERE tg.EntityType = '{entity}' AND tg.EntityId = {idCol} AND tg.Tag IN {v}) = {Param2("n", tags.Length)}"
                };
            }
            case "lastActivity":
            {
                // last touch: recorded activity, else creation (a record nobody ever touched is as old as its creation)
                var col = entity switch
                {
                    SegmentEntities.Lead => "COALESCE(l.LastActivityAt, l.CreatedAt)",
                    SegmentEntities.Contact => "COALESCE(ct.LastActivityAt, ct.CreatedAt)",
                    _ => "COALESCE((SELECT MAX(a.ActivityAt) FROM crm.Activities a WHERE a.CustomerId = cu.Id AND a.IsDeleted = 0), cu.CreatedAt)"
                };
                return op switch
                {
                    SegmentOps.Before => $"{col} < {Param(Date(rule.Value))}",
                    SegmentOps.After => $"{col} >= {Param(Date(rule.Value))}",
                    SegmentOps.WithinDays => $"{col} >= DATEADD(DAY, -{Param(Int(rule.Value, meta.Min!.Value, meta.Max!.Value))}, @today)",
                    _ => $"{col} < DATEADD(DAY, -{Param(Int(rule.Value, meta.Min!.Value, meta.Max!.Value))}, @today)"
                };
            }
            case "consentChannel":
            {
                var ch = EnumSingle(rule.Value, meta.Options!);
                var v = Param(ch);
                var person = entity == SegmentEntities.Lead ? "l" : "ct";
                // recipient as MessageService stores it in mkt.UnsubscribeRecords: lower-case email / 84xxxxxxxxx phone
                var recipient = ch == "EMAIL"
                    ? $"{person}.NormalizedEmail"
                    : $"(CASE WHEN {person}.NormalizedPhone LIKE '0%' THEN '84' + SUBSTRING({person}.NormalizedPhone, 2, 30) ELSE {person}.NormalizedPhone END)";
                return $"({person}.MarketingConsent = 1 AND {recipient} IS NOT NULL AND NOT EXISTS (SELECT 1 FROM mkt.UnsubscribeRecords ur " +
                       $"WHERE ur.Recipient = {recipient} AND ur.Channel IN ({v}, 'ALL')))";
            }
            case "customerStatus":
                return InList("cu.Status", op, Param(EnumList(rule.Value, meta.Options!)));
            case "contractExpiringWithinDays":
            case "maintenanceExpiringWithinDays":
            {
                var n = Int(rule.Value, meta.Min!.Value, meta.Max!.Value);
                var col = meta.Field == "contractExpiringWithinDays" ? "k.EndDate" : "k.MaintenanceEndDate";
                return $"EXISTS (SELECT 1 FROM sales.Contracts k WHERE k.CustomerId = {customerIdExpr} AND k.IsDeleted = 0 " +
                       $"AND k.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND {col} >= @today AND {col} <= DATEADD(DAY, {Param(n)}, @today))";
            }
        }
        throw new RuleException($"Unknown field '{meta.Field}'");
    }

    private static string InList(string col, string op, string param) =>
        op == SegmentOps.NotIn ? $"({col} IS NULL OR {col} NOT IN {param})" : $"{col} IN {param}";

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    private static string Clip(string? s) => s is null ? "" : s.Length > 40 ? s[..40] + "…" : s;

    private static IEnumerable<JsonElement> Items(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Array) return v.EnumerateArray().ToList();
        if (v.ValueKind == JsonValueKind.String) return new[] { v };
        throw new RuleException("value must be a list of strings");
    }

    private static string[] TextList(JsonElement v)
    {
        var list = new List<string>();
        foreach (var e in Items(v))
        {
            if (e.ValueKind != JsonValueKind.String) throw new RuleException("value must be a list of strings");
            var s = e.GetString()!.Trim();
            if (s.Length == 0 || s.Length > MaxTextLength) throw new RuleException($"Each value must be 1-{MaxTextLength} characters");
            list.Add(s);
        }
        if (list.Count == 0) throw new RuleException("value must not be empty");
        if (list.Count > MaxListItems) throw new RuleException($"At most {MaxListItems} values are allowed");
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] EnumList(JsonElement v, IReadOnlyList<string> allowed)
    {
        var list = TextList(v).Select(s => s.ToUpperInvariant() is var u && allowed.Contains(u) ? u
            : allowed.FirstOrDefault(a => a == s) ?? throw new RuleException($"Invalid value '{Clip(s)}' (allowed: {string.Join(", ", allowed)})")).ToArray();
        return list.Distinct().ToArray();
    }

    private static string EnumSingle(JsonElement v, IReadOnlyList<string> allowed)
    {
        if (v.ValueKind != JsonValueKind.String) throw new RuleException("value must be a string");
        var s = v.GetString()!.Trim().ToUpperInvariant();
        return allowed.Contains(s) ? s : throw new RuleException($"Invalid value '{Clip(s)}' (allowed: {string.Join(", ", allowed)})");
    }

    private static string[] TagList(JsonElement v)
    {
        var tags = TextList(v).Select(t => NormalizeTag(t) ?? throw new RuleException($"Invalid tag '{Clip(t)}'")).Distinct().ToArray();
        return tags;
    }

    private static string Text(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.String) throw new RuleException("value must be a string");
        var s = v.GetString()!.Trim();
        if (s.Length == 0 || s.Length > MaxTextLength) throw new RuleException($"value must be 1-{MaxTextLength} characters");
        return s;
    }

    private static int Int(JsonElement v, int min, int max)
    {
        int n;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out n)) { }
        else if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out n)) { }
        else throw new RuleException("value must be a whole number");
        if (n < min || n > max) throw new RuleException($"value must be between {min} and {max}");
        return n;
    }

    private static (int, int) IntPair(JsonElement v, int min, int max)
    {
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 2) throw new RuleException("value must be [min, max]");
        var a = Int(v[0], min, max);
        var b = Int(v[1], min, max);
        if (a > b) throw new RuleException("value must be [min, max] with min <= max");
        return (a, b);
    }

    private static DateTime Date(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.String &&
            DateTime.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            && d.Year is >= 2000 and <= 2100)
            return d;
        throw new RuleException("value must be an ISO date (yyyy-MM-dd)");
    }
}
