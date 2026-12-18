using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Sales;

public sealed record BankStatementPreview(string FileName, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> SampleRows, int TotalRows,
    IReadOnlyDictionary<string, int> SuggestedMapping, IReadOnlyList<string> DateFormats);

public sealed record BankStatementImportResult(long ImportId, int TotalRows, int Imported, int Duplicates, int SkippedDebits, IReadOnlyList<BankStatementRowError> Errors);

public sealed class BankStatementImportDto
{
    public long Id { get; set; }
    public string FileName { get; set; } = "";
    public string? AccountNumber { get; set; }
    public int TotalRows { get; set; }
    public int ImportedCount { get; set; }
    public int DuplicateCount { get; set; }
    public int SkippedCount { get; set; }
    public int ErrorCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? CreatedByName { get; set; }
}

public sealed record BankMatchSuggestionDto(long ContractId, string ContractCode, string? ContractNumber, long CustomerId, string CustomerName,
    long PaymentScheduleId, int InstallmentNo, string InstallmentName, decimal Amount, decimal Remaining, DateTime? DueDate, int Score, IReadOnlyList<string> Reasons);

public interface IBankStatementService
{
    Task<BankStatementPreview> PreviewAsync(Stream file, string fileName, CancellationToken ct = default);
    Task<BankStatementImportResult> ImportAsync(Stream file, string fileName, BankStatementMapping mapping, string? accountNumber, CancellationToken ct = default);
    Task<PagedResult<BankStatementImportDto>> ListImportsAsync(PageRequest page, CancellationToken ct = default);
    Task<IReadOnlyList<BankMatchSuggestionDto>> SuggestAsync(long bankTransactionId, CancellationToken ct = default);
}

