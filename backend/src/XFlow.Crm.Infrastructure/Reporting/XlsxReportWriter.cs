using ClosedXML.Excel;
using XFlow.Crm.Core.Reporting;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>Renders a <see cref="ReportTable"/> or an analytics <see cref="ReportBook"/> to an .xlsx workbook (ClosedXML).</summary>
public static class XlsxReportWriter
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static byte[] Write(ReportTable table)
    {
        using var wb = new XLWorkbook();
        WriteSheet(wb.Worksheets.Add(SheetName(table.Name)), table.Title, table.From, table.To, table.Columns, table.Rows, table.Totals);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Analytics report: a summary sheet (KPIs and definition notes) then one sheet per section.</summary>
    public static byte[] Write(ReportBook book)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Tong quan");
        ws.Cell(1, 1).Value = book.Title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = PeriodText(book.From, book.To);
        ws.Cell(4, 1).Value = "Chỉ số";
        ws.Cell(4, 2).Value = "Giá trị";
        ws.Range(4, 1, 4, 2).Style.Font.Bold = true;
        ws.Range(4, 1, 4, 2).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        var r = 5;
        foreach (var k in book.Kpis)
        {
            ws.Cell(r, 1).Value = k.Title;
            SetCell(ws.Cell(r, 2), new ReportColumn(k.Key, k.Title, k.Type is "money" or "percent" ? k.Type : "number"), k.Value);
            r++;
        }
        r++;
        foreach (var n in book.Notes) ws.Cell(r++, 1).Value = n;
        ws.Column(1).Width = 60;
        ws.Column(2).Width = 22;

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Tong quan" };
        foreach (var s in book.Sections)
        {
            var name = SheetName(s.Key);
            for (var i = 2; !used.Add(name); i++) name = SheetName($"{s.Key}{i}");
            WriteSheet(wb.Worksheets.Add(name), s.Title, book.From, book.To, s.Columns, s.Rows, s.Totals);
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    internal static string PeriodText(DateTime from, DateTime to) => $"Kỳ báo cáo: {from:dd/MM/yyyy} - {to.AddTicks(-1):dd/MM/yyyy}";

    private static void WriteSheet(IXLWorksheet ws, string title, DateTime from, DateTime to, IReadOnlyList<ReportColumn> columns,
        IReadOnlyList<IDictionary<string, object?>> rows, IDictionary<string, object?> totals)
    {
        ws.Cell(1, 1).Value = title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = PeriodText(from, to);

        const int headerRow = 4;
        for (var c = 0; c < columns.Count; c++)
        {
            var cell = ws.Cell(headerRow, c + 1);
            cell.Value = columns[c].Title;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        var r = headerRow + 1;
        foreach (var row in rows)
        {
            for (var c = 0; c < columns.Count; c++)
                SetCell(ws.Cell(r, c + 1), columns[c], row.TryGetValue(columns[c].Key, out var v) ? v : null);
            r++;
        }

        if (totals.Count > 0)
        {
            ws.Cell(r, 1).Value = "Tổng cộng";
            ws.Cell(r, 1).Style.Font.Bold = true;
            for (var c = 1; c < columns.Count; c++)
                if (totals.TryGetValue(columns[c].Key, out var v))
                {
                    SetCell(ws.Cell(r, c + 1), columns[c], v);
                    ws.Cell(r, c + 1).Style.Font.Bold = true;
                }
        }

        ws.SheetView.FreezeRows(headerRow);
        if (rows.Count > 0 && columns.Count > 0) ws.Range(headerRow, 1, headerRow + rows.Count, columns.Count).SetAutoFilter();
        if (columns.Count > 0) ws.Columns(1, columns.Count).AdjustToContents(headerRow, r, 10, 60);
    }

    private static void SetCell(IXLCell cell, ReportColumn col, object? value)
    {
        switch (value)
        {
            case null: return;
            case decimal d: cell.Value = d; break;
            case int i: cell.Value = i; break;
            case long l: cell.Value = l; break;
            case double db: cell.Value = db; break;
            case DateTime dt: cell.Value = dt; break;
            case bool b: cell.Value = b; break;
            default: cell.Value = value.ToString(); break;
        }
        cell.Style.NumberFormat.Format = col.Type switch
        {
            "money" => "#,##0",
            "number" => "#,##0.##",
            "percent" => "0.00",
            "date" => "dd/MM/yyyy",
            _ => cell.Style.NumberFormat.Format,
        };
    }

    private static string SheetName(string name) => name.Length > 31 ? name[..31] : name;
}
