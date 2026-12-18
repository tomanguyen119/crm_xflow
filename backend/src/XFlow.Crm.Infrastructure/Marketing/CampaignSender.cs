using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Marketing;

/// <summary>Result of one send-worker pass.</summary>
public sealed record CampaignSendRun(int CampaignsStarted, int Processed, int Sent, int Skipped, int Failed, int CampaignsCompleted, int CampaignsPaused);

/// <summary>
/// Sends due campaigns through <see cref="IMessageDispatcher"/> (MessageService): consent, unsubscribe, frequency cap, providers and delivery
/// logs are all enforced there. Throttled per campaign (ThrottlePerMinute), resumable (recipients are claimed with a lease) and
/// idempotent per recipient: the MessageService DedupeKey is derived from the recipient row, so re-processing a recipient after a crash
/// returns the earlier delivery instead of sending twice.
/// </summary>
public sealed class CampaignSender
{
    private const string MessagePurpose = "MARKETING";
    private readonly IDbConnectionFactory _db;
    private readonly IMessageDispatcher _messages;
    private readonly IEventPublisher _events;
    private readonly IAuditWriter _audit;
    private readonly MarketingOptions _opt;
    private readonly CampaignTrackingKey _key;
    private readonly PublicUrlResolver _urls;
    private readonly ILogger<CampaignSender> _log;

    public CampaignSender(IDbConnectionFactory db, IMessageDispatcher messages, IEventPublisher events, IAuditWriter audit, MarketingOptions opt,
        CampaignTrackingKey key, PublicUrlResolver urls, ILogger<CampaignSender> log)
    { _db = db; _messages = messages; _events = events; _audit = audit; _opt = opt; _key = key; _urls = urls; _log = log; }

    private sealed record DueCampaign(long Id, string Code, string Name, string Channel, string Language, int ThrottlePerMinute, string TemplateCode, bool AutoTracking);

    private sealed class Claimed
    {
        public long Id { get; set; }
        public string Recipient { get; set; } = "";
        public string EntityType { get; set; } = "";
        public long EntityId { get; set; }
        public long? LeadId { get; set; }
        public long? ContactId { get; set; }
        public long? CustomerId { get; set; }
        public string? VariantKey { get; set; }
        public int SendAttemptNo { get; set; }
        public int Attempts { get; set; }
    }

