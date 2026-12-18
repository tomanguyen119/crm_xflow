using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Identity;

public class NotificationTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public NotificationTests(IdentityApiFactory f) => _f = f;

    private async Task<long> NotifyAsync(long userId, string title)
    {
        using var scope = _f.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<INotificationWriter>();
        await using var c = await _f.OpenAsync();
        return await writer.NotifyAsync(c, null, userId, "LEAD_ASSIGNED", title, "Bạn được giao lead mới", "/leads/1", "LEAD", 1);
    }

    [Fact]
    public async Task Users_see_and_update_only_their_own_notifications()
    {
        var (aliceId, alice) = await _f.LoginAsAsync("SALES_STAFF");
        var (bobId, bob) = await _f.LoginAsAsync("SALES_STAFF");
        var n1 = await NotifyAsync(aliceId, "Lead mới #1");
        await NotifyAsync(aliceId, "Lead mới #2");
        var bobNote = await NotifyAsync(bobId, "Lead của Bob");

        var list = await alice.GetAsync("/api/v1/notifications").ShouldBe(HttpStatusCode.OK);
        list.GetProperty("total").GetInt32().Should().Be(2);
        list.GetProperty("items")[0].GetProperty("title").GetString().Should().Be("Lead mới #2");
        list.GetProperty("items")[0].GetProperty("link").GetString().Should().Be("/leads/1");
        (await alice.GetAsync("/api/v1/notifications/unread-count").ShouldBe(HttpStatusCode.OK)).GetProperty("count").GetInt32().Should().Be(2);

        await alice.PostAsync($"/api/v1/notifications/{n1}/read", null).ShouldBe(HttpStatusCode.NoContent);
        (await alice.GetAsync("/api/v1/notifications/unread-count").ShouldBe(HttpStatusCode.OK)).GetProperty("count").GetInt32().Should().Be(1);
        (await alice.GetAsync("/api/v1/notifications?unreadOnly=true").ShouldBe(HttpStatusCode.OK)).GetProperty("total").GetInt32().Should().Be(1);

        // cannot touch someone else's notification
        await alice.PostAsync($"/api/v1/notifications/{bobNote}/read", null).ShouldBe(HttpStatusCode.NotFound);

        (await alice.PostAsync("/api/v1/notifications/read-all", null).ShouldBe(HttpStatusCode.OK)).GetProperty("updated").GetInt32().Should().Be(1);
        (await alice.GetAsync("/api/v1/notifications/unread-count").ShouldBe(HttpStatusCode.OK)).GetProperty("count").GetInt32().Should().Be(0);
        (await bob.GetAsync("/api/v1/notifications/unread-count").ShouldBe(HttpStatusCode.OK)).GetProperty("count").GetInt32().Should().Be(1);
    }
}
