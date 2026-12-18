using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Marketing;

public sealed class NurtureOptions
{
    /// <summary>Seconds between two passes of the nurture worker (Nurture:WorkerIntervalSeconds).</summary>
    public int WorkerIntervalSeconds { get; set; } = 60;
    /// <summary>Enrollments processed per pass.</summary>
    public int MaxPerPass { get; set; } = 200;
    /// <summary>Leads automatically enrolled per sequence and pass.</summary>
    public int MaxAutoEnrollPerPass { get; set; } = 500;
    public int LeaseMinutes { get; set; } = 5;
}

/// <summary>HMAC key of nurture open/click tokens, derived from the campaign tracking key so that tokens of one cannot be replayed on the other.</summary>
public sealed class NurtureTrackingKey
{
    public NurtureTrackingKey(CampaignTrackingKey campaignKey)
    {
        using var h = new HMACSHA256(campaignKey.Key);
        Key = h.ComputeHash(Encoding.UTF8.GetBytes("xflow-crm/nurture-tracking/v1"));
    }
    public byte[] Key { get; }
}

/// <summary>Enrollment state changes shared by the service, the worker, the event handler and the lead merge (all inside the caller's transaction).</summary>
public static class NurtureExits
{
    public static Task AddEventAsync(IDbConnection c, IDbTransaction tx, long enrollmentId, long? stepId, string type, string? detail, long? userId, DateTime now,
        CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.NurtureEvents (EnrollmentId, StepId, EventType, Detail, UserId, OccurredAt)
VALUES (@enrollmentId, @stepId, @type, @detail, @userId, @now)",
            new { enrollmentId, stepId, type, detail = detail is { Length: > 1000 } ? detail[..1000] : detail, userId, now }, tx, cancellationToken: ct));

    /// <summary>Stops an ACTIVE enrollment; false when it was no longer active (idempotent).</summary>
    public static async Task<bool> ExitEnrollmentAsync(IDbConnection c, IDbTransaction tx, long enrollmentId, string reason, string? note, DateTime now, long? userId,
        CancellationToken ct)
    {
        var n = await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureEnrollments
SET Status='EXITED', ExitReason=@reason, ExitNote=@note, ExitedAt=@now, NextDueAt=NULL, LockedUntil=NULL WHERE Id=@enrollmentId AND Status='ACTIVE'",
            new { enrollmentId, reason, note, now }, tx, cancellationToken: ct));
        if (n == 0) return false;
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureStepRuns SET Status='SKIPPED', SkipReason='ENROLLMENT_EXITED', ProcessedAt=@now WHERE EnrollmentId=@enrollmentId AND Status='PENDING'",
            new { enrollmentId, now }, tx, cancellationToken: ct));
        await AddEventAsync(c, tx, enrollmentId, null, NurtureCodes.EvExited, note is null ? reason : $"{reason}: {note}", userId, now, ct);
        return true;
    }

    public static async Task<int> ExitLeadAsync(IDbConnection c, IDbTransaction tx, long leadId, string reason, string? note, DateTime now, long? userId, CancellationToken ct)
    {
        var ids = (await c.QueryAsync<long>(new CommandDefinition("SELECT Id FROM mkt.NurtureEnrollments WHERE LeadId=@leadId AND Status='ACTIVE'",
            new { leadId }, tx, cancellationToken: ct))).ToList();
        var n = 0;
        foreach (var id in ids) n += await ExitEnrollmentAsync(c, tx, id, reason, note, now, userId, ct) ? 1 : 0;
        return n;
    }

    /// <summary>Records a reply on the enrollment and its last sent step (first reply only); exits when the sequence exits on reply. Returns true when it exited.</summary>
    public static async Task<bool> RecordReplyAsync(IDbConnection c, IDbTransaction tx, long enrollmentId, string detail, DateTime now, long? userId, CancellationToken ct)
    {
        var first = await c.ExecuteAsync(new CommandDefinition(
            "UPDATE mkt.NurtureEnrollments SET RepliedAt=@now WHERE Id=@enrollmentId AND RepliedAt IS NULL AND Status='ACTIVE'", new { enrollmentId, now }, tx, cancellationToken: ct));
        if (first == 0) return false;
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureStepRuns SET RepliedAt=@now
WHERE Id = (SELECT TOP 1 Id FROM mkt.NurtureStepRuns WHERE EnrollmentId=@enrollmentId AND Status='SENT' ORDER BY ProcessedAt DESC, Id DESC)",
            new { enrollmentId, now }, tx, cancellationToken: ct));
        await AddEventAsync(c, tx, enrollmentId, null, NurtureCodes.EvReplied, detail, userId, now, ct);
        var exitOnReply = await c.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT s.ExitOnReply FROM mkt.NurtureEnrollments e JOIN mkt.NurtureSequences s ON s.Id=e.SequenceId WHERE e.Id=@enrollmentId", new { enrollmentId }, tx, cancellationToken: ct));
        return exitOnReply && await ExitEnrollmentAsync(c, tx, enrollmentId, NurtureCodes.ExitReplied, null, now, userId, ct);
    }

    internal sealed class LeadFacts
    {
        public long Id { get; set; }
        public string Status { get; set; } = "";
        public bool IsDeleted { get; set; }
        public long? MergedIntoLeadId { get; set; }
        public bool HasOpportunity { get; set; }
    }

    internal static Task<LeadFacts?> LeadFactsAsync(IDbConnection c, IDbTransaction? tx, long leadId, CancellationToken ct) =>
        c.QuerySingleOrDefaultAsync<LeadFacts>(new CommandDefinition(@"
SELECT l.Id, l.Status, l.IsDeleted, l.MergedIntoLeadId,
  CAST(CASE WHEN l.ConvertedOpportunityId IS NOT NULL OR EXISTS (SELECT 1 FROM crm.Opportunities o WHERE o.LeadId = l.Id AND o.IsDeleted = 0) THEN 1 ELSE 0 END AS BIT) AS HasOpportunity
FROM crm.Leads l WHERE l.Id=@leadId", new { leadId }, tx, cancellationToken: ct));

    /// <summary>Applies the exit conditions that do not depend on a channel (converted, opportunity, disqualified, replied, deleted, merged) to every
    /// active enrollment of the lead. Returns the number of enrollments that exited.</summary>
    public static async Task<int> EvaluateLeadAsync(IDbConnection c, IDbTransaction tx, long leadId, DateTime now, CancellationToken ct)
    {
        var lead = await LeadFactsAsync(c, tx, leadId, ct);
        if (lead is null) return 0;
        var rows = (await c.QueryAsync<(long Id, bool ExitOnReply, bool ExitOnConverted, bool ExitOnUnsubscribe, bool ExitOnOpportunity, bool ExitOnDisqualified, DateTime? RepliedAt)>(
            new CommandDefinition(@"SELECT e.Id, s.ExitOnReply, s.ExitOnConverted, s.ExitOnUnsubscribe, s.ExitOnOpportunity, s.ExitOnDisqualified, e.RepliedAt
FROM mkt.NurtureEnrollments e JOIN mkt.NurtureSequences s ON s.Id = e.SequenceId WHERE e.LeadId=@leadId AND e.Status='ACTIVE'", new { leadId }, tx, cancellationToken: ct))).ToList();
        var n = 0;
        foreach (var r in rows)
        {
            var reason = NurtureExitEvaluator.Evaluate(new NurtureExitFlags(r.ExitOnReply, r.ExitOnConverted, r.ExitOnUnsubscribe, r.ExitOnOpportunity, r.ExitOnDisqualified),
                new NurtureExitFacts(lead.IsDeleted, lead.MergedIntoLeadId is not null, lead.Status, lead.HasOpportunity, r.RepliedAt is not null, false));
            if (reason is not null && await ExitEnrollmentAsync(c, tx, r.Id, reason, null, now, null, ct)) n++;
        }
        return n;
    }

    /// <summary>Creates an ACTIVE enrollment scheduled for the first step, or returns why the lead is skipped.</summary>
    internal static async Task<(long? EnrollmentId, string? SkipReason)> EnrollAsync(IDbConnection c, IDbTransaction tx, NurtureService.SequenceRow s, long leadId,
        string source, long? segmentId, DateTime now, long? userId, IHolidayCalendar holidays, CancellationToken ct)
    {
        var lead = await LeadFactsAsync(c, tx, leadId, ct);
        if (lead is null || lead.IsDeleted) return (null, "LEAD_NOT_FOUND");
        if (lead.MergedIntoLeadId is not null) return (null, "LEAD_MERGED");
        if (!NurtureExitEvaluator.EnrollableStatuses.Contains(lead.Status)) return (null, "LEAD_STATUS_" + lead.Status);
        var active = await c.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM mkt.NurtureEnrollments WITH (UPDLOCK, HOLDLOCK) WHERE SequenceId=@sid AND LeadId=@leadId AND Status='ACTIVE'",
            new { sid = s.Id, leadId }, tx, cancellationToken: ct));
        if (active > 0) return (null, "ALREADY_ENROLLED");
        var first = await c.QueryFirstOrDefaultAsync<(long Id, int DelayDays, int DelayHours)>(new CommandDefinition(
            "SELECT TOP 1 Id, DelayDays, DelayHours FROM mkt.NurtureSteps WHERE SequenceId=@sid AND IsDeleted=0 ORDER BY SortOrder, Id", new { sid = s.Id }, tx, cancellationToken: ct));
        if (first.Id == 0) return (null, "NO_STEPS");
        var due = NurtureSchedule.Due(now, first.DelayDays, first.DelayHours, s.Window, holidays);
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.NurtureEnrollments (SequenceId, LeadId, Status, Source, SegmentId, NextStepId, NextDueAt, EnrolledAt, EnrolledBy)
OUTPUT INSERTED.Id VALUES (@sid, @leadId, 'ACTIVE', @source, @segmentId, @step, @due, @now, @userId)",
            new { sid = s.Id, leadId, source, segmentId, step = first.Id, due, now, userId }, tx, cancellationToken: ct));
        await AddEventAsync(c, tx, id, null, NurtureCodes.EvEnrolled, source, userId, now, ct);
        return (id, null);
    }
}

