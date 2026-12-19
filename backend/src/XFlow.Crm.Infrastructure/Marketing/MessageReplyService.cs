using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Marketing;

/// <summary>Inbound reply posted by the inbound integration (mail gateway, Zalo OA webhook relay, SMS MO forwarder).</summary>
public sealed class InboundReplyInput
{
    /// <summary>EMAIL, ZALO or SMS.</summary>
    public string? Channel { get; set; }
    /// <summary>Sender address: e-mail address or phone number (Zalo: the phone number of the follower).</summary>
    public string? From { get; set; }
    /// <summary>Provider message id; makes the call idempotent (same id → same reply).</summary>
    public string? MessageId { get; set; }
    /// <summary>Provider message id of the message being answered (our MessageDeliveryLogs.ProviderMessageId), when the provider gives it.</summary>
    public string? InReplyTo { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public string? Subject { get; set; }
    /// <summary>Text of the reply; only the first 1000 characters are kept.</summary>
    public string? Text { get; set; }
}

public sealed class MarkRepliedInput
{
    public string? Note { get; set; }
}

public sealed record ReplyRecorded(long ReplyId, bool Duplicate, string Channel, string Sender, long? LeadId, long? ContactId, long? CustomerId, long? CampaignId,
    int WokenExecutions);

public sealed record MessageReplyItem(long Id, string Channel, string Sender, long? LeadId, string? LeadName, long? ContactId, string? ContactName, long? CustomerId,
    string? CustomerName, long? CampaignId, string? CampaignName, string? Subject, string? Snippet, string Source, DateTime ReceivedAt, long? RecordedBy,
    string? RecordedByName, string? Note);

/// <summary>
/// Records replies of customers (email / Zalo / SMS): resolves the person by the normalised sender address, links the message being
/// answered (delivery log → campaign), writes an activity on the lead / customer and wakes up the workflow executions waiting for a
/// reply of that person (wait_for_reply node). Used by the inbound integration endpoint and by the staff "mark as replied" action.
/// </summary>
public sealed class MessageReplyService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<MessageReplyService> _log;
    private readonly IEventPublisher? _events;

