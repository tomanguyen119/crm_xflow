using System.Net;
using System.Net.Http.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Messaging;
using Xunit;

namespace XFlow.Crm.Tests.Marketing;

/// <summary>An SMS campaign that reaches the monthly SMS budget pauses (recipients stay queued) instead of skipping everyone.</summary>
public class SmsBudgetCampaignTests : IClassFixture<MarketingApiFactory>
{
    private readonly MarketingApiFactory _f;
    public SmsBudgetCampaignTests(MarketingApiFactory f) => _f = f;

    [Fact]
    public async Task Sms_campaign_pauses_when_the_monthly_budget_is_reached_and_resumes_after_it_is_raised()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var tag = Mk.UniqueTag();
        await using var c = await _f.OpenAsync();
        var phones = new[] { "0905" + Random.Shared.Next(100000, 999999), "0906" + Random.Shared.Next(100000, 999999) };
        foreach (var p in phones)
        {
            var id = await Mk.LeadAsync(c, null, phone: p);
            await Mk.TagAsync(c, "LEAD", id, tag);
        }
        var code = "SMS_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var tpl = await (await admin.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code, channel = "SMS", purpose = "MARKETING", language = "vi", name = "Ưu đãi SMS", body = "Uu dai HrOnline cho {{fullName}}",
        })).ReadJsonAsync(HttpStatusCode.Created);
        var segId = await Mk.SegmentAsync(admin, Mk.TagSegment(tag));
        var campaign = await (await admin.PostAsJsonAsync("/api/v1/marketing/campaigns", new
        {
            name = "SMS " + tag, objective = "Ưu đãi", channel = "SMS", templateId = tpl.GetProperty("id").GetInt64(), segmentId = segId,
            throttlePerMinute = 100, budget = 1_000_000m, variants = Array.Empty<object>(), links = Array.Empty<object>(),
        })).ReadJsonAsync(HttpStatusCode.Created);
        var id0 = campaign.GetProperty("id").GetInt64();
        (await (await admin.PostAsync($"/api/v1/marketing/campaigns/{id0}/audience", null)).ReadJsonAsync(HttpStatusCode.OK))
            .GetProperty("audienceCount").GetInt32().Should().Be(2);

        // budget smaller than one message
        (await admin.PutAsJsonAsync("/api/v1/messaging/sms/budget", new { monthlyBudget = 1, costPerSegment = 600, alertPercent = 80 })).EnsureSuccessStatusCode();
        try
        {
            await (await admin.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id0}/schedule", new { })).ReadJsonAsync(HttpStatusCode.OK);
            var sentBefore = _f.Sms.Sent.Count;
            await _f.RunSenderAsync(DateTime.UtcNow);

            var (status, reason) = await c.QuerySingleAsync<(string, string?)>("SELECT Status, PauseReason FROM mkt.Campaigns WHERE Id=@id0", new { id0 });
            var diag = string.Join("; ", await c.QueryAsync<string>("SELECT CONCAT(Status,'/',SkipReason,'/',Error,'/',Recipient) FROM mkt.CampaignRecipients WHERE CampaignId=@id0", new { id0 }))
                + " | " + string.Join("; ", await c.QueryAsync<string>("SELECT CONCAT(Status,'/',BlockReason,'/',Purpose,'/',Cost) FROM mkt.MessageDeliveryLogs WHERE EntityType='CAMPAIGN' AND EntityId=@id0", new { id0 }));
            status.Should().Be("PAUSED", diag);
            reason.Should().Contain("messaging.smsBudget");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE CampaignId=@id0 AND Status='QUEUED'", new { id0 })).Should().Be(2);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE Channel='SMS' AND Status='BLOCKED' AND BlockReason=@r AND EntityType='CAMPAIGN' AND EntityId=@id0",
                new { id0, r = BlockReasons.SmsBudget })).Should().Be(1);
            _f.Sms.Sent.Count.Should().Be(sentBefore);

            // raise the budget (unlimited) and resume: both recipients are sent
            (await admin.PutAsJsonAsync("/api/v1/messaging/sms/budget", new { alertPercent = 80 })).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id0}/resume", new { })).EnsureSuccessStatusCode();
            await _f.RunSenderAsync(DateTime.UtcNow.AddMinutes(1));
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE CampaignId=@id0 AND Status='SENT'", new { id0 })).Should().Be(2);
            _f.Sms.Sent.Count.Should().Be(sentBefore + 2);
        }
        finally
        {
            await c.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='messaging.smsBudget'");
        }
    }
}
