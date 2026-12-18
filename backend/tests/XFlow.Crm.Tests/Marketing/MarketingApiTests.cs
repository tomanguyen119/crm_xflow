using XFlow.Crm.Core.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Tests.Marketing;

public class MarketingApiTests : IClassFixture<MarketingApiFactory>
{
    private readonly MarketingApiFactory _f;
    public MarketingApiTests(MarketingApiFactory f) => _f = f;

    private static readonly Regex ClickUrl = new(@"https://crm\.test\.local/api/public/m/c/([A-Za-z0-9_\-\.]+)", RegexOptions.Compiled);
    private static readonly Regex OpenUrl = new(@"https://crm\.test\.local/api/public/m/o/([A-Za-z0-9_\-\.]+)", RegexOptions.Compiled);

    private async Task<JsonElement> PreviewAsync(HttpClient client, object body, HttpStatusCode expected = HttpStatusCode.OK) =>
        await (await client.PostAsJsonAsync("/api/v1/marketing/segments/preview", body)).ReadJsonAsync(expected);

    private static object Rule(string field, string op, object value) => new { field, op, value };

    private static int Reason(JsonElement list, string reason) =>
        list.EnumerateArray().Where(x => x.GetProperty("reason").GetString() == reason).Select(x => x.GetProperty("count").GetInt32()).SingleOrDefault();

    // ============================================================================ segments
    [Fact]
    public async Task Segment_preview_counts_matching_leads_and_reports_channel_eligibility()
    {
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        var tag = Mk.UniqueTag();
        await using var c = await _f.OpenAsync();
        var emailA = Mk.Email("a");
        var a = await Mk.LeadAsync(c, emailA, grade: "HOT", score: 80);
        var b = await Mk.LeadAsync(c, Mk.Email("b"), grade: "HOT", score: 90);
        var cc = await Mk.LeadAsync(c, Mk.Email("c"), grade: "COLD", score: 85);
        var d = await Mk.LeadAsync(c, Mk.Email("d"), grade: "HOT", score: 30, lastActivityAt: DateTime.UtcNow.AddDays(-100));
        var e = await Mk.LeadAsync(c, Mk.Email("e"), consent: false, grade: "HOT", score: 70);
        var dup = await Mk.LeadAsync(c, emailA.ToUpperInvariant(), grade: "HOT", score: 75);             // same person as A
        var g = await Mk.LeadAsync(c, null, grade: "HOT", score: 60, phone: "0912345678");                 // no email
        var unsubEmail = Mk.Email("h");
        var h = await Mk.LeadAsync(c, unsubEmail, grade: "HOT", score: 65);
        await c.ExecuteAsync("INSERT INTO mkt.UnsubscribeRecords (Channel, Recipient, Source) VALUES ('EMAIL', @r, 'TEST')", new { r = unsubEmail });
        await Mk.LeadAsync(c, Mk.Email("x"), grade: "HOT", score: 99);                                    // not tagged
        foreach (var id in new[] { a, b, cc, d, e, dup, g, h }) await Mk.TagAsync(c, "LEAD", id, tag);

        var hot = await PreviewAsync(staff, new
        {
            entityType = "LEAD", match = "ALL", channel = "EMAIL",
            rules = new[] { Rule("tags", "any_of", new[] { tag }), Rule("leadGrade", "in", new[] { "HOT" }), Rule("leadScore", "between", new[] { 50, 100 }) }
        });
        hot.GetProperty("count").GetInt32().Should().Be(6);
        hot.GetProperty("sample").EnumerateArray().Select(x => x.GetProperty("entityId").GetInt64()).Should().BeEquivalentTo(new[] { a, b, e, dup, g, h });
        hot.GetProperty("eligible").GetInt32().Should().Be(2);   // A and B
        var excluded = hot.GetProperty("excluded");
        Reason(excluded, "NO_CONSENT").Should().Be(1);
        Reason(excluded, "DUPLICATE").Should().Be(1);
        Reason(excluded, "NO_ADDRESS").Should().Be(1);
        Reason(excluded, "UNSUBSCRIBED").Should().Be(1);

        // consentChannel = consent + address + not unsubscribed, evaluated in SQL
        var consenting = await PreviewAsync(staff, new { entityType = "LEAD", rules = new[] { Rule("tags", "any_of", new[] { tag }), Rule("consentChannel", "eq", "EMAIL") } });
        consenting.GetProperty("count").GetInt32().Should().Be(5);   // A, B, C, D, duplicate of A

        var inactive = await PreviewAsync(staff, new { entityType = "LEAD", rules = new[] { Rule("tags", "any_of", new[] { tag }), Rule("lastActivity", "not_within_days", 30) } });
        inactive.GetProperty("sample").EnumerateArray().Select(x => x.GetProperty("entityId").GetInt64()).Should().Equal(d);

        // ANY = OR: the 8 tagged leads plus the untagged score-99 lead
        var any = await PreviewAsync(staff, new { entityType = "LEAD", match = "ANY", rules = new[] { Rule("tags", "any_of", new[] { tag }), Rule("leadScore", "gte", 99) } });
        any.GetProperty("count").GetInt32().Should().Be(9);

        // saved segment: preview stores the last count
        var segId = await Mk.SegmentAsync(staff, new { name = "HOT " + tag, entityType = "LEAD", rules = new[] { Rule("tags", "any_of", new[] { tag }), Rule("leadGrade", "in", new[] { "hot" }) } });
        var saved = await (await staff.PostAsync($"/api/v1/marketing/segments/{segId}/preview", null)).ReadJsonAsync(HttpStatusCode.OK);
        saved.GetProperty("count").GetInt32().Should().Be(7);
        (await c.ExecuteScalarAsync<int>("SELECT LastCount FROM mkt.Segments WHERE Id=@segId", new { segId })).Should().Be(7);
        var detail = await (await staff.GetAsync($"/api/v1/marketing/segments/{segId}")).ReadJsonAsync(HttpStatusCode.OK);
        detail.GetProperty("rules")[1].GetProperty("value")[0].GetString().Should().Be("hot");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='segment.created' AND EntityId=@segId", new { segId })).Should().Be(1);
    }

