using System.Globalization;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Crm;

namespace XFlow.Crm.Core.Leads;

/// <summary>Permissions of lead enrichment / assignment rules / merge and nurture sequences (seeded by migration 1020).</summary>
public static class LeadNurturePermissions
{
    public const string LeadsMerge = "leads.merge", LeadRulesManage = "leads.rules.manage",
        NurtureView = "nurture.view", NurtureManage = "nurture.manage", NurtureEnroll = "nurture.enroll";
}

/// <summary>Enum-like values of the mkt.Nurture* tables (CHECK constraints of migration 1020).</summary>
public static class NurtureCodes
{
    public const string Draft = "DRAFT", Active = "ACTIVE", Paused = "PAUSED", Archived = "ARCHIVED";
    public static readonly string[] SequenceStatuses = { Draft, Active, Paused, Archived };

    public const string EnrollmentActive = "ACTIVE", EnrollmentCompleted = "COMPLETED", EnrollmentExited = "EXITED";
    public static readonly string[] EnrollmentStatuses = { EnrollmentActive, EnrollmentCompleted, EnrollmentExited };

    public const string SourceManual = "MANUAL", SourceSegment = "SEGMENT", SourceAuto = "AUTO";

    public const string ExitReplied = "REPLIED", ExitConverted = "CONVERTED", ExitUnsubscribed = "UNSUBSCRIBED", ExitOpportunity = "OPPORTUNITY_CREATED",
        ExitDisqualified = "DISQUALIFIED", ExitManual = "MANUAL", ExitMerged = "MERGED", ExitLeadDeleted = "LEAD_DELETED", ExitArchived = "SEQUENCE_ARCHIVED";
    public static readonly string[] ExitReasons = { ExitReplied, ExitConverted, ExitUnsubscribed, ExitOpportunity, ExitDisqualified, ExitManual, ExitMerged, ExitLeadDeleted, ExitArchived };

    public const string RunPending = "PENDING", RunSent = "SENT", RunSkipped = "SKIPPED", RunFailed = "FAILED";

    public const string EvEnrolled = "ENROLLED", EvStepSent = "STEP_SENT", EvStepSkipped = "STEP_SKIPPED", EvStepFailed = "STEP_FAILED",
        EvStepDeferred = "STEP_DEFERRED", EvOpened = "OPENED", EvClicked = "CLICKED", EvReplied = "REPLIED", EvExited = "EXITED", EvCompleted = "COMPLETED";

    public const int MaxSteps = 20, MaxDelayDays = 365, MaxDeferrals = 5;

    /// <summary>Default send days: Monday–Friday (index 0 = Monday … 6 = Sunday).</summary>
    public const string DefaultSendDays = "1111100";
}

/// <summary>Business-hours window of a sequence, in Vietnamese local time. SendDays: 7 chars '0'/'1', Monday first.</summary>
public sealed record NurtureWindow(int StartHour, int EndHour, string SendDays, bool SkipHolidays)
{
    public static NurtureWindow Default { get; } = new(8, 17, NurtureCodes.DefaultSendDays, true);

    public static IReadOnlyDictionary<string, string[]> Validate(int startHour, int endHour, string? sendDays)
    {
        var e = new Dictionary<string, string[]>();
        if (startHour is < 0 or > 23) e["sendWindowStartHour"] = new[] { "The start hour must be between 0 and 23." };
        if (endHour is < 1 or > 24) e["sendWindowEndHour"] = new[] { "The end hour must be between 1 and 24." };
        if (endHour <= startHour) e["sendWindowEndHour"] = new[] { "The end hour must be after the start hour." };
        if (sendDays is null || sendDays.Length != 7 || sendDays.Any(c => c is not ('0' or '1')) || !sendDays.Contains('1'))
            e["sendDays"] = new[] { "Select at least one send day (7 flags, Monday first)." };
        return e;
    }
}

/// <summary>When a nurture step may go out: delay after the previous step, then moved into the sequence's business-hours window (Vietnam time).</summary>
public static class NurtureSchedule
{
    public static DateTime Due(DateTime fromUtc, int delayDays, int delayHours, NurtureWindow window, IHolidayCalendar holidays) =>
        Align(fromUtc.AddDays(delayDays).AddHours(delayHours), window, holidays);

