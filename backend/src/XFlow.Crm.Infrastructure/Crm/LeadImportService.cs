using System.Text;
using ClosedXML.Excel;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;

namespace XFlow.Crm.Infrastructure.Crm;

public sealed record LeadImportResult(int TotalRows, int Created, int Duplicates, IReadOnlyList<ImportRowError> Errors);

/// <summary>Imports leads from .xlsx / .csv. Every row goes through <see cref="ILeadIntakeService"/> (own transaction per row).</summary>
public sealed class LeadImportService
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    private readonly ILeadIntakeService _intake;
    private readonly ICurrentUser _user;
    private readonly ILogger<LeadImportService> _log;

    public LeadImportService(ILeadIntakeService intake, ICurrentUser user, ILogger<LeadImportService> log) { _intake = intake; _user = user; _log = log; }

    public async Task<LeadImportResult> ImportAsync(Stream file, string fileName, long? ownerUserId, CancellationToken ct)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var (headers, rows) = ext switch
        {
            ".xlsx" => ReadXlsx(file),
            ".csv" or ".txt" => ReadCsv(file),
            _ => throw ValidationException.For("file", "Only .xlsx and .csv files are supported.")
        };
        var parsed = LeadImportParser.Parse(headers, rows);
        var errors = new List<ImportRowError>();
        int created = 0, duplicates = 0;
        foreach (var row in parsed)
        {
            ct.ThrowIfCancellationRequested();
            if (row.Command is null) { errors.Add(new ImportRowError(row.Row, row.Error ?? "Invalid row.")); continue; }
            try
            {
                var r = await _intake.IntakeAsync(row.Command with { OwnerUserId = ownerUserId }, ct);
                if (r.IsDuplicate) duplicates++; else created++;
            }
            catch (AppException ex)
            {
                errors.Add(new ImportRowError(row.Row, ex is ValidationException v && v.Errors.Count > 0
                    ? string.Join(" ", v.Errors.SelectMany(e => e.Value)) : ex.Message));
            }
        }
        _log.LogInformation("Lead import {File} by {UserId}: rows={Rows} created={Created} duplicates={Duplicates} errors={Errors}",
            fileName, _user.UserId, parsed.Count, created, duplicates, errors.Count);
        return new LeadImportResult(parsed.Count, created, duplicates, errors);
    }

    private static (IReadOnlyList<string> Headers, IEnumerable<(int, IReadOnlyList<string>)> Rows) ReadCsv(Stream file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var all = CsvReader.ReadAll(reader);
        if (all.Count == 0) throw ValidationException.For("file", "The file is empty.");
        if (all.Count - 1 > LeadImportParser.MaxRows * 2) throw ValidationException.For("file", $"The file contains more than {LeadImportParser.MaxRows} data rows.");
        var rows = all.Skip(1).Select((cells, i) => (i + 2, (IReadOnlyList<string>)cells)).ToList();
        return (all[0], rows);
    }

    private static (IReadOnlyList<string> Headers, IEnumerable<(int, IReadOnlyList<string>)> Rows) ReadXlsx(Stream file)
    {
        XLWorkbook wb;
        try { wb = new XLWorkbook(file); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw ValidationException.For("file", "The file is not a valid .xlsx workbook."); }
        using (wb)
        {
            var ws = wb.Worksheets.First();
            var used = ws.RangeUsed();
            if (used is null) throw ValidationException.For("file", "The worksheet is empty.");
            var firstRow = used.FirstRow().RowNumber();
            var lastRow = used.LastRow().RowNumber();
            var lastCol = used.LastColumn().ColumnNumber();
            if (lastRow - firstRow > LeadImportParser.MaxRows * 2) throw ValidationException.For("file", $"The file contains more than {LeadImportParser.MaxRows} data rows.");
            string Cell(int r, int c)
            {
                var cell = ws.Cell(r, c);
                if (cell.DataType == XLDataType.Number && cell.GetDouble() is var d && d == Math.Floor(d) && Math.Abs(d) < 1e15)
                    return ((long)d).ToString(System.Globalization.CultureInfo.InvariantCulture); // phone / tax code stored as numbers
                return cell.GetFormattedString();
            }
            var headers = Enumerable.Range(1, lastCol).Select(c => Cell(firstRow, c)).ToList();
            var rows = new List<(int, IReadOnlyList<string>)>();
            for (var r = firstRow + 1; r <= lastRow; r++)
                rows.Add((r, Enumerable.Range(1, lastCol).Select(c => Cell(r, c)).ToList()));
            return (headers, rows);
        }
    }

    /// <summary>Import template: header row (Vietnamese) on the first sheet and column guidance on a second sheet. No sample data.</summary>
    public static byte[] BuildTemplate()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Leads");
        var cols = LeadImportParser.TemplateColumns;
        for (var i = 0; i < cols.Length; i++)
        {
            var c = ws.Cell(1, i + 1);
            c.Value = cols[i].Header;
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCE6F1");
            ws.Column(i + 1).Style.NumberFormat.Format = "@"; // keep phone numbers / tax codes as text
        }
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents();
        var help = wb.Worksheets.Add("Hướng dẫn");
        help.Cell(1, 1).Value = "Cột";
        help.Cell(1, 2).Value = "Mô tả";
        help.Row(1).Style.Font.Bold = true;
        for (var i = 0; i < cols.Length; i++)
        {
            help.Cell(i + 2, 1).Value = cols[i].Header;
            help.Cell(i + 2, 2).Value = cols[i].Description;
        }
        var note = cols.Length + 3;
        help.Cell(note, 1).Value = "Ghi chú";
        help.Cell(note, 2).Value = $"Mỗi dòng cần ít nhất Số điện thoại, Email hoặc Tên công ty. Tối đa {LeadImportParser.MaxRows} dòng. " +
                                   "Khách đã đăng ký trong 180 ngày (trùng SĐT/email/MST) được ghi nhận là lead trùng.";
        help.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
