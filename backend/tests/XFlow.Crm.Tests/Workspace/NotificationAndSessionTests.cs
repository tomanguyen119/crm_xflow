using System.Net;
using System.Net.Http.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Tests.Identity;

namespace XFlow.Crm.Tests.Workspace;

public class NotificationCenterTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public NotificationCenterTests(IdentityApiFactory f) => _f = f;

    private async Task<long> NotifyAsync(long userId, string type, string title)
    {
        using var scope = _f.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<INotificationWriter>();
        await using var c = await _f.OpenAsync();
        return await writer.NotifyAsync(c, null, userId, type, title, "Nội dung", "/leads/1", "LEAD", 1);
    }

    [Fact]
    public async Task History_filters_read_state_and_mark_all_by_type()
    {
        var (aliceId, alice) = await _f.LoginAsAsync("SALES_STAFF");
        var (bobId, _) = await _f.LoginAsAsync("SALES_STAFF");
        var lead1 = await NotifyAsync(aliceId, "LEAD_ASSIGNED", "Lead mới A");
        await NotifyAsync(aliceId, "LEAD_ASSIGNED", "Lead mới B");
        var ticket = await NotifyAsync(aliceId, "TICKET_ASSIGNED", "Ticket mới");
        var bobs = await NotifyAsync(bobId, "LEAD_ASSIGNED", "Lead của Bob");

        (await alice.GetAsync("/api/v1/notifications/history?type=LEAD_ASSIGNED").ShouldBe(HttpStatusCode.OK)).GetProperty("total").GetInt32().Should().Be(2);
        (await alice.GetAsync("/api/v1/notifications/history?search=Ticket").ShouldBe(HttpStatusCode.OK)).GetProperty("total").GetInt32().Should().Be(1);
        var today = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd");
        (await alice.GetAsync($"/api/v1/notifications/history?from={today}&to={today}").ShouldBe(HttpStatusCode.OK)).GetProperty("total").GetInt32().Should().Be(3);
        (await alice.GetAsync("/api/v1/notifications/history?from=2020-01-01&to=2020-01-31").ShouldBe(HttpStatusCode.OK)).GetProperty("total").GetInt32().Should().Be(0);
        await alice.GetAsync("/api/v1/notifications/history?type=bad type").ShouldBe(HttpStatusCode.BadRequest);

        await alice.PostAsync($"/api/v1/notifications/{lead1}/read", null).ShouldBe(HttpStatusCode.NoContent);
        (await alice.GetAsync("/api/v1/notifications/history?read=true").ShouldBe(HttpStatusCode.OK)).GetProperty("total").GetInt32().Should().Be(1);
        await alice.PostAsync($"/api/v1/notifications/{lead1}/unread", null).ShouldBe(HttpStatusCode.NoContent);
        (await alice.GetAsync("/api/v1/notifications/history?read=false").ShouldBe(HttpStatusCode.OK)).GetProperty("total").GetInt32().Should().Be(3);
        await alice.PostAsync($"/api/v1/notifications/{bobs}/unread", null).ShouldBe(HttpStatusCode.NotFound);

        (await alice.PostAsync("/api/v1/notifications/history/read-all?type=LEAD_ASSIGNED", null).ShouldBe(HttpStatusCode.OK)).GetProperty("updated").GetInt32().Should().Be(2);
        var unread = await alice.GetAsync("/api/v1/notifications/history?read=false").ShouldBe(HttpStatusCode.OK);
        unread.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetInt64().Should().Be(ticket);
        var types = await alice.GetAsync("/api/v1/notifications/types").ShouldBe(HttpStatusCode.OK);
        types.EnumerateArray().Select(t => t.GetProperty("type").GetString()).Should().BeEquivalentTo("LEAD_ASSIGNED", "TICKET_ASSIGNED");
    }

    [Fact]
    public async Task Preferences_are_respected_by_the_notification_writer()
    {
        var (userId, user) = await _f.LoginAsAsync("SALES_STAFF");
        var prefs = await user.GetAsync("/api/v1/notifications/preferences").ShouldBe(HttpStatusCode.OK);
        var lead = prefs.EnumerateArray().Single(p => p.GetProperty("type").GetString() == "LEAD_ASSIGNED");
        lead.GetProperty("inApp").GetBoolean().Should().BeTrue();
        lead.GetProperty("email").GetBoolean().Should().BeFalse();

        await user.PutAsJsonAsync("/api/v1/notifications/preferences", new[] { new { type = "not valid!", inApp = true, email = false } }).ShouldBe(HttpStatusCode.BadRequest);
        var saved = await user.PutAsJsonAsync("/api/v1/notifications/preferences", new[]
        {
            new { type = "LEAD_ASSIGNED", inApp = false, email = false },
            new { type = "TICKET_ASSIGNED", inApp = true, email = true },
        }).ShouldBe(HttpStatusCode.OK);
        saved.EnumerateArray().Single(p => p.GetProperty("type").GetString() == "TICKET_ASSIGNED").GetProperty("email").GetBoolean().Should().BeTrue();

        (await NotifyAsync(userId, "LEAD_ASSIGNED", "bị tắt")).Should().Be(0, "in-app is off for this type");
        var ticketId = await NotifyAsync(userId, "TICKET_ASSIGNED", "Ticket gửi kèm e-mail");
        ticketId.Should().BeGreaterThan(0);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND Type='LEAD_ASSIGNED'", new { userId })).Should().Be(0);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='notification.email_requested' AND EntityType='USER' AND EntityId=@userId", new { userId }))
            .Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='notification.preferences_updated' AND EntityId=@userId", new { userId })).Should().Be(1);

        // the outbox handler renders NOTIFICATION_EMAIL to the user's address (logged; no provider is configured in tests)
        using (var scope = _f.Services.CreateScope())
            for (var i = 0; i < 5 && await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync() > 0; i++) { }
        var email = await c.ExecuteScalarAsync<string>("SELECT Email FROM sec.Users WHERE Id=@userId", new { userId });
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE TemplateCode='NOTIFICATION_EMAIL' AND Recipient=@email", new { email }))
            .Should().Be(1);

        // back to defaults removes the stored row
        await user.PutAsJsonAsync("/api/v1/notifications/preferences", new[] { new { type = "LEAD_ASSIGNED", inApp = true, email = false } }).ShouldBe(HttpStatusCode.OK);
        (await NotifyAsync(userId, "LEAD_ASSIGNED", "bật lại")).Should().BeGreaterThan(0);
    }
}

