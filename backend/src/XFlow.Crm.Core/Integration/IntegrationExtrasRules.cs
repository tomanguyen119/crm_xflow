using System.Security.Cryptography;
using System.Text;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Security;

namespace XFlow.Crm.Core.Integration;

/// <summary>A permission an integration application (website / partner) can be granted on the public API.</summary>
public sealed record IntegrationScopeInfo(string Code, string Label, string Description);

/// <summary>A website-facing endpoint of the public API (/api/integration/v1/...), with the scope it requires.</summary>
public sealed record PublicEndpointInfo(string Method, string Path, string? Scope, string Description);

/// <summary>Scopes of the public integration API. An application can only call endpoints whose scope it was granted.</summary>
public static class IntegrationScopes
{
    public const string LeadWrite = "lead.write", TrialWrite = "trial.write", EventsWrite = "events.write",
        CustomerRead = "customer.read", LicenseRead = "license.read", LicenseActivate = "license.activate", UsageWrite = "usage.write";

    public static readonly IReadOnlyList<IntegrationScopeInfo> All = new[]
    {
        new IntegrationScopeInfo(LeadWrite, "Gửi đăng ký tư vấn / demo / liên hệ / báo giá / hỗ trợ",
            "Submit lead-type requests (leads, demo, contact, pricing, support)."),
        new IntegrationScopeInfo(TrialWrite, "Gửi đăng ký dùng thử", "Submit trial requests; the CRM creates a lead and a trial record."),
        new IntegrationScopeInfo(EventsWrite, "Gửi sự kiện website", "Post website events (trial.activated, account.created, customer.updated)."),
        new IntegrationScopeInfo(CustomerRead, "Đọc trạng thái khách hàng", "Read the sync-safe status of a registration (lead status, trials, licences) of this application."),
        new IntegrationScopeInfo(LicenseRead, "Kiểm tra bản quyền", "Verify an activation key bound to an instance."),
        new IntegrationScopeInfo(LicenseActivate, "Kích hoạt bản quyền", "Activate a licence key on a domain / instance."),
        new IntegrationScopeInfo(UsageWrite, "Gửi dữ liệu sử dụng sản phẩm", "Push active users per installed product of a customer (health score, upsell)."),
    };

    /// <summary>Scopes the four seeded websites had before scopes existed.</summary>
    public static readonly string[] LegacyDefault = { LeadWrite, TrialWrite, EventsWrite };

    public static bool IsValid(string scope) => All.Any(s => s.Code == scope);

    public static IReadOnlyList<string> Parse(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? Array.Empty<string>()
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    /// <summary>Public endpoints; Path is relative to /api/integration/v1.</summary>
    public static readonly IReadOnlyList<PublicEndpointInfo> Endpoints = new[]
    {
        new PublicEndpointInfo("GET", "ping", null, "Kiểm tra key, chữ ký và đồng hồ / credential check."),
        new PublicEndpointInfo("POST", "leads", LeadWrite, "Đăng ký nhận tư vấn / generic lead."),
        new PublicEndpointInfo("POST", "demo-requests", LeadWrite, "Đăng ký demo."),
        new PublicEndpointInfo("POST", "contact-requests", LeadWrite, "Form liên hệ."),
        new PublicEndpointInfo("POST", "pricing-requests", LeadWrite, "Yêu cầu báo giá."),
        new PublicEndpointInfo("POST", "support-requests", LeadWrite, "Yêu cầu hỗ trợ."),
        new PublicEndpointInfo("POST", "trial-requests", TrialWrite, "Đăng ký dùng thử: tạo lead + bản ghi dùng thử."),
        new PublicEndpointInfo("POST", "webhook/events", EventsWrite, "Sự kiện từ website (trial.activated, account.created, customer.updated)."),
        new PublicEndpointInfo("POST", "message-replies", EventsWrite, "Tin trả lời của người nhận (email/Zalo/SMS) cho bước chờ phản hồi của chiến dịch."),
        new PublicEndpointInfo("GET", "customers/status", CustomerRead, "Trạng thái đăng ký theo externalRef / email (không dữ liệu nội bộ)."),
        new PublicEndpointInfo("POST", "licenses/activate", LicenseActivate, "Kích hoạt mã bản quyền trên domain / instance."),
        new PublicEndpointInfo("POST", "licenses/verify", LicenseRead, "Kiểm tra mã bản quyền đã kích hoạt."),
        new PublicEndpointInfo("POST", "usage", UsageWrite, "Số người dùng hoạt động theo sản phẩm của khách hàng (theo mã số thuế / externalRef)."),
    };

    /// <summary>Scope required by a public endpoint (relative path, e.g. "trial-requests"); null = any authenticated application.</summary>
    public static string? RequiredFor(string endpoint)
    {
        var e = endpoint.Trim('/').ToLowerInvariant();
        return Endpoints.FirstOrDefault(x => x.Path == e)?.Scope;
    }
}

/// <summary>A CRM event that can be pushed to subscribed applications.</summary>
public sealed record OutboundEventInfo(string Code, string Label, string Description, IReadOnlyList<string> Statuses);

/// <summary>Catalogue of CRM → website events available to webhook subscriptions.</summary>
public static class OutboundEvents
{
    public const string ProjectStatusChanged = "project.status_changed", TrialStatusChanged = "trial.status_changed",
        LicenseStatusChanged = "license.status_changed", Ping = "integration.ping",
        CustomerAccountProvisioned = "customer.account_provisioned", CustomerAccountStatusChanged = "customer.account_status_changed";

