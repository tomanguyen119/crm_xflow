using System.Globalization;
using System.Text.Json;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Core.Discovery;

/// <summary>A problem with one cell of an imported row. Code is translated by the UI (discoveryX.rowError.*).</summary>
public sealed record ImportCellIssue(string Field, string Code);

/// <summary>One data row of a company file converted to a <see cref="DiscoveredCompany"/> (null when the row has errors).</summary>
public sealed record CompanyImportRow(int Row, DiscoveredCompany? Company, IReadOnlyList<ImportCellIssue> Errors, IReadOnlyDictionary<string, string?> Values);

/// <summary>
/// Column mapping and validation of company lists uploaded as a discovery source (FILE_IMPORT): directories, association member
/// lists, partner files. Only values present in the file are used; nothing is inferred. Rows are identified by tax code when
/// present, otherwise by normalised name + province, so re-importing the same file does not create new results.
/// </summary>
public static class CompanyFileImport
{
    public const string CompanyName = "companyName", TaxCode = "taxCode", Address = "address", Province = "province", Phone = "phone",
        Email = "email", Website = "website", Industry = "industry", EmployeeCount = "employeeCount", SourceUrl = "sourceUrl";

    /// <summary>Importable fields in display order with recognised header aliases (compared without diacritics, case-insensitive).</summary>
    public static readonly IReadOnlyList<(string Field, string[] Aliases)> Fields = new (string, string[])[]
    {
        (CompanyName, new[] { "ten cong ty", "cong ty", "ten doanh nghiep", "doanh nghiep", "ten", "to chuc", "company", "company name", "name", "organization", "organisation" }),
        (TaxCode, new[] { "ma so thue", "mst", "ma so doanh nghiep", "ma doanh nghiep", "tax code", "tax id", "taxcode", "enterprise code" }),
        (Address, new[] { "dia chi", "dia chi tru so", "tru so", "address", "head office" }),
        (Province, new[] { "tinh thanh pho", "tinh thanh", "tinh", "thanh pho", "khu vuc", "province", "city", "region" }),
        (Phone, new[] { "so dien thoai", "dien thoai", "sdt", "so dt", "hotline", "phone", "phone number", "tel", "telephone" }),
        (Email, new[] { "email", "e mail", "thu dien tu", "mail" }),
        (Website, new[] { "website", "trang web", "web", "site", "url website", "company website" }),
        (Industry, new[] { "nganh nghe", "nganh", "linh vuc", "nganh nghe kinh doanh", "industry", "sector" }),
        (EmployeeCount, new[] { "so nhan su", "so nhan vien", "nhan su", "so lao dong", "quy mo nhan su", "employees", "employee count", "headcount" }),
        (SourceUrl, new[] { "nguon", "link nguon", "url nguon", "duong dan", "source", "source url", "link" }),
    };

    public static IReadOnlyList<string> FieldKeys { get; } = Fields.Select(f => f.Field).ToList();

    /// <summary>Suggested mapping field → column index from the header row (first matching column wins).</summary>
    public static Dictionary<string, int> SuggestMapping(IReadOnlyList<string> headers)
    {
        var map = new Dictionary<string, int>();
        var normalized = headers.Select(LeadImportParser.NormalizeHeader).ToList();
        foreach (var (field, aliases) in Fields)
        {
            for (var i = 0; i < normalized.Count; i++)
                if (normalized[i].Length > 0 && aliases.Contains(normalized[i]) && !map.ContainsValue(i)) { map[field] = i; break; }
        }
        return map;
    }

