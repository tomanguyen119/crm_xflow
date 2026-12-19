using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Identity;

/// <summary>A second API instance (its own calendar cache) sees holiday changes made elsewhere on its next check, not after 5 minutes.</summary>
public class HolidayCalendarSyncTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public HolidayCalendarSyncTests(CrmApiFactory f) => _f = f;

    /// <summary>
    /// Regression: the first (synchronous) load used to block on an async call that resumed on the caller's SynchronizationContext.
    /// On a context with one worker (or xUnit's, one per CPU, on a 2-CPU CI runner) that deadlocked forever.
    /// </summary>
    [Fact]
    public void First_use_on_a_single_threaded_context_does_not_deadlock()
    {
        var calendar = new HolidayCalendar(_f.Services.GetRequiredService<IDbConnectionFactory>(), NullLogger<HolidayCalendar>.Instance);
        bool? result = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new SingleThreadContext());
            result = calendar.IsHoliday(new DateOnly(2031, 1, 1));
        }) { IsBackground = true };
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(60)).Should().BeTrue("the first load must not need the blocked caller's context to finish");
        result.Should().NotBeNull();
    }

    /// <summary>Posts are queued for the owning thread only, which never drains them while it is blocked (like a UI thread).</summary>
    private sealed class SingleThreadContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { /* only the owning thread could run it, and it is blocked */ }
        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }

    [Fact]
    public async Task Another_instance_picks_up_created_and_deleted_holidays_on_its_next_check()
    {
        var other = new HolidayCalendar(_f.Services.GetRequiredService<IDbConnectionFactory>(), NullLogger<HolidayCalendar>.Instance);
        var day = new DateOnly(2031, 9, 3);
        other.IsHoliday(day).Should().BeFalse("first use loads the current list");

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var created = await admin.PostAsJsonAsync("/api/v1/settings/holidays", new { date = "2031-09-03", name = "Nghỉ bù Quốc khánh" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        other.IsHoliday(day).Should().BeFalse("the check interval has not passed yet");
        await other.RefreshAsync(CancellationToken.None);
        other.IsHoliday(day).Should().BeTrue("the change log moved on, so the list is reloaded");

        (await admin.DeleteAsync($"/api/v1/settings/holidays/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await other.RefreshAsync(CancellationToken.None);
        other.IsHoliday(day).Should().BeFalse();
    }

    [Fact]
    public async Task Rows_edited_directly_in_the_database_are_picked_up_on_the_next_check()
    {
        var other = new HolidayCalendar(_f.Services.GetRequiredService<IDbConnectionFactory>(), NullLogger<HolidayCalendar>.Instance);
        var day = new DateOnly(2031, 9, 5);
        var moved = new DateOnly(2031, 9, 8);
        other.IsHoliday(day).Should().BeFalse();
        await using var c = await _f.OpenAsync();
        var id = await c.ExecuteScalarAsync<long>("INSERT INTO core.PublicHolidays (HolidayDate, Name) OUTPUT INSERTED.Id VALUES ('2031-09-05', N'Nhập tay')");
        await other.RefreshAsync(CancellationToken.None);
        other.IsHoliday(day).Should().BeTrue();

        await c.ExecuteAsync("UPDATE core.PublicHolidays SET HolidayDate='2031-09-08' WHERE Id=@id", new { id });
        await other.RefreshAsync(CancellationToken.None);
        other.IsHoliday(day).Should().BeFalse();
        other.IsHoliday(moved).Should().BeTrue();

        await c.ExecuteAsync("DELETE FROM core.PublicHolidays WHERE Id=@id", new { id });
        await other.RefreshAsync(CancellationToken.None);
        other.IsHoliday(moved).Should().BeFalse();
    }

    [Fact]
    public async Task Lookups_trigger_the_background_check_once_the_interval_has_passed()
    {
        var other = new HolidayCalendar(_f.Services.GetRequiredService<IDbConnectionFactory>(), NullLogger<HolidayCalendar>.Instance) { CheckIntervalMs = 0 };
        var day = new DateOnly(2031, 9, 4);
        other.IsHoliday(day).Should().BeFalse();
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.PostAsJsonAsync("/api/v1/settings/holidays", new { date = "2031-09-04", name = "Nghỉ thử nghiệm" })).StatusCode.Should().Be(HttpStatusCode.Created);

        var seen = false;
        for (var i = 0; i < 50 && !seen; i++) { seen = other.IsHoliday(day); if (!seen) await Task.Delay(100); }
        seen.Should().BeTrue();
    }

    [Fact]
    public async Task A_new_holiday_inside_open_tasks_notifies_each_active_project_manager_once_and_moves_no_dates()
    {
        var (pmId, _) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        long active, done, completed;
        await using (var c = await _f.OpenAsync())
        {
            var customer = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'Công ty Lịch Dự Án', N'CONG TY LICH DU AN')");
            async Task<long> ProjectAsync(string status) => await c.ExecuteScalarAsync<long>(
                "INSERT INTO prj.Projects (Name, CustomerId, Status, ProjectManagerId) OUTPUT INSERTED.Id VALUES (N'Dự án lịch', @customer, @status, @pmId)",
                new { customer, status, pmId });
            async Task TaskAsync(long projectId, string title, string start, string due, string status = "IN_PROGRESS") => await c.ExecuteAsync(
                "INSERT INTO prj.ProjectTasks (ProjectId, Title, StartDate, DueDate, Status) VALUES (@projectId, @title, @start, @due, @status)",
                new { projectId, title, start, due, status });
            active = await ProjectAsync("CONFIGURATION");
            await TaskAsync(active, "Cấu hình phân hệ lương", "2032-04-26", "2032-05-04");
            await TaskAsync(active, "Đào tạo người dùng", "2032-04-30", "2032-04-30", "TODO");
            await TaskAsync(active, "Khảo sát", "2032-04-01", "2032-04-20");          // ends before the holiday
            done = await ProjectAsync("TESTING");
            await TaskAsync(done, "Kiểm thử", "2032-04-26", "2032-05-04", "DONE");     // done task: no notice
            completed = await ProjectAsync("COMPLETED");
            await TaskAsync(completed, "Nghiệm thu", "2032-04-26", "2032-05-04");     // completed project: no notice
        }

        var res = await admin.PostAsJsonAsync("/api/v1/settings/holidays", new { date = "2032-04-30", name = "Ngày Giải phóng miền Nam" });
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("projectsNotified").GetInt32().Should().Be(1);

        await using var check = await _f.OpenAsync();
        var notes = (await check.QueryAsync<(long EntityId, string Title, string Body, string Link)>(
            "SELECT EntityId, Title, Body, Link FROM core.Notifications WHERE UserId=@pmId AND Type='PROJECT_SCHEDULE_HOLIDAY'", new { pmId })).ToList();
        notes.Should().ContainSingle();
        notes[0].EntityId.Should().Be(active);
        notes[0].Title.Should().Contain("30/04/2032").And.Contain("2 công việc");
        notes[0].Body.Should().Contain("Cấu hình phân hệ lương").And.Contain("Đào tạo người dùng").And.NotContain("Khảo sát");
        notes[0].Link.Should().Be($"/projects/{active}?tab=gantt");
        (await check.ExecuteScalarAsync<DateTime>("SELECT DueDate FROM prj.ProjectTasks WHERE ProjectId=@active AND Title=N'Cấu hình phân hệ lương'", new { active }))
            .Should().Be(new DateTime(2032, 5, 4), "task dates are commitments and are never moved automatically");
    }
}
