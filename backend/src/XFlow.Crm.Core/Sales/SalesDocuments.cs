using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Core.Sales;

// Sales documents (migration 0980): quotation email + view tracking, contract e-signature requests, contract appendices,
// payment proofs and imported bank statements. Codes mirror the CHECK constraints of 0980_Sales_Documents.sql.

public static class SalesDocumentEvents
{
    /// <summary>First time the customer opens a quotation's public link (published once per quotation).</summary>
    public const string QuotationViewed = "quotation.viewed",
        /// <summary>A contract appendix was approved (second person, separation of duties).</summary>
        ContractAppendixApproved = "contract.appendix_approved",
        /// <summary>The eContract provider reports that a signer declined, the envelope expired, was cancelled or failed.</summary>
        ContractESignFailed = "contract.esign_failed",
        /// <summary>A customer sent a transfer receipt for one of their installments from the portal (entity: the contract).</summary>
        PaymentProofSubmitted = "contract.payment_proof_submitted";

    public static readonly string[] All = { QuotationViewed, ContractAppendixApproved, ContractESignFailed, PaymentProofSubmitted };
}

public static class SalesDocumentEntityTypes
{
    public const string ContractAppendix = "CONTRACT_APPENDIX", PaymentProof = "PAYMENT_PROOF", ESignRequest = "CONTRACT_ESIGN",
        BankStatementImport = "BANK_STATEMENT_IMPORT", QuotationLink = "QUOTATION_LINK";
}

/// <summary>Normalised e-signature envelope statuses. An <see cref="IESignProvider"/> maps its own statuses onto these.</summary>
public static class ESignStatuses
{
    public const string Sent = "SENT", PartiallySigned = "PARTIALLY_SIGNED", Signed = "SIGNED", Declined = "DECLINED", Expired = "EXPIRED",
        Cancelled = "CANCELLED", Failed = "FAILED";
    public static readonly string[] All = { Sent, PartiallySigned, Signed, Declined, Expired, Cancelled, Failed };
    public static readonly string[] Failures = { Declined, Expired, Cancelled, Failed };
    public static bool IsFinal(string status) => status == Signed || Failures.Contains(status);
    public static bool IsOpen(string status) => !IsFinal(status);
}

/// <summary>Roles of e-signature signers. A completed envelope signs the contract with the CUSTOMER and COMPANY signer names.</summary>
public static class ESignSignerRoles
{
    public const string Customer = "CUSTOMER", Company = "COMPANY";
    public static readonly string[] All = { Customer, Company };
}

public static class AppendixStatuses
{
    public const string Draft = "DRAFT", PendingApproval = "PENDING_APPROVAL", Approved = "APPROVED", Rejected = "REJECTED", Cancelled = "CANCELLED";
    public static readonly string[] All = { Draft, PendingApproval, Approved, Rejected, Cancelled };
    public static bool IsEditable(string status) => status is Draft or Rejected;
    /// <summary>Contracts that can receive an appendix: signed and not closed.</summary>
    public static bool ContractAccepts(string contractStatus) =>
        contractStatus is ContractStatuses.Signed or ContractStatuses.InProgress or ContractStatuses.Completed;
}

public static class PaymentProofStatuses
{
    public const string Submitted = "SUBMITTED", Recorded = "RECORDED", Rejected = "REJECTED";
    public static readonly string[] All = { Submitted, Recorded, Rejected };
}

public static class BankTransactionSources
{
    public const string Webhook = "WEBHOOK", Import = "IMPORT";
}

/// <summary>
/// Public quotation link token: <c>base64url("{linkId}.{expiresUnix}.{nonce}") + "." + base64url(HMAC-SHA256(key, payload))</c>.
/// The signature and expiry are checked before any database access; the nonce must equal the one stored (hashed) for the link,
/// so a revoked or replaced link cannot be forged from its id.
/// </summary>
public static class QuotationLinkToken
{
    public static string Create(byte[] key, long linkId, DateTime expiresAtUtc, string nonce)
    {
        var payload = Encoding.UTF8.GetBytes($"{linkId}.{new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds()}.{nonce}");
        return $"{B64(payload)}.{B64(Mac(key, payload))}";
    }