    /// <summary>Validates a user mapping. Returns error messages keyed by "mapping".</summary>
    public static IReadOnlyList<string> ValidateMapping(IReadOnlyDictionary<string, int> mapping, int columnCount)
    {
        var errors = new List<string>();
        foreach (var (field, idx) in mapping)
        {
            if (!FieldKeys.Contains(field)) errors.Add($"Unknown field '{field}'.");
            else if (idx < 0 || idx >= columnCount) errors.Add($"Column {idx + 1} of field '{field}' does not exist in the file.");
        }
        if (!mapping.ContainsKey(CompanyName)) errors.Add("The company name column must be mapped.");
        var dup = mapping.GroupBy(kv => kv.Value).Where(g => g.Count() > 1).Select(g => string.Join(", ", g.Select(x => x.Key))).ToList();
        if (dup.Count > 0) errors.Add($"A column can only be mapped to one field ({string.Join("; ", dup)}).");
        return errors;
    }

    /// <summary>Stable id of an imported company inside a campaign (tax code, else normalised name + province).</summary>
    public static string ExternalIdFor(string name, string? taxCode, string? province)
    {
        if (taxCode is not null) return "tax:" + taxCode;
        var key = "name:" + (ContactNormalizer.NormalizeCompanyName(name) ?? name.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(province)) key += "|" + LeadImportParser.NormalizeHeader(province);
        return key.Length <= 300 ? key : key[..300];
    }

    public static CompanyImportRow ParseRow(int rowNo, IReadOnlyList<string> cells, IReadOnlyDictionary<string, int> mapping, string fileName)
    {
        string? V(string field)
        {
            if (!mapping.TryGetValue(field, out var i) || i < 0 || i >= cells.Count) return null;
            var v = cells[i]?.Trim();
            return string.IsNullOrEmpty(v) ? null : v;
        }
        var values = FieldKeys.ToDictionary(f => f, V);
        var errors = new List<ImportCellIssue>();
        void Len(string field, int max) { if (values[field] is { } v && v.Length > max) errors.Add(new ImportCellIssue(field, "too_long")); }

        var name = values[CompanyName];
        if (name is null) errors.Add(new ImportCellIssue(CompanyName, "required"));
        Len(CompanyName, 300); Len(Address, 500); Len(Province, 100); Len(Industry, 150);

        string? tax = null;
        if (values[TaxCode] is { } rawTax && (tax = ContactNormalizer.NormalizeTaxCode(rawTax)) is null) errors.Add(new ImportCellIssue(TaxCode, "invalid_tax_code"));
        if (values[Phone] is { } rawPhone && (rawPhone.Length > 30 || ContactNormalizer.NormalizePhone(rawPhone) is null)) errors.Add(new ImportCellIssue(Phone, "invalid_phone"));
        string? email = null;
        if (values[Email] is { } rawEmail && (email = ContactNormalizer.NormalizeEmail(rawEmail)) is null) errors.Add(new ImportCellIssue(Email, "invalid_email"));
        if (values[Website] is { } rawWeb && (rawWeb.Length > 500 || ContactNormalizer.ExtractDomain(rawWeb) is null)) errors.Add(new ImportCellIssue(Website, "invalid_website"));
        int? employees = null;
        if (values[EmployeeCount] is { } rawEmp)
        {
            var digits = rawEmp.Replace(".", "").Replace(",", "").Replace(" ", "");
            if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var e) && e >= 0) employees = e;
            else errors.Add(new ImportCellIssue(EmployeeCount, "invalid_number"));
        }
        if (values[SourceUrl] is { } rawUrl && (rawUrl.Length > 1000 || !Uri.TryCreate(rawUrl, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")))
            errors.Add(new ImportCellIssue(SourceUrl, "invalid_url"));

        if (errors.Count > 0 || name is null) return new CompanyImportRow(rowNo, null, errors, values);

        var raw = JsonSerializer.Serialize(new { file = fileName, row = rowNo, values = values.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value) });
        var company = new DiscoveredCompany
        {
            ExternalId = ExternalIdFor(name, tax, values[Province]),
            Name = name,
            TaxCode = tax,
            Address = values[Address],
            Province = values[Province],
            Phone = values[Phone],
            Email = email,
            Website = values[Website],
            Industry = values[Industry],
            EmployeeCount = employees,
            SourceUrl = values[SourceUrl],
            RawJson = raw,
        };
        return new CompanyImportRow(rowNo, company, errors, values);
    }
}