/// <summary>
/// The nurture worker: automatic enrollment (sequences with AutoEnroll, for leads created or changed after activation and never enrolled in that
/// sequence) and sending of due steps. Each step of an enrollment produces exactly one mkt.NurtureStepRuns row (unique per enrollment and step)
/// and goes through <see cref="IMessageDispatcher"/> with a dedupe key, so consent, unsubscribe, the weekly frequency cap and the SMS budget are
/// enforced there and a re-run after a crash never sends twice. Steps only go out inside the sequence's business-hours window (Vietnam time).
/// </summary>
public sealed class NurtureEngine
{
    private const string Purpose = MessagePurposes.Marketing;
    private readonly IDbConnectionFactory _db;
    private readonly IMessageDispatcher _messages;
    private readonly IHolidayCalendar _holidays;
    private readonly PublicUrlResolver _urls;
    private readonly NurtureTrackingKey _key;
    private readonly NurtureOptions _opt;
    private readonly ILogger<NurtureEngine> _log;

    public NurtureEngine(IDbConnectionFactory db, IMessageDispatcher messages, IHolidayCalendar holidays, PublicUrlResolver urls, NurtureTrackingKey key,
        NurtureOptions opt, ILogger<NurtureEngine> log)
    { _db = db; _messages = messages; _holidays = holidays; _urls = urls; _key = key; _opt = opt; _log = log; }

