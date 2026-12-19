using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

/// <summary>Events that change a lead's engagement (handled by <see cref="LeadEngagementRescoreHandler"/>).</summary>
public static class EngagementEvents
{
    /// <summary>First open of a campaign e-mail by a recipient (published by the campaign tracking pixel).</summary>
    public const string CampaignEmailOpened = "campaign.email_opened";
    /// <summary>A DONE interaction (call, meeting, demo...) logged on a lead / customer by a user.</summary>
    public const string ActivityLogged = "activity.logged";

    public static readonly string[] All = { EventTypes.CampaignLinkClicked, ZaloSmsCodes.MessageReplied, CampaignEmailOpened, ActivityLogged };
}

/// <summary>Counts a lead's engagement from the CRM records (<see cref="LeadEngagementFacts"/>).</summary>
public static class LeadEngagement
{
    /// <summary>Activity types that are real two-way interactions logged by staff (notes and system entries do not count).</summary>
    public static readonly string[] InteractionTypes = { "CALL", "MEETING", "DEMO", "CONSULT", "APPOINTMENT" };

    internal const string FactsSql = @"
SELECT
  (SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE LeadId = @leadId AND FirstOpenedAt IS NOT NULL)
  + (SELECT COUNT(*) FROM mkt.NurtureStepRuns r JOIN mkt.NurtureEnrollments e ON e.Id = r.EnrollmentId WHERE e.LeadId = @leadId AND r.FirstOpenedAt IS NOT NULL) AS EmailOpens,
  (SELECT COUNT(*) FROM mkt.CampaignRecipients WHERE LeadId = @leadId AND FirstClickedAt IS NOT NULL)
  + (SELECT COUNT(*) FROM mkt.NurtureStepRuns r JOIN mkt.NurtureEnrollments e ON e.Id = r.EnrollmentId WHERE e.LeadId = @leadId AND r.FirstClickedAt IS NOT NULL) AS LinkClicks,
  (SELECT COUNT(*) FROM mkt.MessageReplies WHERE LeadId = @leadId)
  + (SELECT COUNT(*) FROM mkt.InboundMessages WHERE EntityType = 'LEAD' AND EntityId = @leadId) AS Replies,
  (SELECT COUNT(*) FROM crm.Activities WHERE EntityType = 'LEAD' AND EntityId = @leadId AND IsDeleted = 0 AND Status = 'DONE'
     AND ActivityType IN ('CALL','MEETING','DEMO','CONSULT','APPOINTMENT')) AS Activities";

    public static async Task<LeadEngagementFacts> LoadAsync(IDbConnection conn, IDbTransaction? tx, long leadId, CancellationToken ct)
    {
        var r = await conn.QuerySingleAsync<(int EmailOpens, int LinkClicks, int Replies, int Activities)>(
            new CommandDefinition(FactsSql, new { leadId }, tx, cancellationToken: ct));
        return new LeadEngagementFacts(r.EmailOpens, r.LinkClicks, r.Replies, r.Activities);
    }
}

/// <summary>
/// Re-scores a lead when its engagement changes: an e-mail opened, a campaign / nurture link clicked, a reply received (message.replied)
/// or an interaction logged. The new score, grade and explanation lines are stored on the lead, an ENGAGEMENT_RESCORE entry is written to
/// the enrichment log (old → new score with the engagement explanation) and the change is audited. Idempotent: replaying an event
/// recomputes the same score and writes nothing when nothing changed. Converted, merged and deleted leads are left untouched.
/// </summary>
public sealed class LeadEngagementRescoreHandler : IDomainEventHandler
{
    private readonly IDbConnectionFactory _db;
    private readonly IServiceProvider _services;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<LeadEngagementRescoreHandler> _log;

    public LeadEngagementRescoreHandler(IDbConnectionFactory db, IServiceProvider services, IAuditWriter audit, IClock clock, ILogger<LeadEngagementRescoreHandler> log)
    { _db = db; _services = services; _audit = audit; _clock = clock; _log = log; }

