using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Reporting;

/// <summary>Common dashboard/report filter. <c>To</c> is inclusive (a date without time means the whole day).
/// <c>CustomerId</c> is used by the analytics reports (marketing / projects / tickets / renewals).</summary>
public sealed record ReportFilter(DateTime? From = null, DateTime? To = null, long? OwnerUserId = null, string? ProductLine = null, long? CustomerId = null)
{
    /// <summary>Resolves the period: default = first day of the current month (UTC) .. now. Returns [from, toExclusive).</summary>
    public (DateTime From, DateTime ToExclusive) Period(DateTime utcNow)
    {
        var from = From ?? new DateTime(utcNow.Year, utcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = To is null ? utcNow.Date.AddDays(1) : To.Value.TimeOfDay == TimeSpan.Zero ? To.Value.Date.AddDays(1) : To.Value;
        if (to <= from) throw ValidationException.For("to", "'to' must be after 'from'.");
        if ((to - from).TotalDays > 3700) throw ValidationException.For("from", "The period cannot exceed 10 years.");
        return (from, to);
    }

    public void Validate()
    {
        if (ProductLine is not null && !ProductLines.All.Contains(ProductLine))
            throw ValidationException.For("productLine", $"Unknown product line '{ProductLine}'.");
    }
}

public static class ReportNames
{
    public const string SalesByOwner = "sales-by-owner", SalesByProduct = "sales-by-product", RevenueByMonth = "revenue-by-month",
        LeadsBySource = "leads-by-source", Receivables = "receivables", Pipeline = "pipeline";
    public static readonly string[] All = { SalesByOwner, SalesByProduct, RevenueByMonth, LeadsBySource, Receivables, Pipeline };
}

public sealed record ReportColumn(string Key, string Title, string Type = "text"); // text | number | money | percent | date

/// <summary>Tabular report returned as JSON or rendered to xlsx.</summary>
public sealed record ReportTable(string Name, string Title, DateTime From, DateTime To, IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<IDictionary<string, object?>> Rows, IDictionary<string, object?> Totals);