    /// <summary>One pass: start due SCHEDULED campaigns, send the next throttled batch of every SENDING campaign, complete finished ones.</summary>
    public async Task<CampaignSendRun> RunOnceAsync(DateTime now, CancellationToken ct = default)
    {
        int started = 0, processed = 0, sent = 0, skipped = 0, failed = 0, completed = 0, paused = 0;
        await using var c = await _db.OpenAsync(ct);

        var due = (await c.QueryAsync<long>(new CommandDefinition(@"SELECT Id FROM mkt.Campaigns
WHERE Status='SCHEDULED' AND IsDeleted=0 AND (ScheduledAt IS NULL OR ScheduledAt <= @now) ORDER BY COALESCE(ScheduledAt, UpdatedAt), Id",
            new { now }, cancellationToken: ct))).ToList();
        foreach (var id in due)
        {
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
            var n = await c.ExecuteAsync(new CommandDefinition(
                "UPDATE mkt.Campaigns SET Status='SENDING', StartedAt=COALESCE(StartedAt, @now) WHERE Id=@id AND Status='SCHEDULED'", new { id, now }, tx, cancellationToken: ct));
            if (n == 1)
            {
                await _audit.WriteAsync(c, tx, "campaign.sending_started", CampaignEventTypes.EntityType, id, new { status = CampaignStatuses.Scheduled },
                    new { status = CampaignStatuses.Sending }, ct);
                started++;
            }
            await tx.CommitAsync(ct);
        }

        var sending = (await c.QueryAsync<DueCampaign>(new CommandDefinition(@"
SELECT c.Id, c.Code, c.Name, c.Channel, c.Language, c.ThrottlePerMinute, t.Code AS TemplateCode, c.AutoTracking
FROM mkt.Campaigns c JOIN mkt.MessageTemplates t ON t.Id = c.TemplateId
WHERE c.Status='SENDING' AND c.IsDeleted=0 ORDER BY c.StartedAt, c.Id", cancellationToken: ct))).ToList();
        var baseUrl = sending.Count > 0 ? await _urls.GetAsync(ct) : null;

        foreach (var cp in sending)
        {
            var result = await SendBatchAsync(c, cp, baseUrl, now, ct);
            processed += result.Processed; sent += result.Sent; skipped += result.Skipped; failed += result.Failed;
            if (result.Paused) { paused++; continue; }
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
            var n = await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.Campaigns SET Status='COMPLETED', CompletedAt=@now
WHERE Id=@id AND Status='SENDING' AND NOT EXISTS (SELECT 1 FROM mkt.CampaignRecipients WHERE CampaignId=@id AND Status='QUEUED')",
                new { id = cp.Id, now }, tx, cancellationToken: ct));
            if (n == 1)
            {
                await _audit.WriteAsync(c, tx, "campaign.completed", CampaignEventTypes.EntityType, cp.Id, new { status = CampaignStatuses.Sending },
                    new { status = CampaignStatuses.Completed }, ct);
                completed++;
                _log.LogInformation("Campaign {CampaignId} {Code} completed", cp.Id, cp.Code);
            }
            await tx.CommitAsync(ct);
        }
        return new CampaignSendRun(started, processed, sent, skipped, failed, completed, paused);
    }

    private sealed record BatchResult(int Processed, int Sent, int Skipped, int Failed, bool Paused);

    private async Task<BatchResult> SendBatchAsync(SqlConnection c, DueCampaign cp, string? baseUrl, DateTime now, CancellationToken ct)
    {
        // throttle: never more than ThrottlePerMinute attempts in any rolling minute; spread over the worker interval
        var lastMinute = await c.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE CampaignId=@id AND LastAttemptAt > @since", new { id = cp.Id, since = now.AddMinutes(-1) }, cancellationToken: ct));
        var perTick = (int)Math.Ceiling(cp.ThrottlePerMinute * Math.Clamp(_opt.WorkerIntervalSeconds, 1, 60) / 60.0);
        var take = Math.Min(Math.Min(cp.ThrottlePerMinute - lastMinute, perTick), _opt.MaxBatchPerTick);
        if (take <= 0) return new BatchResult(0, 0, 0, 0, false);

        var claimed = (await c.QueryAsync<Claimed>(new CommandDefinition(@"
SET TRANSACTION ISOLATION LEVEL READ COMMITTED; -- pooled connections keep the last isolation level; READPAST needs READ COMMITTED
WITH next AS (
    SELECT TOP (@take) * FROM mkt.CampaignRecipients WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE CampaignId=@id AND Status='QUEUED' AND (LockedUntil IS NULL OR LockedUntil < @now)
    ORDER BY Id)
UPDATE next SET LockedUntil=@lease, Attempts=Attempts+1, LastAttemptAt=@now
OUTPUT inserted.Id, inserted.Recipient, inserted.EntityType, inserted.EntityId, inserted.LeadId, inserted.ContactId, inserted.CustomerId, inserted.VariantKey,
       inserted.SendAttemptNo, inserted.Attempts;",
            new { id = cp.Id, take, now, lease = now.AddMinutes(Math.Max(1, _opt.LeaseMinutes)) }, cancellationToken: ct))).OrderBy(x => x.Id).ToList();
        if (claimed.Count == 0) return new BatchResult(0, 0, 0, 0, false);

        var variants = (await CampaignService.VariantsAsync(c, null, cp.Id, ct)).ToDictionary(v => v.Key, v => v.Subject);
        var links = await CampaignService.LinksAsync(c, null, cp.Id, ct);
        var autoLinkIds = links.ToDictionary(l => l.Key, l => l.Id, StringComparer.Ordinal);
        int processed = 0, sent = 0, skipped = 0, failed = 0;
        for (var i = 0; i < claimed.Count; i++)
        {
            var r = claimed[i];
            var status = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Status FROM mkt.Campaigns WHERE Id=@id", new { id = cp.Id }, cancellationToken: ct));
            if (status != CampaignStatuses.Sending)
            {
                await ReleaseAsync(c, claimed.Skip(i).Select(x => x.Id), ct);
                return new BatchResult(processed, sent, skipped, failed, status == CampaignStatuses.Paused);
            }
            processed++;
            var person = await LoadPersonAsync(c, r, ct);
            if (person is null)
            {
                await FinishAsync(c, r, RecipientStatuses.Skipped, "RECORD_DELETED", "The lead/contact was deleted after the audience was built", null, now, ct);
                skipped++;
                continue;
            }
            var ctx = BuildContext(cp, r, person, links, baseUrl);
            var dedupe = r.SendAttemptNo == 0 ? $"mkt:{cp.Id}:{r.Id}" : $"mkt:{cp.Id}:{r.Id}:{r.SendAttemptNo}";
            var subject = r.VariantKey is not null && variants.TryGetValue(r.VariantKey, out var s) ? s : null;
            SendResult res;
            try
            {
                var tracker = cp.Channel == Channels.Email && cp.AutoTracking && baseUrl is not null
                    ? new AutoTracker(c, cp, r.Id, baseUrl, _key.Key, autoLinkIds) : null;
                res = await _messages.SendAsync(new OutboundMessage(cp.Channel, MessagePurpose, r.Recipient, cp.TemplateCode, cp.Language, ctx,
                    CampaignEventTypes.EntityType, cp.Id, null, dedupe, subject), new SendOptions(EmailBodyTransformer: tracker), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Campaign {CampaignId} recipient {RecipientId}: send attempt {Attempt} threw", cp.Id, r.Id, r.Attempts);
                if (r.Attempts >= 3)
                {
                    await FinishAsync(c, r, RecipientStatuses.Failed, null, Clip(ex.Message), null, now, ct);
                    failed++;
                }
                else await ReleaseAsync(c, new[] { r.Id }, ct);
                continue;
            }

            switch (res.Status)
            {
                case DeliveryStatuses.Sent or DeliveryStatuses.Delivered:
                    await MarkSentAsync(c, cp, r, person, res.DeliveryLogId, now, ct);
                    sent++;
                    break;
                case DeliveryStatuses.Blocked when res.BlockReason is BlockReasons.NoProvider or BlockReasons.DailyLimit or BlockReasons.DomainUnverified or BlockReasons.SmsBudget:
                    // nothing left the system: keep the recipient queued (next attempt uses a new dedupe key) and pause the campaign
                    await PauseForProviderAsync(c, cp, r, res, ct);
                    await ReleaseAsync(c, claimed.Skip(i + 1).Select(x => x.Id), ct);
                    return new BatchResult(processed, sent, skipped, failed, true);
                case DeliveryStatuses.Blocked:
                    await FinishAsync(c, r, RecipientStatuses.Skipped, res.BlockReason, res.Error, res.DeliveryLogId, now, ct);
                    skipped++;
                    break;
                case DeliveryStatuses.Queued:
                    // an earlier attempt stopped between MessageService's QUEUED claim and the provider answer: delivery state unknown
                    await FinishAsync(c, r, RecipientStatuses.Failed, CampaignSkipReasons.Interrupted,
                        "A previous send attempt was interrupted before the provider confirmed it; not retried to avoid a duplicate message", res.DeliveryLogId, now, ct);
                    failed++;
                    break;
                default:
                    await FinishAsync(c, r, RecipientStatuses.Failed, null, res.Error, res.DeliveryLogId, now, ct);
                    failed++;
                    break;
            }
        }
        return new BatchResult(processed, sent, skipped, failed, false);
    }

    private sealed record Person(string? FullName, string? Email, string? Phone, string? CompanyName, string? CustomerName, string? LeadCode, string? ProductLine,
        bool MarketingConsent, long? OwnerUserId);

    private static async Task<Person?> LoadPersonAsync(SqlConnection c, Claimed r, CancellationToken ct)
    {
        if (r.LeadId is { } leadId)
            return await c.QuerySingleOrDefaultAsync<Person>(new CommandDefinition(@"
SELECT l.FullName, l.Email, l.Phone, l.CompanyName, cu.Name AS CustomerName, l.Code AS LeadCode, l.ProductLine, l.MarketingConsent, l.OwnerUserId
FROM crm.Leads l LEFT JOIN crm.Customers cu ON cu.Id = l.CustomerId WHERE l.Id=@leadId AND l.IsDeleted=0", new { leadId }, cancellationToken: ct));
        if (r.ContactId is { } contactId)
            return await c.QuerySingleOrDefaultAsync<Person>(new CommandDefinition(@"
SELECT ct.FullName, ct.Email, ct.Phone, cu.Name AS CompanyName, cu.Name AS CustomerName, CAST(NULL AS VARCHAR(20)) AS LeadCode, CAST(NULL AS VARCHAR(30)) AS ProductLine,
       ct.MarketingConsent, cu.OwnerUserId
FROM crm.Contacts ct LEFT JOIN crm.Customers cu ON cu.Id = ct.CustomerId WHERE ct.Id=@contactId AND ct.IsDeleted=0", new { contactId }, cancellationToken: ct));
        return null;
    }

    private Dictionary<string, object?> BuildContext(DueCampaign cp, Claimed r, Person p, IReadOnlyList<CampaignLinkDto> links, string? baseUrl)
    {
        var linkMap = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in links)
            linkMap[l.Key] = baseUrl is null ? l.TargetUrl : $"{baseUrl}/api/public/m/c/{TrackingToken.ForClick(_key.Key, r.Id, l.Id)}";
        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["fullName"] = p.FullName, ["email"] = p.Email, ["phone"] = p.Phone, ["companyName"] = p.CompanyName ?? p.CustomerName,
            ["customerName"] = p.CustomerName ?? p.CompanyName, ["leadCode"] = p.LeadCode,
            ["productName"] = p.ProductLine is null ? null : ProductLines.DisplayName(p.ProductLine),
            ["marketingConsent"] = p.MarketingConsent,
            ["campaignName"] = cp.Name, ["campaignCode"] = cp.Code,
            ["link"] = linkMap,
            ["openPixelUrl"] = baseUrl is null ? null : $"{baseUrl}/api/public/m/o/{TrackingToken.ForOpen(_key.Key, r.Id)}",
        };
    }

    /// <summary>
    /// Automatic tracking of one recipient's rendered e-mail: every trackable href becomes a signed click URL of a stored campaign link
    /// (registered on first sight, so the redirect still only goes to stored URLs) and the open pixel is injected when missing.
    /// </summary>
    private sealed class AutoTracker : IEmailBodyTransformer
    {
        private readonly SqlConnection _c;
        private readonly DueCampaign _cp;
        private readonly long _recipientId;
        private readonly string _baseUrl;
        private readonly byte[] _key;
        private readonly Dictionary<string, long> _linkIds;

        public AutoTracker(SqlConnection c, DueCampaign cp, long recipientId, string baseUrl, byte[] key, Dictionary<string, long> linkIds)
        { _c = c; _cp = cp; _recipientId = recipientId; _baseUrl = baseUrl; _key = key; _linkIds = linkIds; }

        public async Task<string> TransformAsync(string htmlBody, string? unsubscribeUrl, CancellationToken ct)
        {
            var tracked = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var url in HtmlLinkRewriter.FindHrefs(htmlBody).Select(h => h.Url).Distinct(StringComparer.Ordinal))
            {
                if (!CampaignAutoTracking.IsTrackable(url, _baseUrl, unsubscribeUrl)) continue;
                var key = CampaignAutoTracking.KeyFor(url);
                if (!_linkIds.TryGetValue(key, out var linkId))
                {
                    linkId = await CampaignLinkStore.EnsureAutoLinkAsync(_c, null, _cp.Id, _cp.Code, _cp.Channel, url, ct);
                    _linkIds[key] = linkId;
                }
                tracked[url] = $"{_baseUrl}/api/public/m/c/{TrackingToken.ForClick(_key, _recipientId, linkId)}";
            }
            var body = tracked.Count == 0 ? htmlBody : HtmlLinkRewriter.Rewrite(htmlBody, u => tracked.GetValueOrDefault(u));
            return HtmlLinkRewriter.InjectOpenPixel(body, $"{_baseUrl}/api/public/m/o/{TrackingToken.ForOpen(_key, _recipientId)}");
        }
    }

    private async Task MarkSentAsync(SqlConnection c, DueCampaign cp, Claimed r, Person p, long logId, DateTime now, CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.CampaignRecipients
SET Status='SENT', SkipReason=NULL, Error=NULL, DeliveryLogId=@logId, SentAt=COALESCE(SentAt, @now), LockedUntil=NULL WHERE Id=@id",
            new { id = r.Id, logId, now }, tx, cancellationToken: ct));
        await _events.PublishAsync(c, tx, new DomainEventMessage(EventTypes.CampaignSent, CampaignEventTypes.EntityType, cp.Id, new
        {
            campaignId = cp.Id, campaignCode = cp.Code, campaignName = cp.Name, channel = cp.Channel, recipientId = r.Id, recipient = r.Recipient,
            recipientEntityType = r.EntityType, recipientEntityId = r.EntityId, leadId = r.LeadId, contactId = r.ContactId, customerId = r.CustomerId,
            variant = r.VariantKey, ownerUserId = p.OwnerUserId, deliveryLogId = logId
        }), ct);
        await tx.CommitAsync(ct);
    }

    private async Task PauseForProviderAsync(SqlConnection c, DueCampaign cp, Claimed r, SendResult res, CancellationToken ct)
    {
        var reason = res.BlockReason switch
        {
            BlockReasons.DailyLimit => "SMS daily limit (messaging.sms.dailyLimit) reached; resume the campaign when the limit resets.",
            BlockReasons.SmsBudget => "Monthly SMS budget (messaging.smsBudget) reached; raise the budget or resume next month.",
            BlockReasons.DomainUnverified => "Sending domain not verified: " + (res.Error ?? res.BlockReason),
            _ => "Message provider is not configured: " + (res.Error ?? res.BlockReason),
        };
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(
            "UPDATE mkt.CampaignRecipients SET SendAttemptNo=SendAttemptNo+1, LockedUntil=NULL, Error=@err WHERE Id=@id",
            new { id = r.Id, err = Clip(reason) }, tx, cancellationToken: ct));
        var n = await c.ExecuteAsync(new CommandDefinition(
            "UPDATE mkt.Campaigns SET Status='PAUSED', PausedAt=SYSUTCDATETIME(), PauseReason=@reason WHERE Id=@id AND Status='SENDING'",
            new { id = cp.Id, reason = Clip(reason) }, tx, cancellationToken: ct));
        if (n == 1)
            await _audit.WriteAsync(c, tx, "campaign.paused", CampaignEventTypes.EntityType, cp.Id, new { status = CampaignStatuses.Sending },
                new { status = CampaignStatuses.Paused, reason, blockReason = res.BlockReason }, ct);
        await tx.CommitAsync(ct);
        _log.LogWarning("Campaign {CampaignId} paused: {Reason}", cp.Id, reason);
    }

