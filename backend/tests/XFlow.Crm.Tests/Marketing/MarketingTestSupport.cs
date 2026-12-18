using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Marketing;
using XFlow.Crm.Tests.Automation;

namespace XFlow.Crm.Tests.Marketing;

/// <summary>API host with stub message providers (from the automation tests), approval threshold 3 and one-minute worker ticks.</summary>
public class MarketingApiFactory : AutomationApiFactory
{
    public const int ApprovalThreshold = 3;

    protected override IDictionary<string, string?> ExtraSettings
    {
        get
        {
            var d = new Dictionary<string, string?>(base.ExtraSettings)
            {
                ["Marketing:ApprovalThreshold"] = ApprovalThreshold.ToString(),
                ["Marketing:WorkerIntervalSeconds"] = "60",
            };
            return d;
        }
    }

    public async Task<CampaignSendRun> RunSenderAsync(DateTime now)
    {
        await using var scope = ActorScope.Create(Services, ActorScope.Scheduler);
        return await scope.ServiceProvider.GetRequiredService<CampaignSender>().RunOnceAsync(now);
    }
}

/// <summary>SQL builders and API helpers for marketing tests. Every test isolates its data with a unique tag.</summary>
public static class Mk
{
    public static string UniqueTag() => "t" + Guid.NewGuid().ToString("N")[..10];
    public static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@kh.vn";

    public static Task<long> LeadAsync(IDbConnection c, string? email, bool consent = true, string grade = "WARM", int score = 50,
        string productLine = "HRONLINE", string? province = "Hà Nội", string? utmCampaign = null, long? ownerUserId = null, string? phone = null,
        string status = "NEW", string fullName = "Lê Văn Cường", DateTime? lastActivityAt = null) =>
        c.ExecuteScalarAsync<long>(@"
INSERT INTO crm.Leads (FullName, Email, NormalizedEmail, Phone, NormalizedPhone, ProductLine, RequestType, SourceChannel, SourceWebsite, MarketingConsent,
    Grade, Score, Province, UtmCampaign, OwnerUserId, Status, LastActivityAt, ConvertedAt)
OUTPUT INSERTED.Id
VALUES (@fullName, @email, LOWER(@email), @phone, @phone, @productLine, 'DEMO', 'WEBSITE', 'hronline.vn', @consent, @grade, @score, @province, @utmCampaign,
    @ownerUserId, @status, @lastActivityAt, CASE WHEN @status='CONVERTED' THEN SYSUTCDATETIME() END)",
            new { fullName, email, phone, productLine, consent, grade, score, province, utmCampaign, ownerUserId, status, lastActivityAt });

    public static Task TagAsync(IDbConnection c, string entityType, long id, string tag) =>
        c.ExecuteAsync("INSERT INTO mkt.EntityTags (EntityType, EntityId, Tag) VALUES (@entityType, @id, @tag)", new { entityType, id, tag });

    public static async Task<(long CustomerId, long ContactId)> CustomerAsync(IDbConnection c, string name, string? contactEmail, bool consent,
        string status = "ACTIVE", string? industry = "Xây dựng")
    {
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Customers (Name, NormalizedName, Status, Industry, Province) OUTPUT INSERTED.Id
VALUES (@name, UPPER(@name), @status, @industry, N'Hồ Chí Minh')", new { name, status, industry });
        var contactId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Contacts (CustomerId, FullName, Email, NormalizedEmail, IsPrimary, MarketingConsent)
OUTPUT INSERTED.Id VALUES (@id, N'Trần Thị Bình', @contactEmail, LOWER(@contactEmail), 1, @consent)", new { id, contactEmail, consent });
        return (id, contactId);
    }

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage res, HttpStatusCode expected)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, body);
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>Creates an active MARKETING email template with a tracked link placeholder and the open pixel.</summary>
    public static async Task<(long Id, string Code)> EmailTemplateAsync(HttpClient admin, bool withPixel = true, string linkKey = "demo")
    {
        var code = "CMP_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var body = $"<p>Chào {{{{fullName}}}},</p><p><a href=\"{{{{link.{linkKey}}}}}\">Đăng ký demo</a></p>" +
                   (withPixel ? "<img src=\"{{openPixelUrl}}\" width=\"1\" height=\"1\" alt=\"\">" : "");
        var res = await admin.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code, channel = "EMAIL", purpose = "MARKETING", language = "vi", name = "Chiến dịch HrOnline", subject = "Ưu đãi HrOnline cho {{fullName}}", body
        });
        var json = await res.ReadJsonAsync(HttpStatusCode.Created);
        return (json.GetProperty("id").GetInt64(), code);
    }

    public static async Task<long> SegmentAsync(HttpClient client, object definition)
    {
        var res = await client.PostAsJsonAsync("/api/v1/marketing/segments", definition);
        return (await res.ReadJsonAsync(HttpStatusCode.Created)).GetProperty("id").GetInt64();
    }

    public static object TagSegment(string tag, string entityType = "LEAD", params object[] moreRules) => new
    {
        name = "Seg " + tag, entityType, match = "ALL",
        rules = new object[] { new { field = "tags", op = "any_of", value = new[] { tag } } }.Concat(moreRules).ToArray()
    };

    public static async Task<long> CampaignAsync(HttpClient client, long templateId, long segmentId, object? variants = null, int throttle = 100,
        string? code = null, decimal? actualCost = null, string linkKey = "demo")
    {
        var res = await client.PostAsJsonAsync("/api/v1/marketing/campaigns", new
        {
            name = "Chiến dịch " + Guid.NewGuid().ToString("N")[..6], code, objective = "Tăng đăng ký demo", channel = "EMAIL", templateId, segmentId,
            throttlePerMinute = throttle, budget = 5_000_000m, actualCost,
            variants = variants ?? Array.Empty<object>(),
            links = new[] { new { key = linkKey, url = "https://hronline.vn/demo?ref=mail", appendUtm = true } }
        });
        return (await res.ReadJsonAsync(HttpStatusCode.Created)).GetProperty("id").GetInt64();
    }
}
