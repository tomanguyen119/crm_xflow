using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Tests.Review;

/// <summary>SLA clock: 24/7 pauses, reopening a resolved ticket and priority changes (deterministic clock).</summary>
public class ReviewFixesSlaTests : IClassFixture<ClockedApiFactory>
{
    private readonly ClockedApiFactory _f;
    public ReviewFixesSlaTests(ClockedApiFactory f) => _f = f;

    private static readonly DateTime T0 = new(2026, 12, 14, 2, 0, 0, DateTimeKind.Utc);   // Mon 09:00 ICT

    private async Task<(long TicketId, long PolicyId)> TicketAsync(bool businessHours, int resolutionMinutes, string status = "IN_PROGRESS", DateTime? pausedAt = null,
        string priority = "HIGH")
    {
        await using var c = await _f.OpenAsync();
        var customerId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'Công ty SLA 2', N'CONG TY SLA 2')");
        var policyId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.SlaPolicies (Name, Priority, FirstResponseMinutes, ResolutionMinutes, BusinessHoursOnly, WarningPercent, IsActive)
OUTPUT INSERTED.Id VALUES (N'Review', @priority, 30, @resolutionMinutes, @businessHours, 80, 1)", new { priority, resolutionMinutes, businessHours });
        var due = new SlaCalculator().AddMinutes(T0, resolutionMinutes, businessHours);
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.Tickets (CustomerId, TicketType, Title, Description, Impact, Priority, Status, Channel, SlaPolicyId,
  FirstResponseDueAt, ResolutionDueAt, FirstRespondedAt, SlaPausedAt, CreatedAt)
OUTPUT INSERTED.Id VALUES (@customerId, 'BUG', N'Lỗi', N'...', @priority, @priority, @status, 'STAFF', @policyId, @T0, @due, @T0, @pausedAt, @T0)",
            new { customerId, policyId, due, T0, pausedAt, status, priority });
        return (id, policyId);
    }

    private async Task StatusAsync(long ticketId, string status, DateTime at)
    {
        _f.Clock.UtcNow = at;
        await using var scope = ActorScope.Create(_f.Services, new StaffActor());
        await scope.ServiceProvider.GetRequiredService<SupportService>().ChangeStatusAsync(ticketId, new TicketStatusRequest(status, "test"));
    }

    private async Task<(DateTime? Due, bool Breached, int Paused)> RowAsync(long id)
    {
        await using var c = await _f.OpenAsync();
        return await c.QuerySingleAsync<(DateTime?, bool, int)>("SELECT ResolutionDueAt, ResolutionBreached, SlaPausedMinutes FROM sup.Tickets WHERE Id=@id", new { id });
    }

    [Fact]
    public async Task A_24_7_policy_is_extended_by_wall_clock_time_on_resume()
    {
        var (id, _) = await TicketAsync(businessHours: false, resolutionMinutes: 240, status: "WAITING_CUSTOMER", pausedAt: T0.AddHours(1));
        await StatusAsync(id, "IN_PROGRESS", T0.AddHours(10));
        (await RowAsync(id)).Should().Be((T0.AddHours(13), false, 540), "3 h were left at pause; 24/7 counts wall-clock minutes");
    }

    [Fact]
    public async Task Reopening_a_resolved_ticket_excludes_the_resolved_period()
    {
        var (id, _) = await TicketAsync(businessHours: false, resolutionMinutes: 240);
        await StatusAsync(id, "RESOLVED", T0.AddHours(1));
        await StatusAsync(id, "CLOSED", T0.AddHours(2));
        await StatusAsync(id, "IN_PROGRESS", T0.AddDays(1));        // customer reopens the next day
        var row = await RowAsync(id);
        row.Due.Should().Be(T0.AddDays(1).AddHours(3), "3 h of SLA were left when the ticket was resolved");
        row.Paused.Should().Be(23 * 60);

        // business-hours policy: resolved Mon 10:00 ICT with 6 business hours left, reopened Tue 14:00 ICT → due Wed 11:30 ICT
        var (bh, _) = await TicketAsync(businessHours: true, resolutionMinutes: 480);         // due Mon 17:00 ICT
        await StatusAsync(bh, "RESOLVED", T0.AddHours(1));                                     // Mon 10:00 ICT, 420 min left
        await StatusAsync(bh, "IN_PROGRESS", T0.AddDays(1).AddHours(5));                       // Tue 14:00 ICT
        (await RowAsync(bh)).Due.Should().Be(new SlaCalculator().AddMinutes(T0.AddDays(1).AddHours(5), 420, true));
    }

    [Fact]
    public async Task Priority_change_recomputes_due_dates_from_the_new_policy_and_clears_a_breach_that_no_longer_applies()
    {
        var (id, _) = await TicketAsync(businessHours: false, resolutionMinutes: 60, priority: "HIGH");
        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync(@"INSERT INTO sup.SlaPolicies (Name, TicketType, Priority, FirstResponseMinutes, ResolutionMinutes, BusinessHoursOnly, WarningPercent, IsActive)
VALUES (N'Review LOW BUG', 'BUG', 'LOW', 120, 2880, 0, 80, 1)");
            await c.ExecuteAsync("UPDATE sup.Tickets SET ResolutionBreached=1 WHERE Id=@id", new { id });
        }
        _f.Clock.UtcNow = T0.AddHours(3);
        string rv;
        await using (var c = await _f.OpenAsync())
            rv = Convert.ToBase64String((await c.ExecuteScalarAsync<byte[]>("SELECT RowVersion FROM sup.Tickets WHERE Id=@id", new { id }))!);
        await using (var scope = ActorScope.Create(_f.Services, new StaffActor()))
            await scope.ServiceProvider.GetRequiredService<SupportService>().UpdateAsync(id,
                new UpdateTicketRequest("Lỗi", "...", "BUG", "LOW", "LOW", null, null, null, null, rv));

        (await RowAsync(id)).Should().Be((T0.AddMinutes(2880), false, 0), "the LOW policy gives 48 h from creation, so the HIGH breach no longer applies");
        _f.Clock.UtcNow = T0.AddDays(3);
        await using (var scope = ActorScope.Create(_f.Services, new StaffActor()))
            (await scope.ServiceProvider.GetRequiredService<SupportService>().ScanSlaAsync()).Should().BeGreaterThan(0, "the new deadline can breach again");
        (await RowAsync(id)).Breached.Should().BeTrue();
    }
}