    private static Task FinishAsync(SqlConnection c, Claimed r, string status, string? reason, string? error, long? logId, DateTime now, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.CampaignRecipients
SET Status=@status, SkipReason=@reason, Error=@error, DeliveryLogId=COALESCE(@logId, DeliveryLogId), LockedUntil=NULL WHERE Id=@id",
            new { id = r.Id, status, reason, error = Clip(error), logId }, cancellationToken: ct));

    private static Task ReleaseAsync(SqlConnection c, IEnumerable<long> ids, CancellationToken ct)
    {
        var list = ids.ToList();
        return list.Count == 0 ? Task.CompletedTask
            : c.ExecuteAsync(new CommandDefinition("UPDATE mkt.CampaignRecipients SET LockedUntil=NULL WHERE Id IN @list AND Status='QUEUED'", new { list }, cancellationToken: ct));
    }

    private static string? Clip(string? s) => s is { Length: > 1900 } ? s[..1900] : s;
}

/// <summary>Background send worker (registered only when Workers:Enabled).</summary>
public sealed class CampaignSendWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly MarketingOptions _opt;
    private readonly IClock _clock;
    private readonly ILogger<CampaignSendWorker> _log;
    public CampaignSendWorker(IServiceProvider root, MarketingOptions opt, IClock clock, ILogger<CampaignSendWorker> log) { _root = root; _opt = opt; _clock = clock; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromSeconds(Math.Clamp(_opt.WorkerIntervalSeconds, 1, 60));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                var run = await scope.ServiceProvider.GetRequiredService<CampaignSender>().RunOnceAsync(_clock.UtcNow, stoppingToken);
                if (run.Processed > 0 || run.CampaignsStarted > 0)
                    _log.LogInformation("Campaign send pass: {Processed} processed ({Sent} sent, {Skipped} skipped, {Failed} failed), {Started} started, {Completed} completed",
                        run.Processed, run.Sent, run.Skipped, run.Failed, run.CampaignsStarted, run.CampaignsCompleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Campaign send pass failed"); }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
