using System.Text.RegularExpressions;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Core.Discovery;

/// <summary>
/// Vietnamese regions (khu vực) used as a campaign criterion. A region expands to its provinces when building search queries
/// (current 34 provincial units after the 2025 reorganisation) and matches the old 63-province names when evaluating a result.
/// </summary>
public static class DiscoveryRegions
{
    public const string North = "NORTH", Central = "CENTRAL", South = "SOUTH";
    public static readonly string[] All = { North, Central, South };

    /// <summary>Current provincial units per region (query building).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Provinces = new Dictionary<string, string[]>
    {
        [North] = new[] { "Hà Nội", "Hải Phòng", "Quảng Ninh", "Cao Bằng", "Lạng Sơn", "Lai Châu", "Điện Biên", "Sơn La", "Lào Cai", "Tuyên Quang",
            "Thái Nguyên", "Phú Thọ", "Bắc Ninh", "Hưng Yên", "Ninh Bình" },
        [Central] = new[] { "Thanh Hóa", "Nghệ An", "Hà Tĩnh", "Quảng Trị", "Huế", "Đà Nẵng", "Quảng Ngãi", "Gia Lai", "Khánh Hòa", "Đắk Lắk", "Lâm Đồng" },
        [South] = new[] { "TP. Hồ Chí Minh", "Đồng Nai", "Tây Ninh", "Vĩnh Long", "Đồng Tháp", "An Giang", "Cần Thơ", "Cà Mau" },
    };

    /// <summary>Former province names (before 2025) still found in addresses and directories (matching only).</summary>
    private static readonly IReadOnlyDictionary<string, string[]> FormerProvinces = new Dictionary<string, string[]>
    {
        [North] = new[] { "Hà Giang", "Yên Bái", "Bắc Kạn", "Hòa Bình", "Vĩnh Phúc", "Bắc Giang", "Hải Dương", "Thái Bình", "Hà Nam", "Nam Định" },
        [Central] = new[] { "Quảng Bình", "Thừa Thiên Huế", "Quảng Nam", "Bình Định", "Phú Yên", "Ninh Thuận", "Kon Tum", "Đắk Nông", "Bình Thuận" },
        [South] = new[] { "Hồ Chí Minh", "Bình Dương", "Bà Rịa - Vũng Tàu", "Bình Phước", "Long An", "Tiền Giang", "Bến Tre", "Trà Vinh", "Hậu Giang",
            "Sóc Trăng", "Bạc Liêu", "Kiên Giang" },
    };

    private static readonly Dictionary<string, string> RegionByProvince = BuildIndex();

    private static Dictionary<string, string> BuildIndex()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var region in All)
            foreach (var p in Provinces[region].Concat(FormerProvinces[region]))
                if (DiscoveryFit.NormalizeProvince(p) is { } key) d[key] = region;
        d["hcm"] = South; d["tphcm"] = South; d["sai gon"] = South; d["ba ria vung tau"] = South; d["vung tau"] = South;
        return d;
    }

    /// <summary>Region of a province name (any spelling, with or without "Tỉnh" / "TP."), or null when unknown.</summary>
    public static string? RegionOf(string? province)
    {
        var key = DiscoveryFit.NormalizeProvince(province);
        if (key is null) return null;
        if (RegionByProvince.TryGetValue(key, out var r)) return r;
        key = key.Replace("-", " ");
        key = string.Join(' ', key.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return RegionByProvince.TryGetValue(key, out r) ? r : null;
    }

    /// <summary>Region detected in a free-text address (last matching province name wins, as addresses end with the province).</summary>
    public static string? RegionOfAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        foreach (var part in address.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Reverse())
            if (RegionOf(part) is { } r) return r;
        return null;
    }

    /// <summary>Province spellings of a region as stored by sources (current and former names, with "Tỉnh" / "Thành phố" / "TP." prefixes): SQL filters.</summary>
    public static IReadOnlyList<string> ProvinceNames(string region)
    {
        if (!Provinces.TryGetValue(region, out var current)) return Array.Empty<string>();
        var names = current.Concat(FormerProvinces[region]).Select(p => p.StartsWith("TP. ", StringComparison.Ordinal) ? p[4..] : p).ToList();
        if (region == South) names.Add("Hồ Chí Minh");
        return names.SelectMany(n => new[] { n, "Tỉnh " + n, "Thành phố " + n, "TP. " + n, "TP " + n }).Distinct(StringComparer.Ordinal).ToList();
    }

    public static string Label(string region) => region switch { North => "Miền Bắc", Central => "Miền Trung", South => "Miền Nam", _ => region };
}

