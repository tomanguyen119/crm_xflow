using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Sales;

/// <summary>HMAC key of public quotation links (Sales:QuotationLinkSecret, or derived from Security:DataEncryptionKey).</summary>
public sealed class QuotationLinkKey
{
    public QuotationLinkKey(IConfiguration cfg)
    {
        var explicitSecret = cfg["Sales:QuotationLinkSecret"];
        var baseKey = !string.IsNullOrWhiteSpace(explicitSecret) ? explicitSecret : cfg["Security:DataEncryptionKey"] ?? "";
        if (baseKey.Length < 16) throw new InvalidOperationException("Security:DataEncryptionKey (or Sales:QuotationLinkSecret) must be configured");
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(baseKey));
        Key = h.ComputeHash(Encoding.UTF8.GetBytes("xflow-crm/quotation-link/v1"));
    }
    public byte[] Key { get; }
}

// ------------------------------ DTOs ------------------------------
public sealed record SendQuotationEmailRequest(List<long>? ContactIds, string? TemplateCode, string? Language, string? Subject, string? Message,
    bool? AttachPdf, int? LinkValidDays);

public sealed record QuotationEmailResult(long? ContactId, string Recipient, string Status, string? BlockReason, string? Error, long? DeliveryLogId);
public sealed record SendQuotationEmailResponse(IReadOnlyList<QuotationEmailResult> Results, int SentCount, string QuotationStatus);
public sealed record CreateQuotationLinkRequest(string? Language, int? ValidDays, long? ContactId);
public sealed record QuotationLinkCreated(long Id, string Url, DateTime ExpiresAt);
public sealed record QuotationEmailTemplateDto(long Id, string Code, string Language, string Name, string? Subject);

public sealed class QuotationLinkDto
{
    public long Id { get; set; }
    public long? ContactId { get; set; }
    public string? ContactName { get; set; }
    public string? RecipientEmail { get; set; }
    public string Language { get; set; } = "vi";
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? CreatedByName { get; set; }
    public int ViewCount { get; set; }
    public DateTime? LastViewedAt { get; set; }
    public bool IsActive { get; set; }
}

public sealed class QuotationEmailDto
{
    public long Id { get; set; }
    public long? ContactId { get; set; }
    public string? ContactName { get; set; }
    public string Recipient { get; set; } = "";
    public string TemplateCode { get; set; } = "";
    public string Language { get; set; } = "";
    public string? Subject { get; set; }
    public string Status { get; set; } = "";
    public string? BlockReason { get; set; }
    public string? Error { get; set; }
    public bool AttachedPdf { get; set; }
    public long? LinkId { get; set; }
    public long? DeliveryLogId { get; set; }
    public DateTime SentAt { get; set; }
    public string? SentByName { get; set; }
}

public sealed class QuotationViewDto
{
    public long Id { get; set; }
    public long LinkId { get; set; }
    public string Kind { get; set; } = "";
    public DateTime ViewedAt { get; set; }
    public string? RecipientEmail { get; set; }
    /// <summary>First 10 hex chars of the IP HMAC: tells viewers apart without revealing the address.</summary>
    public string? Viewer { get; set; }
    public string? UserAgent { get; set; }
}

public sealed record QuotationTrackingDto(int ViewCount, int PdfDownloadCount, DateTime? FirstViewedAt, DateTime? LastViewedAt,
    IReadOnlyList<QuotationLinkDto> Links, IReadOnlyList<QuotationEmailDto> Emails, IReadOnlyList<QuotationViewDto> RecentViews);

/// <summary>What the public link shows: the quotation (internal notes excluded by the page), seller/customer and link facts.</summary>
public sealed record PublicQuotationView(QuotationDto Quotation, SalesCrmSync.PartyInfo Customer, string Language, DateTime ExpiresAt, bool IsCurrent);

public enum PublicLinkState { Ok, Invalid, Expired, Revoked }

