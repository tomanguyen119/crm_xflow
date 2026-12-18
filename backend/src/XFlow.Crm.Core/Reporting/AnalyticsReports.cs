namespace XFlow.Crm.Core.Reporting;

/// <summary>Analytics reports (GET /api/v1/reports/analytics/{name}): KPI tiles + tabular sections, drill-down and Excel/PDF export.</summary>
public static class AnalyticsReportNames
{
    public const string Marketing = "marketing", Projects = "projects", Tickets = "tickets", Renewals = "renewals";
    public static readonly string[] All = { Marketing, Projects, Tickets, Renewals };
}

/// <summary>
/// Drill-down reference: the list of records behind a figure. <see cref="Kind"/> names the record list of the report
/// (e.g. <c>leads</c>, <c>projects</c>, <c>tickets</c>, <c>contracts</c>); <see cref="Params"/> narrows it. The caller sends both back to
/// GET /api/v1/reports/analytics/{name}/drill together with the same filters, so the list is recomputed with the caller's data scope.
/// </summary>
public sealed record ReportDrill(string Kind, IReadOnlyDictionary<string, string?> Params);

/// <summary>A KPI tile. <c>Value</c> null = not computable (nothing to divide by). Type: number | money | percent | days | hours | score.</summary>
public sealed record ReportKpi(string Key, string Title, decimal? Value, string Type = "number", ReportDrill? Drill = null);

/// <summary>
/// A tabular section. Each row is a column-key → value map; the reserved key <c>_drill</c> maps column keys to a <see cref="ReportDrill"/>
/// (the clickable figures of the row) and <c>_link</c> is the detail page of the row's record (relative SPA path).
/// </summary>
public sealed record ReportSection(string Key, string Title, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<IDictionary<string, object?>> Rows,
    IDictionary<string, object?> Totals);

/// <summary>An analytics report: period, KPI tiles, sections and definition notes (shown in the UI and in exports).</summary>
public sealed record ReportBook(string Name, string Title, DateTime From, DateTime To, IReadOnlyList<ReportKpi> Kpis, IReadOnlyList<ReportSection> Sections,
    IReadOnlyList<string> Notes);

public static class ReportRowKeys
{
    public const string Drill = "_drill", Link = "_link";
}