    [Fact]
    public async Task Customer_and_contact_segments_filter_on_customer_status_and_contract_expiry()
    {
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        var tag = Mk.UniqueTag();
        await using var c = await _f.OpenAsync();
        var (cu1, ct1) = await Mk.CustomerAsync(c, "Công ty Một " + tag, Mk.Email("k1"), consent: true);
        var (cu2, ct2) = await Mk.CustomerAsync(c, "Công ty Hai " + tag, Mk.Email("k2"), consent: true);
        var (cu3, _) = await Mk.CustomerAsync(c, "Công ty Ba " + tag, Mk.Email("k3"), consent: true, status: "PROSPECT", industry: "Bán lẻ");
        var today = VietnamTime.Today(DateTime.UtcNow);
        await Automation.TestData.ContractAsync(c, cu1, null, today.AddDays(20));
        await Automation.TestData.ContractAsync(c, cu2, null, today.AddDays(200));
        await Automation.TestData.ContractAsync(c, cu3, null, today.AddDays(10));
        foreach (var id in new[] { cu1, cu2, cu3 }) await Mk.TagAsync(c, "CUSTOMER", id, tag);

        // tags through the API (normalised to lower-case)
        var tagRes = await staff.PostAsJsonAsync("/api/v1/marketing/tags", new { entityType = "CONTACT", entityIds = new[] { ct1, ct2 }, tags = new[] { tag.ToUpperInvariant() } });
        (await tagRes.ReadJsonAsync(HttpStatusCode.OK)).GetProperty("added").GetInt32().Should().Be(2);
        (await (await staff.GetAsync($"/api/v1/marketing/tags/CONTACT/{ct1}")).ReadJsonAsync(HttpStatusCode.OK))[0].GetString().Should().Be(tag);

        var renewal = await PreviewAsync(staff, new
        {
            entityType = "CUSTOMER", channel = "EMAIL",
            rules = new[] { Rule("tags", "any_of", new[] { tag }), Rule("customerStatus", "in", new[] { "ACTIVE" }), Rule("maintenanceExpiringWithinDays", "lte", 30) }
        });
        renewal.GetProperty("count").GetInt32().Should().Be(1);
        var row = renewal.GetProperty("sample")[0];
        row.GetProperty("entityId").GetInt64().Should().Be(cu1);
        row.GetProperty("contactId").GetInt64().Should().Be(ct1);
        renewal.GetProperty("eligible").GetInt32().Should().Be(1);

        var contacts = await PreviewAsync(staff, new
        {
            entityType = "CONTACT", rules = new[] { Rule("tags", "any_of", new[] { tag }), Rule("industry", "contains", "Xây") }
        });
        contacts.GetProperty("count").GetInt32().Should().Be(2);

        // lead-only fields are refused for customer segments
        var wrong = await PreviewAsync(staff, new { entityType = "CUSTOMER", rules = new[] { Rule("leadGrade", "in", new[] { "HOT" }) } }, HttpStatusCode.BadRequest);
        wrong.GetProperty("errors").GetProperty("rules[0]")[0].GetString().Should().Contain("not available");
    }

    [Fact]
    public async Task Segment_rules_reject_injection_attempts_and_treat_text_values_as_data()
    {
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        var bad = await PreviewAsync(staff, new
        {
            entityType = "LEAD",
            rules = new object[]
            {
                Rule("Status; DROP TABLE crm.Leads; --", "in", new[] { "NEW" }),
                Rule("leadGrade", "in) OR 1=1 --", new[] { "HOT" }),
                Rule("leadGrade", "in", new[] { "HOT') OR 1=1 --" }),
                Rule("tags", "any_of", new[] { "x'; DELETE FROM mkt.EntityTags; --" }),
                Rule("leadScore", "gte", "1; SELECT 1"),
                Rule("lastActivity", "before", "2024-01-01'); DROP TABLE crm.Leads; --"),
            }
        }, HttpStatusCode.BadRequest);
        var errors = bad.GetProperty("errors");
        for (var i = 0; i < 6; i++) errors.TryGetProperty($"rules[{i}]", out _).Should().BeTrue($"rule {i} must be rejected");
        errors.GetProperty("rules[0]")[0].GetString().Should().StartWith("Unknown field");

        var badEntity = await PreviewAsync(staff, new { entityType = "LEAD' OR 1=1 --", rules = Array.Empty<object>() }, HttpStatusCode.BadRequest);
        badEntity.GetProperty("errors").TryGetProperty("entityType", out _).Should().BeTrue();

        // free text is a parameter: the classic payload matches nothing and the table is intact
        var literal = await PreviewAsync(staff, new { entityType = "LEAD", rules = new[] { Rule("province", "in", new[] { "x' OR '1'='1" }) } });
        literal.GetProperty("count").GetInt32().Should().Be(0);
        var like = await PreviewAsync(staff, new { entityType = "LEAD", rules = new[] { Rule("industry", "contains", "%' OR 1=1 --") } });
        like.GetProperty("count").GetInt32().Should().Be(0);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int?>("SELECT OBJECT_ID('crm.Leads')")).Should().NotBeNull();

