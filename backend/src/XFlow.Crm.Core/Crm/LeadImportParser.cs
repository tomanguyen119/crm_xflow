using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Core.Crm;

public sealed record ImportRowError(int Row, string Message);

/// <summary>A data row of an import file converted into an intake command (or an error for that row).</summary>
public sealed record ParsedImportRow(int Row, LeadIntakeCommand? Command, string? Error);

/// <summary>
/// Maps import file headers (Vietnamese or English, with or without diacritics) to lead fields and converts rows into
/// <see cref="LeadIntakeCommand"/>s with SourceChannel IMPORT. File-format readers (CSV here, XLSX in Infrastructure)
/// produce a header row plus data rows of raw cell strings.
/// </summary>
public static partial class LeadImportParser
{
    public const int MaxRows = 5000;

    /// <summary>Column field keys in the order used by the import template, with the template (Vietnamese) header.</summary>
    public static readonly (string Field, string Header, string Description)[] TemplateColumns =
    {
        ("fullName", "Họ và tên", "Họ tên người liên hệ"),
        ("phone", "Số điện thoại", "Số điện thoại di động hoặc cố định"),
        ("email", "Email", "Địa chỉ email"),
        ("jobTitle", "Chức vụ", "Chức danh người liên hệ"),
        ("companyName", "Tên công ty", "Tên doanh nghiệp"),
        ("taxCode", "Mã số thuế", "10 chữ số hoặc 10 chữ số-3 chữ số"),
        ("industry", "Ngành nghề", "Lĩnh vực hoạt động"),
        ("companySize", "Quy mô", "1-10, 11-50, 51-200, 201-500, 501-1000, 1000+"),
        ("employeeCount", "Số nhân sự", "Số nguyên"),
        ("address", "Địa chỉ", ""),
        ("province", "Tỉnh/Thành phố", ""),
        ("website", "Website", "Website doanh nghiệp"),
        ("product", "Sản phẩm", "XFLOW, HRONLINE, CONBASE, LANDCORE, CUSTOM, SERVICE hoặc mã sản phẩm"),
        ("requestType", "Loại yêu cầu", "LEAD, DEMO, CONTACT, PRICING, TRIAL, SUPPORT (mặc định IMPORT)"),
        ("needs", "Nhu cầu", ""),
        ("message", "Ghi chú", ""),
        ("budget", "Ngân sách", "Số tiền (VND)"),
        ("sourceWebsite", "Website nguồn", "Ví dụ hronline.vn"),
        ("utmCampaign", "Chiến dịch", "UTM campaign"),
        ("marketingConsent", "Đồng ý nhận tin", "Có/Không"),
    };

    private static readonly Dictionary<string, string> HeaderAliases = BuildAliases();