    public sealed record Parsed(long LinkId, DateTime ExpiresAtUtc, string Nonce);

    /// <summary>Returns the parsed token when the signature is valid (expiry is NOT checked here), otherwise null.</summary>
    public static Parsed? Verify(byte[] key, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 512) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        try
        {
            var payload = FromB64(parts[0]);
            if (!CryptographicOperations.FixedTimeEquals(FromB64(parts[1]), Mac(key, payload))) return null;
            var s = Encoding.UTF8.GetString(payload).Split('.');
            if (s.Length != 3 || !long.TryParse(s[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || !long.TryParse(s[1], NumberStyles.None, CultureInfo.InvariantCulture, out var exp)) return null;
            return new Parsed(id, DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime, s[2]);
        }
        catch (FormatException) { return null; }
    }

    public static string NewNonce() => B64(RandomNumberGenerator.GetBytes(18));
    public static byte[] HashNonce(string nonce) => SHA256.HashData(Encoding.UTF8.GetBytes(nonce));

    /// <summary>Viewer IP addresses are never stored in clear: HMAC(key, ip) hex.</summary>
    public static string HashIp(byte[] key, string? ip) =>
        Convert.ToHexString(Mac(key, Encoding.UTF8.GetBytes("ip|" + (ip ?? "")))).ToLowerInvariant();

    private static byte[] Mac(byte[] key, byte[] payload) { using var h = new HMACSHA256(key); return h.ComputeHash(payload); }
    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

// ------------------------------------------------------------------ bank statement import
/// <summary>Column mapping of a bank statement file: 0-based column indexes chosen by the user (null = not present).</summary>
public sealed record BankStatementMapping(int? TransactionAt, int? Amount, int? Credit, int? Debit, int? Description, int? ReferenceNo,
    int? TransactionId, int? AccountNumber, string? DateFormat, string? Currency);

public sealed record BankStatementRow(int Row, string? TransactionId, DateTime TransactionAt, decimal Amount, string Currency, string? Description,
    string? ReferenceNo, string? AccountNumber, string ExternalTransactionId);

public sealed record BankStatementRowError(int Row, string Message);

public sealed record BankStatementParseResult(IReadOnlyList<BankStatementRow> Credits, int SkippedDebits, IReadOnlyList<BankStatementRowError> Errors);

/// <summary>
/// Turns raw statement rows into incoming transfers. Only credits (money received) are kept; debits and zero rows are skipped.
/// Amount comes either from one signed "amount" column or from separate credit/debit columns. Rows without a bank transaction id
/// get a deterministic id <c>IMP-{sha256(date|amount|description|reference|account)}</c> so importing the same statement twice
/// does not create duplicates.
/// </summary>
public static partial class BankStatementParser
{
    public const int MaxRows = 5000;

    public static readonly string[] Fields = { "transactionAt", "amount", "credit", "debit", "description", "referenceNo", "transactionId", "accountNumber" };

    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["transactionAt"] = new[] { "ngay giao dich", "ngay gd", "ngay", "ngay hach toan", "thoi gian", "ngay hieu luc", "transaction date", "date", "posting date", "value date", "booking date" },
        ["amount"] = new[] { "so tien", "so tien giao dich", "amount", "transaction amount" },
        ["credit"] = new[] { "ghi co", "so tien ghi co", "co", "phat sinh co", "tien vao", "credit", "credit amount", "deposit", "deposits" },
        ["debit"] = new[] { "ghi no", "so tien ghi no", "no", "phat sinh no", "tien ra", "debit", "debit amount", "withdrawal", "withdrawals" },
        ["description"] = new[] { "noi dung", "dien giai", "mo ta", "noi dung giao dich", "noi dung chuyen khoan", "description", "details", "narrative", "remark", "remarks" },
        ["referenceNo"] = new[] { "so tham chieu", "ma tham chieu", "so but toan", "reference", "reference no", "ref", "ref no" },
        ["transactionId"] = new[] { "ma giao dich", "so giao dich", "so gd", "ma gd", "transaction id", "transaction no", "trans id", "txn id" },
        ["accountNumber"] = new[] { "so tai khoan", "tai khoan doi ung", "so tk", "tk doi ung", "account", "account number", "account no" },
    };

    /// <summary>Suggests a mapping from header names (Vietnamese/English, with or without diacritics).</summary>
    public static Dictionary<string, int> SuggestMapping(IReadOnlyList<string> headers)
    {
        var normalized = headers.Select(Crm.LeadImportParser.NormalizeHeader).ToList();
        var result = new Dictionary<string, int>();
        foreach (var (field, aliases) in Aliases)
        {
            var idx = normalized.FindIndex(h => aliases.Contains(h));
            if (idx >= 0 && !result.ContainsValue(idx)) result[field] = idx;
        }
        return result;
    }

    public static void Validate(BankStatementMapping m, int columnCount)
    {
        var errors = new Dictionary<string, string[]>();
        void Check(string name, int? v) { if (v is not null && (v < 0 || v >= columnCount)) errors[name] = new[] { $"{name} is not a column of the file." }; }
        Check("transactionAt", m.TransactionAt); Check("amount", m.Amount); Check("credit", m.Credit); Check("debit", m.Debit);
        Check("description", m.Description); Check("referenceNo", m.ReferenceNo); Check("transactionId", m.TransactionId); Check("accountNumber", m.AccountNumber);
        if (m.TransactionAt is null) errors["transactionAt"] = new[] { "Map the transaction date column." };
        if (m.Amount is null && m.Credit is null) errors["amount"] = new[] { "Map an amount column or a credit column." };
        if (m.Currency is not null && !CurrencyRegex().IsMatch(m.Currency)) errors["currency"] = new[] { "currency must be an ISO 4217 code." };
        if (m.DateFormat is not null && (m.DateFormat.Length > 30 || !DateFormats.Contains(m.DateFormat))) errors["dateFormat"] = new[] { "Unsupported date format." };
        if (errors.Count > 0) throw new ValidationException("The column mapping is not valid.", errors);
    }

    /// <summary>Date formats offered in the UI (first one wins when "auto").</summary>
    public static readonly string[] DateFormats = { "dd/MM/yyyy", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd-MM-yyyy", "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "MM/dd/yyyy", "d/M/yyyy" };

    public static BankStatementParseResult Parse(IEnumerable<(int Row, IReadOnlyList<string> Cells)> rows, BankStatementMapping m)
    {
        var credits = new List<BankStatementRow>();
        var errors = new List<BankStatementRowError>();
        var skipped = 0;
        var currency = m.Currency ?? "VND";
        foreach (var (row, cells) in rows)
        {
            string? Cell(int? i) => i is null || i >= cells.Count ? null : string.IsNullOrWhiteSpace(cells[i.Value]) ? null : cells[i.Value].Trim();
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            var dateText = Cell(m.TransactionAt);
            if (dateText is null || ParseDate(dateText, m.DateFormat) is not { } at) { errors.Add(new(row, $"Invalid date '{dateText}'.")); continue; }
            decimal amount;
            if (m.Amount is not null)
            {
                var a = ParseAmount(Cell(m.Amount));
                if (a is null) { errors.Add(new(row, $"Invalid amount '{Cell(m.Amount)}'.")); continue; }
                amount = a.Value;
            }
            else
            {
                var credit = Cell(m.Credit) is { } c ? ParseAmount(c) : 0m;
                if (credit is null) { errors.Add(new(row, $"Invalid credit amount '{Cell(m.Credit)}'.")); continue; }
                var debit = Cell(m.Debit) is { } d ? ParseAmount(d) : 0m;
                if (debit is null) { errors.Add(new(row, $"Invalid debit amount '{Cell(m.Debit)}'.")); continue; }
                amount = credit.Value != 0 ? Math.Abs(credit.Value) : -Math.Abs(debit.Value);
            }
            if (amount <= 0) { skipped++; continue; }
            if (decimal.Round(amount, 2) != amount) { errors.Add(new(row, "Amount has more than 2 decimals.")); continue; }
            var description = Truncate(Cell(m.Description), 1000);
            var reference = Truncate(Cell(m.ReferenceNo), 100);
            var account = Truncate(Cell(m.AccountNumber), 50);
            var txId = Truncate(Cell(m.TransactionId), 150);
            var external = txId is not null ? "IMP-" + txId
                : "IMP-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{at:O}|{amount.ToString(CultureInfo.InvariantCulture)}|{description}|{reference}|{account}"))).ToLowerInvariant()[..40];
            credits.Add(new BankStatementRow(row, txId, at, amount, currency, description, reference, account, external));
        }
        return new BankStatementParseResult(credits, skipped, errors);
    }

    /// <summary>Parses Vietnamese ("1.500.000", "1.500.000,50") and international ("1,500,000.50") amounts; parentheses / minus = negative.</summary>
    public static decimal? ParseAmount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().Replace(" ", "").Replace("\u00a0", "").Replace("VND", "", StringComparison.OrdinalIgnoreCase).Replace("đ", "").Replace("₫", "");
        var negative = false;
        if (s.StartsWith('(') && s.EndsWith(')')) { negative = true; s = s[1..^1]; }
        if (s.StartsWith('-')) { negative = true; s = s[1..]; }
        else if (s.StartsWith('+')) s = s[1..];
        if (s.Length == 0 || !AmountRegex().IsMatch(s)) return null;
        int lastDot = s.LastIndexOf('.'), lastComma = s.LastIndexOf(',');
        string normalized;
        if (lastDot >= 0 && lastComma >= 0)
            normalized = lastComma > lastDot ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        else if (lastComma >= 0)
            normalized = s.Count(ch => ch == ',') > 1 || s.Length - lastComma - 1 == 3 ? s.Replace(",", "") : s.Replace(',', '.');
        else if (lastDot >= 0)
            normalized = s.Count(ch => ch == '.') > 1 || s.Length - lastDot - 1 == 3 ? s.Replace(".", "") : s;
        else normalized = s;
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
        return negative ? -v : v;
    }

    /// <summary>Parses a statement date. Without a time the transfer is placed at 00:00 Vietnam time. Returned as UTC.</summary>
    public static DateTime? ParseDate(string text, string? format)
    {
        var s = text.Trim();
        var formats = format is null ? DateFormats.Concat(new[] { "d/M/yyyy H:mm:ss", "d/M/yyyy H:mm", "yyyy-MM-ddTHH:mm:ss", "dd.MM.yyyy" }).ToArray() : new[] { format };
        DateTime local;
        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)) local = d;
        else if (format is null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var oa) && oa is > 20000 and < 80000)
            local = DateTime.FromOADate(oa); // Excel serial date
        else return null;
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), VietnamTime.Zone);
    }

    private static string? Truncate(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;

    [GeneratedRegex(@"^[0-9][0-9.,]*$")]
    private static partial Regex AmountRegex();

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyRegex();
}