// ------------------------------ Service ------------------------------
public interface IQuotationShareService
{
    Task<IReadOnlyList<QuotationEmailTemplateDto>> ListTemplatesAsync(CancellationToken ct = default);
    Task<SendQuotationEmailResponse> SendEmailAsync(long quotationId, SendQuotationEmailRequest r, CancellationToken ct = default);
    Task<QuotationLinkCreated> CreateLinkAsync(long quotationId, CreateQuotationLinkRequest r, CancellationToken ct = default);
    Task RevokeLinkAsync(long quotationId, long linkId, CancellationToken ct = default);
    Task<QuotationTrackingDto> GetTrackingAsync(long quotationId, CancellationToken ct = default);
    /// <summary>Public (anonymous): validates the signed token, records the view and returns what the page shows.</summary>
    Task<(PublicLinkState State, PublicQuotationView? View)> OpenPublicAsync(string? token, string kind, string? ip, string? userAgent, CancellationToken ct = default);
    Task<(PublicLinkState State, byte[]? Pdf, string? FileName)> PublicPdfAsync(string? token, string? ip, string? userAgent, CancellationToken ct = default);
}

/// <summary>
/// Sends quotations by email through the messaging pipeline (template + PDF attachment + delivery log) with one signed public link per
/// recipient, and tracks link views. The first view of a quotation notifies its owner and publishes <c>quotation.viewed</c>.
/// </summary>
public sealed class QuotationShareService : IQuotationShareService
{
    public const string TemplatePrefix = "QUOTATION", DefaultTemplate = "QUOTATION_SEND";
    public const int DefaultLinkDays = 30, MaxLinkDays = 180, MaxRecipients = 20;
    private const string PublicPath = "/api/public/quotations";

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IQuotationService _quotations;
    private readonly IQuotationPdfRenderer _pdf;
    private readonly IMessageDispatcher _messages;
    private readonly IProviderSettingsStore _settings;
    private readonly MessagingOptions _messaging;
    private readonly SalesOptions _options;
    private readonly QuotationLinkKey _key;
    private readonly INotificationWriter? _notifier;
    private readonly ILogger<QuotationShareService> _log;