    /// <summary>Portal account events: entity = the customer's portal user (sec.Users, UserType CUSTOMER).</summary>
    public static bool IsAccountEvent(string eventType) => eventType is CustomerAccountProvisioned or CustomerAccountStatusChanged;

    public static readonly IReadOnlyList<OutboundEventInfo> All = new[]
    {
        new OutboundEventInfo(EventTypes.LeadStatusChanged, "Trạng thái tư vấn thay đổi", "Lead status changed.",
            new[] { "received", "contacted", "consulting", "qualified", "not_qualified", "converted" }),
        new OutboundEventInfo(EventTypes.LeadConverted, "Lead chuyển thành cơ hội", "Lead converted.", new[] { "converted" }),
        new OutboundEventInfo(EventTypes.OpportunityStageChanged, "Giai đoạn cơ hội thay đổi", "Opportunity stage changed.",
            new[] { "consulting", "demo", "proposal", "contract_pending", "won", "closed_lost" }),
        new OutboundEventInfo(EventTypes.OpportunityWon, "Đã chốt", "Opportunity won.", new[] { "won" }),
        new OutboundEventInfo(EventTypes.ContractSigned, "Đã ký hợp đồng", "Contract signed.", new[] { "contract_signed" }),
        new OutboundEventInfo(EventTypes.PaymentConfirmed, "Đã xác nhận thanh toán", "Payment confirmed.", new[] { "payment_confirmed" }),
        new OutboundEventInfo(EventTypes.ContractDeploymentReady, "Sẵn sàng triển khai", "Contract ready for deployment.", new[] { "deployment" }),
        new OutboundEventInfo(ProjectStatusChanged, "Trạng thái triển khai thay đổi", "Deployment project status changed.",
            ProjectSyncStatus.Labels.Keys.ToList()),
        new OutboundEventInfo(TrialStatusChanged, "Trạng thái dùng thử thay đổi", "Trial status changed.",
            TrialStatuses.SyncLabels.Keys.ToList()),
        new OutboundEventInfo(LicenseStatusChanged, "Trạng thái kích hoạt bản quyền thay đổi", "Licence activation status changed.",
            LicenseStatuses.SyncLabels.Keys.ToList()),
        new OutboundEventInfo(CustomerAccountProvisioned, "Đã cấp tài khoản khách hàng", "Customer portal account provisioned (status + references only).",
            new[] { "account_provisioned" }),
        new OutboundEventInfo(CustomerAccountStatusChanged, "Trạng thái tài khoản khách hàng thay đổi", "Customer portal account activated / disabled / deleted.",
            new[] { "account_active", "account_disabled", "account_deleted" }),
    };

    public static bool IsSubscribable(string eventType) => All.Any(e => e.Code == eventType);

