using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Reporting;

namespace XFlow.Crm.Api.Controllers.Reporting;

/// <summary>
/// Dashboard drill-down and export (dashboard.view). Filters as the dashboards: from, to (inclusive days), ownerUserId, productLine.
/// GET drill?kind=leads|customers|opportunities|contracts|payments|quotations|receivables|tasks|renewal-terms|projects|tickets|messages&amp;[drill parameters]
/// returns the records behind a figure (row <c>_link</c> = detail page; format=xlsx|pdf exports the list). Kinds that need another module
/// permission (receivables.view, projects.view, tickets.view; messages = organisation-wide scope) are refused without it.
/// GET {executive|sales|marketing}/export?format=xlsx|pdf exports a dashboard.
/// </summary>
[ApiController]
[Route("api/v1/dashboard")]
public sealed class DashboardExportController : ControllerBase
{
    private static readonly HashSet<string> FilterKeys = new(StringComparer.OrdinalIgnoreCase) { "from", "to", "ownerUserId", "productLine", "customerId", "format", "kind" };
    private readonly IReportingService _svc;
    private readonly ICurrentUser _user;
    private readonly ILogger<DashboardExportController> _log;

    public DashboardExportController(IReportingService svc, ICurrentUser user, ILogger<DashboardExportController> log) { _svc = svc; _user = user; _log = log; }

    [HttpGet("drill"), HasPermission(Permissions.DashboardView)]
    public async Task<IActionResult> Drill([FromQuery] string kind, [FromQuery] ReportQuery q, CancellationToken ct)
    {
        var format = Format(q.Format, allowJson: true);
        if (string.IsNullOrWhiteSpace(kind)) throw ValidationException.For("kind", "kind is required.");
        var args = Request.Query.Where(kv => !FilterKeys.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => (string?)kv.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var table = await _svc.DrillAsync(kind, args, q.ToFilter(), ct);
        if (format == "json") return Ok(table);
        _log.LogInformation("Dashboard drill-down {Kind} exported as {Format} by user {UserId}", kind, format, _user.UserId);
        var file = $"{table.Name}_{table.From:yyyyMMdd}_{table.To.AddTicks(-1):yyyyMMdd}.{format}";
        return format == "xlsx" ? File(XlsxReportWriter.Write(table), XlsxReportWriter.ContentType, file) : File(PdfReportWriter.Write(table), PdfReportWriter.ContentType, file);
    }

    [HttpGet("{name}/export"), HasPermission(Permissions.DashboardView)]
    public async Task<IActionResult> Export(string name, [FromQuery] ReportQuery q, CancellationToken ct)
    {
        var format = Format(q.Format, allowJson: false);
        var book = await _svc.GetDashboardBookAsync(name, q.ToFilter(), ct);
        _log.LogInformation("Dashboard {Dashboard} exported as {Format} by user {UserId}", book.Name, format, _user.UserId);
        var file = $"dashboard-{book.Name}_{book.From:yyyyMMdd}_{book.To.AddTicks(-1):yyyyMMdd}.{format}";
        return format == "xlsx" ? File(XlsxReportWriter.Write(book), XlsxReportWriter.ContentType, file) : File(PdfReportWriter.Write(book), PdfReportWriter.ContentType, file);
    }

    private static string Format(string? value, bool allowJson)
    {
        var format = (value ?? (allowJson ? "json" : "")).Trim().ToLowerInvariant();
        if (format is "xlsx" or "pdf" || (allowJson && format == "json")) return format;
        throw ValidationException.For("format", allowJson ? "format must be json, xlsx or pdf." : "format must be xlsx or pdf.");
    }
}