/// <summary>
/// Bank statement import (CSV / XLSX with a user-chosen column mapping) into <c>sales.BankTransactions</c> (Source=IMPORT, UNMATCHED) and match
/// suggestions for unmatched transfers. An uploaded file is not a verified payment source, so imported lines never confirm money by themselves:
/// matching records a PENDING_CONFIRMATION payment (<see cref="IPaymentService.MatchBankTransactionAsync"/>) that a second person confirms.
/// </summary>
public sealed class BankStatementService : IBankStatementService
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<BankStatementService> _log;

    public BankStatementService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, ILogger<BankStatementService> log)
    { _db = db; _audit = audit; _user = user; _log = log; }

    // ------------------------------ file reading ------------------------------
    private static (IReadOnlyList<string> Headers, List<(int Row, IReadOnlyList<string> Cells)> Rows) Read(byte[] content, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var (headers, rows) = ext switch
        {
            ".xlsx" => ReadXlsx(content),
            ".csv" or ".txt" => ReadCsv(content),
            _ => throw ValidationException.For("file", "Only .xlsx and .csv bank statements are supported.")
        };
        if (headers.All(string.IsNullOrWhiteSpace)) throw ValidationException.For("file", "The first row must contain the column headers.");
        if (rows.Count > BankStatementParser.MaxRows) throw ValidationException.For("file", $"The statement contains more than {BankStatementParser.MaxRows} rows.");
        return (headers, rows);
    }

    private static (IReadOnlyList<string>, List<(int, IReadOnlyList<string>)>) ReadCsv(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var all = CsvReader.ReadAll(reader);
        // skip leading blank lines (bank exports often start with an empty line)
        var start = all.FindIndex(r => r.Any(c => !string.IsNullOrWhiteSpace(c)));
        if (start < 0) throw ValidationException.For("file", "The file is empty.");
        return (all[start], all.Skip(start + 1).Select((cells, i) => (start + i + 2, (IReadOnlyList<string>)cells)).ToList());
    }

    private static (IReadOnlyList<string>, List<(int, IReadOnlyList<string>)>) ReadXlsx(byte[] content)
    {
        XLWorkbook wb;
        try { wb = new XLWorkbook(new MemoryStream(content)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw ValidationException.For("file", "The file is not a valid .xlsx workbook."); }
        using (wb)
        {
            var ws = wb.Worksheets.First();
            var used = ws.RangeUsed() ?? throw ValidationException.For("file", "The worksheet is empty.");
            int first = used.FirstRow().RowNumber(), last = used.LastRow().RowNumber(), lastCol = used.LastColumn().ColumnNumber(), firstCol = used.FirstColumn().ColumnNumber();
            if (last - first > BankStatementParser.MaxRows + 1) throw ValidationException.For("file", $"The statement contains more than {BankStatementParser.MaxRows} rows.");
            string Cell(int r, int c)
            {
                var cell = ws.Cell(r, c);
                if (cell.DataType == XLDataType.DateTime) return cell.GetDateTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
                if (cell.DataType == XLDataType.Number) return cell.GetDouble().ToString("0.##", CultureInfo.InvariantCulture);
                return cell.GetFormattedString();
            }
            var headers = Enumerable.Range(firstCol, lastCol - firstCol + 1).Select(c => Cell(first, c)).ToList();
            var rows = new List<(int, IReadOnlyList<string>)>();
            for (var r = first + 1; r <= last; r++)
                rows.Add((r, Enumerable.Range(firstCol, lastCol - firstCol + 1).Select(c => Cell(r, c)).ToList()));
            return (headers, rows);
        }
    }

    private static async Task<byte[]> ReadAllAsync(Stream file, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        if (ms.Length == 0) throw ValidationException.For("file", "The file is empty.");
        if (ms.Length > MaxFileBytes) throw ValidationException.For("file", "The file exceeds 10 MB.");
        return ms.ToArray();
    }

    public async Task<BankStatementPreview> PreviewAsync(Stream file, string fileName, CancellationToken ct = default)
    {
        var content = await ReadAllAsync(file, ct);
        var (headers, rows) = Read(content, fileName);
        return new BankStatementPreview(Path.GetFileName(fileName), headers, rows.Take(10).Select(r => r.Cells).ToList(), rows.Count,
            BankStatementParser.SuggestMapping(headers), BankStatementParser.DateFormats);
    }

    public async Task<BankStatementImportResult> ImportAsync(Stream file, string fileName, BankStatementMapping mapping, string? accountNumber, CancellationToken ct = default)
    {
        new Validator().Max("accountNumber", accountNumber, 50).ThrowIfInvalid();
        var content = await ReadAllAsync(file, ct);
        var (headers, rows) = Read(content, fileName);
        BankStatementParser.Validate(mapping, headers.Count);
        var parsed = BankStatementParser.Parse(rows, mapping);
        var sha = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        var name = Path.GetFileName(fileName);
        name = name.Length > 260 ? name[..260] : name;
        var account = string.IsNullOrWhiteSpace(accountNumber) ? null : accountNumber.Trim();

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var importId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.BankStatementImports (FileName, Sha256, AccountNumber, MappingJson, TotalRows, ImportedCount, DuplicateCount, SkippedCount, ErrorCount, ErrorsJson, CreatedBy)
OUTPUT INSERTED.Id VALUES (@name, @sha, @account, @mapping, @total, 0, 0, @skipped, @errors, @errorsJson, @userId)",
            new { name, sha, account, mapping = JsonSerializer.Serialize(mapping, SalesJson.Options), total = rows.Count, skipped = parsed.SkippedDebits,
                errors = parsed.Errors.Count, errorsJson = parsed.Errors.Count == 0 ? null : JsonSerializer.Serialize(parsed.Errors.Take(500), SalesJson.Options),
                userId = _user.UserId }, tx, cancellationToken: ct));
        int imported = 0, duplicates = 0;
        foreach (var row in parsed.Credits)
        {
            ct.ThrowIfCancellationRequested();
            var n = await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.BankTransactions (ExternalTransactionId, Amount, Currency, TransactionAt, Description, AccountNumber, ReferenceNo, PayloadJson, Status, MatchNote, Source, ImportId)
SELECT @ExternalTransactionId, @Amount, @Currency, @TransactionAt, @Description, @account, @ReferenceNo, @payload, 'UNMATCHED', @note, 'IMPORT', @importId
WHERE NOT EXISTS (SELECT 1 FROM sales.BankTransactions WITH (UPDLOCK, HOLDLOCK) WHERE ExternalTransactionId=@ExternalTransactionId)",
                new { row.ExternalTransactionId, row.Amount, row.Currency, row.TransactionAt, row.Description, account = row.AccountNumber ?? account, row.ReferenceNo,
                    payload = JsonSerializer.Serialize(new { file = name, row = row.Row, row.TransactionId }, SalesJson.Options),
                    note = $"Nhập từ sao kê {name} (dòng {row.Row})", importId }, tx, cancellationToken: ct));
            if (n == 1) imported++; else duplicates++;
        }
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.BankStatementImports SET ImportedCount=@imported, DuplicateCount=@duplicates WHERE Id=@importId",
            new { imported, duplicates, importId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "BANK_STATEMENT_IMPORTED", SalesDocumentEntityTypes.BankStatementImport, importId, null,
            new { fileName = name, sha256 = sha, account, totalRows = rows.Count, imported, duplicates, skippedDebits = parsed.SkippedDebits, errors = parsed.Errors.Count }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Bank statement {File} imported by {UserId}: rows={Rows} imported={Imported} duplicates={Duplicates} debits={Debits} errors={Errors}",
            name, _user.UserId, rows.Count, imported, duplicates, parsed.SkippedDebits, parsed.Errors.Count);
        return new BankStatementImportResult(importId, rows.Count, imported, duplicates, parsed.SkippedDebits, parsed.Errors);
    }

    public async Task<PagedResult<BankStatementImportDto>> ListImportsAsync(PageRequest page, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sales.BankStatementImports", cancellationToken: ct));
        var items = (await conn.QueryAsync<BankStatementImportDto>(new CommandDefinition(@"
SELECT i.Id, i.FileName, i.AccountNumber, i.TotalRows, i.ImportedCount, i.DuplicateCount, i.SkippedCount, i.ErrorCount, i.CreatedAt, u.FullName AS CreatedByName
FROM sales.BankStatementImports i LEFT JOIN sec.Users u ON u.Id=i.CreatedBy ORDER BY i.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            new { offset = page.Offset, size = page.SafePageSize }, cancellationToken: ct))).ToList();
        return new PagedResult<BankStatementImportDto>(items, total, page.SafePage, page.SafePageSize);
    }

    private sealed class TxRow
    {
        public long Id { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "";
        public DateTime TransactionAt { get; set; }
        public string? Description { get; set; }
        public string? ReferenceNo { get; set; }
        public string Status { get; set; } = "";
    }

    public async Task<IReadOnlyList<BankMatchSuggestionDto>> SuggestAsync(long bankTransactionId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        // same visibility as the bank transaction list: ALL scope, or linked to a contract in scope
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", bankTransactionId);
        var bt = await conn.QuerySingleOrDefaultAsync<TxRow>(new CommandDefinition(
            $"SELECT b.Id, b.Amount, b.Currency, b.TransactionAt, b.Description, b.ReferenceNo, b.Status FROM sales.BankTransactions b LEFT JOIN sales.Contracts c ON c.Id=b.ContractId WHERE b.Id=@id AND {scope}",
            p, cancellationToken: ct)) ?? throw new NotFoundException("BankTransaction", bankTransactionId);
        if (bt.Status != BankTransactionStatuses.Unmatched) return Array.Empty<BankMatchSuggestionDto>();
        var (scope2, p2) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p2.Add("currency", bt.Currency);
        var candidates = await conn.QueryAsync<BankMatchCandidate>(new CommandDefinition($@"
SELECT TOP 5000 c.Id AS ContractId, c.Code AS ContractCode, c.ContractNumber, c.CustomerId, cu.Name AS CustomerName, cu.TaxCode AS CustomerTaxCode,
       ps.Id AS PaymentScheduleId, ps.InstallmentNo, ps.Name AS InstallmentName, ps.Amount, ps.Amount - ps.PaidAmount AS Remaining, ps.DueDate, c.Currency
FROM sales.PaymentSchedules ps JOIN sales.Contracts c ON c.Id=ps.ContractId JOIN crm.Customers cu ON cu.Id=c.CustomerId
WHERE c.IsDeleted=0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND ps.Status IN ('PENDING','PARTIAL') AND c.Currency=@currency AND {scope2}
ORDER BY ps.DueDate", p2, cancellationToken: ct));
        return BankMatchScorer.Rank(bt.Amount, bt.Currency, bt.TransactionAt, $"{bt.Description} {bt.ReferenceNo}", candidates)
            .Select(s => new BankMatchSuggestionDto(s.Candidate.ContractId, s.Candidate.ContractCode, s.Candidate.ContractNumber, s.Candidate.CustomerId,
                s.Candidate.CustomerName, s.Candidate.PaymentScheduleId, s.Candidate.InstallmentNo, s.Candidate.InstallmentName, s.Candidate.Amount,
                s.Candidate.Remaining, s.Candidate.DueDate, s.Score, s.Reasons)).ToList();
    }
}
