using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Support;
using XFlow.Crm.Tests.Review;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>Shared helpers: business-hours tickets on a deterministic clock and holiday changes through the API.</summary>
public abstract class SlaHolidayTestBase
{
    protected readonly ClockedApiFactory F;
    protected SlaHolidayTestBase(ClockedApiFactory f) => F = f;

    /// <summary>Mon 08 Mar 2027 09:00 ICT.</summary>
    protected static readonly DateTime T0 = new(2027, 3, 8, 2, 0, 0, DateTimeKind.Utc);
    protected static DateTime Ict(int day, int hour, int minute = 0) => new DateTime(2027, 3, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-7);

    /// <summary>Each test starts with no open tickets and no holidays; returns an admin client (token issued at real time).</summary>
    protected async Task<HttpClient> ResetAsync()
    {
        F.Clock.UtcNow = DateTime.UtcNow;
        var (_, admin) = await F.LoginAsAsync("ADMIN");
        await using (var c = await F.OpenAsync())
            await c.ExecuteAsync("UPDATE sup.Tickets SET IsDeleted=1; DELETE FROM core.PublicHolidays;");
        await F.Services.GetRequiredService<HolidayCalendar>().ReloadAsync(CancellationToken.None);
        F.Clock.UtcNow = T0;
        return admin;
    }

    protected async Task<long> TicketAsync(bool businessHours, int resolutionMinutes, string status = "IN_PROGRESS", DateTime? due = null)
    {
        await using var c = await F.OpenAsync();
        var customerId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'Công ty Lịch SLA', N'CONG TY LICH SLA')");
        var policyId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.SlaPolicies (Name, Priority, FirstResponseMinutes, ResolutionMinutes, BusinessHoursOnly, WarningPercent, IsActive)
OUTPUT INSERTED.Id VALUES (N'Holiday test', 'HIGH', 30, @resolutionMinutes, @businessHours, 80, 1)", new { resolutionMinutes, businessHours });
        due ??= new SlaCalculator().AddMinutes(T0, resolutionMinutes, businessHours);
        return await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.Tickets (CustomerId, TicketType, Title, Description, Impact, Priority, Status, Channel, SlaPolicyId,
  FirstResponseDueAt, ResolutionDueAt, FirstRespondedAt, CreatedAt)
OUTPUT INSERTED.Id VALUES (@customerId, 'BUG', N'Lỗi', N'...', 'HIGH', 'HIGH', @status, 'STAFF', @policyId, @respDue, @due, @T0, @T0)",
            new { customerId, policyId, respDue = T0.AddMinutes(30), due, T0, status });
    }

    protected async Task<DateTime> DueAsync(long id)
    {
        await using var c = await F.OpenAsync();
        return await c.ExecuteScalarAsync<DateTime>("SELECT ResolutionDueAt FROM sup.Tickets WHERE Id=@id", new { id });
    }

    protected static async Task<JsonElement> OkAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        res.StatusCode.Should().Be(expected, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    protected static Task<JsonElement> AddHolidayAsync(HttpClient admin, string date) =>
        admin.PostAsJsonAsync("/api/v1/settings/holidays", new { date, name = "Nghỉ lễ " + date }).ContinueWith(t => OkAsync(t.Result, HttpStatusCode.Created)).Unwrap();
}

/// <summary>Open SLA deadlines follow holiday changes (inline path).</summary>
public class SlaHolidayRecalculationTests : SlaHolidayTestBase, IClassFixture<ClockedApiFactory>
{
    public SlaHolidayRecalculationTests(ClockedApiFactory f) : base(f) { }

