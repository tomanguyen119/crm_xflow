using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Marketing;
using XFlow.Crm.Tests.Crm;
using XFlow.Crm.Tests.Marketing;

namespace XFlow.Crm.Tests.LeadNurture;

public class NurtureApiFactory : MarketingApiFactory
{
    public async Task<NurtureRunResult> RunNurtureAsync(DateTime now)
    {
        await using var scope = ActorScope.Create(Services, ActorScope.Scheduler);
        return await scope.ServiceProvider.GetRequiredService<NurtureEngine>().RunOnceAsync(now);
    }

    public async Task<LeadIntakeResult> IntakeAsync(LeadIntakeCommand cmd)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ILeadIntakeService>().IntakeAsync(cmd);
    }
}

/// <summary>Nurture sequences end to end: definition, enrollment, the send worker, tracking, exit conditions, auto-enrollment and authorization.</summary>
public class NurtureApiTests : IClassFixture<NurtureApiFactory>
{
    private readonly NurtureApiFactory _f;
    public NurtureApiTests(NurtureApiFactory f) => _f = f;

    private static string Uniq() => Guid.NewGuid().ToString("N")[..8];
    private static string Phone() => "09" + Random.Shared.Next(10000000, 99999999);
    private static readonly object AllDayWindow = new { };

    private async Task<HttpClient> AdminAsync() => (await _f.LoginAsAsync("ADMIN")).Client;

