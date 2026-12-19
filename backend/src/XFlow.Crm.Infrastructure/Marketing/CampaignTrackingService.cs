using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Marketing;

/// <summary>
/// Open pixel and click redirect of campaign messages (public, HMAC-signed tokens). Records mkt.CampaignEvents, updates the recipient's
/// open/click counters, bumps LastActivityAt of the lead / contact and publishes campaign.link_clicked (first click per recipient and link)
/// so automation can react (raise lead score, create a call task ...). A click also counts as an open (images are often blocked).
/// </summary>
public sealed class CampaignTrackingService
{
    private readonly IDbConnectionFactory _db;
    private readonly IEventPublisher _events;
    private readonly CampaignTrackingKey _key;
    private readonly IClock _clock;
    private readonly ILogger<CampaignTrackingService> _log;

    public CampaignTrackingService(IDbConnectionFactory db, IEventPublisher events, CampaignTrackingKey key, IClock clock, ILogger<CampaignTrackingService> log)
    { _db = db; _events = events; _key = key; _clock = clock; _log = log; }

    private sealed record RecipientRow(long Id, long CampaignId, string Recipient, string EntityType, long EntityId, long? LeadId, long? ContactId, long? CustomerId,
        string? VariantKey, string CampaignCode, string CampaignName, string Channel);

    private const string RecipientSql = @"
SELECT r.Id, r.CampaignId, r.Recipient, r.EntityType, r.EntityId, r.LeadId, r.ContactId, r.CustomerId, r.VariantKey, c.Code AS CampaignCode, c.Name AS CampaignName, c.Channel
FROM mkt.CampaignRecipients r JOIN mkt.Campaigns c ON c.Id = r.CampaignId
WHERE r.Id=@rid AND c.IsDeleted=0";

    /// <summary>Records an open. Invalid tokens are ignored (the pixel is always served).</summary>
    public async Task<bool> RecordOpenAsync(string? token, string? ip, string? userAgent, CancellationToken ct)
    {
        var t = TrackingToken.Verify(_key.Key, token);
        if (t is not { Kind: 'o' }) return false;
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await c.QuerySingleOrDefaultAsync<RecipientRow>(new CommandDefinition(RecipientSql, new { rid = t.RecipientId }, tx, cancellationToken: ct));
        if (r is null) { await tx.RollbackAsync(ct); return false; }
        var now = _clock.UtcNow;
        var firstOpen = r.LeadId is not null && await c.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
            "SELECT FirstOpenedAt FROM mkt.CampaignRecipients WITH (UPDLOCK) WHERE Id=@Id", new { r.Id }, tx, cancellationToken: ct)) is null;
        await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO mkt.CampaignEvents (CampaignId, RecipientId, EventType, IpAddress, UserAgent, OccurredAt) VALUES (@CampaignId, @Id, 'OPEN', @ip, @ua, @now);
