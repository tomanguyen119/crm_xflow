using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Email;

public sealed class EmailPlatformOptions
{
    /// <summary>Marketing email (campaigns, marketing workflows) is blocked unless the default sending domain is VERIFIED.</summary>
    public bool RequireVerifiedDomainForMarketing { get; set; } = true;
    /// <summary>Optional comma-separated DNS server IPs used for domain verification (default: the host's resolvers).</summary>
    public string? DnsServers { get; set; }
    /// <summary>Largest accepted provider webhook body.</summary>
    public int WebhookMaxBodyBytes { get; set; } = 2 * 1024 * 1024;
    /// <summary>Accepted clock skew of signed webhook timestamps (SendGrid, Mailgun), in minutes.</summary>
    public int WebhookToleranceMinutes { get; set; } = 15;
}

public static class DomainStatuses
{
    public const string Pending = "PENDING", Verified = "VERIFIED", Failed = "FAILED";
}

public static class DnsMatchModes
{
    public const string Exact = "EXACT", SpfInclude = "SPF_INCLUDE", Prefix = "PREFIX", DkimKey = "DKIM_KEY";
}

public sealed record SenderRoute(string Provider, string? FromEmail, string? FromName, string? ReplyTo, long? DomainId);

/// <summary>Sender resolution used when sending (default sending domain, provider per domain) and the marketing domain policy.</summary>
public sealed class SendingDomainStore
{
    private readonly IDbConnectionFactory _db;
    private readonly EmailPlatformOptions _opt;
    public SendingDomainStore(IDbConnectionFactory db, EmailPlatformOptions opt) { _db = db; _opt = opt; }

    private sealed record Row(long Id, string Domain, string Provider, string FromEmail, string? FromName, string? ReplyTo, string Status);

    /// <summary>
    /// Explicit sender → the sending domain registered for its domain (provider, default name / reply-to), SMTP when none is registered.
    /// No sender → the default sending domain; none → SMTP with the SMTP settings' sender.
    /// </summary>
    public async Task<SenderRoute> ResolveAsync(string? fromEmail, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        if (!string.IsNullOrWhiteSpace(fromEmail))
        {
            var domain = fromEmail[(fromEmail.IndexOf('@') + 1)..].ToLowerInvariant();
            var r = await c.QueryFirstOrDefaultAsync<Row>(new CommandDefinition(
                "SELECT Id, Domain, Provider, FromEmail, FromName, ReplyTo, Status FROM mkt.EmailSendingDomains WHERE Domain=@domain AND IsDeleted=0",
                new { domain }, cancellationToken: ct));
            return r is null ? new SenderRoute(EmailProviders.Smtp, fromEmail, null, null, null) : new SenderRoute(r.Provider, fromEmail, r.FromName, r.ReplyTo, r.Id);
        }
        var d = await DefaultAsync(c, ct);
        return d is null ? new SenderRoute(EmailProviders.Smtp, null, null, null, null) : new SenderRoute(d.Provider, d.FromEmail, d.FromName, d.ReplyTo, d.Id);
    }

    private static Task<Row?> DefaultAsync(SqlConnection c, CancellationToken ct) =>
        c.QueryFirstOrDefaultAsync<Row>(new CommandDefinition(
            "SELECT Id, Domain, Provider, FromEmail, FromName, ReplyTo, Status FROM mkt.EmailSendingDomains WHERE IsDefault=1 AND IsDeleted=0", cancellationToken: ct));

    /// <summary>Null when marketing email may be sent; otherwise why the sender domain blocks it.</summary>
    public async Task<string?> MarketingBlockAsync(CancellationToken ct)
    {
        if (!_opt.RequireVerifiedDomainForMarketing) return null;
        await using var c = await _db.OpenAsync(ct);
        var d = await DefaultAsync(c, ct);
        if (d is null) return "No default sending domain: register and verify a sending domain (Email platform > Sending domains) before sending marketing email.";
        return d.Status == DomainStatuses.Verified ? null : $"The default sending domain {d.Domain} is not verified (status {d.Status}). Publish its DNS records and run the check.";
    }
}