    private static async Task<long> TemplateAsync(HttpClient admin, string channel)
    {
        var code = "NUR_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var body = channel == "EMAIL"
            ? "<p>Chào {{fullName}},</p><p><a href=\"https://hronline.vn/demo?ref=nurture\">Đăng ký demo</a></p>"
            : "Chao {{fullName}}, xem demo HrOnline tai hronline.vn";
        var res = await admin.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code, channel, purpose = "MARKETING", language = "vi", name = "Nurture " + code, subject = channel == "EMAIL" ? "HrOnline cho {{fullName}}" : null, body
        });
        return (await res.ReadJsonAsync(HttpStatusCode.Created)).GetProperty("id").GetInt64();
    }

    private static object Sequence(string name, object[] steps, bool allDay = true, object? extra = null)
    {
        var d = new Dictionary<string, object?>
        {
            ["name"] = name, ["description"] = "Chuỗi chăm sóc thử nghiệm", ["language"] = "vi", ["steps"] = steps,
            ["sendWindowStartHour"] = allDay ? 0 : 8, ["sendWindowEndHour"] = allDay ? 24 : 17, ["sendDays"] = allDay ? "1111111" : "1111100", ["skipHolidays"] = !allDay
        };
        if (extra is not null)
            foreach (var p in extra.GetType().GetProperties()) d[char.ToLowerInvariant(p.Name[0]) + p.Name[1..]] = p.GetValue(extra);
        return d;
    }

    private async Task<long> ActiveSequenceAsync(HttpClient client, object[] steps, bool allDay = true, object? extra = null)
    {
        var s = await client.PostJson("/api/v1/marketing/nurture-sequences", Sequence("Chuỗi " + Uniq(), steps, allDay, extra), 201);
        await client.PostJson($"/api/v1/marketing/nurture-sequences/{s.Id()}/activate", new { });
        return s.Id();
    }

    private static async Task<long> EnrollAsync(HttpClient client, long sequenceId, long leadId)
    {
        var r = await client.PostJson($"/api/v1/marketing/nurture-sequences/{sequenceId}/enroll", new { leadIds = new[] { leadId } });
        r.GetProperty("enrolled").GetInt32().Should().Be(1, r.ToString());
        return r.GetProperty("enrollmentIds")[0].GetInt64();
    }

    private async Task<dynamic> EnrollmentAsync(long id)
    {
        await using var c = await _f.OpenAsync();
        return await c.QuerySingleAsync("SELECT * FROM mkt.NurtureEnrollments WHERE Id=@id", new { id });
    }

    [Fact]
    public async Task Due_steps_are_sent_once_tracked_and_the_enrollment_completes()
    {
        var admin = await AdminAsync();
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var emailTpl = await TemplateAsync(admin, "EMAIL");
        var smsTpl = await TemplateAsync(admin, "SMS");
        var sid = await ActiveSequenceAsync(mm, new object[]
        {
            new { name = "Giới thiệu", channel = "EMAIL", templateId = emailTpl, delayDays = 0, delayHours = 0 },
            new { name = "Nhắc demo", channel = "SMS", templateId = smsTpl, delayDays = 2, delayHours = 0 },
        });
        var email = Mk.Email("nurture");
        var phone = Phone();
        await using var c = await _f.OpenAsync();
        var leadId = await Mk.LeadAsync(c, email, consent: true, phone: phone);
        var eid = await EnrollAsync(mm, sid, leadId);

        var now = DateTime.UtcNow;
        var run = await _f.RunNurtureAsync(now);
        run.Sent.Should().BeGreaterThanOrEqualTo(1);
        var mail = _f.Email.Sent.Single(m => m.To == email.ToLowerInvariant());
        mail.Subject.Should().Contain("Lê Văn Cường");
        var e = await EnrollmentAsync(eid);
        ((string)e.Status).Should().Be("ACTIVE");
        ((DateTime)e.NextDueAt).Should().BeCloseTo(now.AddDays(2), TimeSpan.FromSeconds(5));

        // a second pass at the same time sends nothing more (idempotent)
        await _f.RunNurtureAsync(now);
        _f.Email.Sent.Count(m => m.To == email.ToLowerInvariant()).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.NurtureStepRuns WHERE EnrollmentId=@eid", new { eid })).Should().Be(1);

        // open pixel and click redirect (anonymous, signed)
        var anon = _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var openUrl = Regex.Match(mail.HtmlBody, "https://crm\\.test\\.local(/api/public/nurture/o/[^\"]+)").Groups[1].Value;
        var clickUrl = Regex.Match(mail.HtmlBody, "https://crm\\.test\\.local(/api/public/nurture/c/[^\"]+)").Groups[1].Value;
        openUrl.Should().NotBeEmpty(); clickUrl.Should().NotBeEmpty();
        (await anon.GetAsync(openUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
        var click = await anon.GetAsync(clickUrl);
        click.StatusCode.Should().Be(HttpStatusCode.Redirect);
        click.Headers.Location!.ToString().Should().Be("https://hronline.vn/demo?ref=nurture");
        (await anon.GetAsync("/api/public/nurture/c/forged.token")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anon.GetAsync("/api/public/m/c/" + clickUrl.Split('/').Last())).StatusCode.Should().Be(HttpStatusCode.NotFound); // not a campaign token

        // the SMS step becomes due two days later
        await _f.RunNurtureAsync(now.AddDays(2).AddMinutes(1));
        var intlPhone = "84" + phone.Substring(1);
        _f.Sms.Sent.Select(s => s.Phone).Should().Contain(p => p == intlPhone || p == phone);
        e = await EnrollmentAsync(eid);
        ((string)e.Status).Should().Be("COMPLETED");

        var stats = await mm.GetJson($"/api/v1/marketing/nurture-sequences/{sid}/stats");
        stats.GetProperty("completed").GetInt32().Should().Be(1);
        var steps = stats.GetProperty("steps").EnumerateArray().ToList();
        steps[0].GetProperty("sent").GetInt32().Should().Be(1);
        steps[0].GetProperty("opened").GetInt32().Should().Be(1);
        steps[0].GetProperty("clicked").GetInt32().Should().Be(1);
        steps[1].GetProperty("sent").GetInt32().Should().Be(1);

        var timeline = await mm.GetJson($"/api/v1/marketing/nurture-enrollments/{eid}");
        timeline.GetProperty("events").EnumerateArray().Select(x => x.Str("eventType")).Should()
            .Equal("ENROLLED", "STEP_SENT", "OPENED", "CLICKED", "STEP_SENT", "COMPLETED");
        timeline.GetProperty("runs").GetArrayLength().Should().Be(2);
        var forLead = await mm.GetJson($"/api/v1/leads/{leadId}/nurture");
        forLead.EnumerateArray().Single().Str("status").Should().Be("COMPLETED");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE EntityType='LEAD' AND EntityId=@leadId AND DedupeKey LIKE 'nurture:%'",
            new { leadId })).Should().Be(2);
    }

    [Fact]
    public async Task Exit_conditions_stop_enrollments()
    {
        var admin = await AdminAsync();
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var tpl = await TemplateAsync(admin, "EMAIL");
        var sid = await ActiveSequenceAsync(mm, new object[] { new { channel = "EMAIL", templateId = tpl, delayDays = 1 } });
        await using var c = await _f.OpenAsync();
        async Task<(long Lead, long Enrollment, string Email)> Enrolled(bool consent = true)
        {
            var email = Mk.Email("exit");
            var lead = await Mk.LeadAsync(c, email, consent: consent);
            return (lead, await EnrollAsync(mm, sid, lead), email);
        }

        var disq = await Enrolled();
        await admin.PostJson($"/api/v1/leads/{disq.Lead}/status", new { status = "UNQUALIFIED", reason = "Không có ngân sách" });
        var conv = await Enrolled();
        await admin.PostJson($"/api/v1/leads/{conv.Lead}/convert", new { createOpportunity = true, opportunityName = "Cơ hội HrOnline" });
        await _f.DispatchAsync();
        ((string)(await EnrollmentAsync(disq.Enrollment)).ExitReason).Should().Be("DISQUALIFIED");
        ((string)(await EnrollmentAsync(conv.Enrollment)).ExitReason).Should().Be("CONVERTED");

        var replied = await Enrolled();
        var r = await mm.PostJson($"/api/v1/marketing/nurture-enrollments/{replied.Enrollment}/replied", new { note = "Khách gọi lại hỏi giá" });
        r.Str("status").Should().Be("EXITED");
        r.Str("exitReason").Should().Be("REPLIED");

        var manual = await Enrolled();
        (await mm.PostJson($"/api/v1/marketing/nurture-enrollments/{manual.Enrollment}/exit", new { note = "Sales tự chăm sóc" })).Str("exitReason").Should().Be("MANUAL");
        (await mm.PostJson($"/api/v1/marketing/nurture-enrollments/{manual.Enrollment}/exit", new { }, 422)).Str("code").Should().Be("nurture_enrollment_closed");

        var unsub = await Enrolled();
        await c.ExecuteAsync("INSERT INTO mkt.UnsubscribeRecords (Channel, Recipient, Source) VALUES ('EMAIL', @r, 'TEST')", new { r = unsub.Email.ToLowerInvariant() });
        var noConsent = await Enrolled(consent: false);
        // re-registration of an enrolled lead counts as a reply
        var u = Uniq();
        var original = await _f.IntakeAsync(new LeadIntakeCommand { FullName = "Đỗ Hùng", Email = $"hung.{u}@cty{u}.vn", RequestType = "CONTACT", SourceChannel = "WEBSITE", SourceWebsite = "xflow.vn", MarketingConsent = true });
        var reEid = await EnrollAsync(mm, sid, original.LeadId);
        var again = await _f.IntakeAsync(new LeadIntakeCommand { FullName = "Đỗ Hùng", Email = $"hung.{u}@cty{u}.vn", RequestType = "DEMO", SourceChannel = "WEBSITE", SourceWebsite = "hronline.vn" });
        again.IsDuplicate.Should().BeTrue();
        await _f.DispatchAsync();
        ((string)(await EnrollmentAsync(reEid)).ExitReason).Should().Be("REPLIED");

        await _f.RunNurtureAsync(DateTime.UtcNow.AddDays(1).AddMinutes(5));
        ((string)(await EnrollmentAsync(unsub.Enrollment)).ExitReason).Should().Be("UNSUBSCRIBED");
        _f.Email.Sent.Should().NotContain(m => m.To == unsub.Email.ToLowerInvariant());
        var nc = await EnrollmentAsync(noConsent.Enrollment);
        ((string)nc.Status).Should().Be("COMPLETED");
        (await c.ExecuteScalarAsync<string>("SELECT SkipReason FROM mkt.NurtureStepRuns WHERE EnrollmentId=@id", new { id = noConsent.Enrollment })).Should().Be("NO_CONSENT");

        var stats = await mm.GetJson($"/api/v1/marketing/nurture-sequences/{sid}/stats");
        var reasons = stats.GetProperty("exitReasons").EnumerateArray().ToDictionary(x => x.Str("reason"), x => x.GetProperty("count").GetInt32());
        reasons["REPLIED"].Should().Be(2);
        reasons.Keys.Should().Contain(new[] { "DISQUALIFIED", "CONVERTED", "MANUAL", "UNSUBSCRIBED" });
        stats.GetProperty("steps")[0].GetProperty("skipped").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Frequency_cap_defers_the_step_to_the_next_day()
    {
        var admin = await AdminAsync();
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var tpl = await TemplateAsync(admin, "EMAIL");
        var sid = await ActiveSequenceAsync(mm, new object[] { new { channel = "EMAIL", templateId = tpl, delayDays = 0 } });
        var email = Mk.Email("cap").ToLowerInvariant();
        await using var c = await _f.OpenAsync();
        var leadId = await Mk.LeadAsync(c, email, consent: true);
        for (var i = 0; i < 3; i++)
            await c.ExecuteAsync("INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, Status, CreatedAt) VALUES ('EMAIL','MARKETING',@email,'SENT', DATEADD(DAY,-1,SYSUTCDATETIME()))", new { email });
        var eid = await EnrollAsync(mm, sid, leadId);
        var now = DateTime.UtcNow.AddMinutes(1);
        (await _f.RunNurtureAsync(now)).Deferred.Should().BeGreaterThanOrEqualTo(1);
        var e = await EnrollmentAsync(eid);
        ((string)e.Status).Should().Be("ACTIVE");
        ((int)e.Deferrals).Should().Be(1);
        ((DateTime)e.NextDueAt).Should().BeCloseTo(now.AddDays(1), TimeSpan.FromSeconds(5));
        var run = await c.QuerySingleAsync("SELECT Status, SkipReason FROM mkt.NurtureStepRuns WHERE EnrollmentId=@eid", new { eid });
        ((string)run.Status).Should().Be("PENDING");
        ((string)run.SkipReason).Should().Be("FREQUENCY_CAP");
        var timeline = await mm.GetJson($"/api/v1/marketing/nurture-enrollments/{eid}");
        timeline.GetProperty("events").EnumerateArray().Select(x => x.Str("eventType")).Should().Contain("STEP_DEFERRED");
        _f.Email.Sent.Should().NotContain(m => m.To == email);
    }

    [Fact]
    public async Task Auto_enrollment_by_score_and_product_and_business_hours_window()
    {
        var admin = await AdminAsync();
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var tpl = await TemplateAsync(admin, "EMAIL");
        var sid = await ActiveSequenceAsync(mm, new object[] { new { channel = "EMAIL", templateId = tpl, delayDays = 0 } }, allDay: false,
            extra: new { autoEnroll = true, autoProductLines = new[] { "LANDCORE" }, autoMinScore = 60, autoStatuses = new[] { "NEW", "NURTURING" } });
        await using var c = await _f.OpenAsync();
        var match = await Mk.LeadAsync(c, Mk.Email("auto"), productLine: "LANDCORE", score: 70);
        var lowScore = await Mk.LeadAsync(c, Mk.Email("auto"), productLine: "LANDCORE", score: 40);
        var otherLine = await Mk.LeadAsync(c, Mk.Email("auto"), productLine: "HRONLINE", score: 80);
        var unqualified = await Mk.LeadAsync(c, Mk.Email("auto"), productLine: "LANDCORE", score: 90, status: "UNQUALIFIED");

        // Saturday 2027-01-02 10:00 Vietnam time: outside the Monday–Friday 08–17 window
        var saturday = DateTime.SpecifyKind(new DateTime(2027, 1, 2, 3, 0, 0), DateTimeKind.Utc);
        var r = await _f.RunNurtureAsync(saturday);
        r.AutoEnrolled.Should().BeGreaterThanOrEqualTo(1);
        var enrolled = (await c.QueryAsync<long>("SELECT LeadId FROM mkt.NurtureEnrollments WHERE SequenceId=@sid", new { sid })).ToList();
        enrolled.Should().Contain(match).And.NotContain(new[] { lowScore, otherLine, unqualified });
        var e = await c.QuerySingleAsync("SELECT * FROM mkt.NurtureEnrollments WHERE SequenceId=@sid AND LeadId=@match", new { sid, match });
        ((string)e.Source).Should().Be("AUTO");
        // NextDueAt was in the past (enrolled now) but the worker ran on a Saturday → moved to Monday 08:00 Vietnam time
        ((DateTime)e.NextDueAt).Should().Be(DateTime.SpecifyKind(new DateTime(2027, 1, 4, 1, 0, 0), DateTimeKind.Utc));
        ((int)await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.NurtureStepRuns WHERE EnrollmentId=@id", new { id = (long)e.Id })).Should().Be(0);

        // never auto-enrolled twice, even after exiting
        await mm.PostJson($"/api/v1/marketing/nurture-enrollments/{(long)e.Id}/exit", new { });
        await _f.RunNurtureAsync(saturday);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.NurtureEnrollments WHERE SequenceId=@sid AND LeadId=@match", new { sid, match })).Should().Be(1);
        // leads changed before the sequence was activated are not swept in
        var old = await Mk.LeadAsync(c, Mk.Email("auto"), productLine: "LANDCORE", score: 99);
        await c.ExecuteAsync("UPDATE crm.Leads SET CreatedAt = DATEADD(DAY, -10, CreatedAt) WHERE Id=@old", new { old });
        await _f.RunNurtureAsync(saturday);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.NurtureEnrollments WHERE SequenceId=@sid AND LeadId=@old", new { sid, old })).Should().Be(0);
    }

    [Fact]
    public async Task Sequence_lifecycle_validation_and_authorization()
    {
        var admin = await AdminAsync();
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var emailTpl = await TemplateAsync(admin, "EMAIL");
        var smsTpl = await TemplateAsync(admin, "SMS");

        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        (await staff.PostAsJsonAsync("/api/v1/marketing/nurture-sequences", Sequence("X " + Uniq(), Array.Empty<object>()))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");
        await exec.GetJson("/api/v1/marketing/nurture-sequences");
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        (await support.GetAsync("/api/v1/marketing/nurture-sequences")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // validation: template of another channel, bad window
        (await mm.PostJson("/api/v1/marketing/nurture-sequences", Sequence("Bad " + Uniq(), new object[] { new { channel = "SMS", templateId = emailTpl } }), 400))
            .GetProperty("errors").TryGetProperty("steps[0].templateId", out _).Should().BeTrue();
        var badWindow = Sequence("Bad " + Uniq(), Array.Empty<object>());
        ((Dictionary<string, object?>)badWindow)["sendWindowStartHour"] = 18;
        ((Dictionary<string, object?>)badWindow)["sendWindowEndHour"] = 6;
        await mm.PostJson("/api/v1/marketing/nurture-sequences", badWindow, 400);

        var name = "Chuỗi " + Uniq();
        var draft = await mm.PostJson("/api/v1/marketing/nurture-sequences", Sequence(name, Array.Empty<object>()), 201);
        var id = draft.Id();
        (await mm.PostJson("/api/v1/marketing/nurture-sequences", Sequence(name, Array.Empty<object>()), 422)).Str("code").Should().Be("nurture_name_taken");
        (await mm.PostJson($"/api/v1/marketing/nurture-sequences/{id}/activate", new { }, 422)).Str("code").Should().Be("nurture_no_steps");
        await using var c = await _f.OpenAsync();
        var ownLead = await Mk.LeadAsync(c, Mk.Email("own"), ownerUserId: staffId);
        (await mm.PostJson($"/api/v1/marketing/nurture-sequences/{id}/enroll", new { leadIds = new[] { ownLead } }, 422)).Str("code").Should().Be("nurture_sequence_inactive");

        var full = Sequence(name, new object[]
        {
            new { name = "B1", channel = "EMAIL", templateId = emailTpl, delayDays = 0 },
            new { name = "B2", channel = "SMS", templateId = smsTpl, delayDays = 1 },
            new { name = "B3", channel = "EMAIL", templateId = emailTpl, delayDays = 3 },
        });
        ((Dictionary<string, object?>)full)["rowVersion"] = draft.Str("rowVersion");
        var saved = await mm.PutJson($"/api/v1/marketing/nurture-sequences/{id}", full);
        saved.GetProperty("steps").GetArrayLength().Should().Be(3);
        var active = await mm.PostJson($"/api/v1/marketing/nurture-sequences/{id}/activate", new { });
        active.Str("status").Should().Be("ACTIVE");
        ((Dictionary<string, object?>)full)["rowVersion"] = active.Str("rowVersion");
        (await mm.PutJson($"/api/v1/marketing/nurture-sequences/{id}", full, 422)).Str("code").Should().Be("nurture_sequence_not_editable");
        (await mm.DeleteAsync($"/api/v1/marketing/nurture-sequences/{id}")).StatusCode.Should().Be((HttpStatusCode)422);

        // sales staff may enroll their own lead, not someone else's; EXECUTIVE cannot enroll
        var othersLead = await Mk.LeadAsync(c, Mk.Email("other"), ownerUserId: (await _f.LoginAsAsync("SALES_STAFF")).UserId);
        (await staff.PostAsJsonAsync($"/api/v1/marketing/nurture-sequences/{id}/enroll", new { leadIds = new[] { othersLead } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await exec.PostAsJsonAsync($"/api/v1/marketing/nurture-sequences/{id}/enroll", new { leadIds = new[] { ownLead } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var eid = await EnrollAsync(staff, id, ownLead);
        var again = await staff.PostJson($"/api/v1/marketing/nurture-sequences/{id}/enroll", new { leadIds = new[] { ownLead } });
        again.GetProperty("skipped")[0].Str("reason").Should().Be("ALREADY_ENROLLED");
        (await staff.GetJson($"/api/v1/leads/{ownLead}/nurture")).GetArrayLength().Should().Be(1);
        (await staff.GetAsync($"/api/v1/leads/{othersLead}/nurture")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var staffList = await staff.GetJson($"/api/v1/marketing/nurture-sequences/{id}/enrollments");
        staffList.GetProperty("items").EnumerateArray().Select(x => x.Id("leadId")).Should().Equal(ownLead);

        // segments: only nurture.manage, only LEAD segments
        var tag = Mk.UniqueTag();
        var segLeads = new[] { await Mk.LeadAsync(c, Mk.Email("seg")), await Mk.LeadAsync(c, Mk.Email("seg")), await Mk.LeadAsync(c, Mk.Email("seg"), status: "CONVERTED") };
        foreach (var l in segLeads) await Mk.TagAsync(c, "LEAD", l, tag);
        var segId = await Mk.SegmentAsync(mm, Mk.TagSegment(tag));
        (await staff.PostAsJsonAsync($"/api/v1/marketing/nurture-sequences/{id}/enroll", new { segmentId = segId })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var seg = await mm.PostJson($"/api/v1/marketing/nurture-sequences/{id}/enroll", new { segmentId = segId });
        seg.GetProperty("enrolled").GetInt32().Should().Be(2);
        seg.GetProperty("skipped")[0].Str("reason").Should().Be("LEAD_STATUS_CONVERTED");
        var contactSeg = await Mk.SegmentAsync(mm, Mk.TagSegment(Mk.UniqueTag(), "CONTACT"));
        (await mm.PostJson($"/api/v1/marketing/nurture-sequences/{id}/enroll", new { segmentId = contactSeg }, 422)).Str("code").Should().Be("nurture_segment_not_lead");

        // editing while paused: removing the step an enrollment waits on moves it to the following step
        var paused = await mm.PostJson($"/api/v1/marketing/nurture-sequences/{id}/pause", new { });
        var stepIds = paused.GetProperty("steps").EnumerateArray().Select(x => x.Id()).ToList();
        var withoutFirst = Sequence(name, new object[]
        {
            new { id = stepIds[1], name = "B2", channel = "SMS", templateId = smsTpl, delayDays = 1 },
            new { id = stepIds[2], name = "B3", channel = "EMAIL", templateId = emailTpl, delayDays = 3 },
        });
        ((Dictionary<string, object?>)withoutFirst)["rowVersion"] = paused.Str("rowVersion");
        await mm.PutJson($"/api/v1/marketing/nurture-sequences/{id}", withoutFirst);
        ((long)(await EnrollmentAsync(eid)).NextStepId).Should().Be(stepIds[1]);
        // a paused sequence sends nothing
        await _f.RunNurtureAsync(DateTime.UtcNow.AddDays(10));
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.NurtureStepRuns WHERE EnrollmentId=@eid", new { eid })).Should().Be(0);

        // archiving exits every active enrollment
        var archived = await mm.PostJson($"/api/v1/marketing/nurture-sequences/{id}/archive", new { note = "Hết chương trình" });
        archived.Str("status").Should().Be("ARCHIVED");
        ((string)(await EnrollmentAsync(eid)).ExitReason).Should().Be("SEQUENCE_ARCHIVED");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.NurtureEnrollments WHERE SequenceId=@id AND Status='ACTIVE'", new { id })).Should().Be(0);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='NURTURE_SEQUENCE' AND EntityId=@id", new { id })).Should().BeGreaterThanOrEqualTo(6);
    }
}
