using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Reporting;

/// <summary>
/// Analytics reports (marketing, projects, tickets, renewals): figures against data inserted directly, drill-down consistency,
/// data scope, permissions and Excel / PDF export; project cost entries (budget vs actual). Each scenario isolates its data with its own
/// period (marketing) or its own customer (customerId filter).
/// </summary>
public class AnalyticsReportsTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public AnalyticsReportsTests(CrmApiFactory f) => _f = f;

    private static DateTime Today => VietnamTime.Today(DateTime.UtcNow);
    private static string D(DateTime d) => d.ToString("yyyy-MM-dd");

    // ------------------------------------------------------------------ helpers
    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode expected = HttpStatusCode.OK) => await Json(await c.GetAsync(url), expected);

    private static decimal? Kpi(JsonElement book, string key)
    {
        var k = book.GetProperty("kpis").EnumerateArray().Single(x => x.GetProperty("key").GetString() == key).GetProperty("value");
        return k.ValueKind == JsonValueKind.Null ? null : k.GetDecimal();
    }

    private static bool HasKpi(JsonElement book, string key) => book.GetProperty("kpis").EnumerateArray().Any(x => x.GetProperty("key").GetString() == key);

    private static JsonElement Section(JsonElement book, string key) =>
        book.GetProperty("sections").EnumerateArray().Single(x => x.GetProperty("key").GetString() == key);

    private static bool HasSection(JsonElement book, string key) => book.GetProperty("sections").EnumerateArray().Any(x => x.GetProperty("key").GetString() == key);

    /// <summary>Builds the drill URL of a KPI or a cell exactly as the UI does (drill kind + params + the same filters).</summary>
    private static string DrillUrl(string report, JsonElement drill, string filters)
    {
        var q = new List<string> { $"kind={Uri.EscapeDataString(drill.GetProperty("kind").GetString()!)}" };
        foreach (var p in drill.GetProperty("params").EnumerateObject()) q.Add($"{p.Name}={Uri.EscapeDataString(p.Value.GetString()!)}");
        return $"/api/v1/reports/analytics/{report}/drill?{string.Join('&', q)}&{filters}";
    }

    private static JsonElement KpiDrill(JsonElement book, string key) =>
        book.GetProperty("kpis").EnumerateArray().Single(x => x.GetProperty("key").GetString() == key).GetProperty("drill");

    private static int Count(JsonElement table) => table.GetProperty("rows").GetArrayLength();
    private static IEnumerable<string> Links(JsonElement table) => table.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("_link").GetString()!);

    private async Task<long> CustomerAsync(string name, long? ownerUserId = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name), @ownerUserId)",
            new { name, ownerUserId });
    }

    // ------------------------------------------------------------------ marketing
    [Fact]
    public async Task Marketing_report_computes_funnel_cpl_cost_per_won_and_message_rates_with_drill_down_and_exports()
    {
        // isolated period: May 2031
        const string filters = "from=2031-05-01&to=2031-05-31";
        var at = new DateTime(2031, 5, 10, 3, 0, 0, DateTimeKind.Utc);
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var code = $"SUMMER{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        long campaignId, wonLead, sentLog;
        await using (var c = await _f.OpenAsync())
        {
            var template = await c.ExecuteScalarAsync<long>("SELECT TOP 1 Id FROM mkt.MessageTemplates WHERE Channel='EMAIL' ORDER BY Id");
            campaignId = await c.ExecuteScalarAsync<long>(@"INSERT INTO mkt.Campaigns (Code, Name, Channel, TemplateId, Budget, ActualCost, OwnerUserId, Status, StartedAt, CreatedAt)
OUTPUT INSERTED.Id VALUES (@code, N'Hè 2031', 'EMAIL', @template, 10000000, 3000000, @adminId, 'COMPLETED', @at, @at)", new { code, template, adminId, at });
            const string lead = @"INSERT INTO crm.Leads (FullName, OwnerUserId, SourceChannel, Status, UtmCampaign, CreatedAt) OUTPUT INSERTED.Id VALUES (@n, @o, @ch, @st, @utm, @at)";
            wonLead = await c.ExecuteScalarAsync<long>(lead, new { n = "Lead thắng", o = staffId, ch = "WEBSITE", st = "CONVERTED", utm = code, at });
            await c.ExecuteScalarAsync<long>(lead, new { n = "Lead 2", o = adminId, ch = "WEBSITE", st = "NEW", utm = code, at });
            await c.ExecuteScalarAsync<long>(lead, new { n = "Lead 3", o = adminId, ch = "EVENT", st = "CONTACTED", utm = code, at });
            await c.ExecuteScalarAsync<long>(lead, new { n = "Lead trùng", o = adminId, ch = "WEBSITE", st = "DUPLICATE", utm = code, at });   // not counted
            await c.ExecuteScalarAsync<long>(lead, new { n = "Lead tháng trước", o = adminId, ch = "WEBSITE", st = "NEW", utm = (string?)null, at = at.AddMonths(-1) });
            var customer = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'KH marketing', N'KH MARKETING')");
            var opp = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Opportunities (Name, CustomerId, LeadId, Stage, EstimatedValue, Probability, OwnerUserId, CreatedAt, ClosedAt)
OUTPUT INSERTED.Id VALUES (N'CH thắng', @customer, @wonLead, 'WON', 80000000, 100, @staffId, @at, @at)", new { customer, wonLead, staffId, at });
            await c.ExecuteAsync("UPDATE crm.Leads SET ConvertedOpportunityId=@opp WHERE Id=@wonLead", new { opp, wonLead });

            const string log = @"INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, Status, EntityType, EntityId, Cost, CreatedAt)
OUTPUT INSERTED.Id VALUES ('EMAIL', 'MARKETING', @r, @s, 'CAMPAIGN', @campaignId, @cost, @at)";
            sentLog = await c.ExecuteScalarAsync<long>(log, new { r = "a@kh.vn", s = "SENT", campaignId, cost = 500000m, at });
            await c.ExecuteScalarAsync<long>(log, new { r = "b@kh.vn", s = "DELIVERED", campaignId, cost = 500000m, at });
            await c.ExecuteScalarAsync<long>(log, new { r = "c@kh.vn", s = "OPENED", campaignId, cost = 0m, at });
            await c.ExecuteScalarAsync<long>(log, new { r = "d@kh.vn", s = "BOUNCED", campaignId, cost = 0m, at });
            // the SENT message was opened and clicked through campaign tracking
            await c.ExecuteAsync(@"INSERT INTO mkt.CampaignRecipients (CampaignId, Recipient, EntityType, EntityId, Status, DeliveryLogId, SentAt, FirstOpenedAt, OpenCount, FirstClickedAt, ClickCount)
VALUES (@campaignId, 'a@kh.vn', 'LEAD', @wonLead, 'SENT', @sentLog, @at, @at, 1, @at, 1)", new { campaignId, wonLead, sentLog, at });
        }

        var book = await Get(admin, $"/api/v1/reports/analytics/marketing?{filters}");
        Kpi(book, "leads").Should().Be(3);          // duplicate and previous-month leads excluded
        Kpi(book, "converted").Should().Be(1);
        Kpi(book, "won").Should().Be(1);
        Kpi(book, "campaignCost").Should().Be(4_000_000m);             // 3M actual + 1M message cost
        Kpi(book, "costPerLead").Should().Be(Math.Round(4_000_000m / 3, 0));
        Kpi(book, "costPerWon").Should().Be(4_000_000m);
        Kpi(book, "emailOpenRate").Should().Be(50m);                   // OPENED + tracked open of the SENT one / 4 sent
        Kpi(book, "emailClickRate").Should().Be(25m);
        var campaignRow = Section(book, "byCampaign").GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("code").GetString() == code);
        campaignRow.GetProperty("leads").GetInt32().Should().Be(3);
        campaignRow.GetProperty("budgetUsedPercent").GetDecimal().Should().Be(40m);
        campaignRow.GetProperty("_link").GetString().Should().Be($"/marketing/campaigns/{campaignId}");
        var email = Section(book, "messages").GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("channel").GetString() == "EMAIL");
        email.GetProperty("sent").GetInt32().Should().Be(4);
        email.GetProperty("bounced").GetInt32().Should().Be(1);

        // drill-down: the won KPI lists the won lead, the campaign row lists its 3 leads; numbers and lists agree
        var won = await Get(admin, DrillUrl("marketing", KpiDrill(book, "won"), filters));
        Links(won).Should().Equal($"/leads/{wonLead}");
        var campaignLeads = await Get(admin, DrillUrl("marketing", campaignRow.GetProperty("_drill").GetProperty("leads"), filters));
        Count(campaignLeads).Should().Be(3);
        var bounced = await Get(admin, DrillUrl("marketing", email.GetProperty("_drill").GetProperty("bounced"), filters));
        bounced.GetProperty("rows").EnumerateArray().Single().GetProperty("recipient").GetString().Should().Be("d@kh.vn");
        await Get(admin, $"/api/v1/reports/analytics/marketing/drill?kind=leads&stage=lost&{filters}", HttpStatusCode.BadRequest);
        await Get(admin, $"/api/v1/reports/analytics/marketing/drill?kind=unknown&{filters}", HttpStatusCode.NotFound);

        // the marketing dashboard shows the same CPL / open rate
        var dash = await Get(admin, $"/api/v1/dashboard/marketing?{filters}");
        dash.GetProperty("efficiency").GetProperty("costPerLead").GetDecimal().Should().Be(Kpi(book, "costPerLead")!.Value);
        dash.GetProperty("efficiency").GetProperty("emailOpenRate").GetDecimal().Should().Be(50m);

        // OWN scope: only own leads, no message section (logs have no owner), no message drill
        var own = await Get(staff, $"/api/v1/reports/analytics/marketing?{filters}");
        Kpi(own, "leads").Should().Be(1);
        HasSection(own, "messages").Should().BeFalse();
        HasKpi(own, "emailOpenRate").Should().BeFalse();
        await Get(staff, $"/api/v1/reports/analytics/marketing/drill?kind=messages&channel=EMAIL&metric=sent&{filters}", HttpStatusCode.Forbidden);

        // exports
        var xlsx = await admin.GetAsync($"/api/v1/reports/analytics/marketing?{filters}&format=xlsx");
        xlsx.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var wb = new XLWorkbook(await xlsx.Content.ReadAsStreamAsync()))
        {
            wb.Worksheets.Select(w => w.Name).Should().Contain(new[] { "Tong quan", "byCampaign", "messages" });
            wb.Worksheet("Tong quan").Cell(1, 1).GetString().Should().Be("Báo cáo Marketing");
        }
        var pdf = await admin.GetAsync($"/api/v1/reports/analytics/marketing?{filters}&format=pdf");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        (await pdf.Content.ReadAsByteArrayAsync()).Take(4).Should().Equal("%PDF"u8.ToArray());
        var drillPdf = await admin.GetAsync(DrillUrl("marketing", KpiDrill(book, "leads"), filters) + "&format=pdf");
        drillPdf.StatusCode.Should().Be(HttpStatusCode.OK);
        await Get(admin, $"/api/v1/reports/analytics/marketing?{filters}&format=csv", HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Reports_require_the_module_permission_and_are_closed_to_portal_users()
    {
        var (_, support) = await _f.LoginAsAsync("SUPPORT");          // no dashboard.view / contracts.view / projects.costs
        await Get(support, "/api/v1/reports/analytics/marketing", HttpStatusCode.Forbidden);
        await Get(support, "/api/v1/reports/analytics/renewals", HttpStatusCode.Forbidden);
        await Get(support, "/api/v1/reports/analytics/tickets");
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        await Get(sales, "/api/v1/reports/analytics/tickets", HttpStatusCode.Forbidden);
        await Get(sales, "/api/v1/reports/analytics/projects", HttpStatusCode.Forbidden);
        var customer = await CustomerAsync("Công ty Cổng KH");
        var portal = await _f.ClientForAsync(await _f.CreateUserAsync($"p-{Guid.NewGuid():N}@kh.vn", roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER", customerId: customer));
        await Get(portal, "/api/v1/reports/analytics/projects", HttpStatusCode.Forbidden);
        await Get(portal, "/api/v1/reports/analytics/tickets", HttpStatusCode.Forbidden);
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await Get(admin, "/api/v1/reports/analytics/projects?productLine=NOPE", HttpStatusCode.BadRequest);
        await Get(admin, "/api/v1/reports/analytics/projects?from=2026-05-01&to=2026-04-01", HttpStatusCode.BadRequest);
    }

    // ------------------------------------------------------------------ projects + costs
    private async Task<long> ProjectAsync(long customerId, string status, DateTime start, DateTime plannedEnd, DateTime? actualEnd, long? pmId = null, decimal? budget = null,
        bool baseline = false)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.Projects (Name, CustomerId, ProductLine, Status, StartDate, PlannedEndDate, ActualEndDate, ProjectManagerId, Budget, BaselineSetAt)
OUTPUT INSERTED.Id VALUES (N'Dự án ' + @status, @customerId, 'HRONLINE', @status, @start, @plannedEnd, @actualEnd, @pmId, @budget, @baselineAt)",
            new { customerId, status, start, plannedEnd, actualEnd, pmId, budget, baselineAt = baseline ? DateTime.UtcNow : (DateTime?)null });
    }

    private async Task TaskAsync(long projectId, string title, string status, DateTime due, DateTime? baselineDue = null)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync(@"INSERT INTO prj.ProjectTasks (ProjectId, Title, Status, StartDate, DueDate, BaselineStartDate, BaselineDueDate)
VALUES (@projectId, @title, @status, @start, @due, @bstart, @baselineDue)",
            new { projectId, title, status, start = due.AddDays(-5), due, bstart = baselineDue?.AddDays(-5), baselineDue });
    }

    [Fact]
    public async Task Project_report_covers_on_time_rate_baseline_variance_overdue_tasks_acceptance_and_budget_vs_actual()
    {
        var customer = await CustomerAsync($"KH dự án {Guid.NewGuid():N}");
        var filters = $"from={D(Today.AddDays(-90))}&to={D(Today)}&customerId={customer}";
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (consultantId, consultant) = await _f.LoginAsAsync("CONSULTANT");

        // completed on time with a baseline: forecast end (actual) 3 days after the baseline end
        var done = await ProjectAsync(customer, "COMPLETED", Today.AddDays(-60), Today.AddDays(-5), Today.AddDays(-7), baseline: true);
        await TaskAsync(done, "Go-live", "DONE", Today.AddDays(-7), baselineDue: Today.AddDays(-10));
        // late: past its planned end with an overdue task
        var late = await ProjectAsync(customer, "CONFIGURATION", Today.AddDays(-40), Today.AddDays(-1), null);
        await TaskAsync(late, "Cấu hình lương", "TODO", Today.AddDays(-3));
        // managed by the PM, budget 100M
        var mine = await ProjectAsync(customer, "UAT", Today.AddDays(-30), Today.AddDays(30), null, pmId, 100_000_000m);
        await TaskAsync(mine, "UAT", "IN_PROGRESS", Today.AddDays(20));
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync(@"INSERT INTO prj.ProjectApprovals (ProjectId, ApprovalType, Title, Status, RequestedBy, RespondedAt) VALUES
 (@mine, 'UAT', N'UAT vòng 1', 'REJECTED', @pmId, SYSUTCDATETIME()), (@mine, 'UAT', N'UAT vòng 2', 'APPROVED', @pmId, SYSUTCDATETIME()),
 (@mine, 'SURVEY', N'Khảo sát', 'APPROVED', @pmId, SYSUTCDATETIME())", new { mine, pmId });   // survey: not an acceptance milestone

        // ---- cost entries: PM records actual cost, validation, other users refused
        var cost = await Json(await pm.PostAsJsonAsync($"/api/v1/projects/{mine}/costs",
            new { entryDate = D(Today.AddDays(-2)), category = "LABOR", amount = 90_000_000m, description = "Nhân sự triển khai tháng 1" }), HttpStatusCode.Created);
        cost.GetProperty("actualCost").GetDecimal().Should().Be(90_000_000m);
        cost.GetProperty("canManage").GetBoolean().Should().BeTrue();
        await Json(await pm.PostAsJsonAsync($"/api/v1/projects/{mine}/costs",
            new { entryDate = D(Today.AddDays(-1)), category = "TRAVEL", amount = 30_000_000m, description = "Công tác phí" }), HttpStatusCode.Created);
        await Json(await pm.PostAsJsonAsync($"/api/v1/projects/{mine}/costs",
            new { entryDate = D(Today.AddDays(3)), category = "LABOR", amount = 1m, description = "Tương lai" }), HttpStatusCode.BadRequest);
        await Json(await pm.PostAsJsonAsync($"/api/v1/projects/{mine}/costs",
            new { entryDate = D(Today), category = "FOOD", amount = 0m, description = "" }), HttpStatusCode.BadRequest);
        await Json(await pm.PostAsJsonAsync($"/api/v1/projects/{late}/costs",          // not the PM / member of that project
            new { entryDate = D(Today), category = "LABOR", amount = 1m, description = "x" }), HttpStatusCode.Forbidden);
        await Json(await consultant.GetAsync($"/api/v1/projects/{mine}/costs"), HttpStatusCode.Forbidden);   // no projects.costs.view

        var summary = await Get(pm, $"/api/v1/projects/{mine}/costs");
        summary.GetProperty("actualCost").GetDecimal().Should().Be(120_000_000m);
        summary.GetProperty("variance").GetDecimal().Should().Be(20_000_000m);
        summary.GetProperty("usedPercent").GetDecimal().Should().Be(120m);
        var travel = summary.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("category").GetString() == "TRAVEL");
        var travelId = travel.GetProperty("id").GetInt64();
        await Json(await pm.PutAsJsonAsync($"/api/v1/projects/{mine}/costs/{travelId}",
            new { entryDate = D(Today.AddDays(-1)), category = "TRAVEL", amount = 35_000_000m, description = "Công tác phí", rowVersion = travel.GetProperty("rowVersion").GetString() }));
        await Json(await pm.PutAsJsonAsync($"/api/v1/projects/{mine}/costs/{travelId}",
            new { entryDate = D(Today.AddDays(-1)), category = "TRAVEL", amount = 30_000_000m, description = "Công tác phí", rowVersion = travel.GetProperty("rowVersion").GetString() }), HttpStatusCode.Conflict);
        var extra = await Json(await pm.PostAsJsonAsync($"/api/v1/projects/{mine}/costs",
            new { entryDate = D(Today), category = "OTHER", amount = 5_000_000m, description = "Nhập nhầm" }), HttpStatusCode.Created);
        var extraId = extra.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("category").GetString() == "OTHER").GetProperty("id").GetInt64();
        (await pm.DeleteAsync($"/api/v1/projects/{mine}/costs/{extraId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='PROJECT_COST' AND EntityId=@extraId", new { extraId })).Should().Be(2);

        // ---- report (ALL scope)
        var book = await Get(admin, $"/api/v1/reports/analytics/projects?{filters}");
        Kpi(book, "projects").Should().Be(3);
        Kpi(book, "completed").Should().Be(1);
        Kpi(book, "onTimeRate").Should().Be(100m);
        Kpi(book, "late").Should().Be(1);
        Kpi(book, "overdueTasks").Should().Be(1);
        Kpi(book, "avgScheduleVarianceDays").Should().Be(3m);
        Kpi(book, "acceptanceRate").Should().Be(50m);
        Kpi(book, "actualCost").Should().Be(125_000_000m);
        Kpi(book, "overBudget").Should().Be(1);
        Links(await Get(admin, DrillUrl("projects", KpiDrill(book, "late"), filters))).Should().Equal($"/projects/{late}");
        Links(await Get(admin, DrillUrl("projects", KpiDrill(book, "overBudget"), filters))).Should().Equal($"/projects/{mine}");
        var overdue = await Get(admin, DrillUrl("projects", KpiDrill(book, "overdueTasks"), filters));
        overdue.GetProperty("rows").EnumerateArray().Single().GetProperty("title").GetString().Should().Be("Cấu hình lương");
        Count(await Get(admin, DrillUrl("projects", KpiDrill(book, "acceptanceRate"), filters))).Should().Be(2);
        var statusRow = Section(book, "byStatus").GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("status").GetString() == "UAT");
        Links(await Get(admin, DrillUrl("projects", statusRow.GetProperty("_drill").GetProperty("projects"), filters))).Should().Equal($"/projects/{mine}");

        // ---- PM sees only the project they manage, with costs; a consultant member sees no cost figures
        var pmBook = await Get(pm, $"/api/v1/reports/analytics/projects?{filters}");
        Kpi(pmBook, "projects").Should().Be(1);
        HasKpi(pmBook, "budget").Should().BeTrue();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("INSERT INTO prj.ProjectMembers (ProjectId, UserId, ProjectRole) VALUES (@mine, @consultantId, 'CONSULTANT')", new { mine, consultantId });
        var cBook = await Get(consultant, $"/api/v1/reports/analytics/projects?{filters}");
        Kpi(cBook, "projects").Should().Be(1);
        HasKpi(cBook, "budget").Should().BeFalse();
        Section(cBook, "projects").GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()).Should().NotContain("actualCost");
        HasSection(cBook, "costByCategory").Should().BeFalse();
    }

    // ------------------------------------------------------------------ tickets
    [Fact]
    public async Task Ticket_report_computes_sla_compliance_response_times_csat_and_backlog_aging()
    {
        var customer = await CustomerAsync($"KH ticket {Guid.NewGuid():N}");
        var filters = $"from={D(Today.AddDays(-30))}&to={D(Today)}&customerId={customer}";
        var (supportId, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var now = DateTime.UtcNow;
        long breachedId, oldId;
        await using (var c = await _f.OpenAsync())
        {
            const string t = @"INSERT INTO sup.Tickets (CustomerId, ProductLine, TicketType, Title, Description, Priority, Status, AssigneeUserId, CreatedAt, FirstRespondedAt, ResolvedAt, ClosedAt,
  ResponseBreached, ResolutionBreached, SatisfactionScore)
OUTPUT INSERTED.Id VALUES (@customer, 'HRONLINE', @type, @title, N'Mô tả', @priority, @status, @assignee, @created, @responded, @resolved, @closed, @rb, @sb, @csat)";
            await c.ExecuteScalarAsync<long>(t, new { customer, type = "BUG", title = "Lỗi tính lương", priority = "HIGH", status = "CLOSED", assignee = (long?)supportId,
                created = now.AddDays(-5), responded = (DateTime?)now.AddDays(-5).AddHours(2), resolved = (DateTime?)now.AddDays(-4), closed = (DateTime?)now.AddDays(-3), rb = false, sb = false, csat = (int?)4 });
            breachedId = await c.ExecuteScalarAsync<long>(t, new { customer, type = "BUG", title = "Lỗi chấm công", priority = "CRITICAL", status = "RESOLVED", assignee = (long?)null,
                created = now.AddDays(-6), responded = (DateTime?)now.AddDays(-6).AddHours(4), resolved = (DateTime?)now.AddDays(-2), closed = (DateTime?)null, rb = false, sb = true, csat = (int?)null });
            oldId = await c.ExecuteScalarAsync<long>(t, new { customer, type = "HOWTO", title = "Hướng dẫn", priority = "LOW", status = "IN_PROGRESS", assignee = (long?)null,
                created = now.AddDays(-10), responded = (DateTime?)null, resolved = (DateTime?)null, closed = (DateTime?)null, rb = false, sb = false, csat = (int?)null });
        }

        var book = await Get(admin, $"/api/v1/reports/analytics/tickets?{filters}");
        Kpi(book, "created").Should().Be(3);
        Kpi(book, "resolved").Should().Be(2);
        Kpi(book, "slaCompliance").Should().Be(50m);
        Kpi(book, "slaBreached").Should().Be(1);
        Kpi(book, "avgFirstResponseHours").Should().Be(3m);
        Kpi(book, "csat").Should().Be(4m);
        Kpi(book, "backlog").Should().Be(1);
        Links(await Get(admin, DrillUrl("tickets", KpiDrill(book, "slaBreached"), filters))).Should().Equal($"/tickets/{breachedId}");
        var bug = Section(book, "byType").GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("ticketType").GetString() == "BUG");
        bug.GetProperty("created").GetInt32().Should().Be(2);
        Count(await Get(admin, DrillUrl("tickets", bug.GetProperty("_drill").GetProperty("created"), filters))).Should().Be(2);
        var aging = Section(book, "backlogAging").GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("aging").GetString() == "8-14");
        aging.GetProperty("open").GetInt32().Should().Be(1);
        Links(await Get(admin, DrillUrl("tickets", aging.GetProperty("_drill").GetProperty("open"), filters))).Should().Equal($"/tickets/{oldId}");
        Section(book, "byCustomer").GetProperty("rows").EnumerateArray().Single().GetProperty("_link").GetString().Should().Be($"/customers/{customer}");

        // support staff only see their own assignments
        var mine = await Get(support, $"/api/v1/reports/analytics/tickets?{filters}");
        Kpi(mine, "created").Should().Be(1);
        Kpi(mine, "backlog").Should().Be(0);
        await Get(admin, $"/api/v1/reports/analytics/tickets/drill?kind=tickets&aging=99&{filters}", HttpStatusCode.BadRequest);
    }

    // ------------------------------------------------------------------ renewals
    [Fact]
    public async Task Renewal_report_classifies_expiring_warranty_and_maintenance_as_renewed_lost_or_pending()
    {
        var (ownerId, owner) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await CustomerAsync($"KH gia hạn {Guid.NewGuid():N}", ownerId);
        var filters = $"from={D(Today.AddDays(-30))}&to={D(Today.AddDays(60))}&customerId={customer}";
        long renewedId, lostId, pendingId;
        await using (var c = await _f.OpenAsync())
        {
            const string k = @"INSERT INTO sales.Contracts (CustomerId, Title, Status, ContractType, ParentContractId, TotalAmount, SignedAt, OwnerUserId, WarrantyEndDate, MaintenanceEndDate)
OUTPUT INSERTED.Id VALUES (@customer, @title, @status, @type, @parent, @total, SYSUTCDATETIME(), @ownerId, @warranty, @maintenance)";
            renewedId = await c.ExecuteScalarAsync<long>(k, new { customer, title = "HĐ đã gia hạn", status = "COMPLETED", type = "NEW", parent = (long?)null, total = 200_000_000m, ownerId,
                warranty = (DateTime?)null, maintenance = (DateTime?)Today.AddDays(-10) });
            await c.ExecuteScalarAsync<long>(k, new { customer, title = "HĐ gia hạn bảo trì", status = "SIGNED", type = "RENEWAL", parent = (long?)renewedId, total = 30_000_000m, ownerId,
                warranty = (DateTime?)null, maintenance = (DateTime?)Today.AddDays(355) });
            lostId = await c.ExecuteScalarAsync<long>(k, new { customer, title = "HĐ không gia hạn", status = "COMPLETED", type = "NEW", parent = (long?)null, total = 50_000_000m, ownerId,
                warranty = (DateTime?)null, maintenance = (DateTime?)Today.AddDays(-5) });
            pendingId = await c.ExecuteScalarAsync<long>(k, new { customer, title = "HĐ sắp hết bảo hành", status = "IN_PROGRESS", type = "NEW", parent = (long?)null, total = 80_000_000m, ownerId,
                warranty = (DateTime?)Today.AddDays(20), maintenance = (DateTime?)null });
            await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal)
VALUES (@lostId, 1, 'MAINTENANCE', N'Bảo trì năm 1', 1, N'gói', 12000000, 0, 0, 12000000, 0, 0, 12000000)", new { lostId });
        }

        var book = await Get(admin, $"/api/v1/reports/analytics/renewals?{filters}");
        Kpi(book, "expiring").Should().Be(3);
        Kpi(book, "renewed").Should().Be(1);
        Kpi(book, "lost").Should().Be(1);
        Kpi(book, "pending").Should().Be(1);
        Kpi(book, "renewalRate").Should().Be(50m);
        Kpi(book, "renewedAmount").Should().Be(30_000_000m);
        Kpi(book, "expiringIn90Days").Should().Be(1);
        Links(await Get(admin, DrillUrl("renewals", KpiDrill(book, "lost"), filters))).Should().Equal($"/contracts/{lostId}");
        Links(await Get(admin, DrillUrl("renewals", KpiDrill(book, "pending"), filters))).Should().Equal($"/contracts/{pendingId}");
        var maint = Section(book, "byMonth").GetProperty("rows").EnumerateArray().Where(r => r.GetProperty("kind").GetString() == "MAINTENANCE").ToList();
        maint.Sum(r => r.GetProperty("expiring").GetInt32()).Should().Be(2);
        Section(book, "contracts").GetProperty("rows").EnumerateArray()
            .Single(r => r.GetProperty("_link").GetString() == $"/contracts/{lostId}").GetProperty("maintenanceAmount").GetDecimal().Should().Be(12_000_000m);

        // owner scope: the contract owner sees them, another sales staff sees none
        Kpi(await Get(owner, $"/api/v1/reports/analytics/renewals?{filters}"), "expiring").Should().Be(3);
        Kpi(await Get(other, $"/api/v1/reports/analytics/renewals?{filters}"), "expiring").Should().Be(0);
        var xlsx = await admin.GetAsync($"/api/v1/reports/analytics/renewals?{filters}&format=xlsx");
        xlsx.StatusCode.Should().Be(HttpStatusCode.OK);
        xlsx.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }
}
