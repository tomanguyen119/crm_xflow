using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Leads;

/// <summary>Input facts used for scoring. Only real, collected facts are passed in — nothing is inferred or invented.</summary>
public sealed record LeadScoringInput
{
    public string? ProductLine { get; init; }
    public string? Industry { get; init; }
    public string? CompanySize { get; init; }
    public int? EmployeeCount { get; init; }
    public string RequestType { get; init; } = RequestTypes.Manual;
    public string? CompanyName { get; init; }
    public string? TaxCode { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public string? Website { get; init; }
    public string? Needs { get; init; }
    public string? Message { get; init; }
    public decimal? Budget { get; init; }
    public bool? HasDecisionMaker { get; init; }
    public string? JobTitle { get; init; }
    public int InteractionCount { get; init; }
    public bool MarketingConsent { get; init; }
}

public sealed record ScoreReason(string Criterion, int Points, int MaxPoints, string Explanation);

/// <summary>Lead qualification computed by <see cref="LeadScorer"/> and stored in crm.Leads.Qualification.</summary>
public static class LeadQualifications
{
    public const string Qualified = "QUALIFIED", Unqualified = "UNQUALIFIED";
    public static readonly string[] All = { Qualified, Unqualified };
}

public sealed record LeadScoreResult(int Score, string Grade, string Qualification, string Priority, IReadOnlyList<ScoreReason> Reasons);

/// <summary>
/// Transparent, rule-based lead scoring (0-100). Each criterion contributes bounded points and
/// produces a human-readable explanation, so sales staff can see why a lead was scored.
/// Weights: industry fit 15, company size 15, software need 15, engagement 10, request intent 15,
/// budget 10, decision maker 10, deployment readiness / data completeness 10.
/// </summary>
public static class LeadScorer
{
    private static readonly Dictionary<string, string[]> IndustryKeywords = new()
    {
        [ProductLines.HrOnline] = new[] { "" }, // HR software fits every industry with employees
        [ProductLines.ConBase] = new[] { "xay dung", "xay lap", "construction", "thi cong", "co khi", "ha tang", "ket cau", "noi that", "mep", "kien truc", "tu van thiet ke" },
        [ProductLines.LandCore] = new[] { "bat dong san", "real estate", "dia oc", "nha o", "khu do thi", "san giao dich", "chu dau tu", "property" },
        [ProductLines.XFlow] = new[] { "" },
    };

    private static readonly string[] NeedKeywords =
    {
        "phan mem", "software", "quan ly", "quan tri", "erp", "crm", "hrm", "cham cong", "tinh luong", "luong", "bao hiem", "nhan su",
        "du toan", "du an", "vat tu", "kho", "thau phu", "gio hang", "bang gia", "dai ly", "tu dong hoa", "automation", "ai", "so hoa", "chuyen doi so", "trien khai"
    };

    private static readonly string[] DecisionTitles =
    {
        "giam doc", "tong giam doc", "pho giam doc", "chu tich", "ceo", "cfo", "coo", "cto", "cio", "founder", "owner", "chu doanh nghiep",
        "truong phong", "head", "director", "manager", "ke toan truong", "hr manager"
    };