    [Fact]
    public async Task Adding_a_holiday_pushes_open_deadlines_by_one_business_day_and_deleting_it_pulls_them_back()
    {
        var admin = await ResetAsync();
        var id = await TicketAsync(businessHours: true, resolutionMinutes: 960);   // Mon 09:00 + 960 business minutes = Tue 15:30 ICT
        (await DueAsync(id)).Should().Be(Ict(9, 15, 30));

        var tue = await AddHolidayAsync(admin, "2027-03-09");
        tue.GetProperty("ticketsRecalculated").GetInt32().Should().Be(1);
        tue.GetProperty("slaRecalculationDeferred").GetBoolean().Should().BeFalse();
        (await DueAsync(id)).Should().Be(Ict(10, 15, 30), "Tuesday is now a holiday: the deadline moves to Wednesday");

        // moving the holiday from Tuesday to Thursday: Tuesday counts again, Thursday is after the deadline
        var moved = await OkAsync(await admin.PutAsJsonAsync($"/api/v1/settings/holidays/{tue.GetProperty("id").GetInt64()}",
            new { date = "2027-03-11", name = "Nghỉ lễ dời", rowVersion = tue.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);
        moved.GetProperty("ticketsRecalculated").GetInt32().Should().Be(1);
        (await DueAsync(id)).Should().Be(Ict(9, 15, 30));

        // name-only edit: no calendar change
        var renamed = await OkAsync(await admin.PutAsJsonAsync($"/api/v1/settings/holidays/{tue.GetProperty("id").GetInt64()}",
            new { date = "2027-03-11", name = "Nghỉ lễ (tên mới)", rowVersion = moved.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);
        renamed.GetProperty("ticketsRecalculated").GetInt32().Should().Be(0);

        // a holiday on Tuesday again, then deleted: the deadline comes back
        var again = await AddHolidayAsync(admin, "2027-03-09");
        (await DueAsync(id)).Should().Be(Ict(10, 15, 30));
        F.Clock.UtcNow = T0.AddHours(2);   // Mon 11:00 ICT: time already spent is kept
        var deleted = await OkAsync(await admin.DeleteAsync($"/api/v1/settings/holidays/{again.GetProperty("id").GetInt64()}"), HttpStatusCode.OK);
        deleted.GetProperty("ticketsRecalculated").GetInt32().Should().Be(1);
        deleted.GetProperty("date").GetString().Should().StartWith("2027-03-09");
        (await DueAsync(id)).Should().Be(Ict(9, 15, 30));

        await using var c = await F.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sup.TicketHistory WHERE TicketId=@id AND Field='ResolutionDueAt'", new { id })).Should().Be(4);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='SLA_RECALCULATED' AND EntityType='HOLIDAY_CHANGE'")).Should().Be(4);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sup.SlaHolidayRecalculations WHERE Status='DONE' AND Deferred=0")).Should().Be(4);
    }

    [Fact]
    public async Task Passed_deadlines_deadlines_before_the_holiday_and_24_7_policies_are_untouched()
    {
        var admin = await ResetAsync();
        var passed = await TicketAsync(businessHours: true, resolutionMinutes: 60, due: T0.AddHours(-1));
        var beforeHoliday = await TicketAsync(businessHours: true, resolutionMinutes: 300);        // Mon 14:00 ICT
        var allDay = await TicketAsync(businessHours: false, resolutionMinutes: 2880);             // Wed 09:00 ICT, 24/7
        var resolved = await TicketAsync(businessHours: true, resolutionMinutes: 960, status: "RESOLVED");

        var res = await AddHolidayAsync(admin, "2027-03-09");
        res.GetProperty("ticketsRecalculated").GetInt32().Should().Be(0);
        (await DueAsync(passed)).Should().Be(T0.AddHours(-1));
        (await DueAsync(beforeHoliday)).Should().Be(Ict(8, 14));
        (await DueAsync(allDay)).Should().Be(T0.AddDays(2));
        (await DueAsync(resolved)).Should().Be(Ict(9, 15, 30));

        // a holiday in the past changes nothing either
        (await AddHolidayAsync(admin, "2027-03-01")).GetProperty("ticketsRecalculated").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Waiting_customer_tickets_are_untouched_and_resume_with_the_time_left_when_they_were_paused()
    {
        var admin = await ResetAsync();
        var id = await TicketAsync(businessHours: true, resolutionMinutes: 960);   // due Tue 15:30 ICT
        await StatusAsync(id, "WAITING_CUSTOMER", T0.AddHours(1));                   // Mon 10:00 ICT: 900 business minutes left

        F.Clock.UtcNow = T0.AddHours(2);
        (await AddHolidayAsync(admin, "2027-03-09")).GetProperty("ticketsRecalculated").GetInt32().Should().Be(0);
        (await DueAsync(id)).Should().Be(Ict(9, 15, 30), "the clock is stopped: the stored deadline is not moved");

        // customer answers Wed 09:00 ICT: 900 minutes from then, skipping nothing (Tue holiday is in the past) = Thu 14:30 ICT
        await StatusAsync(id, "IN_PROGRESS", Ict(10, 9));
        (await DueAsync(id)).Should().Be(Ict(11, 14, 30), "the 900 minutes left at the pause are kept even though Tuesday became a holiday");
    }

    private async Task StatusAsync(long ticketId, string status, DateTime at)
    {
        F.Clock.UtcNow = at;
        await using var scope = ActorScope.Create(F.Services, new StaffActor());
        await scope.ServiceProvider.GetRequiredService<SupportService>().ChangeStatusAsync(ticketId, new TicketStatusRequest(status, "test"));
    }
}

/// <summary>Inline limit 0: every change is queued as sla.recalculation_requested and applied by the outbox handler.</summary>
public sealed class DeferredSlaHolidayFactory : ClockedApiFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Delivery:SlaRecalcInlineLimit"] = "0",
        ["Delivery:SlaRecalcBatchSize"] = "1",
    };
}

public class SlaHolidayDeferredRecalculationTests : SlaHolidayTestBase, IClassFixture<DeferredSlaHolidayFactory>
{
    public SlaHolidayDeferredRecalculationTests(DeferredSlaHolidayFactory f) : base(f) { }

    [Fact]
    public async Task Large_changes_are_queued_and_applied_in_order_by_the_outbox_handler()
    {
        var admin = await ResetAsync();
        var a = await TicketAsync(businessHours: true, resolutionMinutes: 960);   // Tue 15:30 ICT
        var b = await TicketAsync(businessHours: true, resolutionMinutes: 960);

        var tue = await AddHolidayAsync(admin, "2027-03-09");
        tue.GetProperty("ticketsRecalculated").GetInt32().Should().Be(0);
        tue.GetProperty("slaRecalculationDeferred").GetBoolean().Should().BeTrue();
        var wed = await AddHolidayAsync(admin, "2027-03-10");
        wed.GetProperty("slaRecalculationDeferred").GetBoolean().Should().BeTrue();
        (await DueAsync(a)).Should().Be(Ict(9, 15, 30), "nothing moves until the worker runs");

        await using (var c = await F.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='sla.recalculation_requested'")).Should().Be(2);

        for (var i = 0; i < 5; i++)
        {
            await using var scope = ActorScope.Create(F.Services, ActorScope.Automation);
            if (await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync() == 0) break;
        }

        (await DueAsync(a)).Should().Be(Ict(11, 15, 30), "Tuesday and Wednesday are both holidays");
        (await DueAsync(b)).Should().Be(Ict(11, 15, 30));
        await using var c2 = await F.OpenAsync();
        (await c2.QueryAsync<(string, bool, int)>("SELECT Status, Deferred, TicketsRecalculated FROM sup.SlaHolidayRecalculations ORDER BY HolidayChangeId"))
            .Should().Equal(("DONE", true, 2), ("DONE", true, 2));
        (await c2.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='SLA_RECALCULATED'")).Should().Be(2);
    }
}