    private static Dictionary<string, string> BuildAliases()
    {
        var map = new Dictionary<string, string[]>
        {
            ["fullName"] = new[] { "ho va ten", "ho ten", "ten", "ten khach hang", "nguoi lien he", "full name", "fullname", "name", "contact name", "contact" },
            ["phone"] = new[] { "so dien thoai", "dien thoai", "sdt", "so dt", "di dong", "phone", "phone number", "mobile", "tel" },
            ["email"] = new[] { "email", "e mail", "thu dien tu", "mail" },
            ["jobTitle"] = new[] { "chuc vu", "chuc danh", "vi tri", "job title", "title", "position" },
            ["companyName"] = new[] { "ten cong ty", "cong ty", "doanh nghiep", "ten doanh nghiep", "to chuc", "company", "company name", "organization", "organisation" },
            ["taxCode"] = new[] { "ma so thue", "mst", "tax code", "tax id", "taxcode", "vat" },
            ["industry"] = new[] { "nganh nghe", "nganh", "linh vuc", "industry", "sector" },
            ["companySize"] = new[] { "quy mo", "quy mo cong ty", "company size", "size" },
            ["employeeCount"] = new[] { "so nhan su", "so nhan vien", "nhan su", "employee count", "employees", "headcount" },
            ["address"] = new[] { "dia chi", "address" },
            ["province"] = new[] { "tinh thanh pho", "tinh thanh", "tinh", "thanh pho", "province", "city" },
            ["website"] = new[] { "website", "trang web", "web", "website doanh nghiep", "company website" },
            ["product"] = new[] { "san pham", "dong san pham", "san pham quan tam", "product", "product line", "product code" },
            ["requestType"] = new[] { "loai yeu cau", "yeu cau", "request type", "request" },
            ["needs"] = new[] { "nhu cau", "needs", "need", "requirements" },
            ["message"] = new[] { "ghi chu", "noi dung", "loi nhan", "note", "notes", "message", "comment" },
            ["budget"] = new[] { "ngan sach", "budget" },
            ["sourceWebsite"] = new[] { "website nguon", "nguon", "source website", "source" },
            ["utmCampaign"] = new[] { "chien dich", "utm campaign", "campaign" },
            ["marketingConsent"] = new[] { "dong y nhan tin", "dong y", "marketing consent", "consent", "opt in" },
        };
        var result = new Dictionary<string, string>();
        foreach (var (field, aliases) in map)
            foreach (var a in aliases) result[a] = field;
        return result;
    }

    public static string NormalizeHeader(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return "";
        var s = ContactNormalizer.RemoveDiacritics(header.Trim()).ToLowerInvariant();
        s = NonAlnum().Replace(s, " ");
        return MultiSpace().Replace(s, " ").Trim();
    }

    /// <summary>Returns field key per column index (null when the column is not recognised).</summary>
    public static IReadOnlyList<string?> MapHeaders(IReadOnlyList<string> headers)
    {
        var fields = headers.Select(h => HeaderAliases.TryGetValue(NormalizeHeader(h), out var f) ? f : null).ToList();
        if (!fields.Any(f => f is "fullName" or "phone" or "email" or "companyName"))
            throw ValidationException.For("file", "The header row must contain at least one of: Họ và tên / Số điện thoại / Email / Tên công ty.");
        return fields;
    }

    /// <summary>Converts data rows (row numbers are 1-based file rows, header = row 1) into intake commands.</summary>
    public static IReadOnlyList<ParsedImportRow> Parse(IReadOnlyList<string> headers, IEnumerable<(int Row, IReadOnlyList<string> Cells)> rows)
    {
        var fields = MapHeaders(headers);
        var result = new List<ParsedImportRow>();
        foreach (var (rowNo, cells) in rows)
        {
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            if (result.Count >= MaxRows)
                throw ValidationException.For("file", $"The file contains more than {MaxRows} data rows.");
            var values = new Dictionary<string, string>();
            for (var i = 0; i < fields.Count && i < cells.Count; i++)
            {
                var f = fields[i];
                var v = cells[i]?.Trim();
                if (f is null || string.IsNullOrEmpty(v) || values.ContainsKey(f)) continue;
                values[f] = v;
            }
            try { result.Add(new ParsedImportRow(rowNo, ToCommand(values), null)); }
            catch (ValidationException ex) { result.Add(new ParsedImportRow(rowNo, null, ex.Message)); }
        }
        return result;
    }

