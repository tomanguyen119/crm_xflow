using System.Globalization;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Discovery.Connectors;

namespace XFlow.Crm.Infrastructure.Discovery;

public sealed record ImportDuplicateDto(string EntityType, long EntityId, string Reason);

public sealed record ImportPreviewRowDto(int Row, IReadOnlyDictionary<string, string?> Values, IReadOnlyList<ImportCellIssue> Errors, bool Valid,
    bool DuplicateInFile, ImportDuplicateDto? Duplicate);

public sealed record ImportPreviewDto(
    string FileName, IReadOnlyList<string> Headers, IReadOnlyList<string> Fields, IReadOnlyDictionary<string, int> Mapping,
    IReadOnlyDictionary<string, int> SuggestedMapping, IReadOnlyList<string> MappingErrors, int TotalRows, int ValidRows, int InvalidRows,
    int DuplicatesInFile, int MaxRows, IReadOnlyList<ImportPreviewRowDto> Rows);

public sealed record ImportRowErrorDto(int Row, string Field, string Code);

public sealed class ImportBatchDto
{
    public long Id { get; set; } public long CampaignId { get; set; } public string CampaignCode { get; set; } = ""; public long? RunId { get; set; }
    public string FileName { get; set; } = ""; public int TotalRows { get; set; } public int ValidRows { get; set; } public int InvalidRows { get; set; }
    public int NewCount { get; set; } public int DuplicateCount { get; set; } public int SkippedCount { get; set; } public int ImportedCount { get; set; }
    public bool EnrichWebsite { get; set; } public string? RunStatus { get; set; } public string? RunMessage { get; set; }
    public DateTime CreatedAt { get; set; } public long? CreatedBy { get; set; } public string? CreatedByName { get; set; }
    public string? ErrorsJson { get; set; }
    public IReadOnlyList<ImportRowErrorDto> Errors =>
        string.IsNullOrEmpty(ErrorsJson) ? Array.Empty<ImportRowErrorDto>() : JsonSerializer.Deserialize<List<ImportRowErrorDto>>(ErrorsJson, Json) ?? new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public interface IDiscoveryFileImportService
{
    /// <summary>Reads the file, applies the mapping (or the suggested one), validates every row and checks the first rows for duplicates.</summary>
    Task<ImportPreviewDto> PreviewAsync(Stream file, string fileName, string? mappingJson, CancellationToken ct = default);
    /// <summary>Imports the valid rows of the file into the campaign as discovery results (source FILE_IMPORT).</summary>
    Task<ImportBatchDto> ImportAsync(Stream file, string fileName, long campaignId, string? mappingJson, bool enrichWebsite, CancellationToken ct = default);
    Task<PagedResult<ImportBatchDto>> ListAsync(long? campaignId, PageRequest page, CancellationToken ct = default);
}

/// <summary>
/// FILE_IMPORT discovery source: CSV / XLSX company lists with column mapping, preview and per-row validation. Valid rows go through
/// <see cref="IDiscoveryRunner.ImportCompaniesAsync"/> (de-duplication against leads, customers and earlier results, scoring);
/// invalid rows are reported with their row number and are not imported.
/// </summary>
public sealed class DiscoveryFileImportService : IDiscoveryFileImportService
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    public const int PreviewRows = 50;

    private readonly IDbConnectionFactory _db;
    private readonly IDiscoverySourceService _sources;
    private readonly IDiscoveryRunner _runner;
    private readonly IDiscoverySourceUsage _usage;
    private readonly ICurrentUser _user;
    private readonly ILogger<DiscoveryFileImportService> _log;

    public DiscoveryFileImportService(IDbConnectionFactory db, IDiscoverySourceService sources, IDiscoveryRunner runner, IDiscoverySourceUsage usage,
        ICurrentUser user, ILogger<DiscoveryFileImportService> log)
    {
        _db = db; _sources = sources; _runner = runner; _usage = usage; _user = user; _log = log;
    }

