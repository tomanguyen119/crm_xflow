using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>
/// Project tasks: approver / collaborators / checklist, field-level change history, checklist-template administration,
/// staff suggestions for a task (product-line boost, workload) and the project.task_overdue reminder.
/// </summary>
public class ProjectTasksTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ProjectTasksTests(CrmApiFactory f) => _f = f;

    // ------------------------------------------------------------------ helpers
    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }
    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.GetAsync(url), e);
    private static async Task<JsonElement> Post(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PostAsJsonAsync(url, body), e);
    private static async Task<JsonElement> Put(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PutAsJsonAsync(url, body), e);

    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    private sealed record Team(long ProjectId, long PmId, HttpClient Pm, long ConsultantId, HttpClient Consultant, long DevId, HttpClient Dev, long OutsiderId, HttpClient Outsider);

    /// <summary>A CUSTOM project (no template) managed by a PROJECT_MANAGER with a consultant and a developer as members.</summary>
    private async Task<Team> TeamAsync(string productLine = "CUSTOM")
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (consultantId, consultant) = await _f.LoginAsAsync("CONSULTANT");
        var (devId, dev) = await _f.LoginAsAsync("DEVELOPER");
        var (outsiderId, outsider) = await _f.LoginAsAsync("CONSULTANT");
        var customer = await CustomerAsync($"Công ty {Guid.NewGuid():N}");
        var created = await Json(await pm.PostAsJsonAsync("/api/v1/projects", new { name = "Triển khai thử", customerId = customer, productLine, projectManagerId = pmId }), HttpStatusCode.Created);
        var projectId = created.GetProperty("project").GetProperty("id").GetInt64();
        (await pm.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = consultantId, projectRole = "CONSULTANT", allocationPercent = 50 })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await pm.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = devId, projectRole = "DEVELOPER" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return new Team(projectId, pmId, pm, consultantId, consultant, devId, dev, outsiderId, outsider);
    }

    private static object TaskBody(string title, long? assignee = null, long? approver = null, string? collaborators = null, string? checklist = null,
        DateTime? start = null, DateTime? due = null, string priority = "MEDIUM", string? rowVersion = null) => new
    {
        title, description = (string?)null, phaseId = (long?)null, parentTaskId = (long?)null, skillCode = "HRM", assigneeUserId = assignee, reviewerUserId = (long?)null,
        approverUserId = approver, collaboratorIdsCsv = collaborators, startDate = start?.ToString("yyyy-MM-dd"), dueDate = due?.ToString("yyyy-MM-dd"), priority,
        isMilestone = false, isCustomerVisible = true, requiresCustomerApproval = false, approvalType = (string?)null, checklistJson = checklist,
        internalNote = (string?)null, sortOrder = (int?)null, rowVersion
    };

    private static async Task<JsonElement> TaskAsync(HttpClient c, long projectId, long taskId) =>
        (await Get(c, $"/api/v1/projects/{projectId}/tasks")).EnumerateArray().Single(t => t.GetProperty("id").GetInt64() == taskId);

    private async Task<int> NotificationsAsync(long userId, string type, long entityId)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND Type=@type AND EntityId=@entityId", new { userId, type, entityId });
    }

    private static string Errors(JsonElement problem) => problem.TryGetProperty("errors", out var e) ? e.ToString() : problem.ToString();

    // ------------------------------------------------------------------ people, checklist, history
    [Fact]
    public async Task Approver_collaborators_and_checklist_are_validated_notified_and_recorded_in_history()
    {
        var t = await TeamAsync();
        var url = $"/api/v1/projects/{t.ProjectId}/tasks";
        var today = VietnamTime.Today(DateTime.UtcNow);

        // approver / collaborators must be active staff of this project
        Errors(await Post(t.Pm, url, TaskBody("A", approver: t.OutsiderId), HttpStatusCode.BadRequest)).Should().Contain("approverUserId");
        Errors(await Post(t.Pm, url, TaskBody("A", collaborators: $"{t.DevId},{t.OutsiderId}"), HttpStatusCode.BadRequest)).Should().Contain("collaboratorIdsCsv");
        Errors(await Post(t.Pm, url, TaskBody("A", collaborators: "1,abc"), HttpStatusCode.BadRequest)).Should().Contain("collaboratorIdsCsv");
        // checklist shape
        foreach (var bad in new[] { "{}", "not json", "[{\"text\":\"\"}]", "[{\"text\":\"a\",\"done\":\"yes\"}]", "[{\"text\":\"a\",\"owner\":1}]", "[1]" })
            Errors(await Post(t.Pm, url, TaskBody("A", checklist: bad), HttpStatusCode.BadRequest)).Should().Contain("checklistJson", bad);

        var checklist = "[{\"text\":\" Chuẩn bị tài liệu \",\"done\":false},{\"Text\":\"Gửi khách\"}]";
        var created = await Json(await t.Pm.PostAsJsonAsync(url, TaskBody("Khảo sát quy trình", assignee: t.ConsultantId, approver: t.DevId,
            collaborators: $"{t.DevId}, {t.DevId}", checklist: checklist, start: today, due: today.AddDays(5))), HttpStatusCode.Created);
        var taskId = created.GetProperty("id").GetInt64();

        var task = await TaskAsync(t.Pm, t.ProjectId, taskId);
        task.GetProperty("approverUserId").GetInt64().Should().Be(t.DevId);
        task.GetProperty("collaboratorIdsCsv").GetString().Should().Be(t.DevId.ToString(), "duplicates are removed");
        task.GetProperty("checklistJson").GetString().Should().Be("[{\"text\":\"Chuẩn bị tài liệu\",\"done\":false},{\"text\":\"Gửi khách\",\"done\":false}]");
        (await NotificationsAsync(t.ConsultantId, "PROJECT_TASK_ASSIGNED", taskId)).Should().Be(1);
        (await NotificationsAsync(t.DevId, "PROJECT_TASK_ASSIGNED", taskId)).Should().Be(1, "collaborators are told about the task too");

        // edit: new title / due date / priority, consultant becomes a collaborator as well
        await Json(await t.Pm.PutAsJsonAsync($"{url}/{taskId}", TaskBody("Khảo sát quy trình nhân sự", assignee: t.ConsultantId, approver: t.DevId,
            collaborators: $"{t.DevId},{t.ConsultantId}", checklist: task.GetProperty("checklistJson").GetString(), start: today, due: today.AddDays(7), priority: "HIGH",
            rowVersion: task.GetProperty("rowVersion").GetString())), HttpStatusCode.NoContent);
        (await NotificationsAsync(t.ConsultantId, "PROJECT_TASK_ASSIGNED", taskId)).Should().Be(2, "the assignee was added as a collaborator");
        (await NotificationsAsync(t.DevId, "PROJECT_TASK_ASSIGNED", taskId)).Should().Be(1, "existing collaborators are not notified again");

        // the assignee ticks items off but cannot rewrite the checklist
        var progressUrl = $"{url}/{taskId}/progress";
        await Json(await t.Consultant.PostAsJsonAsync(progressUrl, new { status = "IN_PROGRESS", progressPercent = 50,
            checklistJson = "[{\"text\":\"Chuẩn bị tài liệu\",\"done\":true},{\"text\":\"Gửi khách\",\"done\":false}]" }), HttpStatusCode.NoContent);
        Errors(await Post(t.Consultant, progressUrl, new { checklistJson = "[{\"text\":\"Việc khác\",\"done\":true}]" }, HttpStatusCode.BadRequest)).Should().Contain("checklistJson");
        Errors(await Post(t.Consultant, progressUrl, new { checklistJson = "[oops" }, HttpStatusCode.BadRequest)).Should().Contain("checklistJson");

        var history = (await Get(t.Pm, $"{url}/{taskId}/history")).EnumerateArray().ToList();
        string? Row(string action, string field, string part) => history.Where(h => h.GetProperty("action").GetString() == action && h.GetProperty("field").GetString() == field)
            .Select(h => h.GetProperty(part).GetString()).FirstOrDefault();
        history.Last().GetProperty("action").GetString().Should().Be("CREATE");
        history.Last().GetProperty("newValue").GetString().Should().Be("Khảo sát quy trình");
        Row("UPDATE", "title", "oldValue").Should().Be("Khảo sát quy trình");
        Row("UPDATE", "title", "newValue").Should().Be("Khảo sát quy trình nhân sự");
        Row("UPDATE", "dueDate", "oldValue").Should().Be(today.AddDays(5).ToString("yyyy-MM-dd"));
        Row("UPDATE", "dueDate", "newValue").Should().Be(today.AddDays(7).ToString("yyyy-MM-dd"));
        Row("UPDATE", "priority", "newValue").Should().Be("HIGH");
        Row("UPDATE", "collaborators", "newValue").Should().Contain("consultant");
        Row("PROGRESS", "status", "oldValue").Should().Be("TODO");
        Row("PROGRESS", "status", "newValue").Should().Be("IN_PROGRESS");
        Row("PROGRESS", "checklist", "newValue").Should().StartWith("1/2: [x] Chuẩn bị tài liệu");
        history.Where(h => h.GetProperty("action").GetString() == "UPDATE").Should().NotContain(h => h.GetProperty("field").GetString() == "assignee", "unchanged fields are not listed");
        history.Should().OnlyContain(h => h.GetProperty("changedByName").GetString() != null);
        history.First(h => h.GetProperty("action").GetString() == "PROGRESS").GetProperty("changedBy").GetInt64().Should().Be(t.ConsultantId);

        // the audit entry of an update now carries old and new values
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<string>("SELECT TOP 1 OldValues FROM core.AuditLogs WHERE EntityType='PROJECT_TASK' AND EntityId=@taskId AND Action='UPDATE'", new { taskId }))
                .Should().Contain("Khảo sát quy trình");

        // members read the history; a staff member outside the project, a customer and another project's path cannot
        (await Get(t.Dev, $"{url}/{taskId}/history")).GetArrayLength().Should().Be(history.Count);
        await Get(t.Outsider, $"{url}/{taskId}/history", HttpStatusCode.Forbidden);
        var portal = await _f.ClientForAsync(await _f.CreateUserAsync($"cu-{Guid.NewGuid():N}@kh.vn", roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER",
            customerId: await CustomerAsync("Khách khác")));
        await Get(portal, $"{url}/{taskId}/history", HttpStatusCode.Forbidden);
        var other = await TeamAsync();
        await Get(other.Pm, $"/api/v1/projects/{other.ProjectId}/tasks/{taskId}/history", HttpStatusCode.NotFound);

        // deleting is recorded too
        (await t.Pm.DeleteAsync($"{url}/{taskId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Get(t.Pm, $"{url}/{taskId}/history"))[0].GetProperty("action").GetString().Should().Be("DELETE");
    }

    [Fact]
    public async Task A_member_who_left_does_not_block_unrelated_edits_but_cannot_be_added_again()
    {
        var t = await TeamAsync();
        var url = $"/api/v1/projects/{t.ProjectId}/tasks";
        var taskId = (await Post(t.Pm, url, TaskBody("Cấu hình", approver: t.DevId, collaborators: t.DevId.ToString()), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        (await t.Pm.DeleteAsync($"/api/v1/projects/{t.ProjectId}/members/{t.DevId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var task = await TaskAsync(t.Pm, t.ProjectId, taskId);
        await Json(await t.Pm.PutAsJsonAsync($"{url}/{taskId}", TaskBody("Cấu hình hệ thống", approver: t.DevId, collaborators: t.DevId.ToString(),
            rowVersion: task.GetProperty("rowVersion").GetString())), HttpStatusCode.NoContent);
        Errors(await Post(t.Pm, url, TaskBody("Khác", approver: t.DevId), HttpStatusCode.BadRequest)).Should().Contain("approverUserId");
        // non-managers cannot edit the task definition at all
        (await t.Consultant.PutAsJsonAsync($"{url}/{taskId}", TaskBody("X"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ------------------------------------------------------------------ checklist templates
    [Fact]
    public async Task Checklist_templates_are_created_edited_and_deactivated_with_permission_and_validation()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, consultant) = await _f.LoginAsAsync("CONSULTANT");
        var code = $"T_{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        object Item(string phase, string title, int days = 2, bool approval = false, string? type = null) => new
        {
            phaseCode = phase, title, skillCode = "hrm", durationDays = days, isMilestone = false, requiresCustomerApproval = approval, approvalType = type, isCustomerVisible = true
        };
        var body = new { code, name = "Triển khai rút gọn", productLine = "CUSTOM", isActive = true, items = new[] { Item("SURVEY", "Khảo sát"), Item("GO_LIVE", "Go-live", 1, true, "ACCEPTANCE") } };

        await Post(consultant, "/api/v1/projects/checklist-templates", body, HttpStatusCode.Forbidden);
        await Post(pm, "/api/v1/projects/checklist-templates", body);
        var id = (await Get(pm, "/api/v1/projects/checklist-templates")).EnumerateArray().Single(x => x.GetProperty("code").GetString() == code).GetProperty("id").GetInt64();
        (await Post(pm, "/api/v1/projects/checklist-templates", body, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("checklist_template_code_exists");
        Errors(await Post(pm, "/api/v1/projects/checklist-templates", new { code = code + "X", name = "x", productLine = "NOPE", isActive = true, items = new[] { Item("SURVEY", "a") } },
            HttpStatusCode.BadRequest)).Should().Contain("productLine");
        Errors(await Post(pm, "/api/v1/projects/checklist-templates", new { code = code + "Y", name = "x", productLine = "CUSTOM", isActive = true, items = new[] { Item("MOON", "a") } },
            HttpStatusCode.BadRequest)).Should().Contain("phaseCode");
        Errors(await Post(pm, "/api/v1/projects/checklist-templates", new { code = code + "Z", name = "x", productLine = "CUSTOM", isActive = true, items = new[] { Item("UAT", "a", 1, true, null) } },
            HttpStatusCode.BadRequest)).Should().Contain("approvalType");

        var detail = await Get(pm, $"/api/v1/projects/checklist-templates/{id}");
        detail.GetProperty("items").GetArrayLength().Should().Be(2);
        detail.GetProperty("items")[0].GetProperty("skillCode").GetString().Should().Be("HRM");

        var updated = await Put(pm, $"/api/v1/projects/checklist-templates/{id}", new
        {
            name = "Triển khai rút gọn v2", productLine = "CUSTOM", isActive = true, rowVersion = detail.GetProperty("rowVersion").GetString(),
            items = new[] { Item("SURVEY", "Khảo sát"), Item("CONFIGURATION", "Cấu hình", 3), Item("GO_LIVE", "Go-live", 1, true, "ACCEPTANCE") }
        });
        updated.GetProperty("name").GetString().Should().Be("Triển khai rút gọn v2");
        updated.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).Should().Equal("Khảo sát", "Cấu hình", "Go-live");
        await Put(consultant, $"/api/v1/projects/checklist-templates/{id}", new { name = "x", productLine = "CUSTOM", isActive = true, items = new[] { Item("SURVEY", "a") } }, HttpStatusCode.Forbidden);
        await Put(pm, "/api/v1/projects/checklist-templates/999999999", new { name = "x", productLine = "CUSTOM", isActive = true, items = new[] { Item("SURVEY", "a") } }, HttpStatusCode.NotFound);

        // a project generated from it gets the kickoff + 3 tasks
        var customer = await CustomerAsync("Khách mẫu checklist");
        var project = await Json(await pm.PostAsJsonAsync("/api/v1/projects", new { name = "DA mẫu", customerId = customer, productLine = "CUSTOM", templateCode = code, projectManagerId = pmId }), HttpStatusCode.Created);
        project.GetProperty("tasks").GetArrayLength().Should().Be(4);

        (await consultant.DeleteAsync($"/api/v1/projects/checklist-templates/{id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await pm.DeleteAsync($"/api/v1/projects/checklist-templates/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Get(pm, $"/api/v1/projects/checklist-templates/{id}")).GetProperty("isActive").GetBoolean().Should().BeFalse();
        (await Get(pm, "/api/v1/projects/checklist-templates?activeOnly=true")).EnumerateArray().Should().NotContain(x => x.GetProperty("id").GetInt64() == id);
        (await Get(pm, "/api/v1/projects/checklist-templates")).EnumerateArray().Should().Contain(x => x.GetProperty("id").GetInt64() == id);
        (await pm.PostAsJsonAsync("/api/v1/projects", new { name = "DA mẫu 2", customerId = customer, productLine = "CUSTOM", templateCode = code, projectManagerId = pmId })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await using var c = await _f.OpenAsync();
        (await c.QueryAsync<string>("SELECT Action FROM core.AuditLogs WHERE EntityType='CHECKLIST_TEMPLATE' AND EntityId=@id", new { id }))
            .Should().BeEquivalentTo(new[] { "CREATE", "UPDATE", "DEACTIVATE" });
    }

    // ------------------------------------------------------------------ staff suggestions
    [Fact]
    public async Task Staff_suggestions_for_a_task_boost_the_product_line_and_show_workload()
    {
        var t = await TeamAsync("LANDCORE");
        var skill = $"SK{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var lineExpert = await _f.CreateUserAsync($"line-{Guid.NewGuid():N}@t.local", roles: new[] { "CONSULTANT" }, fullName: "Chuyên gia LandCore");
        var generalist = await _f.CreateUserAsync($"gen-{Guid.NewGuid():N}@t.local", roles: new[] { "CONSULTANT" }, fullName: "Tư vấn chung");
        await using (var c = await _f.OpenAsync())
        {
            await c.ExecuteAsync("INSERT INTO sec.SkillCatalog (Code, Name, SkillGroup) VALUES (@skill, @skill, 'OTHER')", new { skill });
            await c.ExecuteAsync("INSERT INTO sec.EmployeeSkills (UserId, SkillCode, Level, YearsOfExperience) VALUES (@lineExpert, @skill, 3, 2), (@generalist, @skill, 3, 2), (@lineExpert, 'LANDCORE', 4, 3)",
                new { lineExpert, generalist, skill });
        }
        // the generalist already has an overdue task in this project
        var today = VietnamTime.Today(DateTime.UtcNow);
        (await t.Pm.PostAsJsonAsync($"/api/v1/projects/{t.ProjectId}/members", new { userId = generalist, projectRole = "CONSULTANT", allocationPercent = 80 })).EnsureSuccessStatusCode();
        await Post(t.Pm, $"/api/v1/projects/{t.ProjectId}/tasks", TaskBody("Việc cũ", assignee: generalist, start: today.AddDays(-5), due: today.AddDays(-2)), HttpStatusCode.Created);

        var list = (await Get(t.Pm, $"/api/v1/projects/staff-suggestions?skillCode={skill}&projectId={t.ProjectId}")).EnumerateArray().ToList();
        list.Select(s => s.GetProperty("userId").GetInt64()).Should().Equal(lineExpert, generalist);
        list[0].GetProperty("productLineLevel").GetInt32().Should().Be(4);
        list[0].GetProperty("productLine").GetString().Should().Be("LANDCORE");
        list[0].GetProperty("isProjectMember").GetBoolean().Should().BeFalse();
        list[1].GetProperty("productLineLevel").GetInt32().Should().Be(0);
        list[1].GetProperty("isProjectMember").GetBoolean().Should().BeTrue();
        list[1].GetProperty("openTasks").GetInt32().Should().Be(1);
        list[1].GetProperty("overdueTasks").GetInt32().Should().Be(1);
        list[1].GetProperty("allocationPercent").GetInt32().Should().Be(80);
        list[1].GetProperty("reason").GetString().Should().Contain("1 trễ hạn");

        (await Get(t.Pm, $"/api/v1/projects/staff-suggestions?skillCode={skill}&projectId={t.ProjectId}&productLineOnly=true")).EnumerateArray()
            .Select(s => s.GetProperty("userId").GetInt64()).Should().Equal(lineExpert);
        // without a project: no product-line data
        (await Get(t.Pm, $"/api/v1/projects/staff-suggestions?skillCode={skill}"))[0].GetProperty("productLineLevel").ValueKind.Should().Be(JsonValueKind.Null);
        // a manager of another project cannot probe this one; non-managers have no access to suggestions
        var (_, otherPm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        await Get(otherPm, $"/api/v1/projects/staff-suggestions?skillCode={skill}&projectId={t.ProjectId}", HttpStatusCode.Forbidden);
        await Get(t.Consultant, $"/api/v1/projects/staff-suggestions?skillCode={skill}&projectId={t.ProjectId}", HttpStatusCode.Forbidden);
    }

    // ------------------------------------------------------------------ overdue reminder
    [Fact]
    public async Task Overdue_project_tasks_emit_project_task_overdue_once_per_bucket_and_notify_assignee_and_pm()
    {
        var t = await TeamAsync();
        var now = DateTime.UtcNow;
        var today = VietnamTime.Today(now);
        var url = $"/api/v1/projects/{t.ProjectId}/tasks";
        var late = (await Post(t.Pm, url, TaskBody("Import dữ liệu", assignee: t.ConsultantId, start: today.AddDays(-6), due: today.AddDays(-3)), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var dueToday = (await Post(t.Pm, url, TaskBody("Đúng hạn hôm nay", assignee: t.ConsultantId, start: today, due: today), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var done = (await Post(t.Pm, url, TaskBody("Đã xong", assignee: t.ConsultantId, start: today.AddDays(-6), due: today.AddDays(-3)), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        (await t.Pm.PostAsJsonAsync($"{url}/{done}/progress", new { status = "DONE" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        // a project on hold is not chased
        var paused = await TeamAsync();
        var pausedTask = (await Post(paused.Pm, $"/api/v1/projects/{paused.ProjectId}/tasks", TaskBody("Tạm dừng", assignee: paused.ConsultantId,
            start: today.AddDays(-6), due: today.AddDays(-3)), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE prj.Projects SET Status='ON_HOLD' WHERE Id=@id", new { id = paused.ProjectId });

        async Task<ScanResult> Scan(DateTime at)
        {
            await using var scope = ActorScope.Create(_f.Services, ActorScope.Scheduler);
            return await scope.ServiceProvider.GetRequiredService<IScheduledScanner>().RunAsync(at);
        }
        async Task<List<(string EntityType, long EntityId, string Payload)>> Events(long taskId)
        {
            await using var c = await _f.OpenAsync();
            return (await c.QueryAsync<(string, long, string)>(
                "SELECT EntityType, EntityId, PayloadJson FROM wf.DomainEvents WHERE EventType='project.task_overdue'"))
                .Where(e => System.Text.Json.JsonDocument.Parse(e.Item3).RootElement.TryGetProperty("taskId", out var id)
                    && (id.ValueKind == System.Text.Json.JsonValueKind.Number ? id.GetInt64() : long.Parse(id.GetString()!)) == taskId)
                .ToList();
        }

        (await Scan(now)).ProjectTaskOverdue.Should().BeGreaterThan(0);
        var ev = (await Events(late)).Should().ContainSingle().Subject;
        ev.EntityType.Should().Be("PROJECT");
        ev.EntityId.Should().Be(t.ProjectId);
        using (var doc = JsonDocument.Parse(ev.Payload))
        {
            doc.RootElement.GetProperty("daysOverdue").GetInt32().Should().Be(3);
            doc.RootElement.GetProperty("bucket").GetInt32().Should().Be(1);
            doc.RootElement.GetProperty("assigneeUserId").GetInt64().Should().Be(t.ConsultantId);
            doc.RootElement.GetProperty("projectManagerId").GetInt64().Should().Be(t.PmId);
        }
        (await Events(dueToday)).Should().BeEmpty("a task due today is not overdue yet (Vietnam calendar day)");
        (await Events(done)).Should().BeEmpty();
        (await Events(pausedTask)).Should().BeEmpty();
        (await NotificationsAsync(t.ConsultantId, "PROJECT_TASK_OVERDUE", late)).Should().Be(1);
        (await NotificationsAsync(t.PmId, "PROJECT_TASK_OVERDUE", late)).Should().Be(1);

        await Scan(now);
        (await Events(late)).Should().HaveCount(1, "the same bucket is never emitted twice");
        (await NotificationsAsync(t.PmId, "PROJECT_TASK_OVERDUE", late)).Should().Be(1);

        await Scan(now.AddDays(5)); // 8 days overdue → bucket 7
        (await Events(late)).Should().HaveCount(2);
        (await NotificationsAsync(t.ConsultantId, "PROJECT_TASK_OVERDUE", late)).Should().Be(2);

        AutomationCatalog.TriggerEvents.Should().Contain(e => e.Code == "project.task_overdue" && e.EntityType == EntityTypes.Project && e.Label == "Công việc dự án quá hạn");
    }
}