    public static LeadIntakeCommand ToCommand(IReadOnlyDictionary<string, string> v)
    {
        string? Get(string k) => v.TryGetValue(k, out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
        var phone = Get("phone");
        var email = Get("email");
        var company = Get("companyName");
        var name = Get("fullName");
        if (phone is null && email is null && company is null && name is null)
            throw new ValidationException("Row has no name, phone, email or company.");
        if (phone is null && email is null && company is null)
            throw new ValidationException("Row needs at least a phone number, an email or a company name.");
        if (email is not null && ContactNormalizer.NormalizeEmail(email) is null)
            throw new ValidationException($"Invalid email '{email}'.");
        if (phone is not null && ContactNormalizer.NormalizePhone(phone) is null)
            throw new ValidationException($"Invalid phone number '{phone}'.");
        var tax = Get("taxCode");
        if (tax is not null && ContactNormalizer.NormalizeTaxCode(tax) is null)
            throw new ValidationException($"Invalid tax code '{tax}'.");

        int? employees = null;
        if (Get("employeeCount") is { } ec)
        {
            if (!int.TryParse(ec.Replace(".", "").Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 0)
                throw new ValidationException($"Invalid employee count '{ec}'.");
            employees = n;
        }
        decimal? budget = null;
        if (Get("budget") is { } b)
        {
            budget = ParseMoney(b) ?? throw new ValidationException($"Invalid budget '{b}'.");
        }
        var size = Get("companySize");
        if (size is not null && !CrmCodes.CompanySizes.Contains(size))
            throw new ValidationException($"Invalid company size '{size}'. Allowed: {string.Join(", ", CrmCodes.CompanySizes)}.");

        string? productLine = null, productCode = null;
        if (Get("product") is { } p)
        {
            var up = p.ToUpperInvariant();
            if (ProductLines.All.Contains(up)) productLine = up;
            else productCode = up;
        }
        var requestType = Domain.RequestTypes.Import;
        if (Get("requestType") is { } rt)
        {
            var up = rt.ToUpperInvariant();
            if (!CrmCodes.RequestTypes.Contains(up)) throw new ValidationException($"Invalid request type '{rt}'.");
            requestType = up;
        }

        return new LeadIntakeCommand
        {
            FullName = name, Phone = phone, Email = email, JobTitle = Get("jobTitle"), CompanyName = company, TaxCode = tax,
            Industry = Get("industry"), CompanySize = size, EmployeeCount = employees, Address = Get("address"), Province = Get("province"),
            Website = Get("website"), ProductLine = productLine, ProductCode = productCode, Needs = Get("needs"), Message = Get("message"),
            Budget = budget, RequestType = requestType, SourceChannel = "IMPORT", SourceWebsite = Get("sourceWebsite"),
            UtmCampaign = Get("utmCampaign"), MarketingConsent = ParseBool(Get("marketingConsent")),
        };
    }

    public static decimal? ParseMoney(string s)
    {
        var digits = s.Trim().Replace("VND", "", StringComparison.OrdinalIgnoreCase).Replace("đ", "").Replace("₫", "").Trim();
        // Vietnamese formatting uses '.' or ',' as thousands separators; amounts are whole numbers.
        var cleaned = digits.Replace(".", "").Replace(",", "").Replace(" ", "");
        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : null;
    }

    public static bool ParseBool(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var n = NormalizeHeader(s);
        return n is "co" or "yes" or "y" or "true" or "1" or "x" or "dong y";
    }

    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NonAlnum();
    [GeneratedRegex(@"\s+")] private static partial Regex MultiSpace();
}

/// <summary>Minimal RFC 4180 CSV reader (quoted fields, escaped quotes, embedded newlines). Delimiter ',' or ';' detected from the header line.</summary>
public static class CsvReader
{
    public static List<List<string>> ReadAll(TextReader reader)
    {
        var text = reader.ReadToEnd();
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        var firstLineEnd = text.IndexOfAny(new[] { '\r', '\n' });
        var firstLine = firstLineEnd < 0 ? text : text[..firstLineEnd];
        var delimiter = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';
        if (firstLine.Count(c => c == '\t') > Math.Max(firstLine.Count(c => c == ';'), firstLine.Count(c => c == ','))) delimiter = '\t';

        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }
            if (c == '"' && field.Length == 0) { inQuotes = true; continue; }
            if (c == delimiter) { row.Add(field.ToString()); field.Clear(); continue; }
            if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                rows.Add(row); row = new List<string>();
                continue;
            }
            field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