    private sealed record Parsed(IReadOnlyList<string> Headers, Dictionary<string, int> Mapping, Dictionary<string, int> Suggested, IReadOnlyList<string> MappingErrors,
        IReadOnlyList<CompanyImportRow> Rows, int MaxRows);

    private async Task<(DiscoverySourceSettings Settings, int MaxRows)> SourceAsync(bool enrichWebsite, CancellationToken ct)
    {
        var settings = await _sources.GetSettingsAsync(DiscoverySourceCodes.FileImport, ct);
        if (settings is null || !settings.IsActive)
            throw new BusinessRuleException("source_not_configured", "Nguồn dữ liệu 'FILE_IMPORT' (nhập file) chưa được bật. Vào Discovery > Sources để bật nguồn này.");
        var max = Math.Clamp(settings.GetInt("maxRows", FileImportConnector.DefaultMaxRows), 1, FileImportConnector.HardMaxRows);
        if (enrichWebsite) max = Math.Min(max, Math.Clamp(settings.GetInt("maxRowsWithWebsiteCheck", FileImportConnector.DefaultMaxRowsWithWebsiteCheck), 1, max));
        return (settings, max);
    }

    private static Parsed Parse(Stream file, string fileName, string? mappingJson, int maxRows)
    {
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        var (headers, rows) = ext switch
        {
            ".xlsx" => ReadXlsx(file, maxRows),
            ".csv" or ".txt" => ReadCsv(file, maxRows),
            _ => throw ValidationException.For("file", "Only .xlsx and .csv files are supported."),
        };
        if (headers.All(string.IsNullOrWhiteSpace)) throw ValidationException.For("file", "The first row must contain the column headers.");
        var suggested = CompanyFileImport.SuggestMapping(headers);
        Dictionary<string, int> mapping;
        if (string.IsNullOrWhiteSpace(mappingJson)) mapping = new Dictionary<string, int>(suggested);
        else
        {
            try { mapping = JsonSerializer.Deserialize<Dictionary<string, int>>(mappingJson) ?? new(); }
            catch (JsonException) { throw ValidationException.For("mapping", "mapping must be a JSON object { field: columnIndex }."); }
        }
        var mappingErrors = CompanyFileImport.ValidateMapping(mapping, headers.Count);
        var data = rows.Where(r => !r.Cells.All(string.IsNullOrWhiteSpace)).ToList();
        if (data.Count > maxRows) throw ValidationException.For("file", $"The file contains {data.Count} data rows; at most {maxRows} rows can be imported at once.");
        var parsed = mappingErrors.Count > 0
            ? new List<CompanyImportRow>()
            : data.Select(r => CompanyFileImport.ParseRow(r.Row, r.Cells, mapping, Path.GetFileName(fileName ?? ""))).ToList();
        return new Parsed(headers, mapping, suggested, mappingErrors, parsed, maxRows);
    }

    public async Task<ImportPreviewDto> PreviewAsync(Stream file, string fileName, string? mappingJson, CancellationToken ct = default)
    {
        var (_, maxRows) = await SourceAsync(false, ct);
        var p = Parse(file, fileName, mappingJson, FileImportConnector.HardMaxRows);
        var seen = new HashSet<string>();
        var dupInFile = 0;
        var preview = new List<ImportPreviewRowDto>();
        await using var conn = await _db.OpenAsync(ct);
        foreach (var r in p.Rows)
        {
            var inFile = r.Company is not null && !seen.Add(r.Company.ExternalId);
            if (inFile) dupInFile++;
            if (preview.Count >= PreviewRows) continue;
            ImportDuplicateDto? dup = null;
            if (r.Company is { } c && !inFile)
            {
                var m = await DiscoveryDeduplicator.FindAsync(conn, null, Keys(c), ct);
                if (m is not null) dup = new ImportDuplicateDto(m.EntityType, m.EntityId, m.Reason);
            }
            preview.Add(new ImportPreviewRowDto(r.Row, r.Values, r.Errors, r.Company is not null, inFile, dup));
        }
        var valid = p.Rows.Count(r => r.Company is not null);
        return new ImportPreviewDto(Path.GetFileName(fileName), p.Headers, CompanyFileImport.FieldKeys, p.Mapping, p.Suggested, p.MappingErrors, p.Rows.Count,
            valid, p.Rows.Count - valid, dupInFile, maxRows, preview);
    }