    public static IReadOnlyList<string> Codes => All.Select(e => e.Code).ToList();
}

public static class ProjectSyncStatus
{
    /// <summary>Outbound status vocabulary for deployment projects ("project_" + lower-case project status).</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["project_pending"] = "Chờ triển khai", ["project_kickoff"] = "Khởi động dự án", ["project_survey"] = "Khảo sát",
        ["project_business_analysis"] = "Phân tích nghiệp vụ", ["project_solution_design"] = "Thiết kế giải pháp",
        ["project_configuration"] = "Cấu hình hệ thống", ["project_custom_development"] = "Phát triển tùy biến",
        ["project_integration"] = "Tích hợp hệ thống", ["project_data_migration"] = "Chuyển đổi dữ liệu", ["project_testing"] = "Kiểm thử",
        ["project_training"] = "Đào tạo", ["project_uat"] = "Kiểm thử chấp nhận (UAT)", ["project_acceptance"] = "Nghiệm thu",
        ["project_go_live"] = "Vận hành chính thức", ["project_warranty"] = "Bảo hành", ["project_completed"] = "Hoàn thành",
        ["project_on_hold"] = "Tạm dừng", ["project_cancelled"] = "Đã hủy",
    };

    public static string? From(string? projectStatus) =>
        projectStatus is null ? null : Labels.ContainsKey("project_" + projectStatus.ToLowerInvariant()) ? "project_" + projectStatus.ToLowerInvariant() : null;
}

/// <summary>Outbound status vocabulary of customer portal accounts (no e-mail, name or any credential is ever sent).</summary>
public static class AccountSyncStatus
{
    public const string Active = "ACTIVE", Disabled = "DISABLED", Deleted = "DELETED";

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["account_provisioned"] = "Đã cấp tài khoản", ["account_active"] = "Tài khoản đang hoạt động",
        ["account_disabled"] = "Tài khoản bị khóa", ["account_deleted"] = "Tài khoản đã xóa",
    };

    /// <summary>Opaque reference of a portal account shared with the websites.</summary>
    public static string Ref(long userId) => $"PA-{userId}";
}

public static class TrialStatuses
{
    public const string Requested = "REQUESTED", Active = "ACTIVE", Expired = "EXPIRED", Converted = "CONVERTED", Cancelled = "CANCELLED";
    public static readonly string[] All = { Requested, Active, Expired, Converted, Cancelled };
    public const int DefaultDays = 14, MaxDays = 365, MaxWebsiteDays = 90;

    public static readonly IReadOnlyDictionary<string, string> SyncLabels = new Dictionary<string, string>
    {
        ["trial_requested"] = "Đã nhận đăng ký dùng thử", ["trial_active"] = "Đang dùng thử", ["trial_extended"] = "Đã gia hạn dùng thử",
        ["trial_expired"] = "Hết hạn dùng thử", ["trial_converted"] = "Đã chuyển sang mua", ["trial_cancelled"] = "Đã hủy dùng thử",
    };

    public static string SyncStatus(string status, bool extended) => extended ? "trial_extended" : "trial_" + status.ToLowerInvariant();
}

public static class LicenseStatuses
{
    public const string Issued = "ISSUED", Active = "ACTIVE", Suspended = "SUSPENDED", Revoked = "REVOKED", Expired = "EXPIRED";
    public static readonly string[] All = { Issued, Active, Suspended, Revoked, Expired };

    public static readonly IReadOnlyDictionary<string, string> SyncLabels = new Dictionary<string, string>
    {
        ["license_issued"] = "Đã cấp mã kích hoạt", ["license_active"] = "Đã kích hoạt", ["license_suspended"] = "Tạm khóa bản quyền",
        ["license_revoked"] = "Đã thu hồi bản quyền", ["license_expired"] = "Bản quyền hết hạn",
    };

    public static string SyncStatus(string status) => "license_" + status.ToLowerInvariant();
}

/// <summary>Licence activation keys: XFL-XXXXX-XXXXX-XXXXX-XXXXX (Crockford-like alphabet without ambiguous characters).</summary>
public static class ActivationKeys
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Generate()
    {
        var sb = new StringBuilder("XFL");
        for (var g = 0; g < 4; g++)
        {
            sb.Append('-');
            for (var i = 0; i < 5; i++) sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        }
        return sb.ToString();
    }

    /// <summary>Upper-case, whitespace removed; null when the value cannot be a key.</summary>
    public static string? Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var k = new string(key.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        return k.Length is >= 10 and <= 64 && k.All(c => c == '-' || char.IsAsciiLetterOrDigit(c)) ? k : null;
    }

    public static string Hash(string normalizedKey) => RequestSigning.Sha256Hex(normalizedKey);
}