// ------------------------------------------------------------------ admin DTOs
public sealed class SendingDomainInput
{
    public string? Domain { get; set; }
    public string? Provider { get; set; }
    public string? FromEmail { get; set; }
    public string? FromName { get; set; }
    public string? ReplyTo { get; set; }
    public string? SpfInclude { get; set; }
    public string? DkimSelector { get; set; }
    public bool? IsDefault { get; set; }
}

public sealed record DnsRecordItem(long Id, string Purpose, string RecordType, string Host, string Value, string MatchMode, bool IsRequired, string Source,
    string Status, string? FoundValue, DateTime? CheckedAt);

public sealed record SendingDomainItem(long Id, string Domain, string Provider, string FromEmail, string? FromName, string? ReplyTo, bool IsDefault,
    string? SpfInclude, string? DkimSelector, string Status, string? ProviderDomainId, DateTime? ProviderSyncedAt, DateTime? LastCheckedAt,
    DateTime? VerifiedAt, string? LastError, DateTime CreatedAt, bool ProviderConfigured, IReadOnlyList<DnsRecordItem> Records);

public sealed class DomainTestSendInput
{
    public string? Recipient { get; set; }
}

/// <summary>Sending domains: registration, required DNS records, provider sync, live DNS verification, default sender, test send.</summary>
public sealed class SendingDomainService
{
    private static readonly Regex DomainRegex = new(@"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$", RegexOptions.Compiled);
    private static readonly Regex SelectorRegex = new(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$", RegexOptions.Compiled);
    private static readonly Regex SpfMechanismRegex = new(@"^(include:[a-z0-9._-]+\.[a-z]{2,63}|ip4:[0-9]{1,3}(\.[0-9]{1,3}){3}(/[0-9]{1,2})?|ip6:[0-9a-f:]+(/[0-9]{1,3})?|a|mx|a:[a-z0-9.-]+|mx:[a-z0-9.-]+)$", RegexOptions.Compiled);

    /// <summary>SPF mechanism each API provider documents for its sending servers.</summary>
    public static string? ProviderSpfInclude(string provider) => provider switch
    {
        EmailProviders.SendGrid => "include:sendgrid.net",
        EmailProviders.Ses => "include:amazonses.com",
        EmailProviders.Mailgun => "include:mailgun.org",
        _ => null
    };

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IDnsLookup _dns;
    private readonly IProviderSettingsStore _settings;
    private readonly IEnumerable<IEmailApiProvider> _apis;
    private readonly IEmailProvider _email;
    private readonly ILogger<SendingDomainService> _log;

    public SendingDomainService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, IClock clock, IDnsLookup dns, IProviderSettingsStore settings,
        IEnumerable<IEmailApiProvider> apis, IEmailProvider email, ILogger<SendingDomainService> log)
    {
        _db = db; _audit = audit; _user = user; _clock = clock; _dns = dns; _settings = settings; _apis = apis; _email = email; _log = log;
    }

    private IEmailApiProvider? Api(string provider) => _apis.FirstOrDefault(a => a.Code == provider);

    private sealed record DomainRow(long Id, string Domain, string Provider, string FromEmail, string? FromName, string? ReplyTo, bool IsDefault,
        string? SpfInclude, string? DkimSelector, string Status, string? ProviderDomainId, DateTime? ProviderSyncedAt, DateTime? LastCheckedAt,
        DateTime? VerifiedAt, string? LastError, DateTime CreatedAt);

    private sealed record RecordRow(long Id, string Purpose, string RecordType, string Host, string ExpectedValue, string MatchMode, bool IsRequired,
        string Source, string Status, string? FoundValue, DateTime? CheckedAt);

    private const string DomainSelect = @"SELECT Id, Domain, Provider, FromEmail, FromName, ReplyTo, IsDefault, SpfInclude, DkimSelector, Status, ProviderDomainId,
    ProviderSyncedAt, LastCheckedAt, VerifiedAt, LastError, CreatedAt FROM mkt.EmailSendingDomains";