    private static bool DayAllowed(DateTime localDate, NurtureWindow w, IHolidayCalendar holidays)
    {
        var idx = ((int)localDate.DayOfWeek + 6) % 7; // Monday = 0
        if (w.SendDays.Length != 7 || w.SendDays[idx] != '1') return false;
        return !(w.SkipHolidays && holidays.IsHoliday(DateOnly.FromDateTime(localDate)));
    }

    /// <summary>True when the instant lies inside the window (allowed day, StartHour ≤ local hour &lt; EndHour).</summary>
    public static bool IsInWindow(DateTime utc, NurtureWindow w, IHolidayCalendar holidays)
    {
        var local = VietnamTime.ToLocal(utc);
        return DayAllowed(local.Date, w, holidays) && local.TimeOfDay >= TimeSpan.FromHours(w.StartHour) && local.TimeOfDay < TimeSpan.FromHours(w.EndHour);
    }

    /// <summary>The first instant at or after <paramref name="utc"/> inside the window (unchanged when already inside).</summary>
    public static DateTime Align(DateTime utc, NurtureWindow w, IHolidayCalendar holidays)
    {
        var local = VietnamTime.ToLocal(utc);
        var start = TimeSpan.FromHours(w.StartHour);
        var end = TimeSpan.FromHours(w.EndHour);
        for (var i = 0; i < 400; i++)
        {
            var day = local.Date.AddDays(i);
            if (!DayAllowed(day, w, holidays)) continue;
            if (i == 0)
            {
                if (local.TimeOfDay >= end) continue;
                if (local.TimeOfDay >= start) return DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            }
            return VietnamTime.StartOfDayUtc(day).Add(start);
        }
        return DateTime.SpecifyKind(utc, DateTimeKind.Utc); // no allowed day within 400 days (cannot happen with a validated window)
    }
}

/// <summary>One entry of a lead's enrichment log (what the intake pipeline changed, derived or matched).</summary>
public sealed record EnrichmentEntry(string Step, string? Field, string? OldValue, string? NewValue, string? Detail);

public static class EnrichmentSteps
{
    public const string NormalizePhone = "NORMALIZE_PHONE", NormalizeEmail = "NORMALIZE_EMAIL", NormalizeCompany = "NORMALIZE_COMPANY",
        InvalidPhone = "INVALID_PHONE", DeriveDomain = "DERIVE_DOMAIN", FreeMailIgnored = "FREE_MAIL_IGNORED", MatchCustomer = "MATCH_CUSTOMER",
        MatchContact = "MATCH_CONTACT", MatchLead = "MATCH_LEAD", SimilarLeads = "SIMILAR_LEADS", Assignment = "ASSIGNMENT", Merge = "MERGE";
}

/// <summary>Pure part of the intake enrichment pipeline: company domain derivation and the normalisation log.</summary>
public static class LeadEnrichment
{
    /// <summary>
    /// The company's own web domain: the website domain unless it is a shared host (social network, site builder), otherwise the e-mail
    /// domain unless it is free mail (gmail, yahoo…) or shared. Null when neither identifies an organisation.
    /// </summary>
    public static string? CompanyDomain(string? emailDomain, string? websiteDomain)
    {
        if (websiteDomain is not null && !CrmCodes.IsSharedDomain(websiteDomain)) return websiteDomain.ToLowerInvariant();
        if (emailDomain is not null && !CrmCodes.IsSharedDomain(emailDomain)) return emailDomain.ToLowerInvariant();
        return null;
    }

