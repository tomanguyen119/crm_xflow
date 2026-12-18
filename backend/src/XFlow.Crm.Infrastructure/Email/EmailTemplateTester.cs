using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Email;

public sealed class TemplateTestSendInput
{
    public string? Recipient { get; set; }
    /// <summary>Sample values for merge fields (JSON object); combined with the real context of an entity when given.</summary>
    public JsonElement? Context { get; set; }
    public string? EntityType { get; set; }
    public long? EntityId { get; set; }
}

/// <summary>
/// Test send of an EMAIL template from the editor: renders it with sample / entity values and sends one real email marked [TEST] through the
/// default sending domain's provider. Logged in the delivery log; suppressed addresses are refused.
/// </summary>
public sealed class EmailTemplateTester
{
    private readonly IDbConnectionFactory _db;
    private readonly IEmailProvider _email;
    private readonly EntityContextLoader _loader;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<EmailTemplateTester> _log;

    public EmailTemplateTester(IDbConnectionFactory db, IEmailProvider email, EntityContextLoader loader, IAuditWriter audit, ICurrentUser user,
        ILogger<EmailTemplateTester> log)
    { _db = db; _email = email; _loader = loader; _audit = audit; _user = user; _log = log; }

    public async Task<ProviderTestResult> SendAsync(long templateId, TemplateTestSendInput input, CancellationToken ct)
    {
        var recipient = RecipientNormalizer.NormalizeEmail(input.Recipient ?? "") ?? throw ValidationException.For("recipient", "Invalid recipient");
        await using var c = await _db.OpenAsync(ct);
        var t = await c.QueryFirstOrDefaultAsync<(long Id, string Code, string Channel, string Purpose, string Language, string Name, string? Subject, string Body,
            string? TextBody)>(new CommandDefinition(@"SELECT Id, Code, Channel, Purpose, Language, Name, Subject, Body, TextBody FROM mkt.MessageTemplates
WHERE Id=@templateId AND IsDeleted=0", new { templateId }, cancellationToken: ct));
        if (t.Id == 0) throw new NotFoundException("MessageTemplate", templateId);
        if (t.Channel != Channels.Email) throw new BusinessRuleException("template_not_email", "Only EMAIL templates can be test-sent from the email editor.");
        if (await SuppressionService.IsSuppressedAsync(c, null, recipient, ct))
            throw new BusinessRuleException("email_suppressed", $"{recipient} is on the suppression list; remove it first or use another address.");

        var ctx = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (input.EntityType is not null && input.EntityId is not null)
            foreach (var kv in await _loader.LoadAsync(c, input.EntityType, input.EntityId.Value, null, ct)) ctx[kv.Key] = kv.Value;
        if (input.Context is { ValueKind: JsonValueKind.Object } sample)
            foreach (var p in sample.EnumerateObject()) ctx[p.Name] = p.Value.Clone();
        ctx.TryAdd("unsubscribeUrl", "#unsubscribe-test");
        var row = new MessageTemplateRow(t.Id, t.Code, t.Channel, t.Purpose, t.Language, t.Name, t.Subject, t.Body, null, true) { TextBody = t.TextBody };
        var rendered = MessageRenderer.Render(row, ctx);
        var subject = "[TEST] " + (rendered.Subject ?? t.Name);
        if (subject.Length > 300) subject = subject[..300];

        var logId = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.MessageDeliveryLogs (Channel, Purpose, Recipient, TemplateCode, Subject, Body, Status, Error)
OUTPUT INSERTED.Id VALUES ('EMAIL', 'TRANSACTIONAL', @recipient, @Code, @subject, @Body, 'QUEUED', @note)",
            new { recipient, t.Code, subject, rendered.Body, note = $"Template test send by user {_user.UserId}" }, cancellationToken: ct));
        ProviderTestResult result;
        try
        {
            var r = await _email.SendAsync(new EmailEnvelope(recipient, null, subject, rendered.Body,
                new Dictionary<string, string> { ["X-XFlow-Message-Id"] = logId.ToString() }, TextBody: rendered.Text, DeliveryLogId: logId), ct);
            result = new ProviderTestResult(DeliveryStatuses.Sent, r.Provider, r.ProviderMessageId, null, logId);
        }
        catch (ProviderNotConfiguredException ex) { result = new ProviderTestResult(DeliveryStatuses.Blocked, null, null, ex.Message, logId); }
        catch (Exception ex) when (ex is not OperationCanceledException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Template {Code} test send failed", t.Code);
            result = new ProviderTestResult(DeliveryStatuses.Failed, null, null, ex is ProviderRejectedException ? ex.Message : "Sending failed; see the server log.", logId);
        }
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.MessageDeliveryLogs SET Status=@Status, Provider=@Provider, ProviderMessageId=@ProviderMessageId, Error=@Error,
    BlockReason=CASE WHEN @Status='BLOCKED' THEN 'NO_PROVIDER' END, SentAt=CASE WHEN @Status='SENT' THEN SYSUTCDATETIME() END WHERE Id=@logId",
            new { result.Status, result.Provider, result.ProviderMessageId, Error = SendingDomainService.Clip(result.Error, 1900), logId }, cancellationToken: ct));
        await _audit.WriteAsync(c, null, "email_template.test_sent", "MESSAGE_TEMPLATE", templateId, null, new { recipient, result.Status }, ct);
        return result;
    }
}