        // saving an invalid definition is refused too, and only segments.manage holders may preview ad-hoc rules
        (await staff.PostAsJsonAsync("/api/v1/marketing/segments", new { name = "Bad", entityType = "LEAD", rules = new[] { Rule("1=1", "eq", 1) } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.PostAsJsonAsync("/api/v1/marketing/segments/preview", new { entityType = "LEAD" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.GetAsync("/api/v1/marketing/campaigns")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ============================================================================ campaigns
    private async Task<(long CampaignId, string Tag, List<long> LeadIds)> CampaignWithLeadsAsync(HttpClient client, HttpClient templateAdmin, int leads,
        object? variants = null, int throttle = 100, string? code = null, decimal? actualCost = null, long? ownerUserId = null)
    {
        var tag = Mk.UniqueTag();
        await using var c = await _f.OpenAsync();
        var ids = new List<long>();
        for (var i = 0; i < leads; i++)
        {
            var id = await Mk.LeadAsync(c, Mk.Email("cp" + i), ownerUserId: ownerUserId, fullName: $"Khách {i}");
            await Mk.TagAsync(c, "LEAD", id, tag);
            ids.Add(id);
        }
        var (templateId, _) = await Mk.EmailTemplateAsync(templateAdmin);
        var segId = await Mk.SegmentAsync(client, Mk.TagSegment(tag));
        var campaignId = await Mk.CampaignAsync(client, templateId, segId, variants, throttle, code, actualCost);
        return (campaignId, tag, ids);
    }

    private static async Task<JsonElement> BuildAudienceAsync(HttpClient client, long id) =>
        await (await client.PostAsync($"/api/v1/marketing/campaigns/{id}/audience", null)).ReadJsonAsync(HttpStatusCode.OK);

    private static async Task<JsonElement> ScheduleAsync(HttpClient client, long id, HttpStatusCode expected = HttpStatusCode.OK) =>
        await (await client.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/schedule", new { })).ReadJsonAsync(expected);

    private async Task<List<(long Id, string Recipient, string Status, string? SkipReason, string? VariantKey, long? LeadId)>> RecipientsAsync(long campaignId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<(long, string, string, string?, string?, long?)>(
            "SELECT Id, Recipient, Status, SkipReason, VariantKey, LeadId FROM mkt.CampaignRecipients WHERE CampaignId=@campaignId ORDER BY Id", new { campaignId })).ToList();
    }

    [Fact]
    public async Task Campaigns_above_the_approval_threshold_need_a_campaigns_approve_holder()
    {
        var (_, staff) = await _f.LoginAsAsync("MARKETING_STAFF");
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var (id, _, _) = await CampaignWithLeadsAsync(staff, manager, MarketingApiFactory.ApprovalThreshold + 1);

        var built = await BuildAudienceAsync(staff, id);
        built.GetProperty("audienceCount").GetInt32().Should().Be(4);
        built.GetProperty("approvalRequired").GetBoolean().Should().BeTrue();

        var refused = await ScheduleAsync(staff, id, (HttpStatusCode)422);
        refused.GetProperty("code").GetString().Should().Be("approval_required");
        (await staff.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/approve", new { note = "tự duyệt" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var approved = await (await manager.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/approve", new { note = "OK gửi" })).ReadJsonAsync(HttpStatusCode.OK);
        approved.GetProperty("approval").GetProperty("approvedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        approved.GetProperty("allowedActions").EnumerateArray().Select(x => x.GetString()).Should().Contain("schedule");

        // rebuilding the audience invalidates the approval
        await BuildAudienceAsync(staff, id);
        (await ScheduleAsync(staff, id, (HttpStatusCode)422)).GetProperty("code").GetString().Should().Be("approval_required");
        await (await manager.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/approve", new { })).ReadJsonAsync(HttpStatusCode.OK);
        var scheduled = await ScheduleAsync(staff, id);
        scheduled.GetProperty("status").GetString().Should().Be("SCHEDULED");

        // a scheduled campaign cannot be edited; cancelling skips every queued recipient
        var rv = scheduled.GetProperty("rowVersion").GetString();
        (await staff.PutAsJsonAsync($"/api/v1/marketing/campaigns/{id}", new { name = "x", channel = "EMAIL", templateId = scheduled.GetProperty("templateId").GetInt64(), rowVersion = rv }))
            .StatusCode.Should().Be((HttpStatusCode)422);
        (await staff.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/cancel", new { reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var cancelled = await (await staff.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/cancel", new { reason = "Đổi nội dung" })).ReadJsonAsync(HttpStatusCode.OK);
        cancelled.GetProperty("status").GetString().Should().Be("CANCELLED");
        (await RecipientsAsync(id)).Should().OnlyContain(r => r.Status == "SKIPPED" && r.SkipReason == CampaignSkipReasons.Cancelled);

        // at the threshold no approval is needed
        var (small, _, _) = await CampaignWithLeadsAsync(staff, manager, MarketingApiFactory.ApprovalThreshold);
        (await BuildAudienceAsync(staff, small)).GetProperty("approvalRequired").GetBoolean().Should().BeFalse();
        (await ScheduleAsync(staff, small)).GetProperty("status").GetString().Should().Be("SCHEDULED");
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='CAMPAIGN' AND EntityId=@id AND Action='campaign.approved'", new { id }))
            .Should().Be(2);
    }

    [Fact]
    public async Task Worker_sends_through_MessageService_and_records_consent_and_unsubscribe_skips()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var variants = new[] { new { key = "A", subject = "Ưu đãi A cho {{fullName}}", splitPercent = 50 }, new { key = "B", subject = "Ưu đãi B cho {{fullName}}", splitPercent = 50 } };
        var (id, tag, leads) = await CampaignWithLeadsAsync(manager, manager, 3, variants);
        await using var c = await _f.OpenAsync();
        // excluded at snapshot time: no consent / unsubscribed
        var noConsent = await Mk.LeadAsync(c, Mk.Email("nc"), consent: false);
        var unsubEmail = Mk.Email("us");
        var unsub = await Mk.LeadAsync(c, unsubEmail);
        await c.ExecuteAsync("INSERT INTO mkt.UnsubscribeRecords (Channel, Recipient, Source) VALUES ('ALL', @r, 'TEST')", new { r = unsubEmail });
        await Mk.TagAsync(c, "LEAD", noConsent, tag);
        await Mk.TagAsync(c, "LEAD", unsub, tag);

        var built = await BuildAudienceAsync(manager, id);
        built.GetProperty("matched").GetInt32().Should().Be(5);
        built.GetProperty("audienceCount").GetInt32().Should().Be(3);
        Reason(built.GetProperty("excluded"), "NO_CONSENT").Should().Be(1);
        Reason(built.GetProperty("excluded"), "UNSUBSCRIBED").Should().Be(1);
        built.GetProperty("variants").EnumerateArray().Sum(v => v.GetProperty("count").GetInt32()).Should().Be(3);

        // after the snapshot: one person unsubscribes, another withdraws consent – MessageService decides at send time
        var recipients = await RecipientsAsync(id);
        (await manager.PostAsJsonAsync("/api/v1/unsubscribes", new { channel = "EMAIL", recipient = recipients[1].Recipient, reason = "test" })).IsSuccessStatusCode.Should().BeTrue();
        await c.ExecuteAsync("UPDATE crm.Leads SET MarketingConsent=0 WHERE Id=@id", new { id = recipients[2].LeadId });

        await ScheduleAsync(manager, id);
        await _f.RunSenderAsync(DateTime.UtcNow);

        var after = await RecipientsAsync(id);
        after[0].Status.Should().Be("SENT");
        after[1].Status.Should().Be("SKIPPED"); after[1].SkipReason.Should().Be(BlockReasons.Unsubscribed);
        after[2].Status.Should().Be("SKIPPED"); after[2].SkipReason.Should().Be(BlockReasons.NoConsent);
        var mails = _f.Email.Sent.Where(m => m.To == after[0].Recipient).ToList();
        mails.Should().HaveCount(1);
        mails[0].Subject.Should().Be($"Ưu đãi {after[0].VariantKey} cho Khách 0");
        mails[0].HtmlBody.Should().MatchRegex(ClickUrl.ToString()).And.MatchRegex(OpenUrl.ToString());
        mails[0].Headers.Should().ContainKey("List-Unsubscribe");
        _f.Email.Sent.Should().NotContain(m => m.To == after[1].Recipient || m.To == after[2].Recipient);
        after.Select(r => r.VariantKey).Should().OnlyContain(v => v == "A" || v == "B");

        (await c.ExecuteScalarAsync<string>("SELECT Status FROM mkt.Campaigns WHERE Id=@id", new { id })).Should().Be("COMPLETED");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='campaign.sent' AND EntityType='CAMPAIGN' AND EntityId=@id", new { id }))
            .Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE EntityType='CAMPAIGN' AND EntityId=@id", new { id })).Should().Be(3);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='CAMPAIGN' AND EntityId=@id AND Action='campaign.completed'", new { id }))
            .Should().Be(1);

        var list = await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}/recipients?status=SKIPPED")).ReadJsonAsync(HttpStatusCode.OK);
        list.GetProperty("total").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Sending_is_throttled_resumable_and_idempotent_per_recipient()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var (id, _, _) = await CampaignWithLeadsAsync(manager, manager, 3, throttle: 2);
        await BuildAudienceAsync(manager, id);
        await ScheduleAsync(manager, id);
        var recipients = await RecipientsAsync(id);
        var now = DateTime.UtcNow;

        // simulate a worker that crashed after MessageService delivered recipient #1 but before the recipient row was updated
        await using (var scope = _f.AutomationScope())
        {
            await using var db = await _f.OpenAsync();
            var templateCode = await db.ExecuteScalarAsync<string>("SELECT t.Code FROM mkt.Campaigns c JOIN mkt.MessageTemplates t ON t.Id=c.TemplateId WHERE c.Id=@id", new { id });
            var first = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("EMAIL", "MARKETING", recipients[0].Recipient,
                templateCode!, "vi", new Dictionary<string, object?> { ["fullName"] = "Khách 0", ["marketingConsent"] = true }, "CAMPAIGN", id,
                DedupeKey: $"mkt:{id}:{recipients[0].Id}"));
            first.Status.Should().Be("SENT");
        }
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE mkt.CampaignRecipients SET LockedUntil=@past, Attempts=1 WHERE Id=@rid", new { past = now.AddMinutes(-1), rid = recipients[0].Id });

        await _f.RunSenderAsync(now);                       // throttle 2/min: two recipients
        (await RecipientsAsync(id)).Select(r => r.Status).Should().Equal("SENT", "SENT", "QUEUED");
        await _f.RunSenderAsync(now.AddSeconds(30));        // still inside the same minute
        (await RecipientsAsync(id)).Select(r => r.Status).Should().Equal("SENT", "SENT", "QUEUED");
        _f.Email.Sent.Count(m => m.To == recipients[0].Recipient).Should().Be(1, "the earlier delivery is found by its dedupe key, not sent again");

        // paused campaigns are not processed; resume continues where it stopped
        (await manager.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/pause", new { reason = "Kiểm tra nội dung" })).StatusCode.Should().Be(HttpStatusCode.OK);
        await _f.RunSenderAsync(now.AddMinutes(2));
        (await RecipientsAsync(id))[2].Status.Should().Be("QUEUED");
        var resumed = await (await manager.PostAsync($"/api/v1/marketing/campaigns/{id}/resume", null)).ReadJsonAsync(HttpStatusCode.OK);
        resumed.GetProperty("status").GetString().Should().Be("SENDING");
        await _f.RunSenderAsync(now.AddMinutes(2));
        (await RecipientsAsync(id)).Should().OnlyContain(r => r.Status == "SENT");
        foreach (var r in recipients) _f.Email.Sent.Count(m => m.To == r.Recipient).Should().Be(1);
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM mkt.Campaigns WHERE Id=@id", new { id })).Should().Be("COMPLETED");

        // running again after completion changes nothing
        await _f.RunSenderAsync(now.AddMinutes(5));
        foreach (var r in recipients) _f.Email.Sent.Count(m => m.To == r.Recipient).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT SUM(Attempts) FROM mkt.CampaignRecipients WHERE CampaignId=@id", new { id })).Should().Be(4);   // 1 simulated + 3 worker claims
        (await manager.PostAsync($"/api/v1/marketing/campaigns/{id}/resume", null)).StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Fact]
    public async Task Click_redirect_only_goes_to_campaign_links_and_feeds_tracking_and_automation()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var (ownerId, _) = await _f.LoginAsAsync("SALES_STAFF");
        var (id, _, leads) = await CampaignWithLeadsAsync(manager, manager, 1, code: "CLICK-" + Guid.NewGuid().ToString("N")[..6], ownerUserId: ownerId);
        var (otherId, _, _) = await CampaignWithLeadsAsync(manager, manager, 1);

        // automation reacts to clicks: create a call task for the lead owner
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wf = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = "CLICK_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Gọi lại khi nhấp link", triggerEvent = "campaign.link_clicked",
            maxRunsPerEntityPerDay = 1000,
            definition = JsonDocument.Parse("""
              {"start":"t1","nodes":[
               {"id":"t1","type":"create_task","config":{"title":"Gọi {{lead.fullName}} ({{campaign.code}})","taskType":"CALL","assignee":"lead.ownerUserId","dueInHours":4},"next":"u1"},
               {"id":"u1","type":"update_field","config":{"field":"lead.priority","value":"HIGH"},"next":"end"},
               {"id":"end","type":"end"}]}
              """).RootElement
        });
        var wfId = (await wf.ReadJsonAsync(HttpStatusCode.Created)).GetProperty("id").GetInt64();
        (await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        await BuildAudienceAsync(manager, id);
        await BuildAudienceAsync(manager, otherId);
        await ScheduleAsync(manager, id);
        await ScheduleAsync(manager, otherId);
        await _f.RunSenderAsync(DateTime.UtcNow);
        var recipient = (await RecipientsAsync(id)).Single();
        var mail = _f.Email.Sent.Single(m => m.To == recipient.Recipient);
        var clickToken = ClickUrl.Match(mail.HtmlBody).Groups[1].Value;
        var openToken = OpenUrl.Match(mail.HtmlBody).Groups[1].Value;
        var code = (await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}")).ReadJsonAsync(HttpStatusCode.OK)).GetProperty("code").GetString();

        var anon = _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var click = await anon.GetAsync($"/api/public/m/c/{clickToken}");
        click.StatusCode.Should().Be(HttpStatusCode.Redirect);
        click.Headers.Location!.ToString().Should().Be($"https://hronline.vn/demo?ref=mail&utm_source=xflow-crm&utm_medium=email&utm_campaign={code}");
        (await anon.GetAsync($"/api/public/m/c/{clickToken}?url=https://evil.example")).Headers.Location!.Host.Should().Be("hronline.vn");

        // forged / tampered tokens and links of another campaign are refused
        var tampered = clickToken[..^2] + (clickToken[^2] == 'A' ? "B" : "A") + clickToken[^1];
        (await anon.GetAsync($"/api/public/m/c/{tampered}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anon.GetAsync("/api/public/m/c/aHR0cHM6Ly9ldmlsLmV4YW1wbGU.AAAAAAAAAAAAAAAAAAAAAA")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anon.GetAsync($"/api/public/m/c/{openToken}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await using var c = await _f.OpenAsync();
        var otherLinkId = await c.ExecuteScalarAsync<long>("SELECT Id FROM mkt.CampaignLinks WHERE CampaignId=@otherId", new { otherId });
        var key = _f.Services.GetRequiredService<CampaignTrackingKey>().Key;
        (await anon.GetAsync($"/api/public/m/c/{TrackingToken.ForClick(key, recipient.Id, otherLinkId)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // open pixel: always a GIF, recorded only for valid tokens
        var pixel = await anon.GetAsync($"/api/public/m/o/{openToken}");
        pixel.StatusCode.Should().Be(HttpStatusCode.OK);
        pixel.Content.Headers.ContentType!.MediaType.Should().Be("image/gif");
        (await anon.GetAsync("/api/public/m/o/not-a-token")).StatusCode.Should().Be(HttpStatusCode.OK);

        var rec = await c.QuerySingleAsync<(int ClickCount, int OpenCount, DateTime? FirstClickedAt, DateTime? FirstOpenedAt)>(
            "SELECT ClickCount, OpenCount, FirstClickedAt, FirstOpenedAt FROM mkt.CampaignRecipients WHERE Id=@Id", new { recipient.Id });
        rec.ClickCount.Should().Be(2);
        rec.OpenCount.Should().Be(1);
        rec.FirstClickedAt.Should().NotBeNull();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.CampaignEvents WHERE RecipientId=@Id", new { recipient.Id })).Should().Be(3);
        (await c.ExecuteScalarAsync<DateTime?>("SELECT LastActivityAt FROM crm.Leads WHERE Id=@id", new { id = leads[0] }))
            .Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(2));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Activities WHERE EntityType='LEAD' AND EntityId=@id AND ActivityType='SYSTEM'", new { id = leads[0] }))
            .Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='campaign.link_clicked' AND EntityId=@id", new { id }))
            .Should().Be(1, "only the first click per recipient and link is published");

        await _f.DispatchAsync();
        var task = await c.QuerySingleAsync<(string Title, long? AssigneeUserId, string TaskType)>(
            "SELECT t.Title, t.AssigneeUserId, t.TaskType FROM crm.Tasks t JOIN wf.WorkflowExecutions e ON t.SourceKey = CONCAT('wf:', e.Id, ':t1') WHERE e.WorkflowId=@wfId",
            new { wfId });
        task.AssigneeUserId.Should().Be(ownerId);
        task.TaskType.Should().Be("CALL");
        task.Title.Should().Be($"Gọi Khách 0 ({code})");
        (await c.ExecuteScalarAsync<string>("SELECT Priority FROM crm.Leads WHERE Id=@id", new { id = leads[0] })).Should().Be("HIGH");
    }

    private async Task<(long CampaignId, List<long> LeadIds)> AutoTrackedCampaignAsync(HttpClient manager, HttpClient admin, int leads, bool autoTracking)
    {
        var tag = Mk.UniqueTag();
        await using var c = await _f.OpenAsync();
        var ids = new List<long>();
        for (var i = 0; i < leads; i++)
        {
            var leadId = await Mk.LeadAsync(c, Mk.Email("auto" + i), fullName: $"Khách {i}");
            await Mk.TagAsync(c, "LEAD", leadId, tag);
            ids.Add(leadId);
        }
        // a plain template: no {{link.*}} placeholder and no open pixel
        const string body = "<html><body><p>Chào {{fullName}},</p>" +
                            "<p><a class=\"btn\" href=\"https://hronline.vn/bang-gia?goi=pro&amp;ky=nam#chi-tiet\">Bảng giá</a></p>" +
                            "<p><a href='https://hronline.vn/demo?email={{email}}'>Đăng ký demo</a> · <a href=\"mailto:sales@hronline.vn\">Gửi email</a></p>" +
                            "<p><a href=\"{{unsubscribeUrl}}\">Hủy đăng ký</a></p></body></html>";
        var t = await (await admin.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code = "AUTO_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), channel = "EMAIL", purpose = "MARKETING", language = "vi",
            name = "Bản tin HrOnline", subject = "Bản tin cho {{fullName}}", body
        })).ReadJsonAsync(HttpStatusCode.Created);
        var segId = await Mk.SegmentAsync(manager, Mk.TagSegment(tag));
        var created = await (await manager.PostAsJsonAsync("/api/v1/marketing/campaigns", new
        {
            name = "Bản tin " + Guid.NewGuid().ToString("N")[..6], channel = "EMAIL", templateId = t.GetProperty("id").GetInt64(), segmentId = segId,
            throttlePerMinute = 100, autoTracking
        })).ReadJsonAsync(HttpStatusCode.Created);
        return (created.GetProperty("id").GetInt64(), ids);
    }

    [Fact]
    public async Task Auto_tracking_rewrites_plain_links_injects_the_pixel_and_redirects_only_to_stored_urls()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (id, leads) = await AutoTrackedCampaignAsync(manager, admin, 2, autoTracking: true);

        var detail = await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}")).ReadJsonAsync(HttpStatusCode.OK);
        detail.GetProperty("autoTracking").GetBoolean().Should().BeTrue();
        detail.GetProperty("trackingWarnings").GetArrayLength().Should().Be(0, "every link is tracked and the pixel is injected");
        var code = detail.GetProperty("code").GetString();

        await BuildAudienceAsync(manager, id);
        await ScheduleAsync(manager, id);
        await using var c = await _f.OpenAsync();
        // the template's static link is registered when the campaign is scheduled
        (await c.QueryAsync<string>("SELECT Url FROM mkt.CampaignLinks WHERE CampaignId=@id AND IsAuto=1", new { id }))
            .Should().Equal("https://hronline.vn/bang-gia?goi=pro&ky=nam#chi-tiet");

        await _f.RunSenderAsync(DateTime.UtcNow);
        var recipients = await RecipientsAsync(id);
        recipients.Should().OnlyContain(r => r.Status == "SENT");
        var mail = _f.Email.Sent.Single(m => m.To == recipients[0].Recipient);
        var clicks = ClickUrl.Matches(mail.HtmlBody).Select(m => m.Groups[1].Value).ToList();
        clicks.Should().HaveCount(2);
        mail.HtmlBody.Should().Contain("<a class=\"btn\" href=\"https://crm.test.local/api/public/m/c/").And.Contain("<a href='https://crm.test.local/api/public/m/c/")
            .And.Contain("href=\"mailto:sales@hronline.vn\"").And.Contain("https://crm.test.local/api/public/unsubscribe?token=")
            .And.NotContain("https://hronline.vn/");
        OpenUrl.Matches(mail.HtmlBody).Should().HaveCount(1);
        mail.HtmlBody.Should().MatchRegex(@"<img src=""https://crm\.test\.local/api/public/m/o/[^""]+""[^>]*></body></html>$");
        // stored body (delivery log) is the tracked one as well
        (await c.ExecuteScalarAsync<string>("SELECT Body FROM mkt.MessageDeliveryLogs WHERE EntityType='CAMPAIGN' AND EntityId=@id AND Recipient=@r",
            new { id, r = recipients[0].Recipient })).Should().Be(mail.HtmlBody);

        // static link + one personalised link per recipient, all stored with the campaign
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.CampaignLinks WHERE CampaignId=@id AND IsAuto=1", new { id })).Should().Be(3);

        var anon = _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var pricing = await anon.GetAsync($"/api/public/m/c/{clicks[0]}");
        pricing.StatusCode.Should().Be(HttpStatusCode.Redirect);
        pricing.Headers.Location!.ToString().Should()
            .Be($"https://hronline.vn/bang-gia?goi=pro&ky=nam&utm_source=xflow-crm&utm_medium=email&utm_campaign={code}#chi-tiet");
        var demo = await anon.GetAsync($"/api/public/m/c/{clicks[1]}?url=https://evil.example");
        demo.StatusCode.Should().Be(HttpStatusCode.Redirect);
        demo.Headers.Location!.ToString().Should()
            .Be($"https://hronline.vn/demo?email={recipients[0].Recipient}&utm_source=xflow-crm&utm_medium=email&utm_campaign={code}");

        // an unknown URL (a link id that is not stored for this campaign) is refused, even with a validly signed token
        var key = _f.Services.GetRequiredService<CampaignTrackingKey>().Key;
        var maxLinkId = await c.ExecuteScalarAsync<long>("SELECT MAX(Id) FROM mkt.CampaignLinks");
        (await anon.GetAsync($"/api/public/m/c/{TrackingToken.ForClick(key, recipients[0].Id, maxLinkId + 1000)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var foreignLink = await c.ExecuteScalarAsync<long>("SELECT TOP 1 Id FROM mkt.CampaignLinks WHERE CampaignId<>@id ORDER BY Id DESC", new { id });
        (await anon.GetAsync($"/api/public/m/c/{TrackingToken.ForClick(key, recipients[0].Id, foreignLink)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var rec = await c.QuerySingleAsync<(int ClickCount, int OpenCount)>("SELECT ClickCount, OpenCount FROM mkt.CampaignRecipients WHERE Id=@Id", new { recipients[0].Id });
        rec.ClickCount.Should().Be(2);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='campaign.link_clicked' AND EntityId=@id", new { id })).Should().Be(2);
        (await c.ExecuteScalarAsync<string>("SELECT TOP 1 Subject FROM crm.Activities WHERE EntityType='LEAD' AND EntityId=@lead AND ActivityType='SYSTEM'",
            new { lead = leads[0] })).Should().Contain("https://hronline.vn/bang-gia");

        var stats = await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}/stats")).ReadJsonAsync(HttpStatusCode.OK);
        stats.GetProperty("uniqueClicks").GetInt32().Should().Be(1);
        stats.GetProperty("links").EnumerateArray().Should().OnlyContain(l => l.GetProperty("isAuto").GetBoolean());
        var after = await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}")).ReadJsonAsync(HttpStatusCode.OK);
        after.GetProperty("links").GetArrayLength().Should().Be(0);
        after.GetProperty("autoLinks").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task Without_auto_tracking_plain_links_stay_untouched_and_are_reported()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (id, _) = await AutoTrackedCampaignAsync(manager, admin, 1, autoTracking: false);
        var detail = await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}")).ReadJsonAsync(HttpStatusCode.OK);
        detail.GetProperty("autoTracking").GetBoolean().Should().BeFalse();
        detail.GetProperty("trackingWarnings").EnumerateArray().Select(x => x.GetString()).Should()
            .Contain(x => x!.Contains("openPixelUrl")).And.Contain(x => x!.Contains("automatic tracking is off"));

        await BuildAudienceAsync(manager, id);
        await ScheduleAsync(manager, id);
        await _f.RunSenderAsync(DateTime.UtcNow);
        var recipient = (await RecipientsAsync(id)).Single();
        var mail = _f.Email.Sent.Single(m => m.To == recipient.Recipient);
        mail.HtmlBody.Should().Contain("href=\"https://hronline.vn/bang-gia?goi=pro&amp;ky=nam#chi-tiet\"");
        ClickUrl.IsMatch(mail.HtmlBody).Should().BeFalse();
        OpenUrl.IsMatch(mail.HtmlBody).Should().BeFalse();
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.CampaignLinks WHERE CampaignId=@id", new { id })).Should().Be(0);
    }

    [Fact]
    public async Task Click_workflows_are_limited_per_lead_not_per_campaign()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var wf = await admin.PostAsJsonAsync("/api/v1/workflows", new
        {
            code = "CLICKCAP_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Ưu tiên lead khi nhấp", triggerEvent = "campaign.link_clicked",
            maxRunsPerEntityPerDay = 5,
            definition = JsonDocument.Parse("""
              {"start":"u1","nodes":[{"id":"u1","type":"update_field","config":{"field":"lead.priority","value":"HIGH"},"next":"end"},{"id":"end","type":"end"}]}
              """).RootElement
        });
        var wfId = (await wf.ReadJsonAsync(HttpStatusCode.Created)).GetProperty("id").GetInt64();
        (await admin.PostAsync($"/api/v1/workflows/{wfId}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        // ten leads, an e-mail with six distinct links (auto-tracked)
        var tag = Mk.UniqueTag();
        await using var c = await _f.OpenAsync();
        var leads = new List<long>();
        for (var i = 0; i < 10; i++)
        {
            var leadId = await Mk.LeadAsync(c, Mk.Email("cap" + i), fullName: $"Khách {i}");
            await Mk.TagAsync(c, "LEAD", leadId, tag);
            leads.Add(leadId);
        }
        var body = "<p>Chào {{fullName}}</p>" + string.Concat(Enumerable.Range(1, 6).Select(n => $"<a href=\"https://hronline.vn/tinh-nang-{n}\">Tính năng {n}</a> "));
        var t = await (await admin.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code = "CAP_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), channel = "EMAIL", purpose = "MARKETING", language = "vi",
            name = "Giới thiệu tính năng", subject = "Tính năng mới", body
        })).ReadJsonAsync(HttpStatusCode.Created);
        var segId = await Mk.SegmentAsync(manager, Mk.TagSegment(tag));
        var id = (await (await manager.PostAsJsonAsync("/api/v1/marketing/campaigns", new
        {
            name = "Tính năng " + Guid.NewGuid().ToString("N")[..6], channel = "EMAIL", templateId = t.GetProperty("id").GetInt64(), segmentId = segId, throttlePerMinute = 100
        })).ReadJsonAsync(HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await BuildAudienceAsync(manager, id);
        (await manager.PostAsJsonAsync($"/api/v1/marketing/campaigns/{id}/approve", new { note = "OK" })).StatusCode.Should().Be(HttpStatusCode.OK);
        await ScheduleAsync(manager, id);
        await _f.RunSenderAsync(DateTime.UtcNow);
        var recipients = await RecipientsAsync(id);
        recipients.Should().HaveCount(10).And.OnlyContain(r => r.Status == "SENT");

        var anon = _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        // every lead clicks the first link once
        foreach (var r in recipients)
        {
            var first = ClickUrl.Match(_f.Email.Sent.Single(m => m.To == r.Recipient).HtmlBody).Groups[1].Value;
            (await anon.GetAsync($"/api/public/m/c/{first}")).StatusCode.Should().Be(HttpStatusCode.Redirect);
        }
        await _f.DispatchAsync();
        var runs = (await c.QueryAsync<(string Status, string RateLimitKey)>(
            "SELECT Status, RateLimitKey FROM wf.WorkflowExecutions WHERE WorkflowId=@wfId", new { wfId })).ToList();
        runs.Should().HaveCount(10).And.OnlyContain(x => x.Status == "COMPLETED", "ten different leads are ten different rate-limit keys");
        runs.Select(x => x.RateLimitKey).Should().BeEquivalentTo(leads.Select(l => $"LEAD:{l}"));

        // the same lead clicking five more links: six runs for one lead in a day, the sixth hits the cap of 5
        var lead0Clicks = ClickUrl.Matches(_f.Email.Sent.Single(m => m.To == recipients[0].Recipient).HtmlBody).Select(m => m.Groups[1].Value).ToList();
        lead0Clicks.Should().HaveCount(6);
        foreach (var token in lead0Clicks.Skip(1))
            (await anon.GetAsync($"/api/public/m/c/{token}")).StatusCode.Should().Be(HttpStatusCode.Redirect);
        await _f.DispatchAsync();
        var lead0 = (await c.QueryAsync<(string Status, string? Error)>(
            "SELECT Status, Error FROM wf.WorkflowExecutions WHERE WorkflowId=@wfId AND RateLimitKey=@key ORDER BY Id",
            new { wfId, key = $"LEAD:{recipients[0].LeadId}" })).ToList();
        lead0.Should().HaveCount(6);
        lead0.Take(5).Should().OnlyContain(x => x.Status == "COMPLETED");
        lead0[5].Status.Should().Be("CANCELLED");
        lead0[5].Error.Should().Contain("MaxRunsPerEntityPerDay (5)").And.Contain($"LEAD:{recipients[0].LeadId}");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.WorkflowExecutions WHERE WorkflowId=@wfId AND Status='COMPLETED'", new { wfId })).Should().Be(14);
        await admin.PostAsync($"/api/v1/workflows/{wfId}/pause", null);
    }

    [Fact]
    public async Task Stats_report_delivery_engagement_unsubscribes_attribution_and_cost()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var code = "SPRING-" + Guid.NewGuid().ToString("N")[..6];
        var (id, _, leads) = await CampaignWithLeadsAsync(manager, manager, 3, code: code, actualCost: 1_000_000m);
        await BuildAudienceAsync(manager, id);
        await using var c = await _f.OpenAsync();
        var recipients = await RecipientsAsync(id);
        await c.ExecuteAsync("UPDATE crm.Leads SET MarketingConsent=0 WHERE Id=@id", new { id = recipients[2].LeadId });
        await ScheduleAsync(manager, id);
        await _f.RunSenderAsync(DateTime.UtcNow);

        var anon = _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var mail0 = _f.Email.Sent.Single(m => m.To == recipients[0].Recipient);
        var mail1 = _f.Email.Sent.Single(m => m.To == recipients[1].Recipient);
        (await anon.GetAsync($"/api/public/m/c/{ClickUrl.Match(mail0.HtmlBody).Groups[1].Value}")).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await anon.GetAsync($"/api/public/m/o/{OpenUrl.Match(mail1.HtmlBody).Groups[1].Value}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await anon.GetAsync($"/api/public/m/o/{OpenUrl.Match(mail1.HtmlBody).Groups[1].Value}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await c.ExecuteAsync("INSERT INTO mkt.UnsubscribeRecords (Channel, Recipient, Source) VALUES ('EMAIL', @r, 'LINK')", new { r = recipients[1].Recipient });
        // leads that arrived with utm_campaign = campaign code
        await Mk.LeadAsync(c, Mk.Email("utm1"), utmCampaign: code);
        await Mk.LeadAsync(c, Mk.Email("utm2"), utmCampaign: code, status: "CONVERTED");
        await Mk.LeadAsync(c, Mk.Email("utm3"), utmCampaign: code, status: "DUPLICATE");

        var s = await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}/stats")).ReadJsonAsync(HttpStatusCode.OK);
        s.GetProperty("audience").GetInt32().Should().Be(3);
        s.GetProperty("sent").GetInt32().Should().Be(2);
        s.GetProperty("skipped").GetInt32().Should().Be(1);
        Reason(s.GetProperty("skippedByReason"), "NO_CONSENT").Should().Be(1);
        s.GetProperty("failed").GetInt32().Should().Be(0);
        s.GetProperty("uniqueOpens").GetInt32().Should().Be(2);     // the click counts as an open of recipient 0
        s.GetProperty("totalOpens").GetInt32().Should().Be(2);
        s.GetProperty("uniqueClicks").GetInt32().Should().Be(1);
        s.GetProperty("ctr").GetDecimal().Should().Be(0.5m);
        s.GetProperty("openRate").GetDecimal().Should().Be(1m);
        s.GetProperty("unsubscribes").GetInt32().Should().Be(1);
        s.GetProperty("leadsCreated").GetInt32().Should().Be(2);
        s.GetProperty("leadsConverted").GetInt32().Should().Be(1);
        s.GetProperty("returningLeads").GetInt32().Should().Be(1);
        s.GetProperty("totalCost").GetDecimal().Should().Be(1_000_000m);
        s.GetProperty("costPerLead").GetDecimal().Should().Be(500_000m);
        s.GetProperty("budgetUsedPercent").GetDecimal().Should().Be(20m);
        s.GetProperty("links")[0].GetProperty("uniqueClicks").GetInt32().Should().Be(1);

        (await manager.PutAsJsonAsync($"/api/v1/marketing/campaigns/{id}/cost", new { actualCost = 3_000_000m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var s2 = await (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}/stats")).ReadJsonAsync(HttpStatusCode.OK);
        s2.GetProperty("costPerLead").GetDecimal().Should().Be(1_500_000m);
        (await manager.DeleteAsync($"/api/v1/marketing/campaigns/{id}")).StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Fact]
    public async Task Campaign_definition_is_validated()
    {
        var (_, manager) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var (templateId, _) = await Mk.EmailTemplateAsync(manager);
        async Task<JsonElement> Bad(object body) => (await (await manager.PostAsJsonAsync("/api/v1/marketing/campaigns", body)).ReadJsonAsync(HttpStatusCode.BadRequest)).GetProperty("errors");

        (await Bad(new { name = "Z", channel = "ZALO", templateId })).TryGetProperty("channel", out _).Should().BeTrue();
        (await Bad(new { name = "S", channel = "SMS", templateId })).GetProperty("templateId")[0].GetString().Should().Contain("does not match");
        (await Bad(new { name = "V", channel = "EMAIL", templateId, variants = new[] { new { key = "A", subject = "a", splitPercent = 60 }, new { key = "B", subject = "b", splitPercent = 30 } } }))
            .TryGetProperty("variants", out _).Should().BeTrue();
        (await Bad(new { name = "L", channel = "EMAIL", templateId, links = new[] { new { key = "x", url = "javascript:alert(1)" } } }))
            .TryGetProperty("links", out _).Should().BeTrue();
        (await Bad(new { name = "C", code = "bad code'--", channel = "EMAIL", templateId })).TryGetProperty("code", out _).Should().BeTrue();

        // audience and schedule preconditions
        var created = await (await manager.PostAsJsonAsync("/api/v1/marketing/campaigns", new { name = "Không phân khúc", channel = "EMAIL", templateId }))
            .ReadJsonAsync(HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        created.GetProperty("code").GetString().Should().MatchRegex("^CMP[0-9]{6}$");
        created.GetProperty("trackingWarnings").EnumerateArray().Select(w => w.GetString()).Should().Contain(w => w!.Contains("link.demo"));
        (await (await manager.PostAsync($"/api/v1/marketing/campaigns/{id}/audience", null)).ReadJsonAsync((HttpStatusCode)422))
            .GetProperty("code").GetString().Should().Be("segment_required");
        (await ScheduleAsync(manager, id, (HttpStatusCode)422)).GetProperty("code").GetString().Should().Be("audience_not_built");

        // template uses {{link.demo}} but the campaign defines no such link → scheduling refused
        var tag = Mk.UniqueTag();
        await using var c = await _f.OpenAsync();
        await Mk.TagAsync(c, "LEAD", await Mk.LeadAsync(c, Mk.Email("v")), tag);
        var segId = await Mk.SegmentAsync(manager, Mk.TagSegment(tag));
        var put = await manager.PutAsJsonAsync($"/api/v1/marketing/campaigns/{id}", new
        {
            name = "Có phân khúc", channel = "EMAIL", templateId, segmentId = segId, rowVersion = created.GetProperty("rowVersion").GetString()
        });
        await put.ReadJsonAsync(HttpStatusCode.OK);
        (await manager.PutAsJsonAsync($"/api/v1/marketing/campaigns/{id}", new { name = "stale", channel = "EMAIL", templateId, rowVersion = created.GetProperty("rowVersion").GetString() }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        await BuildAudienceAsync(manager, id);
        (await ScheduleAsync(manager, id, (HttpStatusCode)422)).GetProperty("code").GetString().Should().Be("undefined_link_placeholder");
        (await manager.DeleteAsync($"/api/v1/marketing/campaigns/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await manager.GetAsync($"/api/v1/marketing/campaigns/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