// ------------------------------------------------------------------ bank transaction → installment suggestions
public sealed record BankMatchCandidate(long ContractId, string ContractCode, string? ContractNumber, long CustomerId, string CustomerName, string? CustomerTaxCode,
    long PaymentScheduleId, int InstallmentNo, string InstallmentName, decimal Amount, decimal Remaining, DateTime? DueDate, string Currency);

public sealed record BankMatchSuggestion(BankMatchCandidate Candidate, int Score, IReadOnlyList<string> Reasons);

/// <summary>
/// Scores open installments against an incoming transfer: exact outstanding amount (40), exact installment amount (25), contract code or number
/// in the transfer text (40), customer tax code (25) or name (15) in the text, due date within 15 days (10). Currency must match.
/// Suggestions only: a person confirms the match, and the payment still needs a second person's confirmation.
/// </summary>
public static class BankMatchScorer
{
    public const string AmountEqualsRemaining = "AMOUNT_EQUALS_REMAINING", AmountEqualsInstallment = "AMOUNT_EQUALS_INSTALLMENT",
        ContractCodeInText = "CONTRACT_CODE_IN_TEXT", ContractNumberInText = "CONTRACT_NUMBER_IN_TEXT", TaxCodeInText = "TAX_CODE_IN_TEXT",
        CustomerNameInText = "CUSTOMER_NAME_IN_TEXT", DueDateNear = "DUE_DATE_NEAR", AmountWithinRemaining = "AMOUNT_WITHIN_REMAINING";

