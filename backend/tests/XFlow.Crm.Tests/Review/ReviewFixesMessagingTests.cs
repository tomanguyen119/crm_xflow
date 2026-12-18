using System.Net;
using System.Net.Http.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Tests.Automation;

namespace XFlow.Crm.Tests.Review;

/// <summary>
/// P3: marketing consent is the consent recorded for the address actually messaged. P4: the weekly marketing cap is per person
/// across channels; unsubscribe stays per address and channel. SMS daily quota follows the Vietnamese calendar day.
/// </summary>
public class ReviewFixesMessagingTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public ReviewFixesMessagingTests(AutomationApiFactory f) => _f = f;

    private async Task<string> TemplateAsync(string channel, string purpose)
    {
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var code = "RV_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var res = await mm.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code, channel, purpose, language = "vi", name = "Bản tin", subject = "Bản tin", body = "Chào {{fullName}} {{unsubscribeUrl}}"
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return code;
    }

    private async Task<long> LeadAsync(string? email, string? phone, bool consent)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Leads (FullName, Email, NormalizedEmail, Phone, NormalizedPhone, MarketingConsent)
OUTPUT INSERTED.Id VALUES (N'Người nhận', @email, @email, @phone, @phone, @consent)", new { email, phone, consent });
    }

    private async Task<SendResult> SendAsync(string channel, string template, string to, bool contextConsent, string purpose = "MARKETING")
    {
        await using var scope = _f.AutomationScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage(channel, purpose, to, template, "vi",
            new Dictionary<string, object?> { ["fullName"] = "Khách", ["marketingConsent"] = contextConsent }));
    }

    private static string Phone() => "09" + Random.Shared.Next(10_000_000, 99_999_999);

    [Fact]
    public async Task Consent_is_checked_for_the_recipient_address_not_taken_from_the_workflow_context()
    {
        var template = await TemplateAsync("EMAIL", "MARKETING");
        var consenting = $"yes-{Guid.NewGuid():N}@kh.vn";
        var other = $"no-{Guid.NewGuid():N}@kh.vn";
        await LeadAsync(consenting, null, consent: true);
        await LeadAsync(other, null, consent: false);

        // a workflow triggered by the consenting lead but sending to another address must not borrow its consent
        var borrowed = await SendAsync("EMAIL", template, other, contextConsent: true);
        borrowed.BlockReason.Should().Be(BlockReasons.NoConsent);
        // an unknown address has no consent at all
        (await SendAsync("EMAIL", template, $"nobody-{Guid.NewGuid():N}@kh.vn", contextConsent: true)).BlockReason.Should().Be(BlockReasons.NoConsent);
        // the consent recorded for the address counts even when the caller's context says otherwise
        (await SendAsync("EMAIL", template, consenting.ToUpperInvariant(), contextConsent: false)).Status.Should().Be("SENT");
    }

    [Fact]
    public async Task Weekly_marketing_cap_counts_every_channel_of_the_person_and_unsubscribe_stays_per_channel()
    {
        var template = await TemplateAsync("EMAIL", "MARKETING");
        var email = $"cap-{Guid.NewGuid():N}@kh.vn";
        var phone = Phone();
        await LeadAsync(email, phone, consent: true);
        var smsRecipient = RecipientNormalizer.NormalizeVnPhone(phone)!;
        await using (var c = await _f.OpenAsync())
        {
            // 3 marketing SMS (= the weekly cap configured for the factory) already reached this person this week
            for (var i = 0; i < 3; i++)
                await c.ExecuteAsync("INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, TemplateCode, Status) VALUES ('SMS','MARKETING',@smsRecipient,'X','SENT')",
                    new { smsRecipient });
        }
        (await SendAsync("EMAIL", template, email, contextConsent: true)).BlockReason.Should().Be(BlockReasons.FrequencyCap);

        // unsubscribing SMS does not unsubscribe the person's email
        var email2 = $"unsub-{Guid.NewGuid():N}@kh.vn";
        var phone2 = Phone();
        await LeadAsync(email2, phone2, consent: true);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("INSERT INTO mkt.UnsubscribeRecords (Channel, Recipient, Reason, Source) VALUES ('SMS', @r, N'Không nhận SMS', 'TEST')",
                new { r = RecipientNormalizer.NormalizeVnPhone(phone2) });
        (await SendAsync("EMAIL", template, email2, contextConsent: true)).Status.Should().Be("SENT");
    }

    [Fact]
    public async Task Sms_daily_quota_counts_the_vietnamese_calendar_day()
    {
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var code = "SMSVN_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        (await mm.PostAsJsonAsync("/api/v1/message-templates", new { code, channel = "SMS", name = "Thông báo", body = "Ma {{leadCode}}" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var dayStart = VietnamTime.StartOfTodayUtc(DateTime.UtcNow);
        int before;
        await using (var c = await _f.OpenAsync())
        {
            before = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE Channel='SMS' AND CreatedAt >= @dayStart AND Status IN ('QUEUED','SENT','DELIVERED')",
                new { dayStart });
            // two sent just before 00:00 ICT (yesterday in Vietnam), two just after (today in Vietnam)
            foreach (var at in new[] { dayStart.AddMinutes(-2), dayStart.AddMinutes(-1), dayStart.AddMinutes(1), dayStart.AddMinutes(2) })
                await c.ExecuteAsync("INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, TemplateCode, Status, CreatedAt) VALUES ('SMS','TRANSACTIONAL','84900000000','X','SENT',@at)",
                    new { at });
        }
        _f.Sms.DailyLimit = before + 3;
        try
        {
            (await SendAsync("SMS", code, "0912000111", false, "TRANSACTIONAL")).Status.Should().Be("SENT", "yesterday's (ICT) messages do not use today's quota");
            (await SendAsync("SMS", code, "0912000112", false, "TRANSACTIONAL")).BlockReason.Should().Be(BlockReasons.DailyLimit,
                "messages sent after 00:00 ICT count against today's quota");
        }
        finally { _f.Sms.DailyLimit = null; }
    }
}
