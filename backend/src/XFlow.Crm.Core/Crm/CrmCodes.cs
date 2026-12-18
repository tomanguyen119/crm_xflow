namespace XFlow.Crm.Core.Crm;

/// <summary>CRM enum-like values. They mirror the CHECK constraints of the crm.* tables (migration 0002).</summary>
public static class CrmCodes
{
    public static readonly string[] SourceChannels = { "WEBSITE", "DISCOVERY", "MANUAL", "IMPORT", "REFERRAL", "EVENT", "OTHER" };
    public static readonly string[] ManualSourceChannels = { "MANUAL", "REFERRAL", "EVENT", "OTHER" };
    public static readonly string[] RequestTypes = { "LEAD", "DEMO", "CONTACT", "PRICING", "TRIAL", "SUPPORT", "MANUAL", "DISCOVERY", "IMPORT" };
    public static readonly string[] Grades = { "HOT", "WARM", "COLD" };
    public static readonly string[] Priorities = { "HIGH", "MEDIUM", "LOW" };
    public static readonly string[] CustomerStatuses = { "PROSPECT", "ACTIVE", "INACTIVE", "CHURNED" };
    public static readonly string[] CompanySizes = { "1-10", "11-50", "51-200", "201-500", "501-1000", "1000+" };
    public static readonly string[] ContactRoles = { "REPRESENTATIVE", "DECISION_MAKER", "IT", "BUSINESS", "FINANCE", "OTHER" };
    public static readonly string[] ActivityEntityTypes = { "LEAD", "CUSTOMER", "CONTACT", "OPPORTUNITY", "QUOTATION", "CONTRACT" };
    public static readonly string[] ActivityTypes = { "CALL", "EMAIL", "MEETING", "DEMO", "CONSULT", "DOCUMENT", "QUOTE", "FOLLOWUP", "NOTE", "SMS", "ZALO", "SYSTEM", "APPOINTMENT" };
    /// <summary>Activity lifecycle: PLANNED (calendar item, may carry a reminder) → DONE or CANCELLED. Logged interactions are DONE.</summary>
    public static readonly string[] ActivityStatuses = { "PLANNED", "DONE", "CANCELLED" };
    public static readonly string[] TaskStatuses = { "OPEN", "IN_PROGRESS", "DONE", "CANCELLED" };

    /// <summary>Lead statuses considered "open" work for an owner (used for assignment load balancing).</summary>
    public static readonly string[] OpenLeadStatuses = { "NEW", "CONTACTED", "NURTURING", "QUALIFIED" };

    /// <summary>Window in which a new registration with the same phone / email / tax code is treated as a duplicate.</summary>
    public const int DuplicateWindowDays = 180;

    private static readonly HashSet<string> SharedHostingDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "facebook.com", "fb.com", "m.facebook.com", "zalo.me", "linkedin.com", "instagram.com", "tiktok.com", "youtube.com",
        "google.com", "sites.google.com", "blogspot.com", "wordpress.com", "wixsite.com", "x.com", "twitter.com", "shopee.vn", "tiki.vn", "lazada.vn"
    };

    /// <summary>True for domains shared by many organisations (social networks, free mail, site builders) that must not identify a customer.</summary>
    public static bool IsSharedDomain(string? domain) =>
        domain is not null && (SharedHostingDomains.Contains(domain) || Leads.ContactNormalizer.IsFreeMailDomain(domain));

    public static bool In(string? value, string[] set) => value is not null && set.Contains(value);
}
