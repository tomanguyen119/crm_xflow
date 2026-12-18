using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>Customer portal project overview, project / support dashboards (with list drill-down consistency) and the executive delivery tiles.</summary>
public class DeliveryDashboardsTests : IClassFixture<CrmApiFactory>
{
    private const string Today = "CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE)";
    private readonly CrmApiFactory _f;
    public DeliveryDashboardsTests(CrmApiFactory f) => _f = f;

    // ------------------------------------------------------------------ helpers
    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    /// <summary>Deployment project generated from a signed HrOnline contract (see DeliveryTests), status and dates set for the scenario.</summary>
    private async Task<long> ProjectAsync(long customerId, string status, int plannedEndInDays, int taskDueInDays = 30)
    {
        long contractId;
        await using (var c = await _f.OpenAsync())
        {
            contractId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, TotalAmount, StartDate, DeploymentReadyAt)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', 'SIGNED', SYSUTCDATETIME(), 100000000, CAST(SYSUTCDATETIME() AS DATE), SYSUTCDATETIME())", new { customerId });
            await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @contractId, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { contractId });
        }
        await using (var scope = ActorScope.Create(_f.Services, ActorScope.Automation))
        {
            var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().OfType<DeploymentReadyHandler>().Single();
            await handler.HandleAsync(new DomainEventEnvelope(1, "contract.deployment_ready", "CONTRACT", contractId, null, null, null, $"test:{contractId}", 0, DateTime.UtcNow), default);
        }
        await using var db = await _f.OpenAsync();
        var id = await db.ExecuteScalarAsync<long>("SELECT Id FROM prj.Projects WHERE ContractId=@contractId AND IsDeleted=0", new { contractId });
        await db.ExecuteAsync($@"
UPDATE prj.Projects SET Status=@status, ProjectManagerId=NULL, PlannedEndDate=DATEADD(DAY,@plannedEndInDays,{Today}),
  ActualEndDate=CASE WHEN @status='COMPLETED' THEN {Today} ELSE NULL END WHERE Id=@id;
DELETE FROM prj.ProjectMembers WHERE ProjectId=@id;
UPDATE prj.ProjectTasks SET AssigneeUserId=NULL, Status='TODO', DueDate=DATEADD(DAY,@taskDueInDays,{Today}), StartDate={Today} WHERE ProjectId=@id;",
            new { id, status, plannedEndInDays, taskDueInDays });
        return id;
    }

    private async Task AddPmAsync(long projectId, long pmId)
    {
        var (_, head) = await _f.LoginAsAsync("ADMIN");
        (await head.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = pmId, projectRole = "PM" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task<long[]> LeafTasksAsync(long projectId, int n)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<long>(@"SELECT TOP (@n) t.Id FROM prj.ProjectTasks t WHERE t.ProjectId=@projectId AND t.IsDeleted=0
  AND NOT EXISTS (SELECT 1 FROM prj.ProjectTasks ch WHERE ch.ParentTaskId=t.Id) ORDER BY t.Id", new { projectId, n })).ToArray();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => c.GetAsync(url).ContinueWith(t => Json(t.Result, e)).Unwrap();
    private static async Task<int> Total(HttpClient c, string url) => (await Get(c, url)).GetProperty("total").GetInt32();
    private static IEnumerable<long> Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64());
    private static int CountOf(JsonElement list, string key) =>
        list.EnumerateArray().Where(x => x.GetProperty("key").GetString() == key).Select(x => x.GetProperty("count").GetInt32()).SingleOrDefault();

    // ------------------------------------------------------------------ portal
    [Fact]
    public async Task Portal_overview_counts_customer_visible_tasks_and_lists_acceptance_milestones_of_own_company_only()
    {
        var customerA = await CustomerAsync("Công ty CP Thép Việt Nhật");
        var customerB = await CustomerAsync("Công ty TNHH Gỗ An Cường");
        var projectId = await ProjectAsync(customerA, "CONFIGURATION", 60);
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        await AddPmAsync(projectId, pmId);
        var t = await LeafTasksAsync(projectId, 6);
        long firstPhase, lastPhase;
        await using (var c = await _f.OpenAsync())
        {
            (firstPhase, lastPhase) = await c.QuerySingleAsync<(long, long)>(@"SELECT (SELECT TOP 1 Id FROM prj.ProjectPhases WHERE ProjectId=@projectId ORDER BY SortOrder),
  (SELECT TOP 1 Id FROM prj.ProjectPhases WHERE ProjectId=@projectId ORDER BY SortOrder DESC)", new { projectId });
            await c.ExecuteAsync($@"
UPDATE prj.ProjectTasks SET IsCustomerVisible=0, IsMilestone=0 WHERE ProjectId=@projectId;
UPDATE prj.ProjectTasks SET IsCustomerVisible=1, PhaseId=@lastPhase WHERE Id IN @visible;
UPDATE prj.ProjectTasks SET Status='IN_PROGRESS', AssigneeUserId=@pmId WHERE Id=@t0;
UPDATE prj.ProjectTasks SET Status='DONE', PhaseId=@firstPhase WHERE Id=@t1;
UPDATE prj.ProjectTasks SET Status='WAITING_CUSTOMER' WHERE Id=@t2;
UPDATE prj.ProjectTasks SET StartDate=DATEADD(DAY,-4,{Today}), DueDate=DATEADD(DAY,-2,{Today}) WHERE Id=@t3;
UPDATE prj.ProjectTasks SET IsMilestone=1, Title=N'Mốc nghiệm thu giai đoạn 1' WHERE Id=@t4;
UPDATE prj.ProjectTasks SET Status='IN_PROGRESS', StartDate=DATEADD(DAY,-7,{Today}), DueDate=DATEADD(DAY,-5,{Today}), IsMilestone=1, Title=N'Mốc nội bộ' WHERE Id=@t5;   -- hidden: never counted nor listed
INSERT INTO prj.ProjectApprovals (ProjectId, ApprovalType, Title, Status, RequestedBy) VALUES
 (@projectId, 'ACCEPTANCE', N'Biên bản nghiệm thu phân hệ lương', 'PENDING', @pmId),
 (@projectId, 'SURVEY', N'Biên bản khảo sát', 'PENDING', @pmId);",
                new { projectId, firstPhase, lastPhase, visible = t[..5], pmId, t0 = t[0], t1 = t[1], t2 = t[2], t3 = t[3], t4 = t[4], t5 = t[5] });
        }
        var portalA = await _f.ClientForAsync(await _f.CreateUserAsync($"ca-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { "CUSTOMER_USER" }, userType: "CUSTOMER", customerId: customerA));
        var portalB = await _f.ClientForAsync(await _f.CreateUserAsync($"cb-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER", customerId: customerB));

        var o = await Get(portalA, "/api/v1/portal/dashboard/projects");
        var p = o.GetProperty("projects").EnumerateArray().Single(x => x.GetProperty("projectId").GetInt64() == projectId);
        p.GetProperty("tasksTotal").GetInt32().Should().Be(5);
        p.GetProperty("tasksInProgress").GetInt32().Should().Be(1);
        p.GetProperty("tasksDone").GetInt32().Should().Be(1);
        p.GetProperty("tasksWaitingCustomer").GetInt32().Should().Be(1);
        p.GetProperty("tasksOverdue").GetInt32().Should().Be(1);
        await using (var c = await _f.OpenAsync())
        {
            // the first phase only holds a finished task, so the current phase is the one with open work
            var lastName = await c.ExecuteScalarAsync<string>("SELECT Name FROM prj.ProjectPhases WHERE Id=@lastPhase", new { lastPhase });
            p.GetProperty("currentPhaseName").GetString().Should().Be(lastName);
        }
        var milestones = o.GetProperty("upcomingMilestones").EnumerateArray().ToList();
        milestones.Select(m => m.GetProperty("title").GetString()).Should().BeEquivalentTo("Biên bản nghiệm thu phân hệ lương", "Mốc nghiệm thu giai đoạn 1");
        milestones.Single(m => m.GetProperty("kind").GetString() == "MILESTONE").GetProperty("id").GetInt64().Should().Be(t[4]);
        milestones.Single(m => m.GetProperty("kind").GetString() == "APPROVAL").GetProperty("approvalType").GetString().Should().Be("ACCEPTANCE");

        // assignee shown to the customer by display name only
        var detail = await Get(portalA, $"/api/v1/portal/projects/{projectId}");
        var task = detail.GetProperty("tasks").EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == t[0]);
        task.GetProperty("assigneeName").GetString().Should().NotBeNullOrEmpty();
        task.TryGetProperty("assigneeEmail", out _).Should().BeFalse();

        // isolation: another company sees nothing of it, staff accounts are refused
        var other = await Get(portalB, "/api/v1/portal/dashboard/projects");
        other.GetProperty("projects").GetArrayLength().Should().Be(0);
        other.GetProperty("upcomingMilestones").GetArrayLength().Should().Be(0);
        await Get(pm, "/api/v1/portal/dashboard/projects", HttpStatusCode.Forbidden);
        await Get(_f.CreateClient(), "/api/v1/portal/dashboard/projects", HttpStatusCode.Unauthorized);
    }

    // ------------------------------------------------------------------ project dashboard
    [Fact]
    public async Task Project_dashboard_kpis_follow_scope_and_match_the_drill_down_lists()
    {
        var customer = await CustomerAsync("Công ty CP Nhựa Bình Minh Xanh");
        var late = await ProjectAsync(customer, "CONFIGURATION", -1);          // past its planned end
        var done = await ProjectAsync(customer, "COMPLETED", 5);               // completed before the planned end
        var onTrack = await ProjectAsync(customer, "TESTING", 40);             // in progress, nothing overdue
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");            // DEPARTMENT scope: sees its own projects only
        await AddPmAsync(late, pmId);
        await AddPmAsync(done, pmId);
        var (consultantId, _) = await _f.LoginAsAsync("CONSULTANT");
        var lt = await LeafTasksAsync(late, 2);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync($@"
UPDATE prj.ProjectTasks SET AssigneeUserId=@consultantId WHERE Id IN @lt;
UPDATE prj.ProjectTasks SET StartDate=DATEADD(DAY,-3,{Today}), DueDate=DATEADD(DAY,-1,{Today}) WHERE Id=@first;
UPDATE prj.Projects SET ProgressPercent=40 WHERE Id=@late;
INSERT INTO prj.ProjectApprovals (ProjectId, ApprovalType, Title, Status, RequestedBy, RespondedAt) VALUES
 (@late, 'ACCEPTANCE', N'Nghiệm thu đợt 1', 'APPROVED', @pmId, SYSUTCDATETIME()),
 (@late, 'UAT', N'UAT phân hệ chấm công', 'REJECTED', @pmId, SYSUTCDATETIME()),
 (@late, 'HANDOVER', N'Bàn giao', 'PENDING', @pmId, NULL),
 (@late, 'SURVEY', N'Khảo sát', 'APPROVED', @pmId, SYSUTCDATETIME());",
                new { consultantId, lt, first = lt[0], late, pmId });

        var d = (await Get(pm, "/api/v1/dashboard/delivery?section=projects")).GetProperty("projects");
        d.GetProperty("inProgress").GetInt32().Should().Be(1);
        d.GetProperty("late").GetInt32().Should().Be(1);
        d.GetProperty("averageProgress").GetDecimal().Should().Be(40m);
        d.GetProperty("completed").GetInt32().Should().Be(1);
        d.GetProperty("completedOnTime").GetInt32().Should().Be(1);
        d.GetProperty("onTimeRate").GetDecimal().Should().Be(100m);
        d.GetProperty("acceptanceApproved").GetInt32().Should().Be(1);
        d.GetProperty("acceptanceDecided").GetInt32().Should().Be(2);
        d.GetProperty("acceptanceRate").GetDecimal().Should().Be(50m);
        d.GetProperty("pendingAcceptance").GetInt32().Should().Be(1);
        CountOf(d.GetProperty("byProductLine"), "HRONLINE").Should().Be(2);
        CountOf(d.GetProperty("byStatus"), "COMPLETED").Should().Be(1);
        var w = d.GetProperty("workload").EnumerateArray().Single(x => x.ValueKind == JsonValueKind.Object && x.GetProperty("userId").ValueKind == JsonValueKind.Number && x.GetProperty("userId").GetInt64() == consultantId);
        w.GetProperty("openTasks").GetInt32().Should().Be(2);
        w.GetProperty("overdueTasks").GetInt32().Should().Be(1);
        w.GetProperty("projects").GetInt32().Should().Be(1);

        // drill-down lists count the same projects
        Ids(await Get(pm, "/api/v1/projects?bucket=LATE&pageSize=100")).Should().Equal(late);
        Ids(await Get(pm, "/api/v1/projects?bucket=ACTIVE&pageSize=100")).Should().Equal(late);
        Ids(await Get(pm, "/api/v1/projects?bucket=COMPLETED_ON_TIME&pageSize=100")).Should().Equal(done);
        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");
        var all = (await Get(exec, "/api/v1/dashboard/delivery?section=projects")).GetProperty("projects");
        all.GetProperty("late").GetInt32().Should().Be(await Total(exec, "/api/v1/projects?bucket=LATE"));
        all.GetProperty("inProgress").GetInt32().Should().Be(await Total(exec, "/api/v1/projects?bucket=ACTIVE"));
        Ids(await Get(exec, "/api/v1/projects?bucket=ACTIVE&pageSize=100")).Should().Contain(new[] { late, onTrack }).And.NotContain(done);

        // a project manager of other projects sees none of these
        var (_, otherPm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var none = (await Get(otherPm, "/api/v1/dashboard/delivery?section=projects")).GetProperty("projects");
        none.GetProperty("inProgress").GetInt32().Should().Be(0);
        none.GetProperty("late").GetInt32().Should().Be(0);
        none.GetProperty("workload").GetArrayLength().Should().Be(0);

        // section only computes what was asked; permissions and inputs are checked
        (await Get(pm, "/api/v1/dashboard/delivery?section=projects")).GetProperty("support").ValueKind.Should().Be(JsonValueKind.Null);
        var (_, presales) = await _f.LoginAsAsync("PRESALES");               // projects.view without tickets.view
        await Get(presales, "/api/v1/dashboard/delivery?section=support", HttpStatusCode.Forbidden);
        (await Get(presales, "/api/v1/dashboard/delivery")).GetProperty("support").ValueKind.Should().Be(JsonValueKind.Null);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        await Get(sales, "/api/v1/dashboard/delivery?section=projects", HttpStatusCode.Forbidden);
        await Get(pm, "/api/v1/dashboard/delivery?section=finance", HttpStatusCode.BadRequest);
        await Get(pm, "/api/v1/projects?bucket=SOMEDAY", HttpStatusCode.BadRequest);
    }

    // ------------------------------------------------------------------ support dashboard
    [Fact]
    public async Task Support_dashboard_kpis_match_ticket_list_filters_and_follow_assignment_scope()
    {
        var customer = await CustomerAsync("Công ty CP Dược phẩm Hậu Giang Mới");
        var (supportId, support) = await _f.LoginAsAsync("SUPPORT");          // DEPARTMENT scope: own assignments
        async Task<long> Ticket(string type, string title)
        {
            var r = await Json(await support.PostAsJsonAsync("/api/v1/tickets", new { customerId = customer, ticketType = type, title, description = title + " – chi tiết.", impact = "LOW" }), HttpStatusCode.Created);
            return r.GetProperty("ticket").GetProperty("id").GetInt64();
        }
        var fresh = await Ticket("BUG", "Lỗi tính lương tháng 12");
        var working = await Ticket("SUPPORT", "Hướng dẫn chốt công");
        var overdue = await Ticket("SUPPORT", "Không xuất được báo cáo BHXH");
        var rated1 = await Ticket("HOWTO", "Cách khai báo ca");
        var rated2 = await Ticket("HOWTO", "Cách cấu hình phép năm");
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync(@"
UPDATE sup.Tickets SET AssigneeUserId=NULL, ProductLine=NULL, FirstRespondedAt=NULL, ResponseBreached=0, ResolutionBreached=0,
  FirstResponseDueAt=DATEADD(HOUR,8,SYSUTCDATETIME()), ResolutionDueAt=DATEADD(DAY,3,SYSUTCDATETIME()) WHERE CustomerId=@customer;
UPDATE sup.Tickets SET Status='NEW', ProductLine='HRONLINE', AssigneeUserId=@supportId WHERE Id=@fresh;
UPDATE sup.Tickets SET Status='IN_PROGRESS', ProductLine='HRONLINE', FirstRespondedAt=DATEADD(MINUTE,90,CreatedAt) WHERE Id=@working;
UPDATE sup.Tickets SET Status='ACKNOWLEDGED', FirstRespondedAt=DATEADD(MINUTE,30,CreatedAt), ResolutionDueAt=DATEADD(HOUR,-1,SYSUTCDATETIME()) WHERE Id=@overdue;
UPDATE sup.Tickets SET Status='CLOSED', ClosedAt=SYSUTCDATETIME(), SatisfactionScore=4 WHERE Id=@rated1;
UPDATE sup.Tickets SET Status='CLOSED', ClosedAt=SYSUTCDATETIME(), SatisfactionScore=5 WHERE Id=@rated2;",
                new { customer, supportId, fresh, working, overdue, rated1, rated2 });

        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");                   // ALL scope
        var s = (await Get(exec, "/api/v1/dashboard/delivery?section=support")).GetProperty("support");
        s.GetProperty("scopeAssigneeUserId").ValueKind.Should().Be(JsonValueKind.Null);
        s.GetProperty("new").GetInt32().Should().Be(await Total(exec, "/api/v1/tickets?status=NEW")).And.BeGreaterThan(0);
        s.GetProperty("processing").GetInt32().Should().Be(await Total(exec, "/api/v1/tickets?statusGroup=PROCESSING"));
        s.GetProperty("slaOverdue").GetInt32().Should().Be(await Total(exec, "/api/v1/tickets?statusGroup=SLA_OVERDUE"));
        Ids(await Get(exec, "/api/v1/tickets?statusGroup=SLA_OVERDUE&pageSize=100")).Should().Contain(overdue).And.NotContain(working);
        Ids(await Get(exec, "/api/v1/tickets?statusGroup=PROCESSING&pageSize=100")).Should().Contain(new[] { working, overdue }).And.NotContain(fresh);
        CountOf(s.GetProperty("openByProductLine"), "HRONLINE").Should().Be(await Total(exec, "/api/v1/tickets?productLine=HRONLINE&openOnly=true")).And.Be(2);
        CountOf(s.GetProperty("openByType"), "SUPPORT").Should().Be(await Total(exec, "/api/v1/tickets?ticketType=SUPPORT&openOnly=true"));
        s.GetProperty("averageFirstResponseHoursLast30Days").GetDecimal().Should().Be(1.0m);
        s.GetProperty("averageCsatLast90Days").GetDecimal().Should().Be(4.5m);
        s.GetProperty("csatResponsesLast90Days").GetInt32().Should().Be(2);

        // SUPPORT (DEPARTMENT scope) sees its own assignments; the scope is returned for drill-down links
        var mine = (await Get(support, "/api/v1/dashboard/delivery?section=support")).GetProperty("support");
        mine.GetProperty("scopeAssigneeUserId").GetInt64().Should().Be(supportId);
        mine.GetProperty("new").GetInt32().Should().Be(1);
        mine.GetProperty("processing").GetInt32().Should().Be(0);
        mine.GetProperty("new").GetInt32().Should().Be(await Total(support, $"/api/v1/tickets?status=NEW&assigneeUserId={supportId}"));

        await Get(exec, "/api/v1/tickets?statusGroup=WHATEVER", HttpStatusCode.BadRequest);
    }

    // ------------------------------------------------------------------ executive dashboard
    [Fact]
    public async Task Executive_dashboard_shows_projects_in_progress_late_projects_and_open_tickets()
    {
        var customer = await CustomerAsync("Công ty CP Vận tải Biển Đông Á");
        await ProjectAsync(customer, "TRAINING", -3);
        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");
        var d = (await Get(exec, "/api/v1/dashboard/executive")).GetProperty("delivery");
        d.GetProperty("projectsInProgress").GetInt32().Should().Be(await Total(exec, "/api/v1/projects?bucket=ACTIVE")).And.BeGreaterThan(0);
        d.GetProperty("lateProjects").GetInt32().Should().Be(await Total(exec, "/api/v1/projects?bucket=LATE")).And.BeGreaterThan(0);
        d.GetProperty("openTickets").GetInt32().Should().Be(await Total(exec, "/api/v1/tickets?openOnly=true"));

        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");      // dashboard.view without projects/tickets
        (await Get(marketing, "/api/v1/dashboard/executive")).GetProperty("delivery").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
