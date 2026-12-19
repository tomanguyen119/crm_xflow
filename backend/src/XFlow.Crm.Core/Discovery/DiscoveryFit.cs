using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Core.Discovery;

/// <summary>Campaign facts used to evaluate a found company (regions, business types and software needs added by migration 1110).</summary>
public sealed record CampaignFitContext(string ProductLine, IReadOnlyList<string> Industries, IReadOnlyList<string> Provinces,
    IReadOnlyList<string>? Regions = null, IReadOnlyList<string>? BusinessTypes = null, IReadOnlyList<string>? SoftwareNeeds = null);

public sealed record DiscoveryEvaluation(
    int FitScore, string FitGrade, IReadOnlyList<ScoreReason> Reasons, string SuggestedPitch, decimal Confidence,
    string? IndustryGuess, string? IndustrySource);

/// <summary>
/// Evaluates a discovered company: fit score (the standard <see cref="LeadScorer"/> with RequestType DISCOVERY, so the
/// number is comparable with other leads), an explanation, a pitch template per product line and a data confidence.
/// Only collected facts are used.
/// </summary>
public static class DiscoveryFit
{
    // Google Places (New) place types -> industry family (names chosen so LeadScorer keyword matching works)
    private static readonly Dictionary<string, string> PlaceTypeIndustry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["general_contractor"] = "Xây dựng", ["electrician"] = "Xây dựng", ["plumber"] = "Xây dựng", ["roofing_contractor"] = "Xây dựng",
        ["painter"] = "Xây dựng", ["home_improvement_store"] = "Xây dựng",
        ["real_estate_agency"] = "Bất động sản", ["apartment_complex"] = "Bất động sản", ["apartment_building"] = "Bất động sản",
        ["housing_complex"] = "Bất động sản",
        ["accounting"] = "Kế toán - Kiểm toán", ["lawyer"] = "Luật", ["insurance_agency"] = "Bảo hiểm", ["bank"] = "Tài chính - Ngân hàng",
        ["finance"] = "Tài chính - Ngân hàng", ["hospital"] = "Y tế", ["doctor"] = "Y tế", ["dental_clinic"] = "Y tế", ["pharmacy"] = "Y tế",
        ["school"] = "Giáo dục - Đào tạo", ["university"] = "Giáo dục - Đào tạo", ["secondary_school"] = "Giáo dục - Đào tạo",
        ["lodging"] = "Khách sạn - Du lịch", ["hotel"] = "Khách sạn - Du lịch", ["travel_agency"] = "Khách sạn - Du lịch",
        ["restaurant"] = "Nhà hàng - F&B", ["cafe"] = "Nhà hàng - F&B", ["car_dealer"] = "Ô tô", ["moving_company"] = "Logistics - Vận tải",
        ["storage"] = "Logistics - Vận tải", ["supermarket"] = "Bán lẻ", ["store"] = "Bán lẻ", ["shopping_mall"] = "Bán lẻ",
    };

    public static (string? Industry, string? Source) GuessIndustry(DiscoveredCompany company, CompanyEnrichment? enrichment)
    {
        if (!string.IsNullOrWhiteSpace(company.Industry)) return (company.Industry.Trim(), "SOURCE_DATA");
        foreach (var t in company.Types)
            if (PlaceTypeIndustry.TryGetValue(t, out var ind)) return (ind, "PLACE_TYPE");
        if (enrichment is { Verified: true } && WebsiteContentAnalyzer.IndustryFromSignals(enrichment.IndustrySignals) is { } w)
            return (w, "WEBSITE_SIGNALS");
        return (null, null);
    }

    public static DiscoveryEvaluation Evaluate(CampaignFitContext campaign, DiscoveredCompany company, CompanyEnrichment? enrichment,
        string? phone, string? email, string? website, string? taxCode, string? province, LeadScoringConfig? scoring = null,
        string? businessType = null, IReadOnlyList<string>? matchedNeeds = null)
    {
        var (industry, industrySource) = GuessIndustry(company, enrichment);
        matchedNeeds ??= Array.Empty<string>();
        var needs = enrichment is { Verified: true }
            ? string.Join("; ", new[]
                {
                    enrichment.Description, enrichment.NeedSignals.Count > 0 ? "Tín hiệu: " + string.Join(", ", enrichment.NeedSignals) : null,
                    matchedNeeds.Count > 0 ? "Nhu cầu phần mềm: " + string.Join(", ", matchedNeeds) : null,
                }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : null;

        var score = LeadScorer.Score(new LeadScoringInput
        {
            ProductLine = campaign.ProductLine,
            Industry = industry,
            EmployeeCount = company.EmployeeCount,
            RequestType = RequestTypes.Discovery,
            CompanyName = company.Name,
            TaxCode = taxCode,
            Email = email,
            Phone = phone,
            Website = website,
            Needs = needs,
        }, scoring);

        var reasons = score.Reasons.ToList();
        // Campaign targeting notes (explanations only; points come from LeadScorer)
        if (campaign.Industries.Count > 0)
        {
            var match = industry is not null && campaign.Industries.Any(i => Similar(i, industry));
            reasons.Add(new ScoreReason("campaign_industry", 0, 0, industry is null
                ? "Chưa xác định được ngành nghề từ nguồn dữ liệu"
                : match ? $"Ngành '{industry}' thuộc ngành mục tiêu của chiến dịch" : $"Ngành '{industry}' không nằm trong ngành mục tiêu của chiến dịch"));
        }
        if (campaign.Provinces.Count > 0 && province is not null)
        {
            var match = campaign.Provinces.Any(p => Similar(p, province));
            reasons.Add(new ScoreReason("campaign_province", 0, 0, match ? $"Địa bàn '{province}' thuộc khu vực mục tiêu" : $"Địa bàn '{province}' ngoài khu vực mục tiêu"));
        }
        if (campaign.Regions is { Count: > 0 } regions)
        {
            var region = DiscoveryRegions.RegionOf(province) ?? DiscoveryRegions.RegionOfAddress(company.Address);
            reasons.Add(new ScoreReason("campaign_region", 0, 0, region is null
                ? "Chưa xác định được khu vực của doanh nghiệp"
                : regions.Contains(region) ? $"Thuộc khu vực mục tiêu ({DiscoveryRegions.Label(region)})" : $"Ngoài khu vực mục tiêu ({DiscoveryRegions.Label(region)})"));
        }
        if (campaign.BusinessTypes is { Count: > 0 } types)
            reasons.Add(new ScoreReason("campaign_business_type", 0, 0, businessType is null
                ? "Tên doanh nghiệp không cho biết loại hình doanh nghiệp"
                : types.Contains(businessType) ? $"Loại hình '{BusinessTypes.Label(businessType)}' đúng tiêu chí chiến dịch"
                : $"Loại hình '{BusinessTypes.Label(businessType)}' không thuộc tiêu chí chiến dịch"));
        if (campaign.SoftwareNeeds is { Count: > 0 })
            reasons.Add(new ScoreReason("campaign_software_need", 0, 0, matchedNeeds.Count > 0
                ? $"Website thể hiện nhu cầu: {string.Join(", ", matchedNeeds)}"
                : enrichment is { Verified: true } ? "Website không nêu nhu cầu phần mềm mục tiêu của chiến dịch" : "Chưa có nội dung website để đối chiếu nhu cầu phần mềm"));
        if (enrichment is not null)
            reasons.Add(new ScoreReason("website_check", 0, 0, enrichment.Verified
                ? $"Website truy cập được{(enrichment.Title is null ? "" : $": \"{enrichment.Title}\"")}"
                : $"Website chưa xác minh: {enrichment.Note}"));

        return new DiscoveryEvaluation(score.Score, score.Grade, reasons,
            Pitch(campaign.ProductLine, company.Name, industry, province, enrichment, matchedNeeds),
            Confidence(company, enrichment, phone, website, taxCode), industry, industrySource);
    }

    /// <summary>
    /// Data confidence 0..1: how much of the record is backed by verifiable public facts.
    /// Licensed listing 0.4, operational status 0.1, address 0.1, phone 0.1, website reachable 0.2, tax code published 0.1.
    /// </summary>
    public static decimal Confidence(DiscoveredCompany c, CompanyEnrichment? e, string? phone, string? website, string? taxCode)
    {
        var v = 0.4m;
        if (string.Equals(c.BusinessStatus, "OPERATIONAL", StringComparison.OrdinalIgnoreCase)) v += 0.1m;
        if (!string.IsNullOrWhiteSpace(c.Address)) v += 0.1m;
        if (!string.IsNullOrWhiteSpace(phone)) v += 0.1m;
        if (!string.IsNullOrWhiteSpace(website) && e is { Verified: true }) v += 0.2m;
        if (!string.IsNullOrWhiteSpace(taxCode)) v += 0.1m;
        return Math.Min(1m, v);
    }

    /// <summary>Suggested opening pitch (template per product line). Mentions only facts that were collected.</summary>
    public static string Pitch(string productLine, string companyName, string? industry, string? province, CompanyEnrichment? e,
        IReadOnlyList<string>? matchedNeeds = null)
    {
        var where = province is null ? "" : $" tại {province}";
        var industryText = industry is null ? "" : $" trong lĩnh vực {industry.ToLowerInvariant()}";
        var body = productLine switch
        {
            ProductLines.HrOnline =>
                $"HrOnline giúp {companyName} tự động hóa chấm công, tính lương, BHXH và thuế TNCN trên một hệ thống, giảm thời gian xử lý bảng lương mỗi kỳ.",
            ProductLines.ConBase =>
                $"ConBase là ERP chuyên cho doanh nghiệp xây dựng: quản lý dự án, dự toán, vật tư, thầu phụ và tiến độ thi công tập trung, giúp {companyName} kiểm soát chi phí từng công trình.",
            ProductLines.LandCore =>
                $"LandCore giúp {companyName} quản lý dự án, giỏ hàng, bảng giá và hệ thống đại lý/sàn phân phối theo thời gian thực, rút ngắn chu trình bán hàng bất động sản.",
            ProductLines.Custom =>
                $"xFlow AI phát triển phần mềm theo đặc thù quy trình của {companyName}, tích hợp với hệ thống hiện có.",
            ProductLines.Service =>
                $"xFlow AI cung cấp dịch vụ triển khai, tích hợp và đào tạo giúp {companyName} đưa phần mềm vào vận hành nhanh.",
            _ =>
                $"xFlow AI giúp {companyName} tự động hóa quy trình nghiệp vụ và ứng dụng AI vào vận hành, giảm thao tác thủ công giữa các phòng ban.",
        };
        var hook = e is { Verified: true, NeedSignals.Count: > 0 }
            ? $" Website của quý công ty cho thấy: {string.Join(", ", e.NeedSignals)} – đây là những điểm {ProductLines.DisplayName(productLine)} có thể hỗ trợ trực tiếp."
            : "";
        if (matchedNeeds is { Count: > 0 })
            hook += $" Chúng tôi nhận thấy quý công ty quan tâm tới {string.Join(", ", matchedNeeds)} – {ProductLines.DisplayName(productLine)} đáp ứng trực tiếp nhu cầu này.";
        return $"Kính chào {companyName}{where}. xFlow AI có giải pháp dành cho doanh nghiệp{industryText}. {body}{hook} Anh/chị có thể dành 20 phút để chúng tôi demo giải pháp phù hợp không?";
    }

    private static bool Similar(string a, string b)
    {
        var x = ContactNormalizer.RemoveDiacritics(a).ToLowerInvariant();
        var y = ContactNormalizer.RemoveDiacritics(b).ToLowerInvariant();
        return x.Contains(y) || y.Contains(x);
    }

    /// <summary>Diacritic-free province core used for comparisons ("TP. Hồ Chí Minh" -> "ho chi minh").</summary>
    public static string? NormalizeProvince(string? province)
    {
        if (string.IsNullOrWhiteSpace(province)) return null;
        var s = ContactNormalizer.RemoveDiacritics(province).ToLowerInvariant().Replace(".", " ").Trim();
        foreach (var prefix in new[] { "thanh pho ", "tinh ", "tp ", "city " })
            if (s.StartsWith(prefix)) s = s[prefix.Length..].Trim();
        s = s.Replace(" city", "").Replace(" province", "").Trim();
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return s.Length == 0 ? null : s;
    }
}
