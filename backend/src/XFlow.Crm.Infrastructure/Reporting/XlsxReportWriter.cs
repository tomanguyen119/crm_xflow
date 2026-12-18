using ClosedXML.Excel;
using XFlow.Crm.Core.Reporting;

namespace XFlow.Crm.Infrastructure.Reporting;

/// <summary>Renders a <see cref="ReportTable"/> to an .xlsx workbook (ClosedXML).</summary>
public static class XlsxReportWriter
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static byte[] Write(ReportTable table)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(SheetName(table.Name));
        ws.Cell(1, 1).Value = table.Title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = $"Kỳ báo cáo: {table.From:dd/MM/yyyy} - {table.To.AddTicks(-1):dd/MM/yyyy}";

        const int headerRow = 4;
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var cell = ws.Cell(headerRow, c + 1);
            cell.Value = table.Columns[c].Title;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        var r = headerRow + 1;
        foreach (var row in table.Rows)
        {
            for (var c = 0; c < table.Columns.Count; c++)
                SetCell(ws.Cell(r, c + 1), table.Columns[c], row.TryGetValue(table.Columns[c].Key, out var v) ? v : null);
            r++;
        }

        if (table.Totals.Count > 0)
        {
            ws.Cell(r, 1).Value = "Tổng cộng";
            ws.Cell(r, 1).Style.Font.Bold = true;
            for (var c = 1; c < table.Columns.Count; c++)
                if (table.Totals.TryGetValue(table.Columns[c].Key, out var v))
                {
                    SetCell(ws.Cell(r, c + 1), table.Columns[c], v);
                    ws.Cell(r, c + 1).Style.Font.Bold = true;
                }
        }

        ws.SheetView.FreezeRows(headerRow);
        if (table.Rows.Count > 0) ws.Range(headerRow, 1, headerRow + table.Rows.Count, table.Columns.Count).SetAutoFilter();
        ws.Columns(1, table.Columns.Count).AdjustToContents(headerRow, r, 10, 60);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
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