public class SessionManagementTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public SessionManagementTests(IdentityApiFactory f) => _f = f;

    private async Task<(string Access, string Refresh)> LoginAsync(string email, string userAgent)
    {
        var client = _f.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        var r = await client.LoginRaw(email, IdentityTestSupport.Password).ShouldBe(HttpStatusCode.OK);
        return (r.GetProperty("accessToken").GetString()!, r.GetProperty("refreshToken").GetString()!);
    }

    [Fact]
    public async Task User_lists_and_revokes_own_sessions_and_revoked_tokens_stop_working()
    {
        var email = IdentityTestSupport.Email("sessions");
        var userId = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var laptop = await LoginAsync(email, "Laptop-Browser/1.0");
        var phone = await LoginAsync(email, "Phone-App/2.0");
        var tablet = await LoginAsync(email, "Tablet/3.0");
        var me = _f.CreateClient().WithBearer(laptop.Access);

        var list = await me.GetAsync("/api/v1/auth/sessions").ShouldBe(HttpStatusCode.OK);
        list.GetArrayLength().Should().Be(3);
        var current = list.EnumerateArray().Single(s => s.GetProperty("isCurrent").GetBoolean());
        current.GetProperty("userAgent").GetString().Should().Contain("Laptop");
        var phoneSession = list.EnumerateArray().Single(s => s.GetProperty("userAgent").GetString()!.Contains("Phone")).GetProperty("id").GetString();

        await me.DeleteAsync($"/api/v1/auth/sessions/{phoneSession}").ShouldBe(HttpStatusCode.NoContent);
        await me.DeleteAsync($"/api/v1/auth/sessions/{phoneSession}").ShouldBe(HttpStatusCode.NotFound);
        await _f.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = phone.Refresh }).ShouldBe(HttpStatusCode.Unauthorized);
        await _f.CreateClient().WithBearer(phone.Access).GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.Unauthorized);

        // refresh keeps the session id; "sign out other devices" keeps only the current one
        var refreshed = await _f.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = laptop.Refresh }).ShouldBe(HttpStatusCode.OK);
        var me2 = _f.CreateClient().WithBearer(refreshed.GetProperty("accessToken").GetString()!);
        (await me2.GetAsync("/api/v1/auth/sessions").ShouldBe(HttpStatusCode.OK)).EnumerateArray()
            .Single(s => s.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetString().Should().Be(current.GetProperty("id").GetString());
        (await me2.PostAsync("/api/v1/auth/sessions/revoke-others", null).ShouldBe(HttpStatusCode.OK)).GetProperty("revoked").GetInt32().Should().Be(1);
        await _f.CreateClient().WithBearer(tablet.Access).GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.Unauthorized);
        await me2.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK);
        (await me2.GetAsync("/api/v1/auth/sessions").ShouldBe(HttpStatusCode.OK)).GetArrayLength().Should().Be(1);

        // tokens without a session id cannot "keep the current session"
        var noSid = await _f.ClientForAsync(userId);
        await noSid.PostAsync("/api/v1/auth/sessions/revoke-others", null).ShouldBe((HttpStatusCode)422);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityId=@userId AND Action IN ('auth.session_revoked','auth.sessions_revoked')", new { userId }))
            .Should().Be(2);
    }

    [Fact]
    public async Task Admin_views_and_revokes_sessions_of_a_user()
    {
        var email = IdentityTestSupport.Email("victim");
        var userId = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var s1 = await LoginAsync(email, "Browser-A");
        await LoginAsync(email, "Browser-B");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");

        await manager.GetAsync($"/api/v1/users/{userId}/sessions").ShouldBe(HttpStatusCode.Forbidden);
        await _f.CreateClient().WithBearer(s1.Access).GetAsync($"/api/v1/users/{userId}/sessions").ShouldBe(HttpStatusCode.Forbidden);
        var list = await admin.GetAsync($"/api/v1/users/{userId}/sessions").ShouldBe(HttpStatusCode.OK);
        list.GetArrayLength().Should().Be(2);
        list.EnumerateArray().Should().OnlyContain(s => !s.GetProperty("isCurrent").GetBoolean());
        await admin.GetAsync("/api/v1/users/999999999/sessions").ShouldBe(HttpStatusCode.NotFound);

        var first = list[0].GetProperty("id").GetString();
        await admin.DeleteAsync($"/api/v1/users/{userId}/sessions/{first}").ShouldBe(HttpStatusCode.NoContent);
        (await admin.PostAsync($"/api/v1/users/{userId}/sessions/revoke-all", null).ShouldBe(HttpStatusCode.OK)).GetProperty("revoked").GetInt32().Should().Be(1);
        (await admin.GetAsync($"/api/v1/users/{userId}/sessions").ShouldBe(HttpStatusCode.OK)).GetArrayLength().Should().Be(0);
        await _f.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = s1.Refresh }).ShouldBe(HttpStatusCode.Unauthorized);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityId=@userId AND Action LIKE 'auth.session%by_admin'", new { userId })).Should().Be(2);
    }
}
