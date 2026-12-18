using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Reporting;

namespace XFlow.Crm.Api.Controllers.Reporting;

/// <summary>
/// Analytics reports with drill-down and Excel / PDF export. Filters: from, to (inclusive days), ownerUserId, productLine, customerId;
/// format = json (default) | xlsx | pdf. Drill-down: GET {report}/drill?kind=...&amp;[drill parameters]&amp;[same filters] returns the records behind
/// a figure (each row's <c>_link</c> is its detail page). Permissions: marketing = dashboard.view, projects = projects.view,
/// tickets = tickets.view, renewals = contracts.view; data scope is applied by the service.
/// </summary>
[ApiController]
[Route("api/v1/reports/analytics")]
public sealed class AnalyticsReportsController : ControllerBase
{
    private static readonly HashSet<string> FilterKeys = new(StringComparer.OrdinalIgnoreCase) { "from", "to", "ownerUserId", "productLine", "customerId", "format", "kind" };
    private readonly IAnalyticsReportService _svc;
    private readonly ICurrentUser _user;
    private readonly ILogger<AnalyticsReportsController> _log;

    public AnalyticsReportsController(IAnalyticsReportService svc, ICurrentUser user, ILogger<AnalyticsReportsController> log) { _svc = svc; _user = user; _log = log; }

    [HttpGet(AnalyticsReportNames.Marketing), HasPermission(Permissions.DashboardView)]
    public Task<IActionResult> Marketing([FromQuery] ReportQuery q, CancellationToken ct) => Book(AnalyticsReportNames.Marketing, q, ct);

    [HttpGet(AnalyticsReportNames.Projects), HasPermission(ProjectPermissions.View)]
    public Task<IActionResult> Projects([FromQuery] ReportQuery q, CancellationToken ct) => Book(AnalyticsReportNames.Projects, q, ct);

    [HttpGet(AnalyticsReportNames.Tickets), HasPermission(SupportPermissions.TicketsView)]
    public Task<IActionResult> Tickets([FromQuery] ReportQuery q, CancellationToken ct) => Book(AnalyticsReportNames.Tickets, q, ct);

    [HttpGet(AnalyticsReportNames.Renewals), HasPermission(Permissions.ContractsView)]
    public Task<IActionResult> Renewals([FromQuery] ReportQuery q, CancellationToken ct) => Book(AnalyticsReportNames.Renewals, q, ct);

    [HttpGet(AnalyticsReportNames.Marketing + "/drill"), HasPermission(Permissions.DashboardView)]
    public Task<IActionResult> MarketingDrill([FromQuery] string kind, [FromQuery] ReportQuery q, CancellationToken ct) => Drill(AnalyticsReportNames.Marketing, kind, q, ct);

    [HttpGet(AnalyticsReportNames.Projects + "/drill"), HasPermission(ProjectPermissions.View)]
    public Task<IActionResult> ProjectsDrill([FromQuery] string kind, [FromQuery] ReportQuery q, CancellationToken ct) => Drill(AnalyticsReportNames.Projects, kind, q, ct);

    [HttpGet(AnalyticsReportNames.Tickets + "/drill"), HasPermission(SupportPermissions.TicketsView)]
    public Task<IActionResult> TicketsDrill([FromQuery] string kind, [FromQuery] ReportQuery q, CancellationToken ct) => Drill(AnalyticsReportNames.Tickets, kind, q, ct);

    [HttpGet(AnalyticsReportNames.Renewals + "/drill"), HasPermission(Permissions.ContractsView)]
    public Task<IActionResult> RenewalsDrill([FromQuery] string kind, [FromQuery] ReportQuery q, CancellationToken ct) => Drill(AnalyticsReportNames.Renewals, kind, q, ct);

    private static string Format(ReportQuery q)
    {
        var format = (q.Format ?? "json").Trim().ToLowerInvariant();
        if (format is not ("json" or "xlsx" or "pdf")) throw ValidationException.For("format", "format must be json, xlsx or pdf.");
        return format;
    }

    private async Task<IActionResult> Book(string name, ReportQuery q, CancellationToken ct)
    {
        var format = Format(q);
        var book = await _svc.GetAsync(name, q.ToFilter(), ct);
        if (format == "json") return Ok(book);
        _log.LogInformation("Report {Report} exported as {Format} by user {UserId}", name, format, _user.UserId);
        var file = $"{name}_{book.From:yyyyMMdd}_{book.To.AddTicks(-1):yyyyMMdd}.{format}";
        return format == "xlsx" ? File(XlsxReportWriter.Write(book), XlsxReportWriter.ContentType, file) : File(PdfReportWriter.Write(book), PdfReportWriter.ContentType, file);
    }

    private async Task<IActionResult> Drill(string name, string kind, ReportQuery q, CancellationToken ct)
    {
        var format = Format(q);
        if (string.IsNullOrWhiteSpace(kind)) throw ValidationException.For("kind", "kind is required.");
        var parameters = Request.Query.Where(kv => !FilterKeys.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => (string?)kv.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var table = await _svc.DrillAsync(name, kind, parameters, q.ToFilter(), ct);
        if (format == "json") return Ok(table);
        _log.LogInformation("Drill-down {Report}/{Kind} exported as {Format} by user {UserId}", name, kind, format, _user.UserId);
        var file = $"{table.Name}_{table.From:yyyyMMdd}_{table.To.AddTicks(-1):yyyyMMdd}.{format}";
        return format == "xlsx" ? File(XlsxReportWriter.Write(table), XlsxReportWriter.ContentType, file) : File(PdfReportWriter.Write(table), PdfReportWriter.ContentType, file);
    }
}
