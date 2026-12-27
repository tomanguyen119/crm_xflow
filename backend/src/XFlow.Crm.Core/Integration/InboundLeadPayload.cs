using System.Text.Json;
using System.Text.Json.Serialization;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Core.Integration;

/// <summary>UTM block of an inbound website payload (nested form: "utm": { "source": ... }).</summary>
public sealed class InboundUtm
{
    public string? Source { get; set; }
    public string? Medium { get; set; }
    public string? Campaign { get; set; }
    public string? Content { get; set; }
    public string? Term { get; set; }
}

/// <summary>
/// Public JSON contract for website lead/demo/contact/pricing/trial/support requests (camelCase).
/// Documented in docs/INTEGRATION_GUIDE.md. Unknown properties are ignored.
/// </summary>
public sealed class InboundLeadPayload
{
    public string? FullName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? JobTitle { get; set; }
    public string? CompanyName { get; set; }
    public string? TaxCode { get; set; }
    public string? Industry { get; set; }
    public string? CompanySize { get; set; }
    public int? EmployeeCount { get; set; }
    public string? Address { get; set; }
    public string? Province { get; set; }
    public string? Website { get; set; }
    public string? ProductCode { get; set; }
    public string? ProductLine { get; set; }
    public string? Needs { get; set; }
    public string? Message { get; set; }
    public decimal? Budget { get; set; }
    public string? LandingPage { get; set; }
    public string? Referrer { get; set; }
    public InboundUtm? Utm { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmContent { get; set; }
    public string? UtmTerm { get; set; }
    public bool? MarketingConsent { get; set; }
    public string? ConsentText { get; set; }
    public DateTimeOffset? RegisteredAt { get; set; }
    public string? ExternalRef { get; set; }
    /// <summary>trial-requests only: requested trial length in days (1..90, default 14).</summary>
    public int? TrialDays { get; set; }
    /// <summary>trial-requests only: plan / edition name on the website (≤ 50).</summary>
    public string? TrialPlan { get; set; }
    /// <summary>Optional tags put on the lead (≤ 10; 1-50 letters, digits, space, '-', '_' or '.'; stored lower-case),
    /// e.g. the website form type ("web-bao-gia"). Usable in segment rules and shown on the lead.</summary>
    public List<string>? Tags { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };
}

public static class InboundRequestTypes
{
    /// <summary>Public endpoint segment → CRM RequestType.</summary>
    public static readonly IReadOnlyDictionary<string, string> ByEndpoint = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["leads"] = RequestTypes.Lead,
        ["demo-requests"] = RequestTypes.Demo,
        ["contact-requests"] = RequestTypes.Contact,
        ["pricing-requests"] = RequestTypes.Pricing,
        ["trial-requests"] = RequestTypes.Trial,
        ["support-requests"] = RequestTypes.Support,
    };
}

/// <summary>Validates an inbound payload and maps it to the CRM lead intake command.</summary>
public static class InboundLeadValidator
{
    public static readonly string[] CompanySizes = { "1-10", "11-50", "51-200", "201-500", "501-1000", "1000+" };

    private static readonly (string Field, Func<InboundLeadPayload, string?> Get, int Max)[] Lengths =
    {
        ("fullName", p => p.FullName, 200), ("phone", p => p.Phone, 30), ("email", p => p.Email, 256),
        ("jobTitle", p => p.JobTitle, 150), ("companyName", p => p.CompanyName, 300), ("taxCode", p => p.TaxCode, 20),
        ("industry", p => p.Industry, 150), ("companySize", p => p.CompanySize, 20), ("address", p => p.Address, 500),
        ("province", p => p.Province, 100), ("website", p => p.Website, 300), ("productCode", p => p.ProductCode, 50),
        ("productLine", p => p.ProductLine, 30), ("needs", p => p.Needs, 2000), ("message", p => p.Message, 4000),
        ("landingPage", p => p.LandingPage, 1000), ("referrer", p => p.Referrer, 1000),
        ("utm.source", p => p.Utm?.Source ?? p.UtmSource, 200), ("utm.medium", p => p.Utm?.Medium ?? p.UtmMedium, 200),
        ("utm.campaign", p => p.Utm?.Campaign ?? p.UtmCampaign, 200), ("utm.content", p => p.Utm?.Content ?? p.UtmContent, 200),
        ("utm.term", p => p.Utm?.Term ?? p.UtmTerm, 200), ("consentText", p => p.ConsentText, 1000), ("externalRef", p => p.ExternalRef, 200),
        ("trialPlan", p => p.TrialPlan, 50),
    };