/// <summary>Legal form of a Vietnamese enterprise (loại hình doanh nghiệp), detected from its (registered) name.</summary>
public static class BusinessTypes
{
    public const string Tnhh = "TNHH", CoPhan = "CO_PHAN", TuNhan = "TU_NHAN", HopDanh = "HOP_DANH", HopTacXa = "HTX", HoKinhDoanh = "HO_KINH_DOANH";
    public static readonly string[] All = { Tnhh, CoPhan, TuNhan, HopDanh, HopTacXa, HoKinhDoanh };

    private static readonly (string Type, Regex Pattern)[] Patterns =
    {
        (CoPhan, new Regex(@"\b(co phan|cong ty cp|cty cp|ctcp|joint stock|jsc|j\.s\.c)\b", RegexOptions.CultureInvariant)),
        (Tnhh, new Regex(@"\b(tnhh|trach nhiem huu han|co\.?,? ltd|company limited|limited liability|llc)\b", RegexOptions.CultureInvariant)),
        (TuNhan, new Regex(@"\b(doanh nghiep tu nhan|dntn|private enterprise)\b", RegexOptions.CultureInvariant)),
        (HopDanh, new Regex(@"\b(hop danh|partnership)\b", RegexOptions.CultureInvariant)),
        (HopTacXa, new Regex(@"\b(hop tac xa|htx|cooperative)\b", RegexOptions.CultureInvariant)),
        (HoKinhDoanh, new Regex(@"\b(ho kinh doanh|hkd)\b", RegexOptions.CultureInvariant)),
    };

    /// <summary>Type written in the name ("Công ty TNHH ...", "CTCP ..."), or null when the name does not say it.</summary>
    public static string? Detect(params string?[] names)
    {
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var n = ContactNormalizer.RemoveDiacritics(name).ToLowerInvariant();
            foreach (var (type, pattern) in Patterns)
                if (pattern.IsMatch(n)) return type;
        }
        return null;
    }

    public static string Label(string type) => type switch
    {
        Tnhh => "Công ty TNHH", CoPhan => "Công ty cổ phần", TuNhan => "Doanh nghiệp tư nhân", HopDanh => "Công ty hợp danh",
        HopTacXa => "Hợp tác xã", HoKinhDoanh => "Hộ kinh doanh", _ => type,
    };
}

/// <summary>Software needs (nhu cầu phần mềm) of a campaign matched on the analysed website text, diacritics-insensitive, whole words.</summary>
public static class SoftwareNeedMatcher
{
    public static IReadOnlyList<string> Match(IReadOnlyList<string> needs, params string?[] texts)
    {
        if (needs.Count == 0) return Array.Empty<string>();
        var hay = " " + ContactNormalizer.RemoveDiacritics(string.Join(" ", texts.Where(t => !string.IsNullOrWhiteSpace(t)))).ToLowerInvariant() + " ";
        hay = Regex.Replace(hay, @"\s+", " ");
        return needs.Where(n =>
        {
            var k = Regex.Replace(ContactNormalizer.RemoveDiacritics(n.Trim()).ToLowerInvariant(), @"\s+", " ");
            return k.Length > 0 && Regex.IsMatch(hay, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(k).Replace(@"\ ", @"\s+")}(?![\p{{L}}\p{{N}}])");
        }).ToList();
    }
}

/// <summary>Steps of crm.LeadEnrichmentLogs written by the lead engine (after the intake transaction).</summary>
public static class LeadEngineSteps
{
    /// <summary>Tax code / company checked against the business register (BUSINESS_REGISTRY).</summary>
    public const string RegistryCheck = "REGISTRY_CHECK";
    /// <summary>Company website analysed (WEBSITE_ANALYZER).</summary>
    public const string WebsiteAnalysis = "WEBSITE_ANALYSIS";
    /// <summary>Score recomputed after an engagement event (e-mail open / click, reply, logged activity).</summary>
    public const string EngagementRescore = "ENGAGEMENT_RESCORE";
}
