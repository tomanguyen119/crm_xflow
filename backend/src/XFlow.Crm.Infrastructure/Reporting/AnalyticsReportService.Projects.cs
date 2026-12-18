using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>
/// Project report. Projects in the report: visible to the caller (ALL scope, PM or member), matching owner (= project manager),
/// product line and customer, and running during the period (started before its end, not finished before its start; cancelled ones
/// only when cancelled during the period). Late / active / on-time definitions are those of the project dashboard (<see cref="DeliveryFilters"/>).
/// Schedule variance = forecast end (actual end, else the latest task due date, else the planned end) − baseline end (latest baseline due
/// date of the tasks), in days, for projects with a baseline. Acceptance pass rate = approved / decided UAT, acceptance and hand-over
/// approvals answered during the period. Budget / actual cost (projects.costs.view only) are project totals.
/// </summary>
public sealed partial class AnalyticsReportService
{
    private sealed class ProjectRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public long CustomerId { get; set; }
        public string CustomerName { get; set; } = "";
        public string? PmName { get; set; }
        public string Status { get; set; } = "";
        public string? ProductLine { get; set; }
        public decimal ProgressPercent { get; set; }
        public DateTime? PlannedEndDate { get; set; }
        public DateTime? ActualEndDate { get; set; }
        public DateTime? BaselineSetAt { get; set; }
        public decimal? Budget { get; set; }
        public bool IsLate { get; set; }
        public bool IsActive { get; set; }
        public DateTime? BaselineEnd { get; set; }
        public DateTime? CurrentEnd { get; set; }
        public int OverdueTasks { get; set; }
        public int AccApproved { get; set; }
        public int AccRejected { get; set; }
        public decimal ActualCost { get; set; }