    /// <summary>Returns field errors (camelCase field → messages). Empty when valid.</summary>
    public static Dictionary<string, string[]> Validate(InboundLeadPayload p, DateTimeOffset now)
    {
        var errors = new Dictionary<string, List<string>>();
        void Add(string f, string m) { if (!errors.TryGetValue(f, out var l)) errors[f] = l = new List<string>(); l.Add(m); }

        foreach (var (field, get, max) in Lengths)
        {
            var v = get(p);
            if (v is not null && v.Trim().Length > max) Add(field, $"Tối đa {max} ký tự / max {max} characters.");
        }

        var hasPhone = !string.IsNullOrWhiteSpace(p.Phone);
        var hasEmail = !string.IsNullOrWhiteSpace(p.Email);
        if (!hasPhone && !hasEmail)
        {
            Add("phone", "Cần số điện thoại hoặc email / phone or email is required.");
            Add("email", "Cần số điện thoại hoặc email / phone or email is required.");
        }
        if (hasPhone && ContactNormalizer.NormalizePhone(p.Phone) is null) Add("phone", "Số điện thoại không hợp lệ / invalid phone number.");
        if (hasEmail && ContactNormalizer.NormalizeEmail(p.Email) is null) Add("email", "Email không hợp lệ / invalid email address.");
        if (!string.IsNullOrWhiteSpace(p.TaxCode) && ContactNormalizer.NormalizeTaxCode(p.TaxCode) is null)
            Add("taxCode", "Mã số thuế phải gồm 10 chữ số hoặc 10 chữ số-3 chữ số / tax code must be 10 digits or 10-3 digits.");
        if (!string.IsNullOrWhiteSpace(p.CompanySize) && !CompanySizes.Contains(p.CompanySize.Trim()))
            Add("companySize", $"Giá trị hợp lệ / allowed: {string.Join(", ", CompanySizes)}.");
        if (p.EmployeeCount is < 0 or > 10_000_000) Add("employeeCount", "Số nhân sự không hợp lệ / employeeCount must be 0..10000000.");
        if (p.Budget is < 0 or > 1_000_000_000_000_000m) Add("budget", "Ngân sách không hợp lệ / budget must be >= 0.");
        if (!string.IsNullOrWhiteSpace(p.ProductLine) && !ProductLines.All.Contains(p.ProductLine.Trim().ToUpperInvariant()))
            Add("productLine", $"Giá trị hợp lệ / allowed: {string.Join(", ", ProductLines.All)}.");
        if (!string.IsNullOrWhiteSpace(p.Website) && ContactNormalizer.ExtractDomain(p.Website) is null)
            Add("website", "Website không hợp lệ / invalid website.");
        if (p.RegisteredAt is { } r && (r > now.AddMinutes(10) || r < now.AddYears(-5)))
            Add("registeredAt", "Thời điểm đăng ký không hợp lệ / registeredAt is out of range.");
        if (p.TrialDays is < 1 or > TrialStatuses.MaxWebsiteDays)
            Add("trialDays", $"Số ngày dùng thử 1..{TrialStatuses.MaxWebsiteDays} / trialDays must be 1..{TrialStatuses.MaxWebsiteDays}.");
        if (p.Tags is { } tags)
        {
            if (tags.Count > MaxTags) Add("tags", $"Tối đa {MaxTags} thẻ / at most {MaxTags} tags.");
            foreach (var tag in tags)
                if (Marketing.SegmentRuleCompiler.NormalizeTag(tag) is null)
                    Add("tags", $"Thẻ không hợp lệ '{(tag ?? "").Trim()}' (1-50 chữ, số, khoảng trắng, '-', '_', '.') / invalid tag.");
        }
        if (p.MarketingConsent == true && string.IsNullOrWhiteSpace(p.ConsentText))
            Add("consentText", "Cần nội dung đồng ý khi marketingConsent=true / consentText is required when marketingConsent is true.");

        return errors.ToDictionary(k => k.Key, v => v.Value.ToArray());
    }

    public const int MaxTags = 10;

    /// <summary>Normalized, distinct tags of a validated payload.</summary>
    public static IReadOnlyList<string> NormalizedTags(InboundLeadPayload p) =>
        (p.Tags ?? new List<string>()).Select(Marketing.SegmentRuleCompiler.NormalizeTag).OfType<string>().Distinct().Take(MaxTags).ToList();

    private static string? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public static LeadIntakeCommand ToCommand(InboundLeadPayload p, string requestType, long applicationId, string applicationCode,
        string? applicationProductLine, long? defaultOwnerUserId) => new()
    {
        FullName = T(p.FullName),
        Phone = T(p.Phone),
        Email = T(p.Email),
        JobTitle = T(p.JobTitle),
        CompanyName = T(p.CompanyName),
        TaxCode = T(p.TaxCode),
        Industry = T(p.Industry),
        CompanySize = T(p.CompanySize),
        EmployeeCount = p.EmployeeCount,
        Address = T(p.Address),
        Province = T(p.Province),
        Website = T(p.Website),
        ProductLine = T(p.ProductLine)?.ToUpperInvariant() ?? applicationProductLine,
        ProductCode = T(p.ProductCode),
        Needs = T(p.Needs),
        Message = T(p.Message),
        Budget = p.Budget,
        RequestType = requestType,
        SourceChannel = "WEBSITE",
        SourceApplicationId = applicationId,
        SourceWebsite = applicationCode,
        LandingPage = T(p.LandingPage),
        Referrer = T(p.Referrer),
        UtmSource = T(p.Utm?.Source) ?? T(p.UtmSource),
        UtmMedium = T(p.Utm?.Medium) ?? T(p.UtmMedium),
        UtmCampaign = T(p.Utm?.Campaign) ?? T(p.UtmCampaign),
        UtmContent = T(p.Utm?.Content) ?? T(p.UtmContent),
        UtmTerm = T(p.Utm?.Term) ?? T(p.UtmTerm),
        MarketingConsent = p.MarketingConsent == true,
        RegisteredAt = p.RegisteredAt?.UtcDateTime,
        ExternalRef = T(p.ExternalRef),
        DefaultOwnerUserId = defaultOwnerUserId,
    };
}
