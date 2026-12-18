using System.Net;
using System.Net.Http.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Workspace;
using XFlow.Crm.Tests.Identity;
using XFlow.Crm.Tests.Sales;

namespace XFlow.Crm.Tests.Workspace;

/// <summary>Calendar activities: planned / done / cancelled lifecycle, data scope, reminders and payment-due reminders.</summary>
public class ActivityCalendarTests : IClassFixture<SalesConfiguredApiFactory>
{
    private readonly SalesConfiguredApiFactory _f;
    private readonly SalesTestKit _kit;
    public ActivityCalendarTests(SalesConfiguredApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private async Task<ReminderScanResult> ScanAsync(DateTime now)
    {
        using var scope = _f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<WorkspaceReminderScanner>().RunAsync(now);
    }

    private async Task<int> NotificationCountAsync(long userId, string type, string entityType, long entityId)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND Type=@type AND EntityType=@entityType AND EntityId=@entityId",
            new { userId, type, entityType, entityId });
    }

    [Fact]
    public async Task Planned_activity_lifecycle_respects_scope_and_concurrency()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        var leadId = await _f.CreateLeadAsync(staffId);
        var at = DateTime.UtcNow.AddDays(2);

        var created = await staff.PostAsJsonAsync("/api/v1/activities", new
        {
            entityType = "LEAD", entityId = leadId, activityType = "APPOINTMENT", subject = "Tư vấn giải pháp HRM", activityAt = at, durationMinutes = 60,
            status = "PLANNED", location = "Văn phòng khách hàng", reminderMinutes = 30
        }).ShouldBe(HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        created.GetProperty("status").GetString().Should().Be("PLANNED");
        created.GetProperty("entityName").GetString().Should().NotBeNullOrEmpty();
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<DateTime?>("SELECT LastActivityAt FROM crm.Leads WHERE Id=@leadId", new { leadId })).Should().BeNull("a planned activity has not happened yet");

        // calendar range + mine
        var from = at.AddDays(-1).ToString("O"); var to = at.AddDays(1).ToString("O");
        var mine = await staff.GetAsync($"/api/v1/activities?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&mine=true&pageSize=200").ShouldBe(HttpStatusCode.OK);
        mine.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).Should().Contain(id);
        var otherList = await other.GetAsync($"/api/v1/activities?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&pageSize=200").ShouldBe(HttpStatusCode.OK);
        otherList.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).Should().NotContain(id);
        await other.GetAsync($"/api/v1/activities/{id}").ShouldBe(HttpStatusCode.NotFound);

        // validation: reminder only on planned activities, range limits
        await staff.PostAsJsonAsync("/api/v1/activities", new { entityType = "LEAD", entityId = leadId, activityType = "CALL", subject = "x", reminderMinutes = 10 })
            .ShouldBe(HttpStatusCode.BadRequest);
        await staff.GetAsync($"/api/v1/activities?from={Uri.EscapeDataString(to)}&to={Uri.EscapeDataString(from)}").ShouldBe(HttpStatusCode.BadRequest);

        // reschedule (row version), stale version → 409, other user → 404
        var rv = created.GetProperty("rowVersion").GetString();
        var moved = await staff.PutAsJsonAsync($"/api/v1/activities/{id}", new
        {
            entityType = "LEAD", entityId = leadId, activityType = "APPOINTMENT", subject = "Tư vấn giải pháp HRM (dời lịch)", activityAt = at.AddHours(3),
            durationMinutes = 90, status = "PLANNED", reminderMinutes = 15, rowVersion = rv
        }).ShouldBe(HttpStatusCode.OK);
        moved.GetProperty("reminderMinutes").GetInt32().Should().Be(15);
        await staff.PutAsJsonAsync($"/api/v1/activities/{id}", new
        {
            entityType = "LEAD", entityId = leadId, activityType = "APPOINTMENT", subject = "stale", activityAt = at, status = "PLANNED", rowVersion = rv
        }).ShouldBe(HttpStatusCode.Conflict);
        await other.PostAsJsonAsync($"/api/v1/activities/{id}/complete", new { rowVersion = moved.GetProperty("rowVersion").GetString() })
            .ShouldBe(HttpStatusCode.NotFound);

        // complete → DONE, parent last-activity moves
        var done = await staff.PostAsJsonAsync($"/api/v1/activities/{id}/complete",
            new { outcome = "Khách hàng đồng ý demo", rowVersion = moved.GetProperty("rowVersion").GetString() }).ShouldBe(HttpStatusCode.OK);
        done.GetProperty("status").GetString().Should().Be("DONE");
        done.GetProperty("outcome").GetString().Should().Be("Khách hàng đồng ý demo");
        await staff.PostAsJsonAsync($"/api/v1/activities/{id}/cancel", new { rowVersion = done.GetProperty("rowVersion").GetString() })
            .ShouldBe((HttpStatusCode)422);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<DateTime?>("SELECT LastActivityAt FROM crm.Leads WHERE Id=@leadId", new { leadId })).Should().NotBeNull();
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='ACTIVITY' AND EntityId=@id AND Action IN ('activity.updated','activity.completed')", new { id }))
                .Should().Be(2);
        }

        // a user without activities.manage cannot use the calendar API
        var (_, support) = await _f.LoginAsAsync("DEVELOPER");
        await support.GetAsync("/api/v1/activities?mine=true").ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Activity_reminder_is_sent_once_and_rearmed_when_rescheduled()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var leadId = await _f.CreateLeadAsync(staffId);
        var at = DateTime.UtcNow.AddHours(5);
        var a = await staff.PostAsJsonAsync("/api/v1/activities", new
        {
            entityType = "LEAD", entityId = leadId, activityType = "MEETING", subject = "Họp khảo sát", activityAt = at, status = "PLANNED", reminderMinutes = 30
        }).ShouldBe(HttpStatusCode.Created);
        var id = a.GetProperty("id").GetInt64();

        (await ScanAsync(at.AddMinutes(-45))).ActivityReminders.Should().Be(0, "the reminder time has not come yet");
        await ScanAsync(at.AddMinutes(-20));
        (await NotificationCountAsync(staffId, "ACTIVITY_REMINDER", "ACTIVITY", id)).Should().Be(1);
        await ScanAsync(at.AddMinutes(-10));
        (await NotificationCountAsync(staffId, "ACTIVITY_REMINDER", "ACTIVITY", id)).Should().Be(1, "each reminder is sent once");

        var moved = await staff.PutAsJsonAsync($"/api/v1/activities/{id}", new
        {
            entityType = "LEAD", entityId = leadId, activityType = "MEETING", subject = "Họp khảo sát", activityAt = at.AddDays(1), status = "PLANNED",
            reminderMinutes = 30, rowVersion = a.GetProperty("rowVersion").GetString()
        }).ShouldBe(HttpStatusCode.OK);
        await ScanAsync(at.AddDays(1).AddMinutes(-5));
        (await NotificationCountAsync(staffId, "ACTIVITY_REMINDER", "ACTIVITY", id)).Should().Be(2, "rescheduling re-arms the reminder");

        // cancelled activities are not reminded
        await staff.PostAsJsonAsync($"/api/v1/activities/{id}/cancel", new { rowVersion = moved.GetProperty("rowVersion").GetString() }).ShouldBe(HttpStatusCode.OK);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE crm.Activities SET ReminderMinutes=60 WHERE Id=@id", new { id });
        await ScanAsync(at.AddDays(1).AddMinutes(-5));
        (await NotificationCountAsync(staffId, "ACTIVITY_REMINDER", "ACTIVITY", id)).Should().Be(2);
    }

    [Fact]
    public async Task Payment_due_reminders_go_to_owner_and_accountants_once_per_window()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var (accountantId, _) = await _f.LoginAsAsync("ACCOUNTANT");
        var customerId = await _kit.InsertCustomerAsync(ownerUserId: staffId);
        var (contractId, _, _, scheduleIds) = await _kit.SignedContractAsync(staff, manager, customerId);
        DateTime due;
        await using (var c = await _f.OpenAsync())
            due = await c.ExecuteScalarAsync<DateTime>("SELECT DueDate FROM sales.PaymentSchedules WHERE Id=@id", new { id = scheduleIds[0] });

        // 08:00 Vietnam time, 3 days before the due date → window 3 (default days 7, 3, 1)
        var threeDaysBefore = VietnamTime.StartOfDayUtc(due.AddDays(-3)).AddHours(8);
        var r = await ScanAsync(threeDaysBefore);
        r.PaymentDueReminders.Should().BeGreaterThanOrEqualTo(1);
        (await NotificationCountAsync(staffId, "PAYMENT_DUE_SOON", "CONTRACT", contractId)).Should().Be(1);
        (await NotificationCountAsync(accountantId, "PAYMENT_DUE_SOON", "CONTRACT", contractId)).Should().Be(1);
        await ScanAsync(threeDaysBefore.AddHours(2));
        (await NotificationCountAsync(staffId, "PAYMENT_DUE_SOON", "CONTRACT", contractId)).Should().Be(1, "same window → no duplicate");
        await ScanAsync(VietnamTime.StartOfDayUtc(due.AddDays(-1)).AddHours(8));
        (await NotificationCountAsync(staffId, "PAYMENT_DUE_SOON", "CONTRACT", contractId)).Should().Be(2, "the 1-day window reminds again");

        // settings: only settings.manage may change them; validation
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await staff.PutAsJsonAsync("/api/v1/settings/reminders", new { paymentDueDays = new[] { 5 } }).ShouldBe(HttpStatusCode.Forbidden);
        await admin.PutAsJsonAsync("/api/v1/settings/reminders", new { paymentDueDays = new[] { 500 } }).ShouldBe(HttpStatusCode.BadRequest);
        var saved = await admin.PutAsJsonAsync("/api/v1/settings/reminders", new { paymentDueDays = new[] { 2, 10, 2 }, notifyAccountants = false, defaultActivityReminderMinutes = 30 })
            .ShouldBe(HttpStatusCode.OK);
        saved.GetProperty("value").GetProperty("paymentDueDays").EnumerateArray().Select(x => x.GetInt32()).Should().Equal(10, 2);
        (await staff.GetAsync("/api/v1/settings/reminders").ShouldBe(HttpStatusCode.OK)).GetProperty("value").GetProperty("defaultActivityReminderMinutes").GetInt32().Should().Be(30);
    }

    [Fact]
    public void Due_window_is_the_smallest_configured_value_not_below_the_remaining_days()
    {
        var days = new[] { 7, 3, 1 };
        WorkspaceReminderScanner.DueWindow(days, 10).Should().BeNull();
        WorkspaceReminderScanner.DueWindow(days, 7).Should().Be(7);
        WorkspaceReminderScanner.DueWindow(days, 5).Should().Be(7);
        WorkspaceReminderScanner.DueWindow(days, 2).Should().Be(3);
        WorkspaceReminderScanner.DueWindow(days, 0).Should().Be(1);
        WorkspaceReminderScanner.DueWindow(days, -1).Should().BeNull();
    }

    [Fact]
    public async Task Tasks_can_be_filtered_by_due_range_for_the_calendar()
    {
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var due = DateTime.UtcNow.AddDays(3);
        var t = await staff.PostAsJsonAsync("/api/v1/tasks", new { title = "Gửi tài liệu demo", dueAt = due, priority = "HIGH" }).ShouldBe(HttpStatusCode.Created);
        var id = t.GetProperty("id").GetInt64();
        string Q(DateTime d) => Uri.EscapeDataString(d.ToString("O"));
        var inRange = await staff.GetAsync($"/api/v1/tasks?assignee=me&dueFrom={Q(due.AddHours(-1))}&dueTo={Q(due.AddHours(1))}").ShouldBe(HttpStatusCode.OK);
        inRange.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).Should().Contain(id);
        var outside = await staff.GetAsync($"/api/v1/tasks?assignee=me&dueFrom={Q(due.AddDays(1))}&dueTo={Q(due.AddDays(2))}").ShouldBe(HttpStatusCode.OK);
        outside.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).Should().NotContain(id);
    }
}