    public string Name => "leads.engagement_rescore";
    public bool CanHandle(string eventType) => EngagementEvents.All.Contains(eventType);

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        var leadId = LeadOf(evt);
        if (leadId is null) return;
        var r = await RescoreAsync(leadId.Value, evt.EventType, ct);
        if (r is not null)
            _log.LogInformation("Lead {LeadId} re-scored after {EventType} #{EventId}: {Old} -> {New}", leadId, evt.EventType, evt.Id, r.Value.Old, r.Value.New);
    }

    private static long? LeadOf(DomainEventEnvelope evt)
    {
        if (evt.EventType == EngagementEvents.ActivityLogged) return evt.EntityType == "LEAD" ? evt.EntityId : null;
        if (string.IsNullOrWhiteSpace(evt.PayloadJson)) return evt.EntityType == "LEAD" ? evt.EntityId : null;
        using var doc = JsonDocument.Parse(evt.PayloadJson);
        if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("leadId", out var v) && v.ValueKind == JsonValueKind.Number)
            return v.GetInt64();
        return evt.EntityType == "LEAD" ? evt.EntityId : null;
    }

    private sealed class LeadRow
    {
        public long Id { get; set; } public string Status { get; set; } = ""; public long? MergedIntoLeadId { get; set; }
        public string? ProductLine { get; set; } public string? Industry { get; set; } public string? CompanySize { get; set; } public int? EmployeeCount { get; set; }
        public string RequestType { get; set; } = ""; public string? CompanyName { get; set; } public string? TaxCode { get; set; } public string? Email { get; set; }
        public string? Phone { get; set; } public string? NormalizedPhone { get; set; } public string? Website { get; set; } public string? Needs { get; set; }
        public string? Message { get; set; } public decimal? Budget { get; set; } public bool? HasDecisionMaker { get; set; } public string? JobTitle { get; set; }
        public bool MarketingConsent { get; set; } public int? Score { get; set; } public string? Grade { get; set; } public string? Qualification { get; set; }
        public string? Priority { get; set; } public string? ScoreReasonsJson { get; set; } public int Prior { get; set; }
    }

    /// <summary>Recomputes and stores the score; returns (old, new) or null when the lead is not re-scorable or nothing changed.</summary>
    public async Task<(int? Old, int New)?> RescoreAsync(long leadId, string reason, CancellationToken ct)
    {
        var cfg = _services.GetService<ILeadScoringConfigProvider>() is { } p ? await p.GetAsync(ct) : null;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var l = await conn.QuerySingleOrDefaultAsync<LeadRow>(new CommandDefinition(@"
SELECT l.Id, l.Status, l.MergedIntoLeadId, l.ProductLine, l.Industry, l.CompanySize, l.EmployeeCount, l.RequestType, l.CompanyName, l.TaxCode, l.Email,
       l.Phone, l.NormalizedPhone, l.Website, l.Needs, l.Message, l.Budget, l.HasDecisionMaker, l.JobTitle, l.MarketingConsent, l.Score, l.Grade,
       l.Qualification, l.Priority, l.ScoreReasonsJson,
       (SELECT COUNT(*) FROM crm.Leads o WHERE o.IsDeleted = 0 AND o.Id < l.Id
          AND ((l.NormalizedPhone IS NOT NULL AND o.NormalizedPhone = l.NormalizedPhone) OR (l.NormalizedEmail IS NOT NULL AND o.NormalizedEmail = l.NormalizedEmail)
               OR (l.TaxCode IS NOT NULL AND o.TaxCode = l.TaxCode))) AS Prior
FROM crm.Leads l WITH (UPDLOCK, ROWLOCK) WHERE l.Id = @leadId AND l.IsDeleted = 0", new { leadId }, tx, cancellationToken: ct));
        if (l is null || l.Status is LeadStatuses.Converted or LeadStatuses.Duplicate || l.MergedIntoLeadId is not null) { await tx.RollbackAsync(ct); return null; }

        var engagement = await LeadEngagement.LoadAsync(conn, tx, leadId, ct);
        var s = LeadScorer.Score(new LeadScoringInput
        {
            ProductLine = l.ProductLine, Industry = l.Industry, CompanySize = l.CompanySize, EmployeeCount = l.EmployeeCount, RequestType = l.RequestType,
            CompanyName = l.CompanyName, TaxCode = l.TaxCode, Email = l.Email, Phone = l.NormalizedPhone ?? l.Phone, Website = l.Website, Needs = l.Needs,
            Message = l.Message, Budget = l.Budget, HasDecisionMaker = l.HasDecisionMaker, JobTitle = l.JobTitle, InteractionCount = l.Prior,
            MarketingConsent = l.MarketingConsent, Engagement = engagement
        }, cfg);
        var reasonsJson = JsonDefaults.Serialize(s.Reasons);
        if (s.Score == l.Score && s.Grade == l.Grade && s.Qualification == l.Qualification && s.Priority == l.Priority && reasonsJson == l.ScoreReasonsJson)
        {
            await tx.RollbackAsync(ct);
            return null;
        }
        var now = _clock.UtcNow;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET Score=@Score, Grade=@Grade, Qualification=@Qualification, ScoreReasonsJson=@reasonsJson, ScoredAt=@now, Priority=@Priority
WHERE Id=@leadId", new { leadId, s.Score, s.Grade, s.Qualification, reasonsJson, now, s.Priority }, tx, cancellationToken: ct));
        var engagementWhy = s.Reasons.FirstOrDefault(x => x.Criterion == "engagement");
        await LeadEnrichmentLog.WriteAsync(conn, tx, leadId, new[]
        {
            new LeadEnrichmentLog.Entry(LeadEngineSteps.EngagementRescore, "score", l.Score?.ToString(), $"{s.Score} ({s.Grade})",
                $"{reason}: {engagementWhy?.Explanation} [{engagementWhy?.Points}/{engagementWhy?.MaxPoints}]")
        }, null, ct);
        await _audit.WriteAsync(conn, tx, "lead.rescored", "LEAD", leadId, new { l.Score, l.Grade, l.Qualification, l.Priority },
            new { s.Score, s.Grade, s.Qualification, s.Priority, trigger = reason, engagement }, ct);
        await tx.CommitAsync(ct);
        return (l.Score, s.Score);
    }
}
