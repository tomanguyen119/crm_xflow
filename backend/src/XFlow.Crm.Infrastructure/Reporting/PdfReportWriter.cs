using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>
/// Renders reports to PDF with QuestPDF (Community licence, initialised and fonts registered by <see cref="QuotationPdfRenderer.EnsureInitialised"/>;
/// the embedded DejaVu Sans covers Vietnamese). A4 landscape: title, period, KPI grid, definition notes, then one table per section.
/// </summary>
public static class PdfReportWriter
{
    public const string ContentType = "application/pdf";
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public static byte[] Write(ReportBook book) => Render(book.Title, book.From, book.To, col =>
    {
        if (book.Kpis.Count > 0)
            col.Item().PaddingBottom(8).Table(t =>
            {
                const int perRow = 4;
                t.ColumnsDefinition(c => { for (var i = 0; i < perRow; i++) c.RelativeColumn(); });
                foreach (var k in book.Kpis)
                    t.Cell().Padding(2).Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(Colors.Grey.Lighten5).Padding(5).Column(kc =>
                    {
                        kc.Item().Text(k.Title).FontSize(7.5f).FontColor(Colors.Grey.Darken2);
                        kc.Item().Text(Format(k.Value, k.Type)).FontSize(12).SemiBold();
                    });
            });
        foreach (var n in book.Notes) col.Item().Text("• " + n).FontSize(7.5f).FontColor(Colors.Grey.Darken2);
        foreach (var s in book.Sections)
        {
            col.Item().PaddingTop(12).PaddingBottom(4).Text(s.Title).FontSize(11).SemiBold();
            TableOf(col, s.Columns, s.Rows, s.Totals);
        }
    });

    public static byte[] Write(ReportTable table) => Render(table.Title, table.From, table.To, col => TableOf(col, table.Columns, table.Rows, table.Totals));

    private static byte[] Render(string title, DateTime from, DateTime to, Action<ColumnDescriptor> body)
    {
        QuotationPdfRenderer.EnsureInitialised();
        var generated = DateTime.UtcNow;
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(24);
            page.DefaultTextStyle(x => x.FontFamily(QuotationPdfRenderer.FontFamily).FontSize(8));
            page.Header().PaddingBottom(8).Column(h =>
            {
                h.Item().Text(title).FontSize(15).Bold();
                h.Item().Text(XlsxReportWriter.PeriodText(from, to)).FontSize(9).FontColor(Colors.Grey.Darken1);
            });
            page.Content().Column(body);
            page.Footer().Row(r =>
            {
                r.RelativeItem().Text($"xFlow AI CRM · {Core.Common.VietnamTime.ToLocal(generated):dd/MM/yyyy HH:mm}").FontSize(7).FontColor(Colors.Grey.Darken1);
                r.RelativeItem().AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(7).FontColor(Colors.Grey.Darken1));
                    t.Span("Trang ");
                    t.CurrentPageNumber();
                    t.Span("/");
                    t.TotalPages();
                });
            });
        })).GeneratePdf();
    }

    private static void TableOf(ColumnDescriptor col, IReadOnlyList<ReportColumn> columns, IReadOnlyList<IDictionary<string, object?>> rows, IDictionary<string, object?> totals)
    {
        if (columns.Count == 0) return;
        if (rows.Count == 0)
        {
            col.Item().Text("Không có dữ liệu").FontColor(Colors.Grey.Darken1).Italic();
            return;
        }
        var size = columns.Count > 10 ? 6.5f : columns.Count > 7 ? 7.5f : 8.5f;
        col.Item().Table(t =>
        {
            t.ColumnsDefinition(c => { foreach (var cdef in columns) if (cdef.Type == "text") c.RelativeColumn(2); else c.RelativeColumn(); });
            t.Header(h =>
            {
                foreach (var c in columns)
                {
                    var cell = h.Cell().Background(Colors.Blue.Lighten5).BorderBottom(0.75f).BorderColor(Colors.Grey.Medium).Padding(3);
                    (c.Type == "text" ? cell : cell.AlignRight()).Text(c.Title).FontSize(size).SemiBold();
                }
            });
            foreach (var row in rows)
                foreach (var c in columns)
                {
                    var cell = t.Cell().BorderBottom(0.25f).BorderColor(Colors.Grey.Lighten2).Padding(3);
                    (c.Type == "text" ? cell : cell.AlignRight()).Text(Format(row.TryGetValue(c.Key, out var v) ? v : null, c.Type)).FontSize(size);
                }
            if (totals.Count > 0 && columns.Skip(1).Any(c => totals.ContainsKey(c.Key)))
                for (var i = 0; i < columns.Count; i++)
                {
                    var c = columns[i];
                    var text = i == 0 ? "Tổng cộng" : totals.TryGetValue(c.Key, out var v) ? Format(v, c.Type) : "";
                    var cell = t.Cell().Background(Colors.Grey.Lighten4).Padding(3);
                    (i == 0 || c.Type == "text" ? cell : cell.AlignRight()).Text(text).FontSize(size).SemiBold();
                }
        });
    }

    internal static string Format(object? value, string type) => value switch
    {
        null => "—",
        DateTime d => type == "date" ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : d.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        decimal m => Number(m, type),
        int i => Number(i, type),
        long l => Number(l, type),
        double db => Number((decimal)db, type),
        bool b => b ? "Có" : "Không",
        _ => value.ToString() ?? ""
    };

    private static string Number(decimal v, string type) => type switch
    {
        "money" => v.ToString("#,##0", Vi) + " ₫",
        "percent" => v.ToString("0.#", Vi) + "%",
        _ => v.ToString("#,##0.##", Vi)
    };
}