    public MessageReplyService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<MessageReplyService> log,
        IEventPublisher? events = null)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; _events = events; }

    public static readonly string[] ReplyChannels = { Channels.Email, Channels.Zalo, Channels.Sms };
    private static readonly Regex MessageIdRegex = new(@"^[\x21-\x7E]{1,200}$", RegexOptions.Compiled);

    private sealed record Person(long? LeadId, long? ContactId, long? CustomerId);

    // ------------------------------------------------------------------ inbound integration
    public async Task<ReplyRecorded> RecordInboundAsync(long applicationId, string applicationCode, InboundReplyInput input, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var channel = input.Channel?.Trim().ToUpperInvariant();
        if (channel is null || !ReplyChannels.Contains(channel)) errors["channel"] = new[] { "channel must be EMAIL, ZALO or SMS." };
        var sender = channel is null ? null : RecipientNormalizer.Normalize(channel == Channels.Email ? Channels.Email : Channels.Sms, input.From);
        if (sender is null) errors["from"] = new[] { channel == Channels.Email ? "from must be a valid e-mail address." : "from must be a valid Vietnamese phone number." };
        if (input.MessageId is not null && !MessageIdRegex.IsMatch(input.MessageId)) errors["messageId"] = new[] { "messageId must be 1-200 printable ASCII characters." };
        if (input.InReplyTo is not null && input.InReplyTo.Length > 200) errors["inReplyTo"] = new[] { "inReplyTo must be at most 200 characters." };
        if (input.Subject is { Length: > 300 }) errors["subject"] = new[] { "subject must be at most 300 characters." };
        var now = _clock.UtcNow;
        var receivedAt = input.ReceivedAt is { } ra ? DateTime.SpecifyKind(ra.Kind == DateTimeKind.Local ? ra.ToUniversalTime() : ra, DateTimeKind.Utc) : now;
        if (receivedAt > now.AddMinutes(5)) errors["receivedAt"] = new[] { "receivedAt cannot be in the future." };
        if (receivedAt < now.AddDays(-365)) errors["receivedAt"] = new[] { "receivedAt is older than one year." };
        if (errors.Count > 0) throw new ValidationException("One or more fields are invalid.", errors);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        if (input.MessageId is not null)
        {
            var existing = await conn.QueryFirstOrDefaultAsync<(long Id, string Channel, string Sender, long? LeadId, long? ContactId, long? CustomerId, long? CampaignId)?>(
                new CommandDefinition(@"SELECT Id, Channel, Sender, LeadId, ContactId, CustomerId, CampaignId FROM mkt.MessageReplies WITH (UPDLOCK, HOLDLOCK)
WHERE SourceApplicationId=@applicationId AND ExternalMessageId=@MessageId", new { applicationId, input.MessageId }, tx, cancellationToken: ct));
            if (existing is { } e)
            {
                await tx.CommitAsync(ct);
                return new ReplyRecorded(e.Id, true, e.Channel, e.Sender, e.LeadId, e.ContactId, e.CustomerId, e.CampaignId, 0);
            }
        }
        var person = await ResolvePersonAsync(conn, tx, channel!, sender!, ct);
        var (deliveryLogId, campaignId) = await ResolveAnsweredMessageAsync(conn, tx, channel!, sender!, input.InReplyTo, receivedAt, ct);
        var snippet = input.Text is null ? null : Cut(Regex.Replace(input.Text, @"\s+", " ").Trim(), 1000);
        var (replyId, woken) = await InsertAsync(conn, tx, channel!, sender!, person, deliveryLogId, campaignId, Cut(input.Subject?.Trim(), 300), snippet, "INTEGRATION",
            applicationId, input.MessageId, receivedAt, null, null, $"Phản hồi {channel} từ {sender} (qua {applicationCode})", ct);
        await _audit.WriteAsync(conn, tx, "REPLY_RECEIVED", "MESSAGE_REPLY", replyId, null,
            new { channel, sender, person.LeadId, person.ContactId, person.CustomerId, campaignId, applicationCode, input.MessageId }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Inbound {Channel} reply {ReplyId} from {App}: lead {LeadId} contact {ContactId} customer {CustomerId}, woke {Woken} execution(s)",
            channel, replyId, applicationCode, person.LeadId, person.ContactId, person.CustomerId, woken);
        return new ReplyRecorded(replyId, false, channel!, sender!, person.LeadId, person.ContactId, person.CustomerId, campaignId, woken);
    }

    // ------------------------------------------------------------------ staff: mark a waiting recipient as replied
    public async Task<ReplyRecorded> MarkRepliedAsync(long waitId, MarkRepliedInput input, CancellationToken ct = default)
    {
        var note = input.Note?.Trim();
        if (note is { Length: > 500 }) throw ValidationException.For("note", "note must be at most 500 characters.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var w = await conn.QueryFirstOrDefaultAsync<(long Id, long ExecutionId, string Channel, long? LeadId, long? ContactId, long? CustomerId, string? Email, string? Phone,
            string Status, string ExecStatus)?>(new CommandDefinition(@"
SELECT w.Id, w.ExecutionId, w.Channel, w.LeadId, w.ContactId, w.CustomerId, w.Email, w.Phone, w.Status, e.Status
FROM wf.ReplyWaits w WITH (UPDLOCK) JOIN wf.WorkflowExecutions e ON e.Id = w.ExecutionId WHERE w.Id=@waitId", new { waitId }, tx, cancellationToken: ct))
            ?? throw new NotFoundException("ReplyWait", waitId);
        if (w.Status != "WAITING" || w.ExecStatus != "WAITING")
            throw new BusinessRuleException("reply_wait_not_waiting", $"This recipient is no longer waiting for a reply (wait {w.Status}, execution {w.ExecStatus}).");
        var channel = w.Channel != "ANY" ? w.Channel : w.Email is not null ? Channels.Email : w.Phone is not null ? Channels.Sms : Channels.Email;
        var sender = (channel == Channels.Email ? w.Email : w.Phone) ?? w.Email ?? w.Phone ?? "manual";
        var now = _clock.UtcNow;
        var (replyId, woken) = await InsertAsync(conn, tx, channel, sender, new Person(w.LeadId, w.ContactId, w.CustomerId), null, null, null, null, "MANUAL",
            null, null, now, _user.UserId, note, $"Đánh dấu khách đã phản hồi ({channel})", ct);
        await _audit.WriteAsync(conn, tx, "REPLY_MARKED", "WORKFLOW_EXECUTION", w.ExecutionId, new { WaitStatus = w.Status },
            new { ReplyId = replyId, WaitId = waitId, Channel = channel, Note = note }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("User {UserId} marked wait {WaitId} (execution {ExecutionId}) as replied: reply {ReplyId}", _user.UserId, waitId, w.ExecutionId, replyId);
        return new ReplyRecorded(replyId, false, channel, sender, w.LeadId, w.ContactId, w.CustomerId, null, woken);
    }

    // ------------------------------------------------------------------ listing
    public async Task<PagedResult<MessageReplyItem>> ListAsync(long? leadId, long? contactId, long? customerId, long? campaignId, string? channel, PageRequest page,
        CancellationToken ct = default)
    {
        var where = new List<string> { "1=1" };
        if (leadId is not null) where.Add("r.LeadId=@leadId");
        if (contactId is not null) where.Add("r.ContactId=@contactId");
        if (customerId is not null) where.Add("r.CustomerId=@customerId");
        if (campaignId is not null) where.Add("r.CampaignId=@campaignId");
        if (!string.IsNullOrWhiteSpace(channel)) where.Add("r.Channel=@channel");
        var w = string.Join(" AND ", where);
        var p = new { leadId, contactId, customerId, campaignId, channel = channel?.Trim().ToUpperInvariant(), offset = page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.MessageReplies r WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<MessageReplyItem>(new CommandDefinition($@"
SELECT r.Id, r.Channel, r.Sender, r.LeadId, l.FullName AS LeadName, r.ContactId, ct.FullName AS ContactName, r.CustomerId, cu.Name AS CustomerName,
       r.CampaignId, cp.Name AS CampaignName, r.Subject, r.Snippet, r.Source, r.ReceivedAt, r.RecordedBy, u.FullName AS RecordedByName, r.Note
FROM mkt.MessageReplies r
LEFT JOIN crm.Leads l ON l.Id = r.LeadId LEFT JOIN crm.Contacts ct ON ct.Id = r.ContactId LEFT JOIN crm.Customers cu ON cu.Id = r.CustomerId
LEFT JOIN mkt.Campaigns cp ON cp.Id = r.CampaignId LEFT JOIN sec.Users u ON u.Id = r.RecordedBy
WHERE {w} ORDER BY r.ReceivedAt DESC, r.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<MessageReplyItem>(items, total, page.SafePage, page.SafePageSize);
    }

    // ------------------------------------------------------------------ internals
    private static async Task<Person> ResolvePersonAsync(IDbConnection conn, IDbTransaction tx, string channel, string sender, CancellationToken ct)
    {
        string? email = channel == Channels.Email ? ContactNormalizer.NormalizeEmail(sender) : null;
        string? phone = channel == Channels.Email ? null : ContactNormalizer.NormalizePhone("+" + sender);
        var lead = await conn.QueryFirstOrDefaultAsync<(long Id, long? CustomerId, long? ContactId)?>(new CommandDefinition(@"
SELECT TOP 1 Id, CustomerId, ContactId FROM crm.Leads
WHERE IsDeleted=0 AND ((@email IS NOT NULL AND NormalizedEmail=@email) OR (@phone IS NOT NULL AND NormalizedPhone=@phone))
ORDER BY CASE WHEN Status='DUPLICATE' THEN 1 ELSE 0 END, COALESCE(LastActivityAt, CreatedAt) DESC, Id DESC", new { email, phone }, tx, cancellationToken: ct));
        var contact = await conn.QueryFirstOrDefaultAsync<(long Id, long CustomerId)?>(new CommandDefinition(@"
SELECT TOP 1 Id, CustomerId FROM crm.Contacts
WHERE IsDeleted=0 AND ((@email IS NOT NULL AND NormalizedEmail=@email) OR (@phone IS NOT NULL AND NormalizedPhone=@phone))
ORDER BY CASE WHEN @contactId IS NOT NULL AND Id=@contactId THEN 0 ELSE 1 END, IsPrimary DESC, Id DESC",
            new { email, phone, contactId = lead?.ContactId }, tx, cancellationToken: ct));
        return new Person(lead?.Id, contact?.Id ?? lead?.ContactId, contact?.CustomerId ?? lead?.CustomerId);
    }

    /// <summary>The message being answered: by provider message id when given, else the last message sent to the sender on the channel (30 days).</summary>
    private static async Task<(long? DeliveryLogId, long? CampaignId)> ResolveAnsweredMessageAsync(IDbConnection conn, IDbTransaction tx, string channel, string sender,
        string? inReplyTo, DateTime receivedAt, CancellationToken ct)
    {
        var log = await conn.QueryFirstOrDefaultAsync<long?>(new CommandDefinition(@"
SELECT TOP 1 Id FROM mkt.MessageDeliveryLogs
WHERE Channel=@channel AND Status IN ('SENT','DELIVERED','OPENED','CLICKED')
  AND ((@inReplyTo IS NOT NULL AND ProviderMessageId=@inReplyTo) OR (Recipient=@sender AND COALESCE(SentAt, CreatedAt) <= @receivedAt AND COALESCE(SentAt, CreatedAt) >= @from))
ORDER BY CASE WHEN @inReplyTo IS NOT NULL AND ProviderMessageId=@inReplyTo THEN 0 ELSE 1 END, COALESCE(SentAt, CreatedAt) DESC",
            new { channel, sender, inReplyTo, receivedAt, from = receivedAt.AddDays(-30) }, tx, cancellationToken: ct));
        if (log is null) return (null, null);
        var campaign = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT TOP 1 CampaignId FROM mkt.CampaignRecipients WHERE DeliveryLogId=@log", new { log }, tx, cancellationToken: ct));
        return (log, campaign);
    }

    private async Task<(long ReplyId, int Woken)> InsertAsync(SqlConnection conn, SqlTransaction tx, string channel, string sender, Person person, long? deliveryLogId,
        long? campaignId, string? subject, string? snippet, string source, long? applicationId, string? externalId, DateTime receivedAt, long? recordedBy,
        string? note, string activitySubject, CancellationToken ct)
    {
        var replyId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.MessageReplies (Channel, Sender, LeadId, ContactId, CustomerId, InReplyToDeliveryLogId, CampaignId, Subject, Snippet, Source,
    SourceApplicationId, ExternalMessageId, ReceivedAt, RecordedBy, Note)
OUTPUT INSERTED.Id
VALUES (@channel, @sender, @LeadId, @ContactId, @CustomerId, @deliveryLogId, @campaignId, @subject, @snippet, @source,
    @applicationId, @externalId, @receivedAt, @recordedBy, @note)",
            new
            {
                channel, sender, person.LeadId, person.ContactId, person.CustomerId, deliveryLogId, campaignId, subject, snippet, source, applicationId, externalId,
                receivedAt, recordedBy, note
            }, tx, cancellationToken: ct));

        // timeline: the reply is an interaction of the lead (or of the customer of the contact)
        var activityType = channel; // EMAIL / ZALO / SMS are activity types
        if (person.LeadId is not null || person.CustomerId is not null)
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt, UserId, CreatedBy)
VALUES (@entityType, @entityId, @CustomerId, @activityType, @subjectText, @content, @receivedAt, @recordedBy, @recordedBy);
IF @LeadId IS NOT NULL UPDATE crm.Leads SET LastActivityAt = CASE WHEN LastActivityAt IS NULL OR LastActivityAt < @receivedAt THEN @receivedAt ELSE LastActivityAt END WHERE Id=@LeadId;",
                new
                {
                    entityType = person.LeadId is not null ? "LEAD" : "CUSTOMER", entityId = person.LeadId ?? person.CustomerId, person.CustomerId, person.LeadId,
                    activityType, subjectText = Cut(subject is null ? activitySubject : $"{activitySubject}: {subject}", 300),
                    content = snippet ?? note, receivedAt, recordedBy
                }, tx, cancellationToken: ct));

        // engagement of the lead changed: the lead engine re-scores it (crm LeadEngagementRescoreHandler)
        if (person.LeadId is not null && _events is not null)
            await _events.PublishAsync(conn, tx, new DomainEventMessage(XFlow.Crm.Core.Messaging.ZaloSmsCodes.MessageReplied, "LEAD", person.LeadId.Value,
                new { channel, replyId, leadId = person.LeadId, contactId = person.ContactId, campaignId, deliveryLogId, source }), ct);

        // wake up the executions waiting for this person's reply: the worker resumes them and the node takes the 'replied' branch
        var woken = await conn.ExecuteAsync(new CommandDefinition($@"
UPDATE e SET ResumeAt = @now
FROM wf.WorkflowExecutions e
WHERE e.Status = 'WAITING' AND EXISTS (
    SELECT 1 FROM wf.ReplyWaits w JOIN mkt.MessageReplies r ON r.Id = @replyId AND {CampaignNodeRunner.ReplyMatchSql}
    WHERE w.ExecutionId = e.Id AND w.Status = 'WAITING')", new { replyId, now = _clock.UtcNow }, tx, cancellationToken: ct));
        return (replyId, woken);
    }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