    private static DedupeKeys Keys(DiscoveredCompany c)
    {
        var domain = WebsiteAnalyzerConnector.IsCompanyDomain(c.Website) ? ContactNormalizer.ExtractDomain(c.Website) : null;
        return new DedupeKeys(DiscoverySourceCodes.FileImport, c.ExternalId, c.TaxCode, ContactNormalizer.NormalizePhone(c.Phone), domain,
            ContactNormalizer.NormalizeCompanyName(c.Name), c.Province, DiscoveryFit.NormalizeProvince(c.Province));
    }

    public async Task<ImportBatchDto> ImportAsync(Stream file, string fileName, long campaignId, string? mappingJson, bool enrichWebsite, CancellationToken ct = default)
    {
        var (settings, maxRows) = await SourceAsync(enrichWebsite, ct);
        await using (var conn = await _db.OpenAsync(ct))
            await DiscoveryCampaignService.LoadAsync(conn, campaignId, ct);
        var p = Parse(file, fileName, mappingJson, maxRows);
        if (p.MappingErrors.Count > 0)
            throw new ValidationException("The column mapping is invalid.", new Dictionary<string, string[]> { ["mapping"] = p.MappingErrors.ToArray() });
        var companies = p.Rows.Where(r => r.Company is not null).Select(r => r.Company!).ToList();
        if (companies.Count == 0) throw ValidationException.For("file", "The file has no valid rows to import.");
        var name = Path.GetFileName(fileName);

        var ctx = new SourceCallContext(DiscoverySourceCodes.FileImport, DiscoverySourceOperations.Import, name, campaignId);
        try { await _usage.EnsureCanRequestAsync(DiscoverySourceCodes.FileImport, 1, ct); }
        catch (DiscoveryQuotaException ex) { throw new BusinessRuleException(ex.DailyQuota ? "source_quota_exceeded" : "source_rate_limited", ex.Message); }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var run = await _runner.ImportCompaniesAsync(campaignId, name, companies, enrichWebsite, ct);
        await _usage.RecordAsync(ctx with { RunId = run.Id }, run.Status != "FAILED", 1, run.NewCount + run.DuplicateCount, (int)sw.ElapsedMilliseconds, null,
            run.Status == "FAILED" ? run.Message : null, settings.Secrets.Values, ct);

        var errors = p.Rows.SelectMany(r => r.Errors.Select(e => new ImportRowErrorDto(r.Row, e.Field, e.Code))).Take(500).ToList();
        long id;
        await using (var conn = await _db.OpenAsync(ct))
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO discovery.ImportBatches (CampaignId, RunId, FileName, TotalRows, ValidRows, InvalidRows, NewCount, DuplicateCount, SkippedCount, ImportedCount,
    EnrichWebsite, MappingJson, ErrorsJson, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@campaignId, @runId, @name, @total, @valid, @invalid, @new, @dup, @skipped, @imported, @enrichWebsite, @mapping, @errors, @u)", new
            {
                campaignId, runId = run.Id, name = Cut(name, 260), total = p.Rows.Count, valid = companies.Count, invalid = p.Rows.Count - companies.Count,
                @new = run.NewCount, dup = run.DuplicateCount, skipped = run.SkippedCount, imported = run.ImportedCount, enrichWebsite,
                mapping = JsonSerializer.Serialize(p.Mapping), errors = errors.Count == 0 ? null : JsonSerializer.Serialize(errors, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                u = _user.UserId
            }, cancellationToken: ct));
        _log.LogInformation("Discovery file import {File} into campaign {CampaignId} by {UserId}: rows={Rows} valid={Valid} new={New} dup={Dup}",
            name, campaignId, _user.UserId, p.Rows.Count, companies.Count, run.NewCount, run.DuplicateCount);
        return await GetAsync(id, ct);
    }

    private const string BatchSelect = @"SELECT b.Id, b.CampaignId, dc.Code AS CampaignCode, b.RunId, b.FileName, b.TotalRows, b.ValidRows, b.InvalidRows, b.NewCount,
       b.DuplicateCount, b.SkippedCount, b.ImportedCount, b.EnrichWebsite, cr.Status AS RunStatus, cr.Message AS RunMessage, b.CreatedAt, b.CreatedBy,
       u.FullName AS CreatedByName, b.ErrorsJson