    public async Task<NurtureRunResult> RunOnceAsync(DateTime now, CancellationToken ct = default)
    {
        var auto = await AutoEnrollAsync(now, ct);
        int processed = 0, sent = 0, skipped = 0, failed = 0, deferred = 0, exited = 0, completed = 0;
        await using var c = await _db.OpenAsync(ct);
        var claimed = (await c.QueryAsync<long>(new CommandDefinition(@"
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
WITH next AS (
    SELECT TOP (@take) e.* FROM mkt.NurtureEnrollments e WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE e.Status='ACTIVE' AND e.NextDueAt <= @now AND (e.LockedUntil IS NULL OR e.LockedUntil < @now)
      AND EXISTS (SELECT 1 FROM mkt.NurtureSequences s WHERE s.Id = e.SequenceId AND s.Status = 'ACTIVE')
    ORDER BY e.NextDueAt, e.Id)
UPDATE next SET LockedUntil=@lease OUTPUT inserted.Id;",
            new { take = Math.Max(1, _opt.MaxPerPass), now, lease = now.AddMinutes(Math.Max(1, _opt.LeaseMinutes)) }, cancellationToken: ct))).OrderBy(x => x).ToList();
        string? baseUrl = null;
        if (claimed.Count > 0) baseUrl = await _urls.GetAsync(ct);
        foreach (var id in claimed)
        {
            try
            {
                var outcome = await ProcessAsync(c, id, baseUrl, now, ct);
                processed++;
                switch (outcome)
                {
                    case Outcome.Sent: sent++; break;
                    case Outcome.Skipped: skipped++; break;
                    case Outcome.Failed: failed++; break;
                    case Outcome.Deferred: deferred++; break;
                    case Outcome.Exited: exited++; break;
                    case Outcome.Completed: completed++; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Nurture enrollment {EnrollmentId}: processing failed; retried on the next pass", id);
                await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureEnrollments SET LockedUntil=NULL WHERE Id=@id", new { id }, cancellationToken: ct));
            }
        }
        return new NurtureRunResult(auto, processed, sent, skipped, failed, deferred, exited, completed);
    }

    // ------------------------------------------------------------------------------------------- automatic enrollment
    private async Task<int> AutoEnrollAsync(DateTime now, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var ids = (await c.QueryAsync<long>(new CommandDefinition(
            "SELECT Id FROM mkt.NurtureSequences WHERE Status='ACTIVE' AND AutoEnroll=1 AND IsDeleted=0 ORDER BY Id", cancellationToken: ct))).ToList();
        var total = 0;
        foreach (var sid in ids)
        {
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var s = await NurtureService.LoadSequenceAsync(c, tx, sid, ct, forUpdate: true);
            if (s.Status != NurtureCodes.Active || !s.AutoEnroll || s.ActivatedAt is null) { await tx.RollbackAsync(ct); continue; }
            var statuses = AssignmentRuleMatcher.SplitList(s.AutoStatuses);
            if (statuses.Count == 0) statuses = NurtureExitEvaluator.EnrollableStatuses;
            var grades = AssignmentRuleMatcher.SplitList(s.AutoGrades);
            var lines = AssignmentRuleMatcher.SplitList(s.AutoProductLines);
            var leads = (await c.QueryAsync<long>(new CommandDefinition($@"
SELECT TOP (@take) l.Id FROM crm.Leads l
WHERE l.IsDeleted = 0 AND l.MergedIntoLeadId IS NULL AND l.Status IN @statuses
  AND (l.CreatedAt >= @activatedAt OR l.UpdatedAt >= @activatedAt)
  AND (@minScore IS NULL OR l.Score >= @minScore) AND (@maxScore IS NULL OR l.Score <= @maxScore)
  {(grades.Count > 0 ? "AND l.Grade IN @grades" : "")} {(lines.Count > 0 ? "AND l.ProductLine IN @lines" : "")}
  AND NOT EXISTS (SELECT 1 FROM mkt.NurtureEnrollments e WHERE e.SequenceId = @sid AND e.LeadId = l.Id)
ORDER BY l.Id",
                new { take = Math.Max(1, _opt.MaxAutoEnrollPerPass), statuses, activatedAt = s.ActivatedAt, minScore = s.AutoMinScore, maxScore = s.AutoMaxScore, grades, lines, sid },
                tx, cancellationToken: ct))).ToList();
            var n = 0;
            foreach (var leadId in leads)
                if ((await NurtureExits.EnrollAsync(c, tx, s, leadId, NurtureCodes.SourceAuto, null, now, null, _holidays, ct)).EnrollmentId is not null) n++;
            await tx.CommitAsync(ct);
            if (n > 0) _log.LogInformation("Nurture sequence {SequenceId}: {Count} leads enrolled automatically", sid, n);
            total += n;
        }
        return total;
    }

    // ------------------------------------------------------------------------------------------- sending
    private enum Outcome { Sent, Skipped, Failed, Deferred, Exited, Completed, Waiting }

    private sealed class Ctx
    {
        public long Id { get; set; }
        public long SequenceId { get; set; }
        public long LeadId { get; set; }
        public string Status { get; set; } = "";
        public long? NextStepId { get; set; }
        public DateTime? NextDueAt { get; set; }
        public int Deferrals { get; set; }
        public int SendAttemptNo { get; set; }
        public DateTime? RepliedAt { get; set; }
        public string SequenceName { get; set; } = "";
        public string SequenceStatus { get; set; } = "";
        public bool ExitOnReply { get; set; }
        public bool ExitOnConverted { get; set; }
        public bool ExitOnUnsubscribe { get; set; }
        public bool ExitOnOpportunity { get; set; }
        public bool ExitOnDisqualified { get; set; }
        public byte SendWindowStartHour { get; set; }
        public byte SendWindowEndHour { get; set; }
        public string SendDays { get; set; } = "";
        public bool SkipHolidays { get; set; }
        public NurtureWindow Window => new(SendWindowStartHour, SendWindowEndHour, SendDays, SkipHolidays);
    }

    private sealed class StepRow
    {
        public long Id { get; set; }
        public int SortOrder { get; set; }
        public string? Name { get; set; }
        public string Channel { get; set; } = "";
        public bool IsDeleted { get; set; }
        public string TemplateCode { get; set; } = "";
        public string TemplateLanguage { get; set; } = "vi";
    }

    private sealed class Person
    {
        public string? Code { get; set; }
        public string? FullName { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? NormalizedPhone { get; set; }
        public string? CompanyName { get; set; }
        public string? CustomerName { get; set; }
        public string? ProductLine { get; set; }
        public long? OwnerUserId { get; set; }
        public string? OwnerName { get; set; }
    }

    private async Task<Outcome> ProcessAsync(SqlConnection c, long id, string? baseUrl, DateTime now, CancellationToken ct)
    {
        var x = await c.QuerySingleAsync<Ctx>(new CommandDefinition(@"
SELECT e.Id, e.SequenceId, e.LeadId, e.Status, e.NextStepId, e.NextDueAt, e.Deferrals, e.SendAttemptNo, e.RepliedAt, s.Name AS SequenceName, s.Status AS SequenceStatus,
  s.ExitOnReply, s.ExitOnConverted, s.ExitOnUnsubscribe, s.ExitOnOpportunity, s.ExitOnDisqualified, s.SendWindowStartHour, s.SendWindowEndHour, s.SendDays, s.SkipHolidays
FROM mkt.NurtureEnrollments e JOIN mkt.NurtureSequences s ON s.Id = e.SequenceId WHERE e.Id=@id", new { id }, cancellationToken: ct));
        if (x.Status != NurtureCodes.EnrollmentActive || x.SequenceStatus != NurtureCodes.Active) { await ReleaseAsync(c, id, ct); return Outcome.Waiting; }
        var flags = new NurtureExitFlags(x.ExitOnReply, x.ExitOnConverted, x.ExitOnUnsubscribe, x.ExitOnOpportunity, x.ExitOnDisqualified);
        var lead = await NurtureExits.LeadFactsAsync(c, null, x.LeadId, ct);
        var reason = NurtureExitEvaluator.Evaluate(flags, new NurtureExitFacts(lead is null || lead.IsDeleted, lead?.MergedIntoLeadId is not null, lead?.Status ?? "",
            lead?.HasOpportunity ?? false, x.RepliedAt is not null, false));
        if (reason is not null) return await ExitAsync(c, x, reason, null, now, ct);

        var step = x.NextStepId is null ? null : await c.QuerySingleOrDefaultAsync<StepRow>(new CommandDefinition(@"
SELECT st.Id, st.SortOrder, st.Name, st.Channel, st.IsDeleted, t.Code AS TemplateCode, t.Language AS TemplateLanguage
FROM mkt.NurtureSteps st JOIN mkt.MessageTemplates t ON t.Id = st.TemplateId WHERE st.Id=@sid", new { sid = x.NextStepId }, cancellationToken: ct));
        if (step is null) return await CompleteAsync(c, x, now, ct);

        if (!NurtureSchedule.IsInWindow(now, x.Window, _holidays))
        {
            var at = NurtureSchedule.Align(now, x.Window, _holidays);
            await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureEnrollments SET NextDueAt=@at, LockedUntil=NULL WHERE Id=@id", new { id, at }, cancellationToken: ct));
            return Outcome.Waiting;
        }

        var person = await c.QuerySingleAsync<Person>(new CommandDefinition(@"
SELECT l.Code, l.FullName, l.Email, l.Phone, l.NormalizedPhone, l.CompanyName, cu.Name AS CustomerName, l.ProductLine, l.OwnerUserId, u.FullName AS OwnerName
FROM crm.Leads l LEFT JOIN crm.Customers cu ON cu.Id = l.CustomerId LEFT JOIN sec.Users u ON u.Id = l.OwnerUserId WHERE l.Id=@leadId", new { leadId = x.LeadId }, cancellationToken: ct));
        var raw = step.Channel == Channels.Email ? person.Email : person.NormalizedPhone ?? person.Phone;
        var recipient = RecipientNormalizer.Normalize(step.Channel, raw);
        if (recipient is not null && x.ExitOnUnsubscribe)
        {
            var unsub = await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.UnsubscribeRecords WHERE Recipient=@recipient AND Channel IN (@ch, 'ALL')", new { recipient, ch = step.Channel }, cancellationToken: ct));
            if (unsub > 0) return await ExitAsync(c, x, NurtureCodes.ExitUnsubscribed, $"{step.Channel} {recipient}", now, ct);
        }

        var runId = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
IF NOT EXISTS (SELECT 1 FROM mkt.NurtureStepRuns WHERE EnrollmentId=@eid AND StepId=@sid)
    INSERT INTO mkt.NurtureStepRuns (EnrollmentId, StepId, Channel, Recipient, Status, ScheduledAt) VALUES (@eid, @sid, @ch, @recipient, 'PENDING', @due);
SELECT Id FROM mkt.NurtureStepRuns WHERE EnrollmentId=@eid AND StepId=@sid;",
            new { eid = id, sid = step.Id, ch = step.Channel, recipient = recipient ?? raw, due = x.NextDueAt }, cancellationToken: ct));
        var runStatus = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Status FROM mkt.NurtureStepRuns WHERE Id=@runId", new { runId }, cancellationToken: ct));
        if (runStatus != NurtureCodes.RunPending)
            // the step was already finished by an earlier pass that stopped before moving on: just move on
            return await AdvanceAsync(c, x, step, runId, runStatus ?? NurtureCodes.RunFailed, null, null, null, now, ct);
        if (recipient is null)
            return await AdvanceAsync(c, x, step, runId, NurtureCodes.RunSkipped, "NO_ADDRESS", $"The lead has no valid {(step.Channel == Channels.Email ? "e-mail address" : "mobile number")}", null, now, ct);

        var ctx = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["fullName"] = person.FullName, ["email"] = person.Email, ["phone"] = person.Phone, ["companyName"] = person.CompanyName ?? person.CustomerName,
            ["customerName"] = person.CustomerName ?? person.CompanyName, ["leadCode"] = person.Code,
            ["productName"] = person.ProductLine is null ? null : ProductLines.DisplayName(person.ProductLine), ["ownerName"] = person.OwnerName,
            ["sequenceName"] = x.SequenceName, ["stepName"] = step.Name,
            ["openPixelUrl"] = baseUrl is null ? null : $"{baseUrl}/api/public/nurture/o/{TrackingToken.ForOpen(_key.Key, runId)}",
        };
        var dedupe = x.SendAttemptNo == 0 ? $"nurture:{id}:{step.Id}" : $"nurture:{id}:{step.Id}:{x.SendAttemptNo}";
        var tracker = step.Channel == Channels.Email && baseUrl is not null ? new Tracker(c, runId, baseUrl, _key.Key) : null;
        SendResult res;
        try
        {
            res = await _messages.SendAsync(new OutboundMessage(step.Channel, Purpose, recipient, step.TemplateCode, step.TemplateLanguage, ctx, "LEAD", x.LeadId, null, dedupe),
                new SendOptions(EmailBodyTransformer: tracker), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Nurture enrollment {EnrollmentId} step {StepId}: send threw", id, step.Id);
            return await AdvanceAsync(c, x, step, runId, NurtureCodes.RunFailed, null, Clip(ex.Message), null, now, ct);
        }

        switch (res.Status)
        {
            case DeliveryStatuses.Sent or DeliveryStatuses.Delivered:
                return await AdvanceAsync(c, x, step, runId, NurtureCodes.RunSent, null, null, res.DeliveryLogId, now, ct);
            case DeliveryStatuses.Blocked when res.BlockReason == BlockReasons.Unsubscribed && x.ExitOnUnsubscribe:
                await FinishRunAsync(c, null, runId, NurtureCodes.RunSkipped, res.BlockReason, res.Error, res.DeliveryLogId, now, ct);
                return await ExitAsync(c, x, NurtureCodes.ExitUnsubscribed, $"{step.Channel} {recipient}", now, ct);
            case DeliveryStatuses.Blocked when res.BlockReason == BlockReasons.FrequencyCap:
                if (x.Deferrals + 1 >= NurtureCodes.MaxDeferrals)
                    return await AdvanceAsync(c, x, step, runId, NurtureCodes.RunSkipped, res.BlockReason, "Weekly frequency cap reached on every retry", res.DeliveryLogId, now, ct);
                return await DeferAsync(c, x, step, runId, res.BlockReason, NurtureSchedule.Align(now.AddDays(1), x.Window, _holidays), true, now, ct);
            case DeliveryStatuses.Blocked when res.BlockReason is BlockReasons.NoProvider or BlockReasons.DailyLimit:
                return await DeferAsync(c, x, step, runId, res.BlockReason + (res.Error is null ? "" : ": " + res.Error),
                    NurtureSchedule.Align(now.AddHours(1), x.Window, _holidays), false, now, ct);
            case DeliveryStatuses.Blocked:
                return await AdvanceAsync(c, x, step, runId, NurtureCodes.RunSkipped, res.BlockReason, res.Error, res.DeliveryLogId, now, ct);
            case DeliveryStatuses.Queued:
                return await AdvanceAsync(c, x, step, runId, NurtureCodes.RunFailed, "INTERRUPTED",
                    "An earlier send attempt was interrupted before the provider confirmed it; not retried to avoid a duplicate message", res.DeliveryLogId, now, ct);
            default:
                return await AdvanceAsync(c, x, step, runId, NurtureCodes.RunFailed, null, res.Error, res.DeliveryLogId, now, ct);
        }
    }

    private static Task ReleaseAsync(SqlConnection c, long id, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureEnrollments SET LockedUntil=NULL WHERE Id=@id", new { id }, cancellationToken: ct));

    private static async Task<int> FinishRunAsync(SqlConnection c, SqlTransaction? tx, long runId, string status, string? reason, string? error, long? logId, DateTime now,
        CancellationToken ct) =>
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureStepRuns
SET Status=@status, SkipReason=@reason, Error=@error, DeliveryLogId=COALESCE(@logId, DeliveryLogId), ProcessedAt=@now WHERE Id=@runId AND Status='PENDING'",
            new { runId, status, reason, error = Clip(error), logId, now }, tx, cancellationToken: ct));

    private async Task<Outcome> ExitAsync(SqlConnection c, Ctx x, string reason, string? note, DateTime now, CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await NurtureExits.ExitEnrollmentAsync(c, tx, x.Id, reason, note, now, null, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Nurture enrollment {EnrollmentId} (lead {LeadId}) exited: {Reason}", x.Id, x.LeadId, reason);
        return Outcome.Exited;
    }

    private static async Task<Outcome> CompleteAsync(SqlConnection c, Ctx x, DateTime now, CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var n = await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureEnrollments
SET Status='COMPLETED', CompletedAt=@now, NextStepId=NULL, NextDueAt=NULL, LockedUntil=NULL WHERE Id=@id AND Status='ACTIVE'", new { id = x.Id, now }, tx, cancellationToken: ct));
        if (n == 1) await NurtureExits.AddEventAsync(c, tx, x.Id, null, NurtureCodes.EvCompleted, null, null, now, ct);
        await tx.CommitAsync(ct);
        return Outcome.Completed;
    }

    private async Task<Outcome> DeferAsync(SqlConnection c, Ctx x, StepRow step, long runId, string reason, DateTime at, bool countDeferral, DateTime now, CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureEnrollments
SET NextDueAt=@at, Deferrals=Deferrals + @inc, SendAttemptNo=SendAttemptNo+1, LockedUntil=NULL WHERE Id=@id AND Status='ACTIVE';
UPDATE mkt.NurtureStepRuns SET SkipReason=@code WHERE Id=@runId AND Status='PENDING';",
            new { id = x.Id, at, inc = countDeferral ? 1 : 0, runId, code = reason.Split(':')[0] is var code0 && code0.Length > 50 ? code0[..50] : reason.Split(':')[0] }, tx, cancellationToken: ct));
        if (x.Deferrals == 0 || countDeferral)
            await NurtureExits.AddEventAsync(c, tx, x.Id, step.Id, NurtureCodes.EvStepDeferred, $"{reason} → {at:yyyy-MM-dd HH:mm} UTC", null, now, ct);
        await tx.CommitAsync(ct);
        return Outcome.Deferred;
    }

    /// <summary>Finishes the step run (when still pending) and moves the enrollment to the next step, or completes it after the last one.</summary>
    private async Task<Outcome> AdvanceAsync(SqlConnection c, Ctx x, StepRow step, long runId, string status, string? reason, string? error, long? logId, DateTime now,
        CancellationToken ct)
    {
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        if (await FinishRunAsync(c, tx, runId, status, reason, error, logId, now, ct) == 1)
        {
            var type = status switch { NurtureCodes.RunSent => NurtureCodes.EvStepSent, NurtureCodes.RunSkipped => NurtureCodes.EvStepSkipped, _ => NurtureCodes.EvStepFailed };
            await NurtureExits.AddEventAsync(c, tx, x.Id, step.Id, type, reason is null ? error : error is null ? reason : $"{reason}: {error}", null, now, ct);
        }
        var next = await c.QueryFirstOrDefaultAsync<(long Id, int DelayDays, int DelayHours)>(new CommandDefinition(@"
SELECT TOP 1 Id, DelayDays, DelayHours FROM mkt.NurtureSteps WHERE SequenceId=@sid AND IsDeleted=0 AND (SortOrder > @order OR (SortOrder = @order AND Id > @stepId))
ORDER BY SortOrder, Id", new { sid = x.SequenceId, order = step.SortOrder, stepId = step.Id }, tx, cancellationToken: ct));
        var sent = status == NurtureCodes.RunSent;
        Outcome outcome;
        if (next.Id == 0)
        {
            var n = await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureEnrollments
SET Status='COMPLETED', CompletedAt=@now, NextStepId=NULL, NextDueAt=NULL, Deferrals=0, SendAttemptNo=0, LockedUntil=NULL,
  LastSentAt=CASE WHEN @sent=1 THEN @now ELSE LastSentAt END
WHERE Id=@id AND Status='ACTIVE' AND NextStepId=@stepId", new { id = x.Id, now, sent, stepId = step.Id }, tx, cancellationToken: ct));
            if (n == 1) await NurtureExits.AddEventAsync(c, tx, x.Id, null, NurtureCodes.EvCompleted, null, null, now, ct);
            outcome = StatusOutcome(status);
        }
        else
        {
            var due = NurtureSchedule.Due(now, next.DelayDays, next.DelayHours, x.Window, _holidays);
            await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureEnrollments
SET NextStepId=@next, NextDueAt=@due, Deferrals=0, SendAttemptNo=0, LockedUntil=NULL, LastSentAt=CASE WHEN @sent=1 THEN @now ELSE LastSentAt END
WHERE Id=@id AND Status='ACTIVE' AND NextStepId=@stepId", new { id = x.Id, next = next.Id, due, now, sent, stepId = step.Id }, tx, cancellationToken: ct));
            outcome = StatusOutcome(status);
        }
        await tx.CommitAsync(ct);
        return outcome;
    }

    private static Outcome StatusOutcome(string status) => status switch
    {
        NurtureCodes.RunSent => Outcome.Sent,
        NurtureCodes.RunSkipped => Outcome.Skipped,
        _ => Outcome.Failed
    };

    private static string? Clip(string? s) => s is { Length: > 1900 } ? s[..1900] : s;

    /// <summary>Rewrites trackable links of a nurture e-mail to signed click URLs (stored per step run) and injects the open pixel.</summary>
    private sealed class Tracker : IEmailBodyTransformer
    {
        private readonly SqlConnection _c;
        private readonly long _runId;
        private readonly string _baseUrl;
        private readonly byte[] _key;
        public Tracker(SqlConnection c, long runId, string baseUrl, byte[] key) { _c = c; _runId = runId; _baseUrl = baseUrl; _key = key; }

        public async Task<string> TransformAsync(string htmlBody, string? unsubscribeUrl, CancellationToken ct)
        {
            var tracked = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var url in HtmlLinkRewriter.FindHrefs(htmlBody).Select(h => h.Url).Distinct(StringComparer.Ordinal))
            {
                if (!CampaignAutoTracking.IsTrackable(url, _baseUrl, unsubscribeUrl) || url.Length > 2000) continue;
                var linkId = await _c.ExecuteScalarAsync<long>(new CommandDefinition(@"
DECLARE @id BIGINT = (SELECT TOP 1 Id FROM mkt.NurtureLinks WHERE StepRunId=@runId AND Url=@url);
IF @id IS NULL BEGIN INSERT INTO mkt.NurtureLinks (StepRunId, Url) VALUES (@runId, @url); SET @id = SCOPE_IDENTITY(); END
SELECT @id;", new { runId = _runId, url }, cancellationToken: ct));
                tracked[url] = $"{_baseUrl}/api/public/nurture/c/{TrackingToken.ForClick(_key, _runId, linkId)}";
            }
            var body = tracked.Count == 0 ? htmlBody : HtmlLinkRewriter.Rewrite(htmlBody, u => tracked.GetValueOrDefault(u));
            return HtmlLinkRewriter.InjectOpenPixel(body, $"{_baseUrl}/api/public/nurture/o/{TrackingToken.ForOpen(_key, _runId)}");
        }
    }
}

/// <summary>Open pixel and click redirect of nurture e-mails (public, HMAC-signed tokens bound to one step run).</summary>
public sealed class NurtureTrackingService
{
    private readonly IDbConnectionFactory _db;
    private readonly NurtureTrackingKey _key;
    private readonly IClock _clock;
    private readonly ILogger<NurtureTrackingService> _log;

    public NurtureTrackingService(IDbConnectionFactory db, NurtureTrackingKey key, IClock clock, ILogger<NurtureTrackingService> log)
    { _db = db; _key = key; _clock = clock; _log = log; }

    private sealed record RunRow(long Id, long EnrollmentId, long StepId, long LeadId, DateTime? FirstOpenedAt, DateTime? FirstClickedAt);

    private const string RunSql = @"SELECT r.Id, r.EnrollmentId, r.StepId, e.LeadId, r.FirstOpenedAt, r.FirstClickedAt
FROM mkt.NurtureStepRuns r WITH (UPDLOCK) JOIN mkt.NurtureEnrollments e ON e.Id = r.EnrollmentId WHERE r.Id=@runId AND r.Status='SENT'";

    public async Task<bool> RecordOpenAsync(string? token, CancellationToken ct)
    {
        var t = TrackingToken.Verify(_key.Key, token);
        if (t is not { Kind: 'o' }) return false;
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await c.QuerySingleOrDefaultAsync<RunRow>(new CommandDefinition(RunSql, new { runId = t.RecipientId }, tx, cancellationToken: ct));
        if (r is null) { await tx.RollbackAsync(ct); return false; }
        var now = _clock.UtcNow;
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureStepRuns SET OpenCount=OpenCount+1, FirstOpenedAt=COALESCE(FirstOpenedAt, @now) WHERE Id=@Id",
            new { r.Id, now }, tx, cancellationToken: ct));
        if (r.FirstOpenedAt is null) await NurtureExits.AddEventAsync(c, tx, r.EnrollmentId, r.StepId, NurtureCodes.EvOpened, null, null, now, ct);
        await TouchLeadAsync(c, tx, r.LeadId, now, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Returns the stored destination of the clicked link, or null for an invalid token / a link of another step run (never an open redirect).</summary>
    public async Task<string?> RecordClickAsync(string? token, CancellationToken ct)
    {
        var t = TrackingToken.Verify(_key.Key, token);
        if (t is not { Kind: 'c', LinkId: { } linkId }) return null;
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var r = await c.QuerySingleOrDefaultAsync<RunRow>(new CommandDefinition(RunSql, new { runId = t.RecipientId }, tx, cancellationToken: ct));
        var url = r is null ? null : await c.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT Url FROM mkt.NurtureLinks WHERE Id=@linkId AND StepRunId=@runId", new { linkId, runId = r.Id }, tx, cancellationToken: ct));
        if (r is null || url is null || CampaignLinkBuilder.ParseDestination(url) is null)
        {
            await tx.RollbackAsync(ct);
            _log.LogWarning("Rejected nurture click token for run {RunId} link {LinkId}", t.RecipientId, linkId);
            return null;
        }
        var now = _clock.UtcNow;
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureStepRuns
SET ClickCount=ClickCount+1, FirstClickedAt=COALESCE(FirstClickedAt, @now), FirstOpenedAt=COALESCE(FirstOpenedAt, @now) WHERE Id=@Id", new { r.Id, now }, tx, cancellationToken: ct));
        if (r.FirstClickedAt is null)
        {
            await NurtureExits.AddEventAsync(c, tx, r.EnrollmentId, r.StepId, NurtureCodes.EvClicked, url.Length > 900 ? url[..900] : url, null, now, ct);
            await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt)
SELECT 'LEAD', l.Id, l.CustomerId, 'SYSTEM', LEFT(N'Nhấp liên kết trong chuỗi chăm sóc ' + s.Name, 300), @url, @now
FROM crm.Leads l JOIN mkt.NurtureEnrollments e ON e.LeadId = l.Id JOIN mkt.NurtureSequences s ON s.Id = e.SequenceId WHERE e.Id=@eid",
                new { eid = r.EnrollmentId, url, now }, tx, cancellationToken: ct));
        }
        if (r.FirstOpenedAt is null) await NurtureExits.AddEventAsync(c, tx, r.EnrollmentId, r.StepId, NurtureCodes.EvOpened, null, null, now, ct);
        await TouchLeadAsync(c, tx, r.LeadId, now, ct);
        await tx.CommitAsync(ct);
        return url;
    }

    private static Task TouchLeadAsync(SqlConnection c, SqlTransaction tx, long leadId, DateTime now, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.Leads SET LastActivityAt=@now WHERE Id=@leadId AND IsDeleted=0 AND (LastActivityAt IS NULL OR LastActivityAt < @now)", new { leadId, now }, tx, cancellationToken: ct));
}

/// <summary>
/// Reacts to CRM events so enrollments stop as soon as an exit condition happens (not only at the next send): lead converted / status changed,
/// opportunity created for the lead, and a re-registration of an enrolled lead (a new lead detected as its duplicate) counts as a reply.
/// </summary>
public sealed class NurtureEventHandler : IDomainEventHandler
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ILogger<NurtureEventHandler> _log;
    public NurtureEventHandler(IDbConnectionFactory db, IClock clock, ILogger<NurtureEventHandler> log) { _db = db; _clock = clock; _log = log; }

    public string Name => "nurture.exits";

    public bool CanHandle(string eventType) => eventType is EventTypes.LeadCreated or EventTypes.LeadStatusChanged or EventTypes.LeadConverted or EventTypes.OpportunityCreated;

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(evt.PayloadJson) ? "{}" : evt.PayloadJson);
        var p = doc.RootElement;
        static long? Long(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;
        static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var now = _clock.UtcNow;
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var exited = 0;
        switch (evt.EventType)
        {
            case EventTypes.LeadCreated:
                var isDuplicate = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("isDuplicate", out var d) && d.ValueKind == JsonValueKind.True;
                if (isDuplicate && Long(p, "duplicateOfLeadId") is { } original)
                {
                    var active = (await c.QueryAsync<long>(new CommandDefinition("SELECT Id FROM mkt.NurtureEnrollments WHERE LeadId=@original AND Status='ACTIVE'",
                        new { original }, tx, cancellationToken: ct))).ToList();
                    var where = Str(p, "sourceWebsite") ?? Str(p, "sourceChannel") ?? "?";
                    foreach (var eid in active)
                        exited += await NurtureExits.RecordReplyAsync(c, tx, eid, $"Registered again ({where}, {Str(p, "code")})", now, null, ct) ? 1 : 0;
                }
                break;
            case EventTypes.OpportunityCreated:
                if (Long(p, "leadId") is { } oppLead) exited += await NurtureExits.EvaluateLeadAsync(c, tx, oppLead, now, ct);
                break;
            default:
                exited += await NurtureExits.EvaluateLeadAsync(c, tx, evt.EntityId, now, ct);
                break;
        }
        await tx.CommitAsync(ct);
        if (exited > 0) _log.LogInformation("Event {EventType} #{EventId}: {Count} nurture enrollments exited", evt.EventType, evt.Id, exited);
    }
}

/// <summary>Background nurture worker (registered only when Workers:Enabled).</summary>
public sealed class NurtureWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly NurtureOptions _opt;
    private readonly IClock _clock;
    private readonly ILogger<NurtureWorker> _log;
    public NurtureWorker(IServiceProvider root, NurtureOptions opt, IClock clock, ILogger<NurtureWorker> log) { _root = root; _opt = opt; _clock = clock; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromSeconds(Math.Clamp(_opt.WorkerIntervalSeconds, 5, 3600));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                var r = await scope.ServiceProvider.GetRequiredService<NurtureEngine>().RunOnceAsync(_clock.UtcNow, stoppingToken);
                if (r.Processed > 0 || r.AutoEnrolled > 0)
                    _log.LogInformation("Nurture pass: {Auto} auto-enrolled, {Processed} processed ({Sent} sent, {Skipped} skipped, {Failed} failed, {Deferred} deferred, {Exited} exited, {Completed} completed)",
                        r.AutoEnrolled, r.Processed, r.Sent, r.Skipped, r.Failed, r.Deferred, r.Exited, r.Completed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Nurture pass failed"); }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