        public bool CompletedIn(Ctx x) => Status == "COMPLETED" && ActualEndDate >= x.From.Date && ActualEndDate < x.To;
        public bool OnTimeIn(Ctx x) => CompletedIn(x) && PlannedEndDate is not null && ActualEndDate <= PlannedEndDate;
        public DateTime? ForecastEnd => ActualEndDate ?? CurrentEnd ?? PlannedEndDate;
        public int? VarianceDays => BaselineSetAt is null || BaselineEnd is null || ForecastEnd is null ? null : (int)(ForecastEnd.Value - BaselineEnd.Value).TotalDays;
        public decimal? CostVariance => Budget is null ? null : ActualCost - Budget.Value;
        public bool OverBudget => Budget is not null && ActualCost > Budget.Value;
    }

    private static readonly string[] ProjectBuckets = { "active", "late", "completed", "ontime", "baseline", "slipped", "overbudget" };

    /// <summary>Projects of the report (alias p). Visibility = <see cref="ProjectService.StaffAccessFilter"/>, whose parameter is added in <see cref="Prepare"/>.</summary>
    private string ProjectWhereSql() =>
        $"p.IsDeleted = 0 AND {ProjectService.StaffAccessFilter(_user, "p").Sql} AND (@owner IS NULL OR p.ProjectManagerId = @owner) AND (@pl IS NULL OR p.ProductLine = @pl) " +
        "AND (@cust IS NULL OR p.CustomerId = @cust) AND COALESCE(p.StartDate, CAST(p.CreatedAt AS DATE)) < @to " +
        "AND (p.ActualEndDate IS NULL OR p.ActualEndDate >= CAST(@from AS DATE)) AND (p.Status <> 'CANCELLED' OR COALESCE(p.UpdatedAt, p.CreatedAt) >= @from)";

    private async Task<List<ProjectRow>> LoadProjectsAsync(SqlConnection c, Ctx x, CancellationToken ct)
    {
        var sql = $@"
SELECT p.Id, p.Code, p.Name, p.CustomerId, cu.Name AS CustomerName, u.FullName AS PmName, p.Status, p.ProductLine, p.ProgressPercent,
       CAST(p.PlannedEndDate AS DATETIME2) AS PlannedEndDate, CAST(p.ActualEndDate AS DATETIME2) AS ActualEndDate, p.BaselineSetAt, p.Budget,
       CAST(CASE WHEN {DeliveryFilters.ProjectLate} THEN 1 ELSE 0 END AS BIT) AS IsLate,
       CAST(CASE WHEN {DeliveryFilters.ProjectActive} THEN 1 ELSE 0 END AS BIT) AS IsActive,
       CAST(tk.BaselineEnd AS DATETIME2) AS BaselineEnd, CAST(tk.CurrentEnd AS DATETIME2) AS CurrentEnd, ISNULL(tk.OverdueTasks, 0) AS OverdueTasks,
       ISNULL(ap.Approved, 0) AS AccApproved, ISNULL(ap.Rejected, 0) AS AccRejected, ISNULL(cs.ActualCost, 0) AS ActualCost
FROM prj.Projects p
JOIN crm.Customers cu ON cu.Id = p.CustomerId
LEFT JOIN sec.Users u ON u.Id = p.ProjectManagerId
OUTER APPLY (SELECT MAX(t.BaselineDueDate) AS BaselineEnd, MAX(t.DueDate) AS CurrentEnd,
                    SUM(CASE WHEN {DeliveryFilters.TaskOverdue} THEN 1 ELSE 0 END) AS OverdueTasks
             FROM prj.ProjectTasks t WHERE t.ProjectId = p.Id AND t.IsDeleted = 0) tk
OUTER APPLY (SELECT SUM(CASE WHEN a.Status = 'APPROVED' THEN 1 ELSE 0 END) AS Approved, SUM(CASE WHEN a.Status = 'REJECTED' THEN 1 ELSE 0 END) AS Rejected
             FROM prj.ProjectApprovals a WHERE a.ProjectId = p.Id AND a.ApprovalType IN {DeliveryFilters.AcceptanceApprovalTypes}
               AND a.RespondedAt >= @from AND a.RespondedAt < @to) ap
OUTER APPLY (SELECT SUM(e.Amount) AS ActualCost FROM prj.ProjectCostEntries e WHERE e.ProjectId = p.Id AND e.IsDeleted = 0) cs
WHERE {ProjectWhereSql()}
ORDER BY p.Code;";
        return (await c.QueryAsync<ProjectRow>(new CommandDefinition(sql, x.P, cancellationToken: ct))).AsList();
    }

    private static IEnumerable<ProjectRow> InBucket(IEnumerable<ProjectRow> rows, string? bucket, Ctx x) => bucket switch
    {
        null => rows,
        "active" => rows.Where(p => p.IsActive),
        "late" => rows.Where(p => p.IsLate),
        "completed" => rows.Where(p => p.CompletedIn(x)),
        "ontime" => rows.Where(p => p.OnTimeIn(x)),
        "baseline" => rows.Where(p => p.VarianceDays is not null),
        "slipped" => rows.Where(p => p.VarianceDays > 0),
        "overbudget" => rows.Where(p => p.OverBudget),
        _ => throw ValidationException.For("bucket", "Unknown bucket.")
    };

    private async Task<ReportBook> ProjectsAsync(Ctx x, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var rows = await LoadProjectsAsync(c, x, ct);
        var costs = _user.Has(ProjectCostPermissions.View);
        const string K = "projects";
        var completed = rows.Count(p => p.CompletedIn(x));
        var onTime = rows.Count(p => p.OnTimeIn(x));
        var withBaseline = rows.Where(p => p.VarianceDays is not null).ToList();
        int approved = rows.Sum(p => p.AccApproved), decided = approved + rows.Sum(p => p.AccRejected);

        var kpis = new List<ReportKpi>
        {
            new("projects", "Dự án trong kỳ", rows.Count, "number", Drill(K)),
            new("active", "Đang triển khai", rows.Count(p => p.IsActive), "number", Drill(K, ("bucket", "active"))),
            new("late", "Trễ hạn", rows.Count(p => p.IsLate), "number", Drill(K, ("bucket", "late"))),
            new("completed", "Hoàn thành trong kỳ", completed, "number", Drill(K, ("bucket", "completed"))),
            new("onTimeRate", "Tỷ lệ hoàn thành đúng hạn (%)", Rate(onTime, completed), "percent", Drill(K, ("bucket", "ontime"))),
            new("avgScheduleVarianceDays", "Chênh lệch tiến độ TB so với baseline (ngày)", Avg(withBaseline.Select(p => (decimal)p.VarianceDays!.Value)), "days", Drill(K, ("bucket", "baseline"))),
            new("behindBaseline", "Dự án chậm so với baseline", withBaseline.Count(p => p.VarianceDays > 0), "number", Drill(K, ("bucket", "slipped"))),
            new("overdueTasks", "Công việc quá hạn", rows.Sum(p => p.OverdueTasks), "number", Drill("overdue-tasks")),
            new("acceptanceRate", "Tỷ lệ nghiệm thu đạt (%)", Rate(approved, decided), "percent", Drill("acceptance")),
        };
        if (costs)
        {
            var budgeted = rows.Where(p => p.Budget is not null).ToList();
            kpis.Add(new("budget", "Ngân sách kế hoạch", budgeted.Sum(p => p.Budget!.Value), "money"));
            kpis.Add(new("actualCost", "Chi phí thực tế", rows.Sum(p => p.ActualCost), "money"));
            kpis.Add(new("costVariance", "Chênh lệch chi phí (thực tế − ngân sách)", budgeted.Sum(p => p.ActualCost - p.Budget!.Value), "money"));
            kpis.Add(new("overBudget", "Dự án vượt ngân sách", rows.Count(p => p.OverBudget), "number", Drill(K, ("bucket", "overbudget"))));
        }

        var sections = new List<ReportSection>
        {
            new("byStatus", "Dự án theo trạng thái", new[] { Col("status", "Trạng thái"), Col("projects", "Số dự án", "number"), Col("late", "Trễ hạn", "number") },
                rows.GroupBy(p => p.Status).OrderBy(g => Array.IndexOf(ProjectStatuses.All, g.Key))
                    .Select(g => WithDrills(Row(("status", g.Key), ("projects", g.Count()), ("late", g.Count(p => p.IsLate))),
                        ("projects", Drill(K, ("status", g.Key))), ("late", Drill(K, ("status", g.Key), ("bucket", "late"))))).ToList(),
                new Dictionary<string, object?> { ["projects"] = rows.Count, ["late"] = rows.Count(p => p.IsLate) }),
            new("byProductLine", "Dự án theo dòng sản phẩm", new[]
                {
                    Col("productLine", "Dòng sản phẩm"), Col("projects", "Số dự án", "number"), Col("active", "Đang triển khai", "number"), Col("late", "Trễ hạn", "number"),
                    Col("completed", "Hoàn thành", "number"), Col("onTimeRate", "Đúng hạn (%)", "percent"), Col("overdueTasks", "CV quá hạn", "number"),
                },
                rows.GroupBy(p => p.ProductLine).OrderByDescending(g => g.Count()).Select(g =>
                {
                    var key = KeyOf(g.Key);
                    var list = g.ToList();
                    int done = list.Count(p => p.CompletedIn(x));
                    return WithDrills(Row(("productLine", g.Key), ("projects", list.Count), ("active", list.Count(p => p.IsActive)), ("late", list.Count(p => p.IsLate)),
                            ("completed", done), ("onTimeRate", Rate(list.Count(p => p.OnTimeIn(x)), done)), ("overdueTasks", list.Sum(p => p.OverdueTasks))),
                        ("projects", Drill(K, ("productLine", key))), ("active", Drill(K, ("productLine", key), ("bucket", "active"))),
                        ("late", Drill(K, ("productLine", key), ("bucket", "late"))), ("completed", Drill(K, ("productLine", key), ("bucket", "completed"))));
                }).ToList(),
                new Dictionary<string, object?>
                {
                    ["projects"] = rows.Count, ["active"] = rows.Count(p => p.IsActive), ["late"] = rows.Count(p => p.IsLate), ["completed"] = completed,
                    ["onTimeRate"] = Rate(onTime, completed), ["overdueTasks"] = rows.Sum(p => p.OverdueTasks),
                }),
        };

        var listCols = new List<ReportColumn>
        {
            Col("code", "Mã"), Col("name", "Dự án"), Col("customerName", "Khách hàng"), Col("pmName", "Quản lý dự án"), Col("status", "Trạng thái"),
            Col("progressPercent", "Tiến độ (%)", "percent"), Col("plannedEndDate", "Kết thúc kế hoạch", "date"), Col("baselineEnd", "Kết thúc baseline", "date"),
            Col("forecastEnd", "Kết thúc dự báo", "date"), Col("varianceDays", "Chênh lệch (ngày)", "number"), Col("overdueTasks", "CV quá hạn", "number"),
            Col("acceptance", "Nghiệm thu đạt/đã duyệt"),
        };
        if (costs)
            listCols.AddRange(new[] { Col("budget", "Ngân sách", "money"), Col("actualCost", "Chi phí thực tế", "money"), Col("costVariance", "Chênh lệch", "money") });
        sections.Add(new ReportSection("projects", "Chi tiết dự án", listCols, rows.Select(p =>
        {
            var row = Row(("code", p.Code), ("name", p.Name), ("customerName", p.CustomerName), ("pmName", p.PmName), ("status", p.Status),
                ("progressPercent", p.ProgressPercent), ("plannedEndDate", p.PlannedEndDate), ("baselineEnd", p.BaselineSetAt is null ? null : p.BaselineEnd),
                ("forecastEnd", p.ForecastEnd), ("varianceDays", p.VarianceDays), ("overdueTasks", p.OverdueTasks),
                ("acceptance", p.AccApproved + p.AccRejected == 0 ? null : $"{p.AccApproved}/{p.AccApproved + p.AccRejected}"));
            if (costs) { row["budget"] = p.Budget; row["actualCost"] = p.ActualCost; row["costVariance"] = p.CostVariance; }
            var id = p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return WithLink(WithDrills(row, ("overdueTasks", Drill("overdue-tasks", ("projectId", id))), ("acceptance", Drill("acceptance", ("projectId", id)))), $"/projects/{p.Id}");
        }).ToList(), costs
            ? new Dictionary<string, object?> { ["overdueTasks"] = rows.Sum(p => p.OverdueTasks), ["budget"] = rows.Sum(p => p.Budget ?? 0m), ["actualCost"] = rows.Sum(p => p.ActualCost) }
            : new Dictionary<string, object?> { ["overdueTasks"] = rows.Sum(p => p.OverdueTasks) }));

        if (costs && rows.Count > 0)
        {
            var ids = rows.Select(p => p.Id).ToArray();
            var byCategory = (await c.QueryAsync<(string Category, decimal Amount, int Entries)>(new CommandDefinition(
                "SELECT e.Category, SUM(e.Amount), COUNT(*) FROM prj.ProjectCostEntries e WHERE e.IsDeleted = 0 AND e.ProjectId IN @ids GROUP BY e.Category",
                new { ids }, cancellationToken: ct))).OrderBy(r => Array.IndexOf(ProjectCostCategories.All, r.Category)).ToList();
            sections.Add(new ReportSection("costByCategory", "Chi phí thực tế theo loại", new[] { Col("category", "Loại chi phí"), Col("entries", "Số khoản", "number"), Col("amount", "Số tiền", "money") },
                byCategory.Select(r => Row(("category", r.Category), ("entries", r.Entries), ("amount", r.Amount))).ToList(),
                new Dictionary<string, object?> { ["entries"] = byCategory.Sum(r => r.Entries), ["amount"] = byCategory.Sum(r => r.Amount) }));
        }

        var notes = new List<string>
        {
            "Dự án trong kỳ: bắt đầu trước khi kỳ kết thúc và chưa kết thúc trước khi kỳ bắt đầu; người phụ trách = quản lý dự án.",
            "Đúng hạn: hoàn thành trong kỳ với ngày kết thúc thực tế không muộn hơn kế hoạch. Trễ hạn: chưa kết thúc và quá ngày kết thúc kế hoạch hoặc có công việc quá hạn.",
            "Chênh lệch tiến độ = ngày kết thúc dự báo − ngày kết thúc baseline (dương = chậm); chỉ tính dự án đã chốt baseline.",
            "Tỷ lệ nghiệm thu đạt = số biên bản UAT/nghiệm thu/bàn giao được duyệt / số đã phản hồi trong kỳ.",
        };
        if (costs) notes.Add("Ngân sách và chi phí thực tế là tổng của dự án (không phân bổ theo kỳ).");
        return new ReportBook(AnalyticsReportNames.Projects, "Báo cáo triển khai dự án", x.From, x.To, kpis, sections, notes);
    }

    private async Task<ReportTable> ProjectsDrillAsync(Ctx x, string kind, DrillArgs d, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        switch (kind)
        {
            case "projects":
            {
                var rows = await LoadProjectsAsync(c, x, ct);
                var status = d.Code("status", ProjectStatuses.All);
                var line = d.Code("productLine", XFlow.Crm.Core.Domain.ProductLines.All);
                var list = InBucket(rows, d.OneOf("bucket", ProjectBuckets), x).Where(p => Matches(status, p.Status) && Matches(line, p.ProductLine)).ToList();
                var costs = _user.Has(ProjectCostPermissions.View);
                var cols = new List<ReportColumn>
                {
                    Col("code", "Mã"), Col("name", "Dự án"), Col("customerName", "Khách hàng"), Col("pmName", "Quản lý dự án"), Col("status", "Trạng thái"),
                    Col("productLine", "Dòng sản phẩm"), Col("progressPercent", "Tiến độ (%)", "percent"), Col("plannedEndDate", "Kết thúc kế hoạch", "date"),
                    Col("actualEndDate", "Kết thúc thực tế", "date"), Col("varianceDays", "Chênh lệch baseline (ngày)", "number"), Col("overdueTasks", "CV quá hạn", "number"),
                };
                if (costs) cols.AddRange(new[] { Col("budget", "Ngân sách", "money"), Col("actualCost", "Chi phí thực tế", "money") });
                return DrillTable(AnalyticsReportNames.Projects, kind, "Danh sách dự án", x, cols, list.Select(p =>
                {
                    var row = Row(("code", p.Code), ("name", p.Name), ("customerName", p.CustomerName), ("pmName", p.PmName), ("status", p.Status),
                        ("productLine", p.ProductLine), ("progressPercent", p.ProgressPercent), ("plannedEndDate", p.PlannedEndDate), ("actualEndDate", p.ActualEndDate),
                        ("varianceDays", p.VarianceDays), ("overdueTasks", p.OverdueTasks));
                    if (costs) { row["budget"] = p.Budget; row["actualCost"] = p.ActualCost; }
                    return WithLink(row, $"/projects/{p.Id}");
                }).ToList());
            }
            case "overdue-tasks":
            {
                var projectId = d.Id("projectId");
                x.P.Add("projectId", projectId);
                var rows = (await c.QueryAsync<(long ProjectId, string ProjectCode, string ProjectName, string? WbsCode, string Title, string? AssigneeName, string Status, DateTime DueDate, int DaysOverdue)>(
                    new CommandDefinition($@"
SELECT p.Id, p.Code, p.Name, t.WbsCode, t.Title, u.FullName, t.Status, CAST(t.DueDate AS DATETIME2), DATEDIFF(DAY, t.DueDate, {VietnamTime.SqlToday})
FROM prj.ProjectTasks t JOIN prj.Projects p ON p.Id = t.ProjectId LEFT JOIN sec.Users u ON u.Id = t.AssigneeUserId
WHERE {ProjectWhereSql()} AND {DeliveryFilters.TaskOverdue} AND (@projectId IS NULL OR p.Id = @projectId)
ORDER BY t.DueDate, p.Code, t.SortOrder", x.P, cancellationToken: ct))).ToList();
                return DrillTable(AnalyticsReportNames.Projects, kind, "Công việc quá hạn", x, new[]
                    {
                        Col("projectCode", "Dự án"), Col("projectName", "Tên dự án"), Col("wbsCode", "WBS"), Col("title", "Công việc"), Col("assigneeName", "Người thực hiện"),
                        Col("status", "Trạng thái"), Col("dueDate", "Hạn", "date"), Col("daysOverdue", "Số ngày quá hạn", "number"),
                    },
                    rows.Select(r => WithLink(Row(("projectCode", r.ProjectCode), ("projectName", r.ProjectName), ("wbsCode", r.WbsCode), ("title", r.Title),
                        ("assigneeName", r.AssigneeName), ("status", r.Status), ("dueDate", r.DueDate), ("daysOverdue", r.DaysOverdue)), $"/projects/{r.ProjectId}")).ToList());
            }
            case "acceptance":
            {
                var projectId = d.Id("projectId");
                var status = d.OneOf("status", "approved", "rejected")?.ToUpperInvariant();
                x.P.Add("projectId", projectId);
                x.P.Add("accStatus", status);
                var rows = (await c.QueryAsync<(long ProjectId, string ProjectCode, string ProjectName, string ApprovalType, string Title, string Status, DateTime RespondedAt, string? RespondedByName)>(
                    new CommandDefinition($@"
SELECT p.Id, p.Code, p.Name, a.ApprovalType, a.Title, a.Status, a.RespondedAt, ru.FullName
FROM prj.ProjectApprovals a JOIN prj.Projects p ON p.Id = a.ProjectId LEFT JOIN sec.Users ru ON ru.Id = a.RespondedBy
WHERE {ProjectWhereSql()} AND a.ApprovalType IN {DeliveryFilters.AcceptanceApprovalTypes} AND a.Status IN ('APPROVED','REJECTED')
  AND a.RespondedAt >= @from AND a.RespondedAt < @to AND (@projectId IS NULL OR p.Id = @projectId) AND (@accStatus IS NULL OR a.Status = @accStatus)
ORDER BY a.RespondedAt DESC", x.P, cancellationToken: ct))).ToList();
                return DrillTable(AnalyticsReportNames.Projects, kind, "Biên bản nghiệm thu đã phản hồi", x, new[]
                    {
                        Col("projectCode", "Dự án"), Col("projectName", "Tên dự án"), Col("approvalType", "Loại"), Col("title", "Biên bản"), Col("status", "Kết quả"),
                        Col("respondedAt", "Ngày phản hồi", "date"), Col("respondedByName", "Người phản hồi"),
                    },
                    rows.Select(r => WithLink(Row(("projectCode", r.ProjectCode), ("projectName", r.ProjectName), ("approvalType", r.ApprovalType), ("title", r.Title),
                        ("status", r.Status), ("respondedAt", r.RespondedAt), ("respondedByName", r.RespondedByName)), $"/projects/{r.ProjectId}")).ToList());
            }
            default: throw UnknownDrill(AnalyticsReportNames.Projects, kind);
        }
    }
}