    public static IReadOnlyList<EnrichmentEntry> Describe(string? rawPhone, string? normPhone, string? rawEmail, string? normEmail, string? company,
        string? normCompany, string? emailDomain, string? websiteDomain)
    {
        var list = new List<EnrichmentEntry>();
        if (rawPhone is not null)
        {
            if (normPhone is null) list.Add(new(EnrichmentSteps.InvalidPhone, "phone", rawPhone, null, "Not a valid Vietnamese or international phone number; not used for matching."));
            else if (normPhone != rawPhone.Trim()) list.Add(new(EnrichmentSteps.NormalizePhone, "phone", rawPhone, normPhone, null));
        }
        if (rawEmail is not null && normEmail is not null && normEmail != rawEmail.Trim())
            list.Add(new(EnrichmentSteps.NormalizeEmail, "email", rawEmail, normEmail, null));
        if (company is not null && normCompany is not null)
            list.Add(new(EnrichmentSteps.NormalizeCompany, "companyName", company, normCompany, "Matching key (no diacritics or legal-form words)."));
        var domain = CompanyDomain(emailDomain, websiteDomain);
        if (emailDomain is not null && CrmCodes.IsSharedDomain(emailDomain))
            list.Add(new(EnrichmentSteps.FreeMailIgnored, "email", emailDomain, null, "Free / shared mail domain: not used to identify the company."));
        if (domain is not null)
            list.Add(new(EnrichmentSteps.DeriveDomain, "companyDomain", null, domain, domain == websiteDomain ? "From the website." : "From the corporate e-mail address."));
        return list;
    }
}

/// <summary>Why another lead looks like the same person / company, and a 0–100 confidence.</summary>
public sealed record DuplicateFacts(string? NormalizedPhone, string? NormalizedEmail, string? TaxCode, string? CompanyDomain, string? NormalizedCompanyName);

public static class DuplicateMatcher
{
    public const string Phone = "PHONE", Email = "EMAIL", TaxCode = "TAX_CODE", Domain = "COMPANY_DOMAIN", CompanyName = "COMPANY_NAME";

    public static (IReadOnlyList<string> Reasons, int Confidence) Compare(DuplicateFacts a, DuplicateFacts b)
    {
        var reasons = new List<string>();
        var score = 0;
        static bool Eq(string? x, string? y) => x is not null && y is not null && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        if (Eq(a.TaxCode, b.TaxCode)) { reasons.Add(TaxCode); score += 50; }
        if (Eq(a.NormalizedPhone, b.NormalizedPhone)) { reasons.Add(Phone); score += 40; }
        if (Eq(a.NormalizedEmail, b.NormalizedEmail)) { reasons.Add(Email); score += 40; }
        if (Eq(a.CompanyDomain, b.CompanyDomain)) { reasons.Add(Domain); score += 20; }
        if (Eq(a.NormalizedCompanyName, b.NormalizedCompanyName)) { reasons.Add(CompanyName); score += 25; }
        return (reasons, Math.Min(100, score));
    }
}

/// <summary>A configured assignment rule (crm.LeadAssignmentRules). Empty condition lists match everything.</summary>
public sealed record AssignmentRuleSpec(long Id, string Name, int Priority, IReadOnlyList<string> ProductLines, IReadOnlyList<string> Provinces,
    IReadOnlyList<string> SourceChannels, IReadOnlyList<string> SourceWebsites, string Method, long? LastAssignedUserId);

public sealed record AssignmentFacts(string? ProductLine, string? Province, string SourceChannel, string? SourceWebsite);

public sealed record MemberLoad(long UserId, int OpenLeadCount, DateTime? LastAssignedAt);

public static class AssignmentMethods
{
    public const string RoundRobin = "ROUND_ROBIN", LeastLoaded = "LEAST_LOADED";
    public static readonly string[] All = { RoundRobin, LeastLoaded };
}

public static class AssignmentRuleMatcher
{
    private static readonly string[] ProvincePrefixes = { "thanh pho ", "tp. ", "tp.", "tp ", "tinh " };

    /// <summary>Lower-case, diacritic-free province without "Tỉnh" / "Thành phố" / "TP." (so "TP. Hồ Chí Minh" = "Hồ Chí Minh").</summary>
    public static string? NormalizeProvince(string? province)
    {
        if (string.IsNullOrWhiteSpace(province)) return null;
        var s = ContactNormalizer.RemoveDiacritics(province.Trim()).ToLower(CultureInfo.InvariantCulture);
        foreach (var p in ProvincePrefixes)
            if (s.StartsWith(p, StringComparison.Ordinal)) { s = s[p.Length..]; break; }
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return s.Length == 0 ? null : s;
    }