    public QuotationShareService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user, IClock clock,
        IQuotationService quotations, IQuotationPdfRenderer pdf, IMessageDispatcher messages, IProviderSettingsStore settings, MessagingOptions messaging,
        SalesOptions options, QuotationLinkKey key, ILogger<QuotationShareService> log, INotificationWriter? notifier = null)
    {
        _db = db; _audit = audit; _events = events; _user = user; _clock = clock; _quotations = quotations; _pdf = pdf; _messages = messages;
        _settings = settings; _messaging = messaging; _options = options; _key = key; _log = log; _notifier = notifier;
    }

    public async Task<IReadOnlyList<QuotationEmailTemplateDto>> ListTemplatesAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<QuotationEmailTemplateDto>(new CommandDefinition(@"
SELECT Id, Code, Language, Name, Subject FROM mkt.MessageTemplates
WHERE Channel='EMAIL' AND Purpose='TRANSACTIONAL' AND IsActive=1 AND IsDeleted=0 AND Code LIKE @prefix
ORDER BY CASE WHEN Code=@def THEN 0 ELSE 1 END, Code, Language", new { prefix = TemplatePrefix + "%", def = DefaultTemplate }, cancellationToken: ct))).ToList();
    }

    private static bool CanShare(string status) => status is QuotationStatuses.Approved or QuotationStatuses.Sent or QuotationStatuses.Accepted;

    private void EnsureShareable(QuotationDto q)
    {
        if (!CanShare(q.Status))
            throw new BusinessRuleException("quotation_not_shareable", $"Only approved, sent or accepted quotations can be sent to the customer (current: {q.Status}).");
        if (q.ValidUntil is not null && q.ValidUntil.Value.Date < VietnamTime.Today(_clock))
            throw new BusinessRuleException("quotation_expired", "The quotation validity date has passed; create a new version.");
    }

    private async Task<string> PublicBaseUrlAsync(CancellationToken ct)
    {
        var url = _messaging.PublicBaseUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            var s = await _settings.GetAsync(ProviderSchemas.Email, ct);
            url = s["publicBaseUrl"];
        }
        if (string.IsNullOrWhiteSpace(url))
            throw new BusinessRuleException("public_base_url_missing",
                "The public address of the CRM is not configured (Messaging > Providers > Email: publicBaseUrl, or Messaging:PublicBaseUrl).");
        return url.TrimEnd('/');
    }

    private sealed class ContactRow { public long Id { get; set; } public long CustomerId { get; set; } public string FullName { get; set; } = ""; public string? Email { get; set; } }

    private async Task<(long Id, string Token, DateTime ExpiresAt)> CreateLinkRowAsync(IDbConnection conn, IDbTransaction tx, long quotationId, string language,
        long? contactId, string? recipient, int days, CancellationToken ct)
    {
        var expires = _clock.UtcNow.AddDays(days);
        expires = new DateTime(expires.Ticks - expires.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var nonce = QuotationLinkToken.NewNonce();
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.QuotationShareLinks (QuotationId, NonceHash, Language, ContactId, RecipientEmail, ExpiresAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@quotationId, @hash, @language, @contactId, @recipient, @expires, @userId)",
            new { quotationId, hash = QuotationLinkToken.HashNonce(nonce), language, contactId, recipient, expires, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "QUOTATION_LINK_CREATED", SalesEntityTypes.Quotation, quotationId, null,
            new { linkId = id, contactId, recipient, language, expiresAt = expires }, ct);
        return (id, QuotationLinkToken.Create(_key.Key, id, expires, nonce), expires);
    }

    private static string NormalizeLanguage(string? lang) => lang == "en" ? "en" : "vi";

    public async Task<QuotationLinkCreated> CreateLinkAsync(long quotationId, CreateQuotationLinkRequest r, CancellationToken ct = default)
    {
        new Validator().When(r.ValidDays is < 1 or > MaxLinkDays, "validDays", $"validDays must be within 1..{MaxLinkDays}.")
            .OneOf("language", r.Language, new[] { "vi", "en" }, required: false).ThrowIfInvalid();
        var baseUrl = await PublicBaseUrlAsync(ct);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var q = await _quotations.LoadAsync(conn, tx, quotationId, true, ct);
        EnsureShareable(q);
        string? email = null;
        if (r.ContactId is not null)
        {
            var c = await conn.QuerySingleOrDefaultAsync<ContactRow>(new CommandDefinition(
                "SELECT Id, CustomerId, FullName, Email FROM crm.Contacts WHERE Id=@ContactId AND IsDeleted=0", new { r.ContactId }, tx, cancellationToken: ct));
            if (c is null || c.CustomerId != q.CustomerId) throw ValidationException.For("contactId", "The contact does not belong to the quotation's customer.");
            email = c.Email;
        }
        var link = await CreateLinkRowAsync(conn, tx, q.Id, NormalizeLanguage(r.Language), r.ContactId, email, r.ValidDays ?? DefaultLinkDays, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Public link {LinkId} for quotation {QuotationId} created by {UserId}", link.Id, q.Id, _user.UserId);
        return new QuotationLinkCreated(link.Id, $"{baseUrl}{PublicPath}/view?t={Uri.EscapeDataString(link.Token)}", link.ExpiresAt);
    }

    public async Task RevokeLinkAsync(long quotationId, long linkId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var q = await _quotations.LoadAsync(conn, tx, quotationId, false, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.QuotationShareLinks SET RevokedAt=SYSUTCDATETIME(), RevokedBy=@userId WHERE Id=@linkId AND QuotationId=@qid AND RevokedAt IS NULL",
            new { linkId, qid = q.Id, userId = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0)
        {
            var exists = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sales.QuotationShareLinks WHERE Id=@linkId AND QuotationId=@qid", new { linkId, qid = q.Id }, tx, cancellationToken: ct));
            if (exists == 0) throw new NotFoundException("QuotationLink", linkId);
        }
        else await _audit.WriteAsync(conn, tx, "QUOTATION_LINK_REVOKED", SalesEntityTypes.Quotation, q.Id, null, new { linkId }, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<SendQuotationEmailResponse> SendEmailAsync(long quotationId, SendQuotationEmailRequest r, CancellationToken ct = default)
    {
        var contactIds = (r.ContactIds ?? new List<long>()).Distinct().ToList();
        var templateCode = string.IsNullOrWhiteSpace(r.TemplateCode) ? DefaultTemplate : r.TemplateCode.Trim().ToUpperInvariant();
        new Validator()
            .When(contactIds.Count == 0, "contactIds", "Choose at least one recipient contact.")
            .When(contactIds.Count > MaxRecipients, "contactIds", $"At most {MaxRecipients} recipients per send.")
            .When(!templateCode.StartsWith(TemplatePrefix, StringComparison.Ordinal), "templateCode", $"Choose a quotation email template (code starting with {TemplatePrefix}).")
            .OneOf("language", r.Language, new[] { "vi", "en" }, required: false)
            .Max("subject", r.Subject, 300).Max("message", r.Message, 2000)
            .When(r.LinkValidDays is < 1 or > MaxLinkDays, "linkValidDays", $"linkValidDays must be within 1..{MaxLinkDays}.")
            .ThrowIfInvalid();
        var language = NormalizeLanguage(r.Language);
        var baseUrl = await PublicBaseUrlAsync(ct);

        QuotationDto q;
        List<ContactRow> contacts;
        string senderName;
        await using (var conn = await _db.OpenAsync(ct))
        {
            q = await _quotations.LoadAsync(conn, null, quotationId, false, ct);
            EnsureShareable(q);
            contacts = (await conn.QueryAsync<ContactRow>(new CommandDefinition(
                "SELECT Id, CustomerId, FullName, Email FROM crm.Contacts WHERE Id IN @contactIds AND IsDeleted=0", new { contactIds }, cancellationToken: ct))).ToList();
            var foreign = contactIds.Where(id => contacts.All(c => c.Id != id || c.CustomerId != q.CustomerId)).ToList();
            if (foreign.Count > 0) throw ValidationException.For("contactIds", $"Contacts {string.Join(", ", foreign)} do not belong to the quotation's customer.");
            var noEmail = contacts.Where(c => string.IsNullOrWhiteSpace(c.Email)).Select(c => c.FullName).ToList();
            if (noEmail.Count > 0) throw ValidationException.For("contactIds", $"These contacts have no email address: {string.Join(", ", noEmail)}.");
            var templateExists = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(*) FROM mkt.MessageTemplates WHERE Code=@templateCode AND Channel='EMAIL' AND Purpose='TRANSACTIONAL' AND IsActive=1 AND IsDeleted=0",
                new { templateCode }, cancellationToken: ct));
            if (templateExists == 0) throw ValidationException.For("templateCode", $"Email template {templateCode} does not exist or is inactive.");
            senderName = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT FullName FROM sec.Users WHERE Id=@UserId", new { _user.UserId }, cancellationToken: ct))
                         ?? _user.DisplayName ?? "";
        }

        var attachPdf = r.AttachPdf ?? true;
        IReadOnlyList<EmailAttachment>? attachments = null;
        if (attachPdf)
        {
            var (pdf, fileName) = await _quotations.RenderPdfAsync(q.Id, language, ct);
            attachments = new[] { new EmailAttachment(fileName, "application/pdf", pdf) };
        }

        var results = new List<QuotationEmailResult>();
        var company = string.IsNullOrWhiteSpace(_options.CompanyName) ? "xFlow AI" : _options.CompanyName;
        foreach (var contact in contacts.OrderBy(c => contactIds.IndexOf(c.Id)))
        {
            (long Id, string Token, DateTime ExpiresAt) link;
            await using (var conn = await _db.OpenAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                link = await CreateLinkRowAsync(conn, tx, q.Id, language, contact.Id, contact.Email, r.LinkValidDays ?? DefaultLinkDays, ct);
                await tx.CommitAsync(ct);
            }
            var viewUrl = $"{baseUrl}{PublicPath}/view?t={Uri.EscapeDataString(link.Token)}";
            var ctx = new Dictionary<string, object?>
            {
                ["contactName"] = contact.FullName, ["customerName"] = q.CustomerName, ["quotationCode"] = q.Code, ["quotationTitle"] = q.Title,
                ["totalAmount"] = $"{QuotationPdfRenderer.FormatMoney(q.TotalAmount, q.Currency, language)} {q.Currency}",
                ["validUntil"] = q.ValidUntil?.ToString("dd/MM/yyyy") ?? "—", ["viewUrl"] = viewUrl,
                ["linkExpiresAt"] = VietnamTime.ToLocal(link.ExpiresAt).ToString("dd/MM/yyyy"), ["message"] = r.Message?.Trim() ?? "",
                ["senderName"] = senderName, ["companyName"] = company,
                ["quotation"] = new Dictionary<string, object?> { ["code"] = q.Code, ["title"] = q.Title, ["versionNo"] = q.VersionNo, ["currency"] = q.Currency, ["totalAmount"] = q.TotalAmount },
                ["contact"] = new Dictionary<string, object?> { ["fullName"] = contact.FullName, ["email"] = contact.Email },
            };
            var send = await _messages.SendAsync(new OutboundMessage(Channels.Email, MessagePurposes.Transactional, contact.Email!, templateCode, language, ctx,
                SalesEntityTypes.Quotation, q.Id, SubjectOverride: string.IsNullOrWhiteSpace(r.Subject) ? null : r.Subject.Trim()),
                new SendOptions(Attachments: attachments), ct);

            await using (var conn = await _db.OpenAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                var subject = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Subject FROM mkt.MessageDeliveryLogs WHERE Id=@DeliveryLogId",
                    new { send.DeliveryLogId }, tx, cancellationToken: ct));
                var emailId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.QuotationEmails (QuotationId, ContactId, Recipient, TemplateCode, Language, Subject, LinkId, DeliveryLogId, Status, BlockReason, Error, AttachedPdf, SentBy)
OUTPUT INSERTED.Id VALUES (@qid, @cid, @email, @templateCode, @language, @subject, @linkId, @logId, @Status, @BlockReason, @error, @attachPdf, @userId)",
                    new { qid = q.Id, cid = contact.Id, email = contact.Email, templateCode, language, subject, linkId = link.Id, logId = send.DeliveryLogId == 0 ? (long?)null : send.DeliveryLogId,
                        send.Status, send.BlockReason, error = send.Error is { Length: > 2000 } e ? e[..2000] : send.Error, attachPdf, userId = _user.UserId }, tx, cancellationToken: ct));
                if (send.Status != DeliveryStatuses.Sent)
                    await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.QuotationShareLinks SET RevokedAt=SYSUTCDATETIME(), RevokedBy=@userId WHERE Id=@id",
                        new { id = link.Id, userId = _user.UserId }, tx, cancellationToken: ct));
                await _audit.WriteAsync(conn, tx, "QUOTATION_EMAILED", SalesEntityTypes.Quotation, q.Id, null,
                    new { emailId, contactId = contact.Id, recipient = contact.Email, templateCode, language, send.Status, send.BlockReason, send.DeliveryLogId, attachPdf }, ct);
                await tx.CommitAsync(ct);
            }
            results.Add(new QuotationEmailResult(contact.Id, contact.Email!, send.Status, send.BlockReason, send.Error, send.DeliveryLogId == 0 ? null : send.DeliveryLogId));
        }

        var sent = results.Count(x => x.Status == DeliveryStatuses.Sent);
        var status = q.Status;
        if (sent > 0 && q.Status == QuotationStatuses.Approved)
            status = (await _quotations.SendAsync(q.Id, ct)).Status; // APPROVED → SENT (opportunity → QUOTE_SENT, quotation.sent)
        _log.LogInformation("Quotation {QuotationId} emailed by {UserId}: {Sent}/{Total} sent", q.Id, _user.UserId, sent, results.Count);
        return new SendQuotationEmailResponse(results, sent, status);
    }

    public async Task<QuotationTrackingDto> GetTrackingAsync(long quotationId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var q = await _quotations.LoadAsync(conn, null, quotationId, false, ct);
        var totals = await conn.QuerySingleAsync<(int Views, int Pdfs, DateTime? First, DateTime? Last)>(new CommandDefinition(@"
SELECT COALESCE(SUM(CASE WHEN Kind='VIEW' THEN 1 ELSE 0 END),0), COALESCE(SUM(CASE WHEN Kind='PDF' THEN 1 ELSE 0 END),0),
       MIN(CASE WHEN Kind='VIEW' THEN ViewedAt END), MAX(CASE WHEN Kind='VIEW' THEN ViewedAt END)
FROM sales.QuotationViews WHERE QuotationId=@id", new { id = q.Id }, cancellationToken: ct));
        var now = _clock.UtcNow;
        var links = (await conn.QueryAsync<QuotationLinkDto>(new CommandDefinition(@"
SELECT l.Id, l.ContactId, c.FullName AS ContactName, l.RecipientEmail, l.Language, l.ExpiresAt, l.RevokedAt, l.CreatedAt, u.FullName AS CreatedByName,
       (SELECT COUNT(*) FROM sales.QuotationViews v WHERE v.LinkId=l.Id AND v.Kind='VIEW') AS ViewCount,
       (SELECT MAX(v.ViewedAt) FROM sales.QuotationViews v WHERE v.LinkId=l.Id) AS LastViewedAt,
       CAST(CASE WHEN l.RevokedAt IS NULL AND l.ExpiresAt > @now THEN 1 ELSE 0 END AS BIT) AS IsActive
FROM sales.QuotationShareLinks l LEFT JOIN crm.Contacts c ON c.Id=l.ContactId LEFT JOIN sec.Users u ON u.Id=l.CreatedBy
WHERE l.QuotationId=@id ORDER BY l.Id DESC", new { id = q.Id, now }, cancellationToken: ct))).ToList();
        var emails = (await conn.QueryAsync<QuotationEmailDto>(new CommandDefinition(@"
SELECT e.Id, e.ContactId, c.FullName AS ContactName, e.Recipient, e.TemplateCode, e.Language, e.Subject, e.Status, e.BlockReason, e.Error, e.AttachedPdf,
       e.LinkId, e.DeliveryLogId, e.SentAt, u.FullName AS SentByName
FROM sales.QuotationEmails e LEFT JOIN crm.Contacts c ON c.Id=e.ContactId LEFT JOIN sec.Users u ON u.Id=e.SentBy
WHERE e.QuotationId=@id ORDER BY e.Id DESC", new { id = q.Id }, cancellationToken: ct))).ToList();
        var views = (await conn.QueryAsync<QuotationViewDto>(new CommandDefinition(@"
SELECT TOP 50 v.Id, v.LinkId, v.Kind, v.ViewedAt, l.RecipientEmail, LEFT(v.IpHash, 10) AS Viewer, v.UserAgent
FROM sales.QuotationViews v JOIN sales.QuotationShareLinks l ON l.Id=v.LinkId WHERE v.QuotationId=@id ORDER BY v.Id DESC", new { id = q.Id }, cancellationToken: ct))).ToList();
        return new QuotationTrackingDto(totals.Views, totals.Pdfs, totals.First, totals.Last, links, emails, views);
    }

    // ------------------------------ public link ------------------------------
    private sealed class LinkRow
    {
        public long Id { get; set; }
        public long QuotationId { get; set; }
        public byte[] NonceHash { get; set; } = Array.Empty<byte>();
        public string Language { get; set; } = "vi";
        public long? ContactId { get; set; }
        public string? RecipientEmail { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? RevokedAt { get; set; }
    }

    private async Task<(PublicLinkState, LinkRow?)> ResolveAsync(IDbConnection conn, string? token, CancellationToken ct)
    {
        var parsed = QuotationLinkToken.Verify(_key.Key, token);
        if (parsed is null) return (PublicLinkState.Invalid, null);
        if (parsed.ExpiresAtUtc <= _clock.UtcNow) return (PublicLinkState.Expired, null);
        var link = await conn.QuerySingleOrDefaultAsync<LinkRow>(new CommandDefinition(
            "SELECT Id, QuotationId, NonceHash, Language, ContactId, RecipientEmail, ExpiresAt, RevokedAt FROM sales.QuotationShareLinks WHERE Id=@LinkId",
            new { parsed.LinkId }, cancellationToken: ct));
        if (link is null || !CryptographicOperations.FixedTimeEquals(link.NonceHash, QuotationLinkToken.HashNonce(parsed.Nonce))) return (PublicLinkState.Invalid, null);
        if (link.RevokedAt is not null) return (PublicLinkState.Revoked, null);
        if (link.ExpiresAt <= _clock.UtcNow) return (PublicLinkState.Expired, null);
        return (PublicLinkState.Ok, link);
    }

    private async Task RecordViewAsync(Microsoft.Data.SqlClient.SqlConnection conn, LinkRow link, QuotationDto q, string kind, string? ip, string? userAgent,
        CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        // serialise views of one quotation so exactly one request sees "first view"
        await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.Quotations WITH (UPDLOCK, ROWLOCK) WHERE Id=@Id", new { q.Id }, tx, cancellationToken: ct));
        var earlier = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sales.QuotationViews WHERE QuotationId=@Id AND Kind='VIEW'", new { q.Id }, tx, cancellationToken: ct));
        var ua = string.IsNullOrWhiteSpace(userAgent) ? null : userAgent.Length > 500 ? userAgent[..500] : userAgent;
        var viewedAt = _clock.UtcNow;
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.QuotationViews (QuotationId, LinkId, Kind, ViewedAt, IpHash, UserAgent) VALUES (@qid, @linkId, @kind, @viewedAt, @ipHash, @ua)",
            new { qid = q.Id, linkId = link.Id, kind, viewedAt, ipHash = QuotationLinkToken.HashIp(_key.Key, ip), ua }, tx, cancellationToken: ct));
        if (kind == "VIEW" && earlier == 0)
        {
            var customer = await SalesCrmSync.LoadCustomerAsync(conn, tx, q.CustomerId, ct);
            var contactName = link.ContactId is null ? null : await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT FullName FROM crm.Contacts WHERE Id=@ContactId", new { link.ContactId }, tx, cancellationToken: ct));
            await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesDocumentEvents.QuotationViewed, SalesEntityTypes.Quotation, q.Id, new
            {
                quotation = new { id = q.Id, code = q.Code, title = q.Title, status = q.Status, versionNo = q.VersionNo, currency = q.Currency, totalAmount = q.TotalAmount,
                    validUntil = q.ValidUntil, ownerUserId = q.OwnerUserId, opportunityId = q.OpportunityId },
                customer = new { id = customer.CustomerId, code = customer.CustomerCode, name = customer.CustomerName, email = customer.CustomerEmail },
                contact = link.ContactId is null ? null : new { id = link.ContactId, fullName = contactName, email = link.RecipientEmail },
                view = new { linkId = link.Id, viewedAt, recipientEmail = link.RecipientEmail },
                quotationCode = q.Code, customerName = customer.CustomerName
            }), ct);
            if (q.OwnerUserId is not null && _notifier is not null)
                await _notifier.NotifyAsync(conn, tx, q.OwnerUserId.Value, "QUOTATION_VIEWED",
                    $"Khách hàng đã mở báo giá {q.Code}",
                    $"{customer.CustomerName}{(link.RecipientEmail is null ? "" : $" ({link.RecipientEmail})")} đã mở xem báo giá \"{q.Title}\" lần đầu.",
                    $"/quotations/{q.Id}", SalesEntityTypes.Quotation, q.Id, ct);
            _log.LogInformation("Quotation {QuotationId} viewed for the first time through link {LinkId}", q.Id, link.Id);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<(PublicLinkState State, PublicQuotationView? View)> OpenPublicAsync(string? token, string kind, string? ip, string? userAgent,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (state, link) = await ResolveAsync(conn, token, ct);
        if (state != PublicLinkState.Ok) { _log.LogInformation("Public quotation link refused: {State}", state); return (state, null); }
        QuotationDto q;
        try { q = await QuotationService.LoadUnscopedAsync(conn, null, link!.QuotationId, false, ct); }
        catch (NotFoundException) { return (PublicLinkState.Invalid, null); }
        await RecordViewAsync(conn, link, q, kind, ip, userAgent, ct);
        var customer = await SalesCrmSync.LoadCustomerAsync(conn, null, q.CustomerId, ct);
        var current = q.Status is QuotationStatuses.Approved or QuotationStatuses.Sent or QuotationStatuses.Accepted
                      && (q.ValidUntil is null || q.ValidUntil.Value.Date >= VietnamTime.Today(_clock));
        return (PublicLinkState.Ok, new PublicQuotationView(q, customer, link.Language, link.ExpiresAt, current));
    }

    public async Task<(PublicLinkState State, byte[]? Pdf, string? FileName)> PublicPdfAsync(string? token, string? ip, string? userAgent, CancellationToken ct = default)
    {
        var (state, view) = await OpenPublicAsync(token, "PDF", ip, userAgent, ct);
        if (state != PublicLinkState.Ok) return (state, null, null);
        var bytes = _pdf.Render(view!.Quotation, view.Customer, view.Language);
        return (state, bytes, $"{view.Quotation.Code}-v{view.Quotation.VersionNo}.pdf");
    }
}