UPDATE mkt.CampaignRecipients SET OpenCount=OpenCount+1, FirstOpenedAt=COALESCE(FirstOpenedAt, @now) WHERE Id=@Id;",
            new { r.CampaignId, r.Id, ip = Clip(ip, 64), ua = Clip(userAgent, 500), now }, tx, cancellationToken: ct));
        await TouchPersonAsync(c, tx, r, now, ct);
        if (firstOpen) // engagement of the lead changed: the lead engine re-scores it (crm LeadEngagementRescoreHandler)
            await _events.PublishAsync(c, tx, new DomainEventMessage("campaign.email_opened", CampaignEventTypes.EntityType, r.CampaignId,
                new { campaignId = r.CampaignId, campaignCode = r.CampaignCode, recipientId = r.Id, leadId = r.LeadId, channel = r.Channel }), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Records a click and returns the stored destination of the link, or null when the token is invalid or the link does not belong to the
    /// recipient's campaign (the caller answers 404 – never redirects to anything that is not stored with the campaign).
    /// </summary>
    public async Task<string?> RecordClickAsync(string? token, string? ip, string? userAgent, CancellationToken ct)
    {
        var t = TrackingToken.Verify(_key.Key, token);
        if (t is not { Kind: 'c', LinkId: { } linkId }) return null;
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await c.QuerySingleOrDefaultAsync<RecipientRow>(new CommandDefinition(RecipientSql, new { rid = t.RecipientId }, tx, cancellationToken: ct));
        var link = r is null ? default : await c.QuerySingleOrDefaultAsync<(long Id, string LinkKey, string TargetUrl, string Url, bool IsAuto)>(new CommandDefinition(
            "SELECT Id, LinkKey, TargetUrl, Url, IsAuto FROM mkt.CampaignLinks WHERE Id=@linkId AND CampaignId=@cid", new { linkId, cid = r.CampaignId }, tx, cancellationToken: ct));
        if (r is null || link.Id == 0 || CampaignLinkBuilder.ParseDestination(link.TargetUrl) is null)
        {
            await tx.RollbackAsync(ct);
            _log.LogWarning("Rejected campaign click token for recipient {RecipientId} link {LinkId}", t.RecipientId, linkId);
            return null;
        }
        var now = _clock.UtcNow;
        // serialise clicks of one recipient so "first click" is decided exactly once
        await c.ExecuteAsync(new CommandDefinition("EXEC sp_getapplock @Resource=@res, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000",
            new { res = $"mkt:click:{r.Id}" }, tx, cancellationToken: ct));
        var previous = await c.QuerySingleAsync<(int ForLink, int Any)>(new CommandDefinition(@"
SELECT COALESCE(SUM(CASE WHEN LinkId=@linkId THEN 1 ELSE 0 END), 0), COUNT(*) FROM mkt.CampaignEvents WHERE RecipientId=@rid AND EventType='CLICK'",
            new { rid = r.Id, linkId }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO mkt.CampaignEvents (CampaignId, RecipientId, EventType, LinkId, IpAddress, UserAgent, OccurredAt) VALUES (@CampaignId, @Id, 'CLICK', @linkId, @ip, @ua, @now);
UPDATE mkt.CampaignRecipients SET ClickCount=ClickCount+1, FirstClickedAt=COALESCE(FirstClickedAt, @now), FirstOpenedAt=COALESCE(FirstOpenedAt, @now) WHERE Id=@Id;",
            new { r.CampaignId, r.Id, linkId, ip = Clip(ip, 64), ua = Clip(userAgent, 500), now }, tx, cancellationToken: ct));
        await TouchPersonAsync(c, tx, r, now, ct);
        if (previous.Any == 0) await AddActivityAsync(c, tx, r, link.IsAuto ? link.Url : link.LinkKey, now, ct);
        if (previous.ForLink == 0)
        {
            var ownerUserId = await OwnerAsync(c, tx, r, ct);
            await _events.PublishAsync(c, tx, new DomainEventMessage(EventTypes.CampaignLinkClicked, CampaignEventTypes.EntityType, r.CampaignId, new
            {
                campaignId = r.CampaignId, campaignCode = r.CampaignCode, campaignName = r.CampaignName, channel = r.Channel, recipientId = r.Id,
                recipient = r.Recipient, recipientEntityType = r.EntityType, recipientEntityId = r.EntityId, leadId = r.LeadId, contactId = r.ContactId,
                customerId = r.CustomerId, variant = r.VariantKey, linkKey = link.LinkKey, url = link.TargetUrl, autoTracked = link.IsAuto, firstClick = previous.Any == 0, ownerUserId
            }), ct);
        }
        await tx.CommitAsync(ct);
        return link.TargetUrl;
    }

    private static async Task TouchPersonAsync(SqlConnection c, SqlTransaction tx, RecipientRow r, DateTime now, CancellationToken ct)
    {
        if (r.LeadId is not null)
            await c.ExecuteAsync(new CommandDefinition(
                "UPDATE crm.Leads SET LastActivityAt=@now WHERE Id=@LeadId AND IsDeleted=0 AND (LastActivityAt IS NULL OR LastActivityAt < @now)",
                new { r.LeadId, now }, tx, cancellationToken: ct));
        if (r.ContactId is not null)
            await c.ExecuteAsync(new CommandDefinition(
                "UPDATE crm.Contacts SET LastActivityAt=@now WHERE Id=@ContactId AND IsDeleted=0 AND (LastActivityAt IS NULL OR LastActivityAt < @now)",
                new { r.ContactId, now }, tx, cancellationToken: ct));
    }

    /// <summary>First click of a recipient is written to the CRM timeline of the lead (or contact) as a SYSTEM activity.</summary>
    private static Task AddActivityAsync(SqlConnection c, SqlTransaction tx, RecipientRow r, string linkLabel, DateTime now, CancellationToken ct)
    {
        var (entityType, entityId) = r.LeadId is { } lid ? ("LEAD", lid) : r.ContactId is { } cid ? ("CONTACT", cid) : (null, 0L);
        if (entityType is null) return Task.CompletedTask;
        var subject = $"Nhấp liên kết '{linkLabel}' trong chiến dịch {r.CampaignCode} - {r.CampaignName}";
        return c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt)
VALUES (@entityType, @entityId, @CustomerId, 'SYSTEM', @subject, @content, @now)",
            new { entityType, entityId, r.CustomerId, subject = subject.Length > 300 ? subject[..300] : subject,
                  content = $"Kênh {r.Channel}, người nhận {r.Recipient}", now }, tx, cancellationToken: ct));
    }

    private static Task<long?> OwnerAsync(SqlConnection c, SqlTransaction tx, RecipientRow r, CancellationToken ct) =>
        r.LeadId is not null
            ? c.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT OwnerUserId FROM crm.Leads WHERE Id=@LeadId", new { r.LeadId }, tx, cancellationToken: ct))
            : r.CustomerId is not null
                ? c.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT OwnerUserId FROM crm.Customers WHERE Id=@CustomerId", new { r.CustomerId }, tx, cancellationToken: ct))
                : Task.FromResult<long?>(null);

    private static string? Clip(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