    public async Task<IReadOnlyList<SendingDomainItem>> ListAsync(CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<DomainRow>(new CommandDefinition($"{DomainSelect} WHERE IsDeleted=0 ORDER BY IsDefault DESC, Domain", cancellationToken: ct))).ToList();
        var list = new List<SendingDomainItem>();
        foreach (var r in rows) list.Add(await ToItemAsync(c, null, r, ct));
        return list;
    }

    public async Task<SendingDomainItem> GetAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        return await ToItemAsync(c, null, await LoadAsync(c, null, id, ct), ct);
    }

    private static async Task<DomainRow> LoadAsync(SqlConnection c, SqlTransaction? tx, long id, CancellationToken ct) =>
        await c.QueryFirstOrDefaultAsync<DomainRow>(new CommandDefinition($"{DomainSelect} WHERE Id=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("SendingDomain", id);

    private async Task<SendingDomainItem> ToItemAsync(SqlConnection c, SqlTransaction? tx, DomainRow r, CancellationToken ct)
    {
        var records = (await c.QueryAsync<RecordRow>(new CommandDefinition(@"SELECT Id, Purpose, RecordType, Host, ExpectedValue, MatchMode, IsRequired, Source, Status,
    FoundValue, CheckedAt FROM mkt.EmailDomainDnsRecords WHERE DomainId=@id ORDER BY SortOrder, Id", new { id = r.Id }, tx, cancellationToken: ct)))
            .Select(x => new DnsRecordItem(x.Id, x.Purpose, x.RecordType, x.Host, PublishValue(x.MatchMode, x.ExpectedValue), x.MatchMode, x.IsRequired, x.Source,
                x.Status, x.FoundValue, x.CheckedAt)).ToList();
        var schema = ProviderSchemas.ForEmailProvider(r.Provider)!;
        var configured = schema.IsConfigured(await _settings.GetAsync(schema, ct));
        return new SendingDomainItem(r.Id, r.Domain, r.Provider, r.FromEmail, r.FromName, r.ReplyTo, r.IsDefault, r.SpfInclude, r.DkimSelector, r.Status,
            r.ProviderDomainId, r.ProviderSyncedAt, r.LastCheckedAt, r.VerifiedAt, r.LastError, r.CreatedAt, configured, records);
    }

    /// <summary>The value to publish: an SPF mechanism is shown as a complete SPF record (merge it into an existing one).</summary>
    public static string PublishValue(string matchMode, string expected) => matchMode == DnsMatchModes.SpfInclude ? $"v=spf1 {expected} ~all" : expected;

    // ------------------------------------------------------------------ create / update / delete
    private sealed record Valid(string Domain, string Provider, string FromEmail, string? FromName, string? ReplyTo, string? SpfInclude, string? DkimSelector);

    private static Valid Validate(SendingDomainInput i, string? fixedDomain)
    {
        var e = new Dictionary<string, string[]>();
        var domain = fixedDomain ?? i.Domain?.Trim().TrimEnd('.').ToLowerInvariant() ?? "";
        if (fixedDomain is null && !DomainRegex.IsMatch(domain)) e["domain"] = new[] { "Enter a domain name such as mail.example.com" };
        var provider = (i.Provider ?? "").Trim().ToUpperInvariant();
        if (!EmailProviders.All.Contains(provider)) e["provider"] = new[] { "Provider must be SMTP, SENDGRID, SES or MAILGUN" };
        var from = RecipientNormalizer.NormalizeEmail(i.FromEmail ?? "");
        if (from is null) e["fromEmail"] = new[] { "Invalid sender email" };
        else if (!from.EndsWith("@" + domain, StringComparison.Ordinal)) e["fromEmail"] = new[] { $"The sender address must belong to {domain}" };
        string? replyTo = null;
        if (!string.IsNullOrWhiteSpace(i.ReplyTo) && (replyTo = RecipientNormalizer.NormalizeEmail(i.ReplyTo)) is null) e["replyTo"] = new[] { "Invalid reply-to email" };
        var name = string.IsNullOrWhiteSpace(i.FromName) ? null : i.FromName.Trim();
        if (name is { Length: > 200 }) e["fromName"] = new[] { "Sender name is too long (max 200)" };
        var spf = string.IsNullOrWhiteSpace(i.SpfInclude) ? null : i.SpfInclude.Trim().ToLowerInvariant();
        var selector = string.IsNullOrWhiteSpace(i.DkimSelector) ? null : i.DkimSelector.Trim().ToLowerInvariant();
        if (provider == EmailProviders.Smtp)
        {
            if (spf is not null && !SpfMechanismRegex.IsMatch(spf)) e["spfInclude"] = new[] { "SPF mechanism such as include:_spf.example.com, ip4:203.0.113.10, a or mx" };
            if (selector is null) e["dkimSelector"] = new[] { "Enter the DKIM selector configured on your mail server (e.g. default, s1)" };
            else if (selector.Length > 63 || !SelectorRegex.IsMatch(selector)) e["dkimSelector"] = new[] { "Invalid DKIM selector" };
        }
        else { spf = null; selector = null; } // API providers: records come from the provider
        if (e.Count > 0) throw new ValidationException("Sending domain is invalid", e);
        return new Valid(domain, provider, from!, name, replyTo, spf, selector);
    }

    /// <summary>Records the system knows without asking the provider: SPF, DMARC and (SMTP) the DKIM key at the selector.</summary>
    public static IReadOnlyList<(string Purpose, string Type, string Host, string Value, string Match, bool Required)> SystemRecords(
        string domain, string provider, string? spfInclude, string? dkimSelector)
    {
        var list = new List<(string, string, string, string, string, bool)>();
        var spf = provider == EmailProviders.Smtp ? spfInclude : ProviderSpfInclude(provider);
        // SMTP: the SPF record authorises the mail server; API providers authenticate with their own return-path/DKIM records, SPF is recommended
        if (spf is not null) list.Add(("SPF", "TXT", domain, spf, DnsMatchModes.SpfInclude, provider == EmailProviders.Smtp));
        else list.Add(("SPF", "TXT", domain, "v=spf1", DnsMatchModes.Prefix, true));
        if (provider == EmailProviders.Smtp && dkimSelector is not null)
            list.Add(("DKIM", "TXT", $"{dkimSelector}._domainkey.{domain}", "v=DKIM1; k=rsa; p=<public key of your mail server>", DnsMatchModes.DkimKey, true));
        // DMARC is required by large mailbox providers for bulk senders; the suggested policy starts with p=none (monitoring)
        list.Add(("DMARC", "TXT", $"_dmarc.{domain}", $"v=DMARC1; p=none; rua=mailto:dmarc-reports@{domain}", DnsMatchModes.Prefix, true));
        return list;
    }

    private static async Task ReplaceSystemRecordsAsync(SqlConnection c, SqlTransaction tx, long domainId, Valid v, CancellationToken ct)
    {
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EmailDomainDnsRecords WHERE DomainId=@domainId AND Source='SYSTEM'", new { domainId }, tx, cancellationToken: ct));
        var order = 0;
        foreach (var r in SystemRecords(v.Domain, v.Provider, v.SpfInclude, v.DkimSelector))
            await c.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.EmailDomainDnsRecords (DomainId, Purpose, RecordType, Host, ExpectedValue, MatchMode, IsRequired, Source, SortOrder)
VALUES (@domainId, @Purpose, @Type, @Host, @Value, @Match, @Required, 'SYSTEM', @order)",
                new { domainId, r.Purpose, r.Type, r.Host, r.Value, r.Match, r.Required, order = r.Purpose == "DMARC" ? 90 : order++ }, tx, cancellationToken: ct));
    }

    public async Task<SendingDomainItem> CreateAsync(SendingDomainInput input, CancellationToken ct)
    {
        var v = Validate(input, null);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var anyDefault = await c.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM mkt.EmailSendingDomains WITH (UPDLOCK, HOLDLOCK) WHERE IsDefault=1 AND IsDeleted=0", transaction: tx, cancellationToken: ct));
        var makeDefault = input.IsDefault == true || anyDefault == 0;
        if (makeDefault && anyDefault > 0)
            await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.EmailSendingDomains SET IsDefault=0 WHERE IsDefault=1 AND IsDeleted=0", transaction: tx, cancellationToken: ct));
        long id;
        try
        {
            id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.EmailSendingDomains
    (Domain, Provider, FromEmail, FromName, ReplyTo, IsDefault, SpfInclude, DkimSelector, CreatedBy)
OUTPUT INSERTED.Id VALUES (@Domain, @Provider, @FromEmail, @FromName, @ReplyTo, @makeDefault, @SpfInclude, @DkimSelector, @uid)",
                new { v.Domain, v.Provider, v.FromEmail, v.FromName, v.ReplyTo, makeDefault, v.SpfInclude, v.DkimSelector, uid = _user.UserId }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw new ConflictException($"The sending domain {v.Domain} is already registered.");
        }
        await ReplaceSystemRecordsAsync(c, tx, id, v, ct);
        await _audit.WriteAsync(c, tx, "email_domain.created", "EMAIL_DOMAIN", id, null, new { v.Domain, v.Provider, v.FromEmail, isDefault = makeDefault }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Sending domain {Domain} ({Provider}) registered by user {UserId}", v.Domain, v.Provider, _user.UserId);
        return await GetAsync(id, ct);
    }

    public async Task<SendingDomainItem> UpdateAsync(long id, SendingDomainInput input, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var old = await LoadAsync(c, tx, id, ct);
        var v = Validate(input, old.Domain);
        var authChanged = v.Provider != old.Provider || v.SpfInclude != old.SpfInclude || v.DkimSelector != old.DkimSelector;
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.EmailSendingDomains SET Provider=@Provider, FromEmail=@FromEmail, FromName=@FromName, ReplyTo=@ReplyTo,
    SpfInclude=@SpfInclude, DkimSelector=@DkimSelector, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid,
    Status=CASE WHEN @authChanged=1 THEN 'PENDING' ELSE Status END, VerifiedAt=CASE WHEN @authChanged=1 THEN NULL ELSE VerifiedAt END,
    ProviderDomainId=CASE WHEN @providerChanged=1 THEN NULL ELSE ProviderDomainId END, ProviderSyncedAt=CASE WHEN @providerChanged=1 THEN NULL ELSE ProviderSyncedAt END
WHERE Id=@id", new { id, v.Provider, v.FromEmail, v.FromName, v.ReplyTo, v.SpfInclude, v.DkimSelector, uid = _user.UserId, authChanged, providerChanged = v.Provider != old.Provider },
            tx, cancellationToken: ct));
        if (v.Provider != old.Provider)
            await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EmailDomainDnsRecords WHERE DomainId=@id AND Source='PROVIDER'", new { id }, tx, cancellationToken: ct));
        if (authChanged) await ReplaceSystemRecordsAsync(c, tx, id, v, ct);
        if (input.IsDefault == true && !old.IsDefault) await SetDefaultInTxAsync(c, tx, id, ct);
        await _audit.WriteAsync(c, tx, "email_domain.updated", "EMAIL_DOMAIN", id,
            new { old.Provider, old.FromEmail, old.FromName, old.ReplyTo, old.SpfInclude, old.DkimSelector, old.Status },
            new { v.Provider, v.FromEmail, v.FromName, v.ReplyTo, v.SpfInclude, v.DkimSelector, status = authChanged ? DomainStatuses.Pending : old.Status }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task SetDefaultAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var d = await LoadAsync(c, tx, id, ct);
        if (!d.IsDefault) await SetDefaultInTxAsync(c, tx, id, ct);
        await _audit.WriteAsync(c, tx, "email_domain.default_set", "EMAIL_DOMAIN", id, null, new { d.Domain }, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task SetDefaultInTxAsync(SqlConnection c, SqlTransaction tx, long id, CancellationToken ct)
    {
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.EmailSendingDomains SET IsDefault=0 WHERE IsDefault=1 AND IsDeleted=0", transaction: tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.EmailSendingDomains SET IsDefault=1 WHERE Id=@id", new { id }, tx, cancellationToken: ct));
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var d = await LoadAsync(c, tx, id, ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.EmailSendingDomains SET IsDeleted=1, IsDefault=0, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "email_domain.deleted", "EMAIL_DOMAIN", id, new { d.Domain, d.Provider, d.IsDefault }, null, ct);
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------ provider sync & verification
    /// <summary>Creates / reads the domain at the API provider and stores the DNS records it requires (DKIM, return-path ...).</summary>
    public async Task<SendingDomainItem> SyncProviderAsync(long id, CancellationToken ct)
    {
        DomainRow d;
        await using (var c0 = await _db.OpenAsync(ct)) d = await LoadAsync(c0, null, id, ct);
        var api = Api(d.Provider) ?? throw new BusinessRuleException("email_domain_no_provider_sync",
            "SMTP domains have no provider records: publish the SPF / DKIM records of your mail server and run the check.");
        ProviderDomainSetup setup;
        try { setup = await api.SetupDomainAsync(d.Domain, ct); }
        catch (ProviderNotConfiguredException) { throw new BusinessRuleException("email_provider_not_configured", $"Configure the {d.Provider} API key first (Email platform > Providers)."); }
        catch (Exception ex) when (ex is HttpRequestException or ProviderRejectedException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Provider sync of sending domain {Domain} at {Provider} failed", d.Domain, d.Provider);
            await using var ce = await _db.OpenAsync(ct);
            await ce.ExecuteAsync(new CommandDefinition("UPDATE mkt.EmailSendingDomains SET LastError=@err WHERE Id=@id",
                new { id, err = Clip($"{d.Provider}: {ex.Message}", 1000) }, cancellationToken: ct));
            throw new BusinessRuleException("email_provider_request_failed", $"{d.Provider} did not accept the request ({ex.Message}). See the server log for details.");
        }

        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await LoadAsync(c, tx, id, ct);
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EmailDomainDnsRecords WHERE DomainId=@id AND Source='PROVIDER'", new { id }, tx, cancellationToken: ct));
        var order = 10;
        foreach (var r in setup.Records)
        {
            // a provider SPF TXT is checked as "contains the provider's include" so it can be merged into an existing SPF record
            var spfInclude = r.Purpose == "SPF" ? Regex.Match(r.Value, @"include:[^\s]+", RegexOptions.IgnoreCase).Value : "";
            var (value, match) = r.Purpose == "SPF" && spfInclude.Length > 0 ? (spfInclude.ToLowerInvariant(), DnsMatchModes.SpfInclude) : (r.Value.Trim(), DnsMatchModes.Exact);
            await c.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.EmailDomainDnsRecords (DomainId, Purpose, RecordType, Host, ExpectedValue, MatchMode, IsRequired, Source, SortOrder)
VALUES (@id, @Purpose, @RecordType, @host, @value, @match, @Required, 'PROVIDER', @order)",
                new { id, r.Purpose, r.RecordType, host = r.Host.Trim().TrimEnd('.').ToLowerInvariant(), value, match, r.Required, order = order++ }, tx, cancellationToken: ct));
        }
        // the provider's SPF record replaces the system suggestion
        if (setup.Records.Any(r => r.Purpose == "SPF"))
            await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EmailDomainDnsRecords WHERE DomainId=@id AND Source='SYSTEM' AND Purpose='SPF'", new { id }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.EmailSendingDomains SET ProviderDomainId=@pid, ProviderSyncedAt=@now, LastError=NULL,
    Status=CASE WHEN Status='VERIFIED' THEN 'PENDING' ELSE Status END, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, pid = Clip(setup.ProviderDomainId, 100), now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "email_domain.provider_synced", "EMAIL_DOMAIN", id, null,
            new { d.Domain, d.Provider, providerDomainId = setup.ProviderDomainId, records = setup.Records.Count }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Looks up every record in live DNS, asks the API provider to validate, and sets the domain status.</summary>
    public async Task<SendingDomainItem> CheckAsync(long id, CancellationToken ct)
    {
        DomainRow d;
        List<RecordRow> records;
        await using (var c0 = await _db.OpenAsync(ct))
        {
            d = await LoadAsync(c0, null, id, ct);
            records = (await c0.QueryAsync<RecordRow>(new CommandDefinition(@"SELECT Id, Purpose, RecordType, Host, ExpectedValue, MatchMode, IsRequired, Source, Status,
    FoundValue, CheckedAt FROM mkt.EmailDomainDnsRecords WHERE DomainId=@id", new { id }, cancellationToken: ct))).ToList();
        }
        var now = _clock.UtcNow;
        var results = new List<(long Id, string Status, string? Found)>();
        foreach (var r in records)
        {
            var answer = r.RecordType == "CNAME" ? await _dns.CnameAsync(r.Host, ct) : await _dns.TxtAsync(r.Host, ct);
            results.Add((r.Id, Evaluate(r.RecordType, r.MatchMode, r.ExpectedValue, answer), answer.Error ?? Clip(string.Join(" | ", answer.Values), 2000)));
        }
        var problems = new List<string>();
        var api = Api(d.Provider);
        bool providerOk = true;
        if (api is not null)
        {
            if (d.ProviderSyncedAt is null) { providerOk = false; problems.Add($"Not synced with {d.Provider}: run \"Sync with provider\" to get the DKIM records."); }
            else
            {
                try
                {
                    providerOk = await api.CheckDomainAsync(d.Domain, d.ProviderDomainId, ct);
                    if (!providerOk) problems.Add($"{d.Provider} has not verified the domain yet (DNS changes can take up to 48 hours).");
                }
                catch (ProviderNotConfiguredException) { providerOk = false; problems.Add($"The {d.Provider} API key is not configured."); }
                catch (Exception ex) when (ex is HttpRequestException or ProviderRejectedException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    _log.LogWarning(ex, "Provider validation of {Domain} at {Provider} failed", d.Domain, d.Provider);
                    providerOk = false; problems.Add($"{d.Provider} validation request failed: {ex.Message}");
                }
            }
        }
        var required = records.Where(r => r.IsRequired).Select(r => r.Id).ToHashSet();
        var failedRequired = results.Where(r => required.Contains(r.Id) && r.Status != "VERIFIED").ToList();
        var hasDkim = records.Any(r => r.Purpose == "DKIM" && r.IsRequired);
        if (!hasDkim && api is null) problems.Add("No DKIM record: set the DKIM selector of your mail server.");
        if (failedRequired.Count > 0)
            problems.Add("DNS records not found or not matching: " + string.Join(", ", records.Where(r => failedRequired.Any(f => f.Id == r.Id)).Select(r => $"{r.Purpose} {r.Host}")));
        var status = problems.Count == 0 && providerOk && (hasDkim || api is not null) ? DomainStatuses.Verified : DomainStatuses.Failed;

        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        foreach (var r in results)
            await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.EmailDomainDnsRecords SET Status=@Status, FoundValue=@Found, CheckedAt=@now WHERE Id=@Id",
                new { r.Id, r.Status, r.Found, now }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.EmailSendingDomains SET Status=@status, LastCheckedAt=@now, LastError=@err,
    VerifiedAt=CASE WHEN @status='VERIFIED' THEN ISNULL(VerifiedAt, @now) ELSE NULL END WHERE Id=@id",
            new { id, status, now, err = problems.Count == 0 ? null : Clip(string.Join(" ", problems), 1000) }, tx, cancellationToken: ct));
        if (status != d.Status)
            await _audit.WriteAsync(c, tx, "email_domain.status_changed", "EMAIL_DOMAIN", id, new { d.Status }, new { status, problems }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Sending domain {Domain} checked: {Status} ({Problems})", d.Domain, status, string.Join(" ", problems));
        return await GetAsync(id, ct);
    }

    private static string Norm(string s) => Regex.Replace(s.Replace("\"", ""), @"\s+", " ").Trim();

    /// <summary>Compares a DNS answer with the expected record (pure; unit-tested).</summary>
    public static string Evaluate(string recordType, string matchMode, string expected, DnsAnswer answer)
    {
        if (answer.Error is not null) return "ERROR";
        if (answer.Values.Count == 0) return "MISSING";
        var values = answer.Values.Select(Norm).ToList();
        switch (matchMode)
        {
            case DnsMatchModes.Exact when recordType == "CNAME":
                return values.Any(v => string.Equals(v.TrimEnd('.'), expected.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase)) ? "VERIFIED" : "MISMATCH";
            case DnsMatchModes.Exact:
                var e = Regex.Replace(expected.Replace("\"", ""), @"\s+", "");
                return values.Any(v => string.Equals(Regex.Replace(v, @"\s+", ""), e, StringComparison.OrdinalIgnoreCase)) ? "VERIFIED" : "MISMATCH";
            case DnsMatchModes.SpfInclude:
            {
                var spf = values.Where(v => v.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase) && (v.Length == 6 || v[6] == ' ')).ToList();
                if (spf.Count == 0) return "MISSING";
                if (spf.Count > 1) return "MISMATCH"; // RFC 7208: more than one SPF record is a permanent error
                var tokens = spf[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => t.TrimStart('+', '~', '?').ToLowerInvariant());
                return tokens.Contains(expected.ToLowerInvariant()) ? "VERIFIED" : "MISMATCH";
            }
            case DnsMatchModes.Prefix:
            {
                if (expected.Equals("v=spf1", StringComparison.OrdinalIgnoreCase))
                {
                    var spf = values.Count(v => v.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase));
                    return spf == 1 ? "VERIFIED" : spf == 0 ? "MISSING" : "MISMATCH";
                }
                var prefix = expected.Split(';')[0].Trim();
                return values.Any(v => v.Split(';')[0].Trim().Equals(prefix, StringComparison.OrdinalIgnoreCase)) ? "VERIFIED" : "MISSING";
            }
            case DnsMatchModes.DkimKey:
                return values.Any(v => Regex.IsMatch(v, @"(^|;)\s*p=[A-Za-z0-9+/=\s]{20,}", RegexOptions.IgnoreCase)) ? "VERIFIED" : "MISMATCH";
            default:
                return "MISMATCH";
        }
    }

    /// <summary>Sends a real test email through the domain's provider with the domain's sender (logged in the delivery log).</summary>
    public async Task<ProviderTestResult> TestSendAsync(long id, DomainTestSendInput input, CancellationToken ct)
    {
        var recipient = RecipientNormalizer.NormalizeEmail(input.Recipient ?? "") ?? throw ValidationException.For("recipient", "Invalid recipient");
        await using var c = await _db.OpenAsync(ct);
        var d = await LoadAsync(c, null, id, ct);
        const string subject = "xFlow AI CRM - kiểm tra tên miền gửi / sending domain test";
        var body = $"<p>Email kiểm tra tên miền gửi <b>{MessageRenderer.EscapeHtml(d.Domain)}</b> qua {d.Provider}.</p><p>Test email for sending domain <b>{MessageRenderer.EscapeHtml(d.Domain)}</b> via {d.Provider}.</p>";
        var logId = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, Subject, Body, Status, Error, FromEmail)
OUTPUT INSERTED.Id VALUES ('EMAIL', 'TRANSACTIONAL', @recipient, @subject, @body, 'QUEUED', @note, @from)",
            new { recipient, subject, body, note = $"Sending domain test by user {_user.UserId}", from = d.FromEmail }, cancellationToken: ct));
        ProviderTestResult result;
        try
        {
            var r = await _email.SendAsync(new EmailEnvelope(recipient, null, subject, body, new Dictionary<string, string> { ["X-XFlow-Message-Id"] = logId.ToString() },
                FromEmail: d.FromEmail, FromName: d.FromName, ReplyTo: d.ReplyTo, DeliveryLogId: logId), ct);
            result = new ProviderTestResult(DeliveryStatuses.Sent, r.Provider, r.ProviderMessageId, null, logId);
        }
        catch (ProviderNotConfiguredException ex) { result = new ProviderTestResult(DeliveryStatuses.Blocked, d.Provider, null, ex.Message, logId); }
        catch (Exception ex) when (ex is HttpRequestException or ProviderRejectedException or TaskCanceledException && !ct.IsCancellationRequested
                                   || ex is MailKit.Net.Smtp.SmtpProtocolException or MailKit.ServiceNotConnectedException or System.Net.Sockets.SocketException or IOException)
        {
            _log.LogWarning(ex, "Test send for sending domain {Domain} failed", d.Domain);
            result = new ProviderTestResult(DeliveryStatuses.Failed, d.Provider, null, ex is ProviderRejectedException ? ex.Message : "Sending failed; see the server log.", logId);
        }
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.MessageDeliveryLogs SET Status=@Status, Provider=@Provider, ProviderMessageId=@ProviderMessageId, Error=@Error,
    BlockReason=CASE WHEN @Status='BLOCKED' THEN 'NO_PROVIDER' END, SentAt=CASE WHEN @Status='SENT' THEN SYSUTCDATETIME() END WHERE Id=@logId",
            new { result.Status, result.Provider, result.ProviderMessageId, Error = Clip(result.Error, 1900), logId }, cancellationToken: ct));
        await _audit.WriteAsync(c, null, "email_domain.test_sent", "EMAIL_DOMAIN", id, null, new { recipient, result.Status }, ct);
        return result;
    }

    internal static string? Clip(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
