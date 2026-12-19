using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Reporting;

namespace XFlow.Crm.Api.Controllers.Reporting;

public sealed class ReportQuery
{
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public long? OwnerUserId { get; set; }
    public string? ProductLine { get; set; }
    /// <summary>Analytics reports only (marketing / projects / tickets / renewals).</summary>
    public long? CustomerId { get; set; }
    public string? Format { get; set; }

    public ReportFilter ToFilter() => new(From, To, OwnerUserId, string.IsNullOrWhiteSpace(ProductLine) ? null : ProductLine.Trim().ToUpperInvariant(), CustomerId);
}

[ApiController]
[Route("api/v1/dashboard")]
public sealed class DashboardController : ControllerBase
{
    private readonly IReportingService _svc;
    public DashboardController(IReportingService svc) => _svc = svc;

    /// <summary>Company-wide KPIs (scoped to the caller's data scope). Receivables are included only with receivables.view.</summary>
    [HttpGet("executive")]
    [HasPermission(Permissions.DashboardView)]
    public Task<ExecutiveDashboard> Executive([FromQuery] ReportQuery q, CancellationToken ct) => _svc.GetExecutiveAsync(q.ToFilter(), ct);

    [HttpGet("sales")]
    [HasPermission(Permissions.DashboardView)]
    public Task<SalesDashboard> Sales([FromQuery] ReportQuery q, CancellationToken ct) => _svc.GetSalesAsync(q.ToFilter(), ct);

    [HttpGet("marketing")]
    [HasPermission(Permissions.DashboardView)]
    public Task<MarketingDashboard> Marketing([FromQuery] ReportQuery q, CancellationToken ct) => _svc.GetMarketingAsync(q.ToFilter(), ct);
}

[ApiController]
[Route("api/v1/reports")]
public sealed class ReportsController : ControllerBase
{
    private readonly IReportingService _svc;
    public ReportsController(IReportingService svc) => _svc = svc;

    /// <summary>Receivables report (requires receivables.view).</summary>
    [HttpGet(ReportNames.Receivables)]
    [HasPermission(Permissions.ReceivablesView)]
    public Task<IActionResult> Receivables([FromQuery] ReportQuery q, CancellationToken ct) => Render(ReportNames.Receivables, q, ct);

    /// <summary>sales-by-owner, sales-by-product, revenue-by-month, leads-by-source, pipeline. format=json (default), xlsx or pdf.</summary>
    [HttpGet("{name}")]
    [HasPermission(Permissions.DashboardView)]
    public Task<IActionResult> Get(string name, [FromQuery] ReportQuery q, CancellationToken ct) => Render(name, q, ct);

    private async Task<IActionResult> Render(string name, ReportQuery q, CancellationToken ct)
    {
        var format = (q.Format ?? "json").Trim().ToLowerInvariant();
        if (format is not ("json" or "xlsx" or "pdf")) throw ValidationException.For("format", "format must be json, xlsx or pdf.");
        var table = await _svc.GetReportAsync(name, q.ToFilter(), ct);
        if (format == "json") return Ok(table);
        var file = $"{name}_{table.From:yyyyMMdd}_{table.To.AddTicks(-1):yyyyMMdd}.{format}";
        return format == "xlsx"
            ? File(XlsxReportWriter.Write(table), XlsxReportWriter.ContentType, file)
            : File(PdfReportWriter.Write(table), PdfReportWriter.ContentType, file);
    }
}
