using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging;

public sealed class TemplateInput
{
    public string? Code { get; set; }
    public string? Channel { get; set; }
    public string? Purpose { get; set; }
    public string? Language { get; set; }
    public string? Name { get; set; }
    public string? Subject { get; set; }
    public string? Body { get; set; }
    public string? ProviderTemplateId { get; set; }
    public string? ProductLine { get; set; }
    public bool? IsActive { get; set; }
    /// <summary>EMAIL: block design of the email designer. When present, Body (HTML) and TextBody are generated from it; null = HTML mode.</summary>
    public JsonElement? Design { get; set; }
    /// <summary>EMAIL in HTML mode: optional plain-text alternative.</summary>
    public string? TextBody { get; set; }
    internal string? DesignJson { get; set; }
}

public sealed record TemplateItem(long Id, string Code, string Channel, string Purpose, string Language, string Name, string? Subject, string Body,
    string? ProviderTemplateId, string? ProductLine, bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt, string? DesignJson, string? TextBody);

public sealed class PreviewInput
{
    public JsonElement? Context { get; set; }
    public string? EntityType { get; set; }
    public long? EntityId { get; set; }
}

public sealed record MessageLogItem(long Id, string Channel, string Purpose, string? Provider, string Recipient, string? TemplateCode, string? Subject,
    string? EntityType, long? EntityId, long? WorkflowExecutionId, string Status, string? BlockReason, string? ProviderMessageId, string? Error,
    decimal? Cost, DateTime CreatedAt, DateTime? SentAt);

public sealed record UnsubscribeItem(long Id, string Channel, string Recipient, string? Reason, string? Source, DateTime CreatedAt);

public sealed class UnsubscribeInput
{
    public string? Channel { get; set; }
    public string? Recipient { get; set; }
    public string? Reason { get; set; }
}

public sealed class ProviderTestInput
{
    public string? Recipient { get; set; }
    public string? TemplateId { get; set; }
    public Dictionary<string, string>? TemplateData { get; set; }
    public string? Message { get; set; }
}

public sealed record ProviderTestResult(string Status, string? Provider, string? ProviderMessageId, string? Error, long? DeliveryLogId, string? Output = null);

public sealed class MessagingAdminService
{
    private static readonly Regex CodeRegex = new("^[A-Z][A-Z0-9_]{2,79}$", RegexOptions.Compiled);
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly IProviderSettingsStore _settings;
    private readonly IEmailProvider _email;
    private readonly IZaloProvider _zalo;
    private readonly ISmsProvider _sms;
    private readonly IAiTextGenerator _ai;
    private readonly EntityContextLoader _loader;
    private readonly UnsubscribeKey _unsubKey;
    private readonly Ai.AiUsageLedger? _aiUsage;
    private readonly SmtpEmailProvider? _smtp;
    private readonly IEnumerable<Email.IEmailApiProvider> _emailApis;
    private readonly IEnumerable<ISmsProviderAdapter> _smsAdapters;
    private readonly ILogger<MessagingAdminService> _log;

    public MessagingAdminService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, IProviderSettingsStore settings, IEmailProvider email,
        IZaloProvider zalo, ISmsProvider sms, IAiTextGenerator ai, EntityContextLoader loader, UnsubscribeKey unsubKey,
        ILogger<MessagingAdminService> log, Ai.AiUsageLedger? aiUsage = null, SmtpEmailProvider? smtp = null,
        IEnumerable<Email.IEmailApiProvider>? emailApis = null, IEnumerable<ISmsProviderAdapter>? smsAdapters = null)
    {
        _aiUsage = aiUsage; _log = log; _smtp = smtp; _emailApis = emailApis ?? Array.Empty<Email.IEmailApiProvider>();
        _smsAdapters = smsAdapters ?? Array.Empty<ISmsProviderAdapter>();
        _db = db; _audit = audit; _user = user; _settings = settings; _email = email; _zalo = zalo; _sms = sms; _ai = ai; _loader = loader; _unsubKey = unsubKey;
    }

    // ------------------------------------------------------------------ templates
    private const string TemplateSelect = @"SELECT Id, Code, Channel, Purpose, Language, Name, Subject, Body, ProviderTemplateId, ProductLine, IsActive, CreatedAt, UpdatedAt,
    DesignJson, TextBody