    public static bool Matches(AssignmentRuleSpec rule, AssignmentFacts f)
    {
        if (rule.ProductLines.Count > 0 && (f.ProductLine is null || !rule.ProductLines.Contains(f.ProductLine, StringComparer.OrdinalIgnoreCase))) return false;
        if (rule.Provinces.Count > 0)
        {
            var p = NormalizeProvince(f.Province);
            if (p is null || !rule.Provinces.Any(x => NormalizeProvince(x) == p)) return false;
        }
        if (rule.SourceChannels.Count > 0 && !rule.SourceChannels.Contains(f.SourceChannel, StringComparer.OrdinalIgnoreCase)) return false;
        if (rule.SourceWebsites.Count > 0 && (f.SourceWebsite is null || !rule.SourceWebsites.Contains(f.SourceWebsite, StringComparer.OrdinalIgnoreCase))) return false;
        return true;
    }

    /// <summary>Matching rules in evaluation order (Priority ascending, then Id).</summary>
    public static IEnumerable<AssignmentRuleSpec> Matching(IEnumerable<AssignmentRuleSpec> rules, AssignmentFacts f) =>
        rules.OrderBy(r => r.Priority).ThenBy(r => r.Id).Where(r => Matches(r, f));

    /// <summary>Round robin over the active members (ascending user id): the member after the last assigned one, wrapping around.</summary>
    public static long? PickRoundRobin(IReadOnlyCollection<long> activeMembers, long? lastAssignedUserId)
    {
        if (activeMembers.Count == 0) return null;
        var sorted = activeMembers.Distinct().OrderBy(x => x).ToList();
        if (lastAssignedUserId is null) return sorted[0];
        return sorted.FirstOrDefault(x => x > lastAssignedUserId.Value) is var next && next != 0 ? next : sorted[0];
    }

    /// <summary>Fewest open leads; ties → least recently assigned (never assigned first) → lowest id.</summary>
    public static long? PickLeastLoaded(IEnumerable<MemberLoad> members) =>
        members.OrderBy(m => m.OpenLeadCount).ThenBy(m => m.LastAssignedAt ?? DateTime.MinValue).ThenBy(m => m.UserId)
            .Select(m => (long?)m.UserId).FirstOrDefault();

    /// <summary>Splits a comma / semicolon / newline separated list into trimmed distinct values.</summary>
    public static IReadOnlyList<string> SplitList(string? csv) =>
        string.IsNullOrWhiteSpace(csv) ? Array.Empty<string>()
            : csv.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Exit conditions configured on a sequence.</summary>
public sealed record NurtureExitFlags(bool OnReply, bool OnConverted, bool OnUnsubscribe, bool OnOpportunity, bool OnDisqualified);

/// <summary>Current facts about an enrolled lead.</summary>
public sealed record NurtureExitFacts(bool LeadDeleted, bool LeadMerged, string LeadStatus, bool HasOpportunity, bool Replied, bool Unsubscribed);

public static class NurtureExitEvaluator
{
    /// <summary>Lead statuses a lead may be (auto-)enrolled from.</summary>
    public static readonly string[] EnrollableStatuses = { "NEW", "CONTACTED", "NURTURING", "QUALIFIED" };

    /// <summary>The reason the enrollment must stop now, or null to continue. A deleted or merged lead always stops.</summary>
    public static string? Evaluate(NurtureExitFlags f, NurtureExitFacts x)
    {
        if (x.LeadDeleted) return NurtureCodes.ExitLeadDeleted;
        if (x.LeadMerged) return NurtureCodes.ExitMerged;
        if (f.OnConverted && x.LeadStatus == "CONVERTED") return NurtureCodes.ExitConverted;
        if (f.OnOpportunity && x.HasOpportunity) return NurtureCodes.ExitOpportunity;
        if (f.OnDisqualified && x.LeadStatus == "UNQUALIFIED") return NurtureCodes.ExitDisqualified;
        if (f.OnReply && x.Replied) return NurtureCodes.ExitReplied;
        if (f.OnUnsubscribe && x.Unsubscribed) return NurtureCodes.ExitUnsubscribed;
        return null;
    }
}