FROM discovery.ImportBatches b
JOIN discovery.Campaigns dc ON dc.Id = b.CampaignId
LEFT JOIN discovery.CampaignRuns cr ON cr.Id = b.RunId
LEFT JOIN sec.Users u ON u.Id = b.CreatedBy";

    private async Task<ImportBatchDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleAsync<ImportBatchDto>(new CommandDefinition(BatchSelect + " WHERE b.Id = @id", new { id }, cancellationToken: ct));
    }

    public async Task<PagedResult<ImportBatchDto>> ListAsync(long? campaignId, PageRequest page, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) FROM discovery.ImportBatches b WHERE (@campaignId IS NULL OR b.CampaignId = @campaignId);
{BatchSelect} WHERE (@campaignId IS NULL OR b.CampaignId = @campaignId)
ORDER BY b.CreatedAt DESC, b.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;", new { campaignId, offset = page.Offset, size = page.SafePageSize }, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var items = (await grid.ReadAsync<ImportBatchDto>()).ToList();
        return new PagedResult<ImportBatchDto>(items, total, page.SafePage, page.SafePageSize);
    }

    // ------------------------------------------------------------------ file readers
    private static (IReadOnlyList<string> Headers, List<(int Row, IReadOnlyList<string> Cells)> Rows) ReadCsv(Stream file, int maxRows)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var all = CsvReader.ReadAll(reader);
        if (all.Count == 0) throw ValidationException.For("file", "The file is empty.");
        if (all.Count - 1 > maxRows * 2 + 100) throw ValidationException.For("file", $"The file contains more than {maxRows} data rows.");
        return (all[0], all.Skip(1).Select((cells, i) => (i + 2, (IReadOnlyList<string>)cells)).ToList());
    }

    private static (IReadOnlyList<string> Headers, List<(int Row, IReadOnlyList<string> Cells)> Rows) ReadXlsx(Stream file, int maxRows)
    {
        XLWorkbook wb;
        try { wb = new XLWorkbook(file); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw ValidationException.For("file", "The file is not a valid .xlsx workbook."); }
        using (wb)
        {
            var ws = wb.Worksheets.First();
            var used = ws.RangeUsed() ?? throw ValidationException.For("file", "The worksheet is empty.");
            var firstRow = used.FirstRow().RowNumber();
            var lastRow = used.LastRow().RowNumber();
            var lastCol = Math.Min(used.LastColumn().ColumnNumber(), 100);
            if (lastRow - firstRow > maxRows * 2 + 100) throw ValidationException.For("file", $"The file contains more than {maxRows} data rows.");
            string Cell(int r, int c)
            {
                var cell = ws.Cell(r, c);
                if (cell.DataType == XLDataType.Number && cell.GetDouble() is var d && d == Math.Floor(d) && Math.Abs(d) < 1e15)
                    return ((long)d).ToString(CultureInfo.InvariantCulture); // tax codes / phones stored as numbers
                return cell.GetFormattedString();
            }
            var headers = Enumerable.Range(1, lastCol).Select(c => Cell(firstRow, c)).ToList();
            var rows = new List<(int, IReadOnlyList<string>)>();
            for (var r = firstRow + 1; r <= lastRow; r++)
                rows.Add((r, Enumerable.Range(1, lastCol).Select(c => Cell(r, c)).ToList()));
            return (headers, rows);
        }
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