    public static LeadScoreResult Score(LeadScoringInput i)
    {
        var reasons = new List<ScoreReason>();
        var industry = Norm(i.Industry);
        var text = Norm($"{i.Needs} {i.Message}");

        // 1. Industry fit (15)
        int industryPts;
        string industryWhy;
        if (i.ProductLine is ProductLines.ConBase or ProductLines.LandCore)
        {
            var kws = IndustryKeywords[i.ProductLine];
            if (industry.Length == 0) { industryPts = 5; industryWhy = "Chưa có thông tin ngành nghề"; }
            else if (kws.Any(k => HasWord(industry, k))) { industryPts = 15; industryWhy = $"Ngành '{i.Industry}' phù hợp trực tiếp với {ProductLines.DisplayName(i.ProductLine)}"; }
            else { industryPts = 3; industryWhy = $"Ngành '{i.Industry}' không phải ngành mục tiêu của {ProductLines.DisplayName(i.ProductLine)}"; }
        }
        else if (i.ProductLine is not null)
        {
            industryPts = industry.Length > 0 ? 12 : 8;
            industryWhy = industry.Length > 0 ? $"{ProductLines.DisplayName(i.ProductLine)} phù hợp đa ngành (ngành: {i.Industry})" : "Sản phẩm phù hợp đa ngành; chưa có thông tin ngành";
        }
        else { industryPts = 4; industryWhy = "Chưa xác định sản phẩm quan tâm"; }
        reasons.Add(new("industry_fit", industryPts, 15, industryWhy));

        // 2. Company size (15)
        var employees = i.EmployeeCount ?? EstimateFromSizeBand(i.CompanySize);
        var (sizePts, sizeWhy) = employees switch
        {
            null => (4, "Chưa có quy mô nhân sự"),
            < 10 => (3, $"Quy mô rất nhỏ (~{employees} nhân sự)"),
            < 50 => (8, $"Quy mô nhỏ (~{employees} nhân sự)"),
            < 200 => (13, $"Quy mô vừa (~{employees} nhân sự) – nhóm khách hàng mục tiêu"),
            _ => (15, $"Quy mô lớn (~{employees} nhân sự) – giá trị hợp đồng tiềm năng cao"),
        };
        reasons.Add(new("company_size", sizePts, 15, sizeWhy));

        // 3. Software need (15)
        var needHits = NeedKeywords.Count(k => HasWord(text, k));
        var needPts = Math.Min(15, needHits * 4 + (text.Length > 30 ? 3 : 0));
        reasons.Add(new("software_need", needPts, 15, needHits > 0 ? $"Nội dung yêu cầu nêu {needHits} nhu cầu phần mềm cụ thể" : text.Length > 0 ? "Có nội dung yêu cầu nhưng chưa nêu rõ nhu cầu" : "Chưa có mô tả nhu cầu"));

        // 4. Engagement (10)
        var engPts = Math.Min(10, i.InteractionCount * 3 + (i.MarketingConsent ? 1 : 0));
        reasons.Add(new("engagement", engPts, 10, i.InteractionCount > 0 ? $"{i.InteractionCount} lần tương tác/đăng ký" : "Chưa có tương tác trước đó"));

        // 5. Request intent (15): demo / pricing are strong buying signals
        var (intentPts, intentWhy) = i.RequestType switch
        {
            RequestTypes.Pricing => (15, "Yêu cầu báo giá – tín hiệu mua hàng mạnh"),
            RequestTypes.Demo => (14, "Yêu cầu demo – tín hiệu quan tâm cao"),
            RequestTypes.Trial => (12, "Đăng ký dùng thử"),
            RequestTypes.Contact or RequestTypes.Lead => (8, "Yêu cầu tư vấn/liên hệ"),
            RequestTypes.Support => (3, "Yêu cầu hỗ trợ (chưa phải nhu cầu mua)"),
            RequestTypes.Discovery => (4, "Doanh nghiệp được tìm thấy chủ động, chưa có tương tác"),
            _ => (6, "Lead nhập thủ công/import"),
        };
        reasons.Add(new("request_intent", intentPts, 15, intentWhy));

        // 6. Budget (10)
        var budgetMention = HasWord(text, "ngan sach") || HasWord(text, "budget") || HasWord(text, "chi phi");
        var (budgetPts, budgetWhy) = i.Budget switch
        {
            > 0 => (10, $"Đã có ngân sách dự kiến ({i.Budget:N0})"),
            _ when budgetMention => (5, "Có đề cập ngân sách/chi phí"),
            _ => (0, "Chưa có thông tin ngân sách"),
        };
        reasons.Add(new("budget", budgetPts, 10, budgetWhy));

        // 7. Decision maker (10)
        var title = Norm(i.JobTitle);
        var (dmPts, dmWhy) = i.HasDecisionMaker switch
        {
            true => (10, "Đã xác định người ra quyết định"),
            false => (2, "Người liên hệ không phải người ra quyết định"),
            _ when title.Length > 0 && DecisionTitles.Any(t => HasWord(title, t)) => (8, $"Chức danh '{i.JobTitle}' có thẩm quyền quyết định"),
            _ => (3, "Chưa xác định người ra quyết định"),
        };
        reasons.Add(new("decision_maker", dmPts, 10, dmWhy));

        // 8. Deployment readiness / verifiable company data (10)
        var emailDomain = i.Email?.Split('@').LastOrDefault();
        var corporateEmail = emailDomain is not null && !ContactNormalizer.IsFreeMailDomain(emailDomain);
        var readiness = 0;
        var facts = new List<string>();
        if (!string.IsNullOrWhiteSpace(i.TaxCode)) { readiness += 4; facts.Add("có MST"); }
        if (corporateEmail) { readiness += 3; facts.Add("email tên miền doanh nghiệp"); }
        if (!string.IsNullOrWhiteSpace(i.Website)) { readiness += 2; facts.Add("có website"); }
        if (!string.IsNullOrWhiteSpace(i.Phone)) { readiness += 1; facts.Add("có SĐT"); }
        readiness = Math.Min(10, readiness);
        reasons.Add(new("deployment_readiness", readiness, 10, facts.Count > 0 ? "Thông tin xác minh được: " + string.Join(", ", facts) : "Thiếu thông tin doanh nghiệp để xác minh"));

        var score = Math.Clamp(reasons.Sum(r => r.Points), 0, 100);
        var grade = score >= 70 ? "HOT" : score >= 45 ? "WARM" : "COLD";
        var hasContact = !string.IsNullOrWhiteSpace(i.Phone) || !string.IsNullOrWhiteSpace(i.Email);
        var qualification = score >= 45 && hasContact && i.RequestType != RequestTypes.Support ? LeadQualifications.Qualified : LeadQualifications.Unqualified;
        var priority = grade == "HOT" || i.RequestType is RequestTypes.Demo or RequestTypes.Pricing ? "HIGH" : grade == "WARM" ? "MEDIUM" : "LOW";
        return new LeadScoreResult(score, grade, qualification, priority, reasons);
    }

    public static int? EstimateFromSizeBand(string? band) => band?.Trim() switch
    {
        "1-10" => 5, "11-50" => 30, "51-200" => 120, "201-500" => 350, "501-1000" => 750, "1000+" or ">1000" => 1500,
        _ => null
    };

    private static readonly ConcurrentDictionary<string, Regex> WordPatterns = new();

    /// <summary>
    /// Keyword match on whole words of the normalised (diacritic-free, lower-case) text: "ai" must not match inside
    /// "lai"/"hai", "kho" not inside "khong", "head" not inside "headquarter". Multi-word keywords match as a phrase.
    /// </summary>
    internal static bool HasWord(string text, string keyword) =>
        keyword.Length > 0 && text.Length > 0 && WordPatterns.GetOrAdd(keyword,
            k => new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(k).Replace(@"\ ", @"\s+")}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant)).IsMatch(text);

    private static string Norm(string? s) => string.IsNullOrWhiteSpace(s) ? "" : ContactNormalizer.RemoveDiacritics(s).ToLowerInvariant();
}