FROM mkt.MessageTemplates";

    public async Task<PagedResult<TemplateItem>> ListTemplatesAsync(PageRequest page, string? channel, string? purpose, CancellationToken ct)
    {
        var where = "IsDeleted=0 AND (@channel IS NULL OR Channel=@channel) AND (@purpose IS NULL OR Purpose=@purpose) AND (@search IS NULL OR Code LIKE @like OR Name LIKE @like)";
        var p = new { channel, purpose, search = page.Search, like = $"%{page.Search}%", page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.MessageTemplates WHERE {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<TemplateItem>(new CommandDefinition(
            $"{TemplateSelect} WHERE {where} ORDER BY Code, Channel, Language OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<TemplateItem>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    public async Task<TemplateItem> GetTemplateAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetTemplateAsync(conn, null, id, ct);
    }

    private static async Task<TemplateItem> GetTemplateAsync(SqlConnection conn, SqlTransaction? tx, long id, CancellationToken ct) =>
        await conn.QueryFirstOrDefaultAsync<TemplateItem>(new CommandDefinition($"{TemplateSelect} WHERE Id=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("MessageTemplate", id);

    public async Task<TemplateItem> CreateTemplateAsync(TemplateInput input, CancellationToken ct)
    {
        var t = ValidateTemplate(input);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        long id;
        try
        {
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProviderTemplateId, ProductLine, IsActive, CreatedBy, DesignJson, TextBody)
OUTPUT INSERTED.Id VALUES (@Code, @Channel, @Purpose, @Language, @Name, @Subject, @Body, @ProviderTemplateId, @ProductLine, @IsActive, @uid, @DesignJson, @TextBody)",
                new { t.Code, t.Channel, t.Purpose, t.Language, t.Name, t.Subject, t.Body, t.ProviderTemplateId, t.ProductLine, t.IsActive, uid = _user.UserId, t.DesignJson, t.TextBody }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw new ConflictException($"Template {t.Code} / {t.Channel} / {t.Language} already exists.");
        }
        await _audit.WriteAsync(conn, tx, "CREATE", "MESSAGE_TEMPLATE", id, null, new { t.Code, t.Channel, t.Language, t.Purpose }, ct);
        await tx.CommitAsync(ct);
        return await GetTemplateAsync(conn, null, id, ct);
    }

    public async Task<TemplateItem> UpdateTemplateAsync(long id, TemplateInput input, CancellationToken ct)
    {
        var t = ValidateTemplate(input);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var old = await GetTemplateAsync(conn, tx, id, ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE mkt.MessageTemplates SET Code=@Code, Channel=@Channel, Purpose=@Purpose, Language=@Language, Name=@Name, Subject=@Subject, Body=@Body,
    ProviderTemplateId=@ProviderTemplateId, ProductLine=@ProductLine, IsActive=@IsActive, DesignJson=@DesignJson, TextBody=@TextBody,
    UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
                new { id, t.Code, t.Channel, t.Purpose, t.Language, t.Name, t.Subject, t.Body, t.ProviderTemplateId, t.ProductLine, t.IsActive, t.DesignJson, t.TextBody, uid = _user.UserId }, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw new ConflictException($"Template {t.Code} / {t.Channel} / {t.Language} already exists.");
        }
        await _audit.WriteAsync(conn, tx, "UPDATE", "MESSAGE_TEMPLATE", id, new { old.Code, old.Subject, old.Body, old.IsActive, designed = old.DesignJson is not null },
            new { t.Code, t.Subject, t.Body, t.IsActive, designed = t.DesignJson is not null }, ct);
        await tx.CommitAsync(ct);
        return await GetTemplateAsync(conn, null, id, ct);
    }

    public async Task DeleteTemplateAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var old = await GetTemplateAsync(conn, tx, id, ct);
        var usedBy = (await conn.QueryAsync<string>(new CommandDefinition(@"SELECT Code FROM wf.Workflows
WHERE IsDeleted=0 AND Status='ACTIVE' AND DefinitionJson LIKE @pattern", new { pattern = $"%\"template\":\"{old.Code}\"%" }, tx, cancellationToken: ct))).ToList();
        var sameCodeLeft = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM mkt.MessageTemplates WHERE Code=@Code AND Channel=@Channel AND IsDeleted=0 AND Id<>@id", new { old.Code, old.Channel, id }, tx, cancellationToken: ct));
        if (usedBy.Count > 0 && sameCodeLeft == 0)
            throw new BusinessRuleException("template_in_use", $"Template {old.Code} is used by active workflows: {string.Join(", ", usedBy)}");
        await conn.ExecuteAsync(new CommandDefinition("UPDATE mkt.MessageTemplates SET IsDeleted=1, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "DELETE", "MESSAGE_TEMPLATE", id, new { old.Code, old.Channel, old.Language }, null, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<object> PreviewAsync(long id, PreviewInput input, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var t = await GetTemplateAsync(conn, null, id, ct);
        var ctx = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (input.EntityType is not null && input.EntityId is not null)
            foreach (var kv in await _loader.LoadAsync(conn, input.EntityType, input.EntityId.Value, null, ct)) ctx[kv.Key] = kv.Value;
        if (input.Context is { ValueKind: JsonValueKind.Object } c)
            foreach (var p in c.EnumerateObject()) ctx[p.Name] = p.Value.Clone();
        ctx.TryAdd("unsubscribeUrl", "#unsubscribe");
        var row = new MessageTemplateRow(t.Id, t.Code, t.Channel, t.Purpose, t.Language, t.Name, t.Subject, t.Body, t.ProviderTemplateId, t.IsActive) { TextBody = t.TextBody };
        try
        {
            var r = MessageRenderer.Render(row, ctx);
            return new { subject = r.Subject, body = r.Body, text = r.Text, channel = t.Channel, missing = MissingPlaceholders(t, ctx) };
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw ValidationException.For("body", "Template cannot be rendered: " + ex.Message);
        }
    }

    private static IReadOnlyList<string> MissingPlaceholders(TemplateItem t, IReadOnlyDictionary<string, object?> ctx) =>
        Regex.Matches((t.Subject ?? "") + t.Body, @"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}").Select(m => m.Groups[1].Value).Distinct()
            .Where(p => TemplateRenderer.Resolve(ctx, p) is null).ToList();

    internal static TemplateInput ValidateTemplate(TemplateInput i)
    {
        var e = new Dictionary<string, string[]>();
        i.Code = i.Code?.Trim().ToUpperInvariant();
        i.Channel = i.Channel?.Trim().ToUpperInvariant();
        i.Purpose = (i.Purpose ?? MessagePurposes.Transactional).Trim().ToUpperInvariant();
        i.Language = (i.Language ?? "vi").Trim().ToLowerInvariant();
        i.IsActive ??= true;
        if (i.Code is null || !CodeRegex.IsMatch(i.Code)) e["code"] = new[] { "Code must be 3-80 characters: A-Z, 0-9, underscore" };
        if (!Channels.Sendable.Contains(i.Channel)) e["channel"] = new[] { "Channel must be EMAIL, ZALO or SMS" };
        if (!MessagePurposes.All.Contains(i.Purpose)) e["purpose"] = new[] { "Purpose must be TRANSACTIONAL or MARKETING" };
        if (i.Language is not ("vi" or "en")) e["language"] = new[] { "Language must be vi or en" };
        if (string.IsNullOrWhiteSpace(i.Name) || i.Name.Length > 200) e["name"] = new[] { "Name is required (max 200)" };
        if (string.IsNullOrWhiteSpace(i.Body)) e["body"] = new[] { "Body is required" };
        if (i.Subject is { Length: > 300 }) e["subject"] = new[] { "Subject is too long (max 300)" };
        if (i.Channel == Channels.Email && string.IsNullOrWhiteSpace(i.Subject)) e["subject"] = new[] { "Email templates require a subject" };
        if (i.ProductLine is not null && !ProductLines.All.Contains(i.ProductLine)) e["productLine"] = new[] { "Unknown product line" };
        if (i.Channel == Channels.Zalo)
        {
            if (i.Purpose != MessagePurposes.Transactional) e["purpose"] = new[] { "Zalo ZNS templates must be TRANSACTIONAL" };
            if (string.IsNullOrWhiteSpace(i.ProviderTemplateId)) e["providerTemplateId"] = new[] { "Zalo ZNS templates require the approved ZNS template id" };
            if (!string.IsNullOrWhiteSpace(i.Body))
                try { MessageRenderer.RenderZaloData(i.Body, new Dictionary<string, object?>()); }
                catch (Exception ex) when (ex is JsonException or FormatException) { e["body"] = new[] { "Zalo body must be a JSON object of ZNS parameters, e.g. {\"customer_name\":\"{{customerName}}\"}" }; }
        }
        if (i.Channel == Channels.Sms && i.Body is { Length: > 612 }) e["body"] = new[] { "SMS body is too long (max 612 characters)" };
        i.DesignJson = null;
        if (i.Design is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } design)
        {
            if (i.Channel != Channels.Email) e["design"] = new[] { "Only EMAIL templates use the designer" };
            else if (e.Count == 0 || (e.Count == 1 && e.ContainsKey("body")))
            {
                // the designer is the source of truth: HTML and plain text are generated, never accepted from the client
                var r = Email.EmailDesigner.Render(design, i.Language!);
                i.Body = r.Html; i.TextBody = r.Text; i.DesignJson = r.DesignJson;
                e.Remove("body");
            }
        }
        else if (i.Channel != Channels.Email) i.TextBody = null;
        if (string.IsNullOrWhiteSpace(i.TextBody)) i.TextBody = null;
        if (i.TextBody is { Length: > 100_000 }) e["textBody"] = new[] { "Plain text is too long" };
        if (e.Count > 0) throw new ValidationException("Template is invalid", e);
        return i;
    }

    // ------------------------------------------------------------------ logs & unsubscribes
    public async Task<PagedResult<MessageLogItem>> ListLogsAsync(PageRequest page, string? channel, string? status, string? recipient, string? entityType,
        long? entityId, long? workflowExecutionId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var where = @"(@channel IS NULL OR Channel=@channel) AND (@status IS NULL OR Status=@status) AND (@recipient IS NULL OR Recipient LIKE @recipientLike)
 AND (@entityType IS NULL OR EntityType=@entityType) AND (@entityId IS NULL OR EntityId=@entityId)
 AND (@workflowExecutionId IS NULL OR WorkflowExecutionId=@workflowExecutionId) AND (@from IS NULL OR CreatedAt >= @from) AND (@to IS NULL OR CreatedAt < @to)
 AND (@search IS NULL OR Recipient LIKE @like OR TemplateCode LIKE @like OR Subject LIKE @like)";
        var p = new
        {
            channel, status, recipient, recipientLike = $"%{recipient}%", entityType, entityId, workflowExecutionId, from, to,
            search = page.Search, like = $"%{page.Search}%", page.Offset, size = page.SafePageSize
        };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.MessageDeliveryLogs WHERE {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<MessageLogItem>(new CommandDefinition($@"SELECT Id, Channel, Purpose, Provider, Recipient, TemplateCode, Subject, EntityType,
    EntityId, WorkflowExecutionId, Status, BlockReason, ProviderMessageId, Error, Cost, CreatedAt, SentAt
FROM mkt.MessageDeliveryLogs WHERE {where} ORDER BY Id {(page.SortDesc ? "DESC" : "ASC")} OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<MessageLogItem>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    public async Task<PagedResult<UnsubscribeItem>> ListUnsubscribesAsync(PageRequest page, string? channel, CancellationToken ct)
    {
        var where = "(@channel IS NULL OR Channel=@channel) AND (@search IS NULL OR Recipient LIKE @like)";
        var p = new { channel, search = page.Search, like = $"%{page.Search}%", page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.UnsubscribeRecords WHERE {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<UnsubscribeItem>(new CommandDefinition($@"SELECT Id, Channel, Recipient, Reason, Source, CreatedAt FROM mkt.UnsubscribeRecords
WHERE {where} ORDER BY Id DESC OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<UnsubscribeItem>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    public static string? NormalizeUnsubscribeRecipient(string channel, string? recipient) =>
        channel == Channels.All
            ? (recipient?.Contains('@') == true ? RecipientNormalizer.NormalizeEmail(recipient) : RecipientNormalizer.NormalizeVnPhone(recipient ?? ""))
            : RecipientNormalizer.Normalize(channel, recipient);

    public async Task<UnsubscribeItem> AddUnsubscribeAsync(UnsubscribeInput input, string source, CancellationToken ct)
    {
        var channel = input.Channel?.Trim().ToUpperInvariant() ?? "";
        if (!Channels.Sendable.Contains(channel) && channel != Channels.All) throw ValidationException.For("channel", "Channel must be EMAIL, ZALO, SMS or ALL");
        var recipient = NormalizeUnsubscribeRecipient(channel, input.Recipient) ?? throw ValidationException.For("recipient", "Invalid recipient");
        return await UpsertUnsubscribeAsync(channel, recipient, input.Reason, source, ct);
    }

    private async Task<UnsubscribeItem> UpsertUnsubscribeAsync(string channel, string recipient, string? reason, string source, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT Id FROM mkt.UnsubscribeRecords WITH (UPDLOCK, HOLDLOCK) WHERE Channel=@channel AND Recipient=@recipient", new { channel, recipient }, tx, cancellationToken: ct));
        if (id is null)
        {
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.UnsubscribeRecords (Channel, Recipient, Reason, Source)
OUTPUT INSERTED.Id VALUES (@channel, @recipient, @reason, @source)", new { channel, recipient, reason = reason is { Length: > 500 } ? reason[..500] : reason, source }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "UNSUBSCRIBE", "UNSUBSCRIBE", id, null, new { channel, recipient, source }, ct);
        }
        await tx.CommitAsync(ct);
        return (await conn.QueryFirstAsync<UnsubscribeItem>(new CommandDefinition(
            "SELECT Id, Channel, Recipient, Reason, Source, CreatedAt FROM mkt.UnsubscribeRecords WHERE Id=@id", new { id }, cancellationToken: ct)));
    }

    public async Task DeleteUnsubscribeAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var old = await conn.QueryFirstOrDefaultAsync<UnsubscribeItem>(new CommandDefinition(
            "SELECT Id, Channel, Recipient, Reason, Source, CreatedAt FROM mkt.UnsubscribeRecords WHERE Id=@id", new { id }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Unsubscribe", id);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.UnsubscribeRecords WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "DELETE", "UNSUBSCRIBE", id, new { old.Channel, old.Recipient }, null, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Public one-click unsubscribe (signed token). Returns the channel/recipient or null when the token is invalid.</summary>
    public async Task<(string Channel, string Recipient)?> UnsubscribeByTokenAsync(string? token, CancellationToken ct)
    {
        var v = UnsubscribeToken.Verify(_unsubKey.Key, token);
        if (v is null) return null;
        await UpsertUnsubscribeAsync(v.Value.Channel, v.Value.Recipient, "Unsubscribe link", "LINK", ct);
        return v;
    }

    // ------------------------------------------------------------------ providers
    public async Task<IReadOnlyList<object>> ListProvidersAsync(CancellationToken ct)
    {
        var list = new List<object>();
        foreach (var s in ProviderSchemas.All) list.Add(await _settings.GetMaskedAsync(s, ct));
        return list;
    }

    public static ProviderSchema SchemaOf(string channel) =>
        ProviderSchemas.ForChannel(channel) ?? throw new NotFoundException("Provider channel", channel);

    /// <summary>Saves provider settings. Endpoint fields (URL/host/port) need settings.manage; changing one clears the provider's
    /// stored secrets unless they are re-entered in the same request (see <see cref="IProviderSettingsStore.SaveAsync"/>).</summary>
    public async Task<object> SaveProviderAsync(string channel, Dictionary<string, string?> values, CancellationToken ct)
    {
        var schema = SchemaOf(channel);
        var r = await _settings.SaveAsync(schema, values, _user.Has(Permissions.SettingsManage), ct);
        if (r.ChangedEndpoints.Count > 0)
            _log.LogWarning("Provider {Channel} endpoint changed by user {UserId}: {Fields}; secrets cleared: {Cleared}",
                schema.Channel, _user.UserId, string.Join(",", r.ChangedEndpoints), string.Join(",", r.ClearedSecrets));
        return await _settings.GetMaskedAsync(schema, ct);
    }

    /// <summary>Error text returned to the client for a failed provider test: status code and a generic message only.
    /// Remote response bodies and server banners are never echoed (SSRF read-back); details are logged server-side.</summary>
    private string SafeTestError(ProviderSchema schema, Exception ex)
    {
        _log.LogWarning(ex, "Provider test for {Channel} failed (user {UserId})", schema.Channel, _user.UserId);
        return ex switch
        {
            HttpRequestException { StatusCode: { } status } => $"Nhà cung cấp trả về HTTP {(int)status} / Provider returned HTTP {(int)status}. Chi tiết trong log máy chủ / See the server log.",
            HttpRequestException => "Không kết nối được tới nhà cung cấp / Could not reach the provider endpoint. Chi tiết trong log máy chủ / See the server log.",
            ProviderRejectedException => $"Nhà cung cấp từ chối tin nhắn / Provider rejected the message ({ex.Message}).",
            TaskCanceledException => "Hết thời gian chờ nhà cung cấp / Provider request timed out.",
            _ => "Kiểm tra nhà cung cấp thất bại / Provider test failed. Chi tiết trong log máy chủ / See the server log."
        };
    }

    /// <summary>Synchronous provider check requested by an administrator (sends one real test message and logs it).</summary>
    public async Task<ProviderTestResult> TestProviderAsync(string channel, ProviderTestInput input, CancellationToken ct)
    {
        var schema = SchemaOf(channel);
        if (schema == ProviderSchemas.Webhook) throw new BusinessRuleException("not_testable", "Webhook signing secret has no test send.");
        if (schema == ProviderSchemas.Ai)
        {
            try
            {
                var r = await _ai.GenerateAsync(new AiTextRequest(input.Message ?? "Trả lời đúng một từ: OK", null, 32), ct);
                if (_aiUsage is not null)
                    await _aiUsage.RecordAsync(Ai.AiUsageLedger.SourceProviderTest, r.Model, r.InputTokens, r.OutputTokens, null, null, ct);
                return new ProviderTestResult("OK", "ANTHROPIC", r.Model, null, null, r.Text);
            }
            catch (AiNotConfiguredException ex) { return new ProviderTestResult(DeliveryStatuses.Blocked, "ANTHROPIC", null, ex.Message, null); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
            { return new ProviderTestResult(DeliveryStatuses.Failed, "ANTHROPIC", null, SafeTestError(schema, ex), null); }
        }
        var emailApi = _emailApis.FirstOrDefault(a => a.Schema == schema);
        if (ProviderSchemas.EmailApi.Contains(schema)) return await TestEmailApiAsync(schema, emailApi, input, ct);
        // each SMS provider card tests its own adapter (not the router), logged as channel SMS
        var smsAdapter = ProviderSchemas.SmsProviders.Contains(schema) ? _smsAdapters.FirstOrDefault(a => a.Schema == schema) : null;
        var logChannel = ProviderSchemas.SmsProviders.Contains(schema) ? Channels.Sms : schema.Channel;
        var recipient = RecipientNormalizer.Normalize(logChannel, input.Recipient) ?? throw ValidationException.For("recipient", "Invalid recipient");
        const string subject = "xFlow AI CRM - kiểm tra kênh gửi";
        var text = input.Message ?? "Đây là tin nhắn kiểm tra cấu hình kênh gửi từ xFlow AI CRM.";
        if (schema == ProviderSchemas.Zalo && string.IsNullOrWhiteSpace(input.TemplateId))
            throw ValidationException.For("templateId", "Zalo ZNS test requires an approved templateId and templateData");

        await using var conn = await _db.OpenAsync(ct);
        var body = schema == ProviderSchemas.Zalo ? JsonSerializer.Serialize(input.TemplateData ?? new()) : schema == ProviderSchemas.Email ? $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>" : text;
        var logId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, Subject, Body, Status, Error)
OUTPUT INSERTED.Id VALUES (@ch, 'TRANSACTIONAL', @recipient, @subject, @body, 'QUEUED', @note)",
            new { ch = logChannel, recipient, subject = schema == ProviderSchemas.Email ? subject : null, body, note = $"Provider test by user {_user.UserId}" }, cancellationToken: ct));
        ProviderTestResult result;
        try
        {
            ProviderSendResult r = logChannel switch
            {
                // the SMTP card tests SMTP itself, whatever provider the default sending domain uses
                Channels.Email => await (_smtp ?? _email).SendAsync(new EmailEnvelope(recipient, null, subject, body, new Dictionary<string, string>(), DeliveryLogId: logId), ct),
                Channels.Zalo => await _zalo.SendAsync(new ZaloEnvelope(recipient, input.TemplateId!, input.TemplateData ?? new(), $"xflow-test-{logId}"), ct),
                _ => await (smsAdapter ?? _sms).SendAsync(new SmsEnvelope(recipient, text, $"xflow-test-{logId}"), ct)
            };
            result = new ProviderTestResult(DeliveryStatuses.Sent, r.Provider, r.ProviderMessageId, null, logId);
        }
        catch (ProviderNotConfiguredException ex) { result = new ProviderTestResult(DeliveryStatuses.Blocked, schema.Provider, null, ex.Message, logId); }
        catch (Exception ex) when (ex is not OperationCanceledException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        { result = new ProviderTestResult(DeliveryStatuses.Failed, schema.Provider, null, SafeTestError(schema, ex), logId); }
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.MessageDeliveryLogs SET Status=@Status, Provider=@Provider, ProviderMessageId=@ProviderMessageId,
    Error=@Error, BlockReason=CASE WHEN @Status='BLOCKED' THEN 'NO_PROVIDER' END, SentAt=CASE WHEN @Status='SENT' THEN SYSUTCDATETIME() END WHERE Id=@logId",
            new { result.Status, result.Provider, result.ProviderMessageId, Error = result.Error is { Length: > 1900 } ? result.Error[..1900] : result.Error, logId }));
        return result;
    }

    /// <summary>Test of an email API provider: one real email from a sending domain that uses the provider (default domain first).</summary>
    private async Task<ProviderTestResult> TestEmailApiAsync(ProviderSchema schema, Email.IEmailApiProvider? api, ProviderTestInput input, CancellationToken ct)
    {
        var recipient = RecipientNormalizer.NormalizeEmail(input.Recipient ?? "") ?? throw ValidationException.For("recipient", "Invalid recipient");
        await using var conn = await _db.OpenAsync(ct);
        var domain = await conn.QueryFirstOrDefaultAsync<(string FromEmail, string? FromName, string? ReplyTo)>(new CommandDefinition(@"SELECT TOP 1 FromEmail, FromName, ReplyTo
FROM mkt.EmailSendingDomains WHERE Provider=@p AND IsDeleted=0 ORDER BY IsDefault DESC, CASE WHEN Status='VERIFIED' THEN 0 ELSE 1 END, Id", new { p = schema.Provider }, cancellationToken: ct));
        if (domain.FromEmail is null || api is null)
            throw new BusinessRuleException("email_domain_required", $"Register a sending domain that uses {schema.Provider} first (Email platform > Sending domains).");
        const string subject = "xFlow AI CRM - kiểm tra kênh gửi";
        var text = input.Message ?? "Đây là tin nhắn kiểm tra cấu hình kênh gửi từ xFlow AI CRM.";
        var body = $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>";
        var logId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, Subject, Body, Status, Error, FromEmail)
OUTPUT INSERTED.Id VALUES ('EMAIL', 'TRANSACTIONAL', @recipient, @subject, @body, 'QUEUED', @note, @from)",
            new { recipient, subject, body, note = $"Provider test by user {_user.UserId}", from = domain.FromEmail }, cancellationToken: ct));
        ProviderTestResult result;
        try
        {
            var r = await api.SendAsync(new EmailEnvelope(recipient, null, subject, body, new Dictionary<string, string>(), FromEmail: domain.FromEmail,
                FromName: domain.FromName, ReplyTo: domain.ReplyTo, DeliveryLogId: logId), ct);
            result = new ProviderTestResult(DeliveryStatuses.Sent, r.Provider, r.ProviderMessageId, null, logId);
        }
        catch (ProviderNotConfiguredException ex) { result = new ProviderTestResult(DeliveryStatuses.Blocked, schema.Provider, null, ex.Message, logId); }
        catch (Exception ex) when (ex is not OperationCanceledException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        { result = new ProviderTestResult(DeliveryStatuses.Failed, schema.Provider, null, SafeTestError(schema, ex), logId); }
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.MessageDeliveryLogs SET Status=@Status, Provider=@Provider, ProviderMessageId=@ProviderMessageId,
    Error=@Error, BlockReason=CASE WHEN @Status='BLOCKED' THEN 'NO_PROVIDER' END, SentAt=CASE WHEN @Status='SENT' THEN SYSUTCDATETIME() END WHERE Id=@logId",
            new { result.Status, result.Provider, result.ProviderMessageId, Error = result.Error is { Length: > 1900 } ? result.Error[..1900] : result.Error, logId }, cancellationToken: ct));
        return result;
    }
}