    public static IReadOnlyList<BankMatchSuggestion> Rank(decimal amount, string currency, DateTime transactionAtUtc, string? text,
        IEnumerable<BankMatchCandidate> candidates, int take = 10)
    {
        var codes = BankReferenceMatcher.ExtractContractCodes(text);
        var folded = Fold(text);
        var digits = Regex.Replace(text ?? "", "[^0-9]", "");
        var day = VietnamTime.ToLocal(transactionAtUtc).Date;
        var list = new List<BankMatchSuggestion>();
        foreach (var c in candidates)
        {
            if (c.Currency != currency || c.Remaining <= 0) continue;
            var reasons = new List<string>();
            var score = 0;
            if (amount == c.Remaining) { score += 40; reasons.Add(AmountEqualsRemaining); }
            else if (amount == c.Amount) { score += 25; reasons.Add(AmountEqualsInstallment); }
            else if (amount < c.Remaining) { score += 5; reasons.Add(AmountWithinRemaining); }
            if (codes.Contains(c.ContractCode)) { score += 40; reasons.Add(ContractCodeInText); }
            else if (c.ContractNumber is { Length: >= 4 } n && folded.Contains(Fold(n))) { score += 40; reasons.Add(ContractNumberInText); }
            if (c.CustomerTaxCode is { Length: >= 10 } tax && digits.Contains(Regex.Replace(tax, "[^0-9]", ""))) { score += 25; reasons.Add(TaxCodeInText); }
            else if (NameMatches(folded, c.CustomerName)) { score += 15; reasons.Add(CustomerNameInText); }
            if (c.DueDate is { } due && Math.Abs((due.Date - day).TotalDays) <= 15) { score += 10; reasons.Add(DueDateNear); }
            if (score > 5 || reasons.Contains(AmountWithinRemaining) && reasons.Count > 1) list.Add(new BankMatchSuggestion(c, score, reasons));
        }
        return list.OrderByDescending(s => s.Score).ThenBy(s => s.Candidate.DueDate ?? DateTime.MaxValue).ThenBy(s => s.Candidate.PaymentScheduleId).Take(take).ToList();
    }

    private static readonly string[] LegalWords = { "cong", "ty", "tnhh", "co", "phan", "cp", "jsc", "ltd", "company", "mtv", "thuong", "mai", "dich", "vu", "va", "tm", "dv" };

    /// <summary>The customer's distinctive name words (without legal-form words) all appear in the transfer text.</summary>
    private static bool NameMatches(string foldedText, string customerName)
    {
        var words = Fold(customerName).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2 && !LegalWords.Contains(w)).ToList();
        if (words.Count == 0) return false;
        var textWords = foldedText.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return words.All(textWords.Contains);
    }

    /// <summary>Lower-case, without diacritics, non-alphanumerics → space (bank texts are usually unaccented upper case).</summary>
    public static string Fold(string? s) =>
        Regex.Replace(Crm.LeadImportParser.NormalizeHeader(s ?? ""), "[^a-z0-9]+", " ").Trim();
}
