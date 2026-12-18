using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Marketing;

/// <summary>
/// Nurture sequences: definition (steps over existing message templates, enrollment rules, exit conditions, business-hours window),
/// lifecycle (DRAFT → ACTIVE ⇄ PAUSED → ARCHIVED), enrollments (manual, from a LEAD segment, automatic via <see cref="NurtureEngine"/>),
/// per-enrollment timeline and per-step statistics. Sending is done by <see cref="NurtureEngine"/> through the shared message pipeline.
/// </summary>
public sealed class NurtureService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly IHolidayCalendar _holidays;
    private readonly MarketingOptions _opt;
    private readonly ILogger<NurtureService> _log;

    public NurtureService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, IHolidayCalendar holidays, MarketingOptions opt,
        ILogger<NurtureService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _holidays = holidays; _opt = opt; _log = log; }

    // ============================================================================================ sequences
    internal sealed class SequenceRow
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public string Language { get; set; } = "vi";
        public string Status { get; set; } = "";
        public bool AutoEnroll { get; set; }
        public string? AutoStatuses { get; set; }
        public int? AutoMinScore { get; set; }
        public int? AutoMaxScore { get; set; }
        public string? AutoGrades { get; set; }
        public string? AutoProductLines { get; set; }
        public bool ExitOnReply { get; set; }
        public bool ExitOnConverted { get; set; }
        public bool ExitOnUnsubscribe { get; set; }
        public bool ExitOnOpportunity { get; set; }
        public bool ExitOnDisqualified { get; set; }
        public byte SendWindowStartHour { get; set; }
        public byte SendWindowEndHour { get; set; }
        public string SendDays { get; set; } = NurtureCodes.DefaultSendDays;
        public bool SkipHolidays { get; set; }
        public DateTime? ActivatedAt { get; set; }
        public long? OwnerUserId { get; set; }
        public string? OwnerName { get; set; }
        public DateTime CreatedAt { get; set; }
        public byte[]? RowVersion { get; set; }

        public NurtureWindow Window => new(SendWindowStartHour, SendWindowEndHour, SendDays, SkipHolidays);
        public NurtureExitFlags ExitFlags => new(ExitOnReply, ExitOnConverted, ExitOnUnsubscribe, ExitOnOpportunity, ExitOnDisqualified);
    }

    internal const string SequenceSql = "SELECT s.*, u.FullName AS OwnerName FROM mkt.NurtureSequences s LEFT JOIN sec.Users u ON u.Id = s.OwnerUserId";

    internal static async Task<SequenceRow> LoadSequenceAsync(IDbConnection c, IDbTransaction? tx, long id, CancellationToken ct, bool forUpdate = false) =>
        await c.QuerySingleOrDefaultAsync<SequenceRow>(new CommandDefinition(
            $"{SequenceSql.Replace("mkt.NurtureSequences s", forUpdate ? "mkt.NurtureSequences s WITH (UPDLOCK, ROWLOCK)" : "mkt.NurtureSequences s")} WHERE s.Id=@id AND s.IsDeleted=0",
            new { id }, tx, cancellationToken: ct)) ?? throw new NotFoundException("NurtureSequence", id);

    private const string StepSql = @"
SELECT st.Id, st.SortOrder, st.Name, st.Channel, st.TemplateId, t.Code AS TemplateCode, t.Name AS TemplateName, t.Purpose AS TemplatePurpose, st.DelayDays, st.DelayHours
FROM mkt.NurtureSteps st JOIN mkt.MessageTemplates t ON t.Id = st.TemplateId
WHERE st.SequenceId=@id AND st.IsDeleted=0 ORDER BY st.SortOrder, st.Id";

    private static IReadOnlyList<string> Actions(string status) => status switch
    {
        NurtureCodes.Draft => new[] { "edit", "delete", "activate", "archive" },
        NurtureCodes.Active => new[] { "pause", "archive", "enroll" },
        NurtureCodes.Paused => new[] { "edit", "activate", "archive", "enroll" },
        _ => Array.Empty<string>(),
    };

    public async Task<PagedResult<NurtureSequenceListItem>> ListAsync(PageRequest page, string? status, CancellationToken ct)
    {
        var where = new List<string> { "s.IsDeleted = 0" };
        var p = new DynamicParameters();
        if (CrmUpper(status) is { } st)
        {
            if (!NurtureCodes.SequenceStatuses.Contains(st)) throw ValidationException.For("status", "Unknown sequence status.");
            where.Add("s.Status = @status"); p.Add("status", st);
        }
        if (Like(page.Search) is { } like) { where.Add(@"(s.Name LIKE @like ESCAPE '\' OR s.Description LIKE @like ESCAPE '\')"); p.Add("like", like); }
        var w = string.Join(" AND ", where);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var c = await _db.OpenAsync(ct);
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.NurtureSequences s WHERE {w}", p, cancellationToken: ct));
        var items = (await c.QueryAsync<NurtureSequenceListItem>(new CommandDefinition($@"
SELECT s.Id, s.Name, s.Description, s.Status, s.AutoEnroll, s.OwnerUserId, u.FullName AS OwnerName, s.ActivatedAt, s.CreatedAt,
  (SELECT COUNT(*) FROM mkt.NurtureSteps st WHERE st.SequenceId = s.Id AND st.IsDeleted = 0) AS StepCount,
  (SELECT COUNT(*) FROM mkt.NurtureEnrollments e WHERE e.SequenceId = s.Id AND e.Status = 'ACTIVE') AS ActiveCount,
  (SELECT COUNT(*) FROM mkt.NurtureEnrollments e WHERE e.SequenceId = s.Id AND e.Status = 'COMPLETED') AS CompletedCount,
  (SELECT COUNT(*) FROM mkt.NurtureEnrollments e WHERE e.SequenceId = s.Id AND e.Status = 'EXITED') AS ExitedCount,
  (SELECT COUNT(*) FROM mkt.NurtureStepRuns r JOIN mkt.NurtureEnrollments e ON e.Id = r.EnrollmentId WHERE e.SequenceId = s.Id AND r.Status = 'SENT') AS SentCount
FROM mkt.NurtureSequences s LEFT JOIN sec.Users u ON u.Id = s.OwnerUserId
WHERE {w} ORDER BY CASE s.Status WHEN 'ACTIVE' THEN 0 WHEN 'PAUSED' THEN 1 WHEN 'DRAFT' THEN 2 ELSE 3 END, s.Id DESC
OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<NurtureSequenceListItem>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<NurtureSequenceDto> GetAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        return await GetAsync(c, null, id, ct);
    }

    private static async Task<NurtureSequenceDto> GetAsync(IDbConnection c, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var s = await LoadSequenceAsync(c, tx, id, ct);
        var steps = (await c.QueryAsync<NurtureStepDto>(new CommandDefinition(StepSql, new { id }, tx, cancellationToken: ct))).ToList();
        return new NurtureSequenceDto
        {
            Id = s.Id, Name = s.Name, Description = s.Description, Language = s.Language, Status = s.Status, AutoEnroll = s.AutoEnroll,
            AutoStatuses = AssignmentRuleMatcher.SplitList(s.AutoStatuses), AutoMinScore = s.AutoMinScore, AutoMaxScore = s.AutoMaxScore,
            AutoGrades = AssignmentRuleMatcher.SplitList(s.AutoGrades), AutoProductLines = AssignmentRuleMatcher.SplitList(s.AutoProductLines),
            ExitOnReply = s.ExitOnReply, ExitOnConverted = s.ExitOnConverted, ExitOnUnsubscribe = s.ExitOnUnsubscribe, ExitOnOpportunity = s.ExitOnOpportunity,
            ExitOnDisqualified = s.ExitOnDisqualified, SendWindowStartHour = s.SendWindowStartHour, SendWindowEndHour = s.SendWindowEndHour, SendDays = s.SendDays,
            SkipHolidays = s.SkipHolidays, ActivatedAt = s.ActivatedAt, OwnerUserId = s.OwnerUserId, OwnerName = s.OwnerName, CreatedAt = s.CreatedAt,
            Steps = steps, AllowedActions = Actions(s.Status), RowVersion = s.RowVersion is null ? null : Convert.ToBase64String(s.RowVersion)
        };
    }

    private sealed record CleanStep(long? Id, string? Name, string Channel, long TemplateId, int DelayDays, int DelayHours);

    private sealed record Clean(string Name, string? Description, string Language, bool AutoEnroll, string? AutoStatuses, int? AutoMinScore, int? AutoMaxScore,
        string? AutoGrades, string? AutoProductLines, bool ExitOnReply, bool ExitOnConverted, bool ExitOnUnsubscribe, bool ExitOnOpportunity, bool ExitOnDisqualified,
        int SendWindowStartHour, int SendWindowEndHour, string SendDays, bool SkipHolidays, IReadOnlyList<CleanStep> Steps);

    private static async Task<Clean> ValidateAsync(IDbConnection c, IDbTransaction tx, NurtureSequenceInput i, CancellationToken ct)
    {
        var e = new Dictionary<string, string[]>();
        var name = Trim(i.Name, 200);
        if (name is null) e["name"] = new[] { "The sequence name is required." };
        var language = (i.Language ?? "vi").Trim().ToLowerInvariant();
        if (language is not ("vi" or "en")) e["language"] = new[] { "Language must be vi or en." };
        var statuses = Upper(i.AutoStatuses);
        if (statuses.Any(s => !NurtureExitEvaluator.EnrollableStatuses.Contains(s)))
            e["autoStatuses"] = new[] { $"Automatic enrollment only from {string.Join(", ", NurtureExitEvaluator.EnrollableStatuses)}." };
        var grades = Upper(i.AutoGrades);
        if (grades.Any(g => g is not ("HOT" or "WARM" or "COLD"))) e["autoGrades"] = new[] { "Unknown grade." };
        var lines = Upper(i.AutoProductLines);
        if (lines.Any(l => !ProductLines.All.Contains(l))) e["autoProductLines"] = new[] { "Unknown product line." };
        if (i.AutoMinScore is < 0 or > 100) e["autoMinScore"] = new[] { "Score must be between 0 and 100." };
        if (i.AutoMaxScore is < 0 or > 100) e["autoMaxScore"] = new[] { "Score must be between 0 and 100." };
        if (i.AutoMinScore is not null && i.AutoMaxScore is not null && i.AutoMinScore > i.AutoMaxScore) e["autoMaxScore"] = new[] { "The maximum score must not be below the minimum." };
        var sendDays = string.IsNullOrWhiteSpace(i.SendDays) ? NurtureCodes.DefaultSendDays : i.SendDays.Trim();
        foreach (var kv in NurtureWindow.Validate(i.SendWindowStartHour, i.SendWindowEndHour, sendDays)) e[kv.Key] = kv.Value;

        var steps = new List<CleanStep>();
        var input = i.Steps ?? new();
        if (input.Count > NurtureCodes.MaxSteps) e["steps"] = new[] { $"At most {NurtureCodes.MaxSteps} steps." };
        var templateIds = input.Where(s => s.TemplateId is not null).Select(s => s.TemplateId!.Value).Distinct().ToList();
        var templates = templateIds.Count == 0 ? new Dictionary<long, (string Channel, bool Active)>()
            : (await c.QueryAsync<(long Id, string Channel, bool IsActive)>(new CommandDefinition(
                "SELECT Id, Channel, IsActive FROM mkt.MessageTemplates WHERE Id IN @templateIds AND IsDeleted=0", new { templateIds }, tx, cancellationToken: ct)))
              .ToDictionary(t => t.Id, t => (Channel: t.Channel, Active: t.IsActive));
        for (var k = 0; k < input.Count; k++)
        {
            var s = input[k];
            var channel = (s.Channel ?? "").Trim().ToUpperInvariant();
            if (!Channels.Sendable.Contains(channel)) { e[$"steps[{k}].channel"] = new[] { "Channel must be EMAIL, SMS or ZALO." }; continue; }
            if (s.TemplateId is null || !templates.TryGetValue(s.TemplateId.Value, out var t)) { e[$"steps[{k}].templateId"] = new[] { "Select an existing message template." }; continue; }
            if (t.Channel != channel) e[$"steps[{k}].templateId"] = new[] { $"The template is for {t.Channel}, not {channel}." };
            else if (!t.Active) e[$"steps[{k}].templateId"] = new[] { "The template is inactive." };
            if (s.DelayDays is < 0 or > NurtureCodes.MaxDelayDays) e[$"steps[{k}].delayDays"] = new[] { $"Delay must be 0–{NurtureCodes.MaxDelayDays} days." };
            if (s.DelayHours is < 0 or > 23) e[$"steps[{k}].delayHours"] = new[] { "Delay hours must be 0–23." };
            steps.Add(new CleanStep(s.Id, Trim(s.Name, 200), channel, s.TemplateId.Value, s.DelayDays, s.DelayHours));
        }
        if (e.Count > 0) throw new ValidationException("The nurture sequence is invalid.", e);
        static string? Csv(IReadOnlyCollection<string> l) => l.Count == 0 ? null : string.Join(",", l);
        return new Clean(name!, Trim(i.Description, 1000), language, i.AutoEnroll, Csv(statuses), i.AutoMinScore, i.AutoMaxScore, Csv(grades), Csv(lines),
            i.ExitOnReply, i.ExitOnConverted, i.ExitOnUnsubscribe, i.ExitOnOpportunity, i.ExitOnDisqualified, i.SendWindowStartHour, i.SendWindowEndHour,
            sendDays, i.SkipHolidays, steps);
    }

    public async Task<long> CreateAsync(NurtureSequenceInput input, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var v = await ValidateAsync(c, tx, input, ct);
        long id;
        try
        {
            id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.NurtureSequences (Name, Description, Language, AutoEnroll, AutoStatuses, AutoMinScore, AutoMaxScore, AutoGrades, AutoProductLines,
  ExitOnReply, ExitOnConverted, ExitOnUnsubscribe, ExitOnOpportunity, ExitOnDisqualified, SendWindowStartHour, SendWindowEndHour, SendDays, SkipHolidays,
  OwnerUserId, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@Name, @Description, @Language, @AutoEnroll, @AutoStatuses, @AutoMinScore, @AutoMaxScore, @AutoGrades, @AutoProductLines,
  @ExitOnReply, @ExitOnConverted, @ExitOnUnsubscribe, @ExitOnOpportunity, @ExitOnDisqualified, @SendWindowStartHour, @SendWindowEndHour, @SendDays, @SkipHolidays,
  @me, @now, @me)", Params(v), tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { throw NameTaken(); }
        await SaveStepsAsync(c, tx, id, v.Steps, ct);
        await _audit.WriteAsync(c, tx, "nurture_sequence.created", "NURTURE_SEQUENCE", id, null, v, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Nurture sequence {SequenceId} '{Name}' created by {UserId}", id, v.Name, _user.UserId);
        return id;
    }

    private DynamicParameters Params(Clean v)
    {
        var p = new DynamicParameters(new
        {
            v.Name, v.Description, v.Language, v.AutoEnroll, v.AutoStatuses, v.AutoMinScore, v.AutoMaxScore, v.AutoGrades, v.AutoProductLines, v.ExitOnReply,
            v.ExitOnConverted, v.ExitOnUnsubscribe, v.ExitOnOpportunity, v.ExitOnDisqualified, v.SendWindowStartHour, v.SendWindowEndHour, v.SendDays, v.SkipHolidays
        });
        p.Add("me", _user.UserId); p.Add("now", _clock.UtcNow);
        return p;
    }

    private static BusinessRuleException NameTaken() => new("nurture_name_taken", "Another nurture sequence already has this name.");

    public async Task UpdateAsync(long id, NurtureSequenceInput input, CancellationToken ct)
    {
        var rv = RowVersions.Parse(input.RowVersion);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var old = await LoadSequenceAsync(c, tx, id, ct, forUpdate: true);
        if (old.Status is not (NurtureCodes.Draft or NurtureCodes.Paused))
            throw new BusinessRuleException("nurture_sequence_not_editable", $"Pause the sequence before editing it (status {old.Status}).");
        var v = await ValidateAsync(c, tx, input, ct);
        var p = Params(v);
        p.Add("id", id); p.Add("rv", rv);
        int n;
        try
        {
            n = await c.ExecuteAsync(new CommandDefinition(@"
UPDATE mkt.NurtureSequences SET Name=@Name, Description=@Description, Language=@Language, AutoEnroll=@AutoEnroll, AutoStatuses=@AutoStatuses,
  AutoMinScore=@AutoMinScore, AutoMaxScore=@AutoMaxScore, AutoGrades=@AutoGrades, AutoProductLines=@AutoProductLines, ExitOnReply=@ExitOnReply,
  ExitOnConverted=@ExitOnConverted, ExitOnUnsubscribe=@ExitOnUnsubscribe, ExitOnOpportunity=@ExitOnOpportunity, ExitOnDisqualified=@ExitOnDisqualified,
  SendWindowStartHour=@SendWindowStartHour, SendWindowEndHour=@SendWindowEndHour, SendDays=@SendDays, SkipHolidays=@SkipHolidays, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0", p, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { throw NameTaken(); }
        if (n == 0) throw new ConflictException("The sequence was modified by someone else. Reload and try again.");
        await SaveStepsAsync(c, tx, id, v.Steps, ct);
        await _audit.WriteAsync(c, tx, "nurture_sequence.updated", "NURTURE_SEQUENCE", id, new { old.Name, old.Status }, v, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Saves the ordered step list: kept steps are updated (their statistics stay attached), new ones inserted, missing ones soft-deleted.
    /// Active enrollments waiting on a removed step move to the step that followed it, or complete when none did.
    /// </summary>
    private async Task SaveStepsAsync(SqlConnection c, SqlTransaction tx, long id, IReadOnlyList<CleanStep> steps, CancellationToken ct)
    {
        var existing = (await c.QueryAsync<(long Id, int SortOrder)>(new CommandDefinition(
            "SELECT Id, SortOrder FROM mkt.NurtureSteps WHERE SequenceId=@id AND IsDeleted=0 ORDER BY SortOrder, Id", new { id }, tx, cancellationToken: ct))).ToList();
        var oldOrder = existing.Select(x => x.Id).ToList();
        var foreign = steps.Where(s => s.Id is not null && !oldOrder.Contains(s.Id.Value)).ToList();
        if (foreign.Count > 0) throw ValidationException.For("steps", "A step does not belong to this sequence.");
        if (steps.Where(s => s.Id is not null).GroupBy(s => s.Id).Any(g => g.Count() > 1)) throw ValidationException.For("steps", "A step is listed twice.");
        var kept = new HashSet<long>();
        for (var k = 0; k < steps.Count; k++)
        {
            var s = steps[k];
            var args = new { id, sid = s.Id, order = k + 1, s.Name, s.Channel, s.TemplateId, s.DelayDays, s.DelayHours };
            if (s.Id is not null)
            {
                await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureSteps SET SortOrder=@order, Name=@Name, Channel=@Channel, TemplateId=@TemplateId,
  DelayDays=@DelayDays, DelayHours=@DelayHours WHERE Id=@sid AND SequenceId=@id", args, tx, cancellationToken: ct));
                kept.Add(s.Id.Value);
            }
            else
                await c.ExecuteAsync(new CommandDefinition(@"INSERT INTO mkt.NurtureSteps (SequenceId, SortOrder, Name, Channel, TemplateId, DelayDays, DelayHours)
VALUES (@id, @order, @Name, @Channel, @TemplateId, @DelayDays, @DelayHours)", args, tx, cancellationToken: ct));
        }
        var removed = oldOrder.Where(x => !kept.Contains(x)).ToList();
        if (removed.Count == 0) return;
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureSteps SET IsDeleted=1 WHERE Id IN @removed", new { removed }, tx, cancellationToken: ct));
        var now = _clock.UtcNow;
        foreach (var r in removed)
        {
            var replacement = oldOrder.SkipWhile(x => x != r).Skip(1).FirstOrDefault(kept.Contains);
            var rep = replacement == 0 ? (long?)null : replacement;
            var affected = (await c.QueryAsync<long>(new CommandDefinition(
                "SELECT Id FROM mkt.NurtureEnrollments WHERE NextStepId=@r AND Status='ACTIVE'", new { r }, tx, cancellationToken: ct))).ToList();
            if (affected.Count == 0) continue;
            if (rep is null)
            {
                await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureEnrollments SET Status='COMPLETED', CompletedAt=@now, NextStepId=NULL, NextDueAt=NULL, LockedUntil=NULL
WHERE Id IN @affected", new { affected, now }, tx, cancellationToken: ct));
                foreach (var eid in affected) await NurtureExits.AddEventAsync(c, tx, eid, null, NurtureCodes.EvCompleted, "The remaining steps were removed from the sequence.", _user.UserId, now, ct);
            }
            else
                await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureEnrollments SET NextStepId=@rep, Deferrals=0 WHERE Id IN @affected",
                    new { affected, rep }, tx, cancellationToken: ct));
        }
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var s = await LoadSequenceAsync(c, tx, id, ct, forUpdate: true);
        if (s.Status != NurtureCodes.Draft) throw new BusinessRuleException("nurture_sequence_not_deletable", "Only DRAFT sequences can be deleted; archive it instead.");
        var used = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.NurtureEnrollments WHERE SequenceId=@id", new { id }, tx, cancellationToken: ct));
        if (used > 0) throw new BusinessRuleException("nurture_sequence_not_deletable", "The sequence already has enrollments; archive it instead.");
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.NurtureSequences SET IsDeleted=1, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "nurture_sequence.deleted", "NURTURE_SEQUENCE", id, new { s.Name }, null, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>DRAFT/PAUSED → ACTIVE (needs at least one step). ActivatedAt is set on the first activation only: automatic enrollment considers
    /// leads created or changed after it.</summary>
    public async Task ActivateAsync(long id, CancellationToken ct) => await TransitionAsync(id, NurtureCodes.Active, null, ct);

    public async Task PauseAsync(long id, CancellationToken ct) => await TransitionAsync(id, NurtureCodes.Paused, null, ct);

    /// <summary>Any → ARCHIVED; every active enrollment exits (SEQUENCE_ARCHIVED).</summary>
    public async Task ArchiveAsync(long id, string? note, CancellationToken ct) => await TransitionAsync(id, NurtureCodes.Archived, note, ct);

    private async Task TransitionAsync(long id, string to, string? note, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var s = await LoadSequenceAsync(c, tx, id, ct, forUpdate: true);
        var allowed = to switch
        {
            NurtureCodes.Active => s.Status is NurtureCodes.Draft or NurtureCodes.Paused,
            NurtureCodes.Paused => s.Status == NurtureCodes.Active,
            NurtureCodes.Archived => s.Status != NurtureCodes.Archived,
            _ => false
        };
        if (!allowed) throw new BusinessRuleException("nurture_invalid_transition", $"A {s.Status} sequence cannot become {to}.");
        var now = _clock.UtcNow;
        if (to == NurtureCodes.Active)
        {
            var steps = await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.NurtureSteps st JOIN mkt.MessageTemplates t ON t.Id=st.TemplateId WHERE st.SequenceId=@id AND st.IsDeleted=0 AND t.IsActive=1 AND t.IsDeleted=0",
                new { id }, tx, cancellationToken: ct));
            var all = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM mkt.NurtureSteps WHERE SequenceId=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct));
            if (all == 0) throw new BusinessRuleException("nurture_no_steps", "Add at least one step before activating the sequence.");
            if (steps < all) throw new BusinessRuleException("nurture_template_inactive", "A step uses an inactive message template.");
        }
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.NurtureSequences SET Status=@to,
  ActivatedAt = CASE WHEN @to='ACTIVE' THEN COALESCE(ActivatedAt, @now) ELSE ActivatedAt END, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, to, now, me = _user.UserId }, tx, cancellationToken: ct));
        var exited = 0;
        if (to == NurtureCodes.Archived)
        {
            var active = (await c.QueryAsync<long>(new CommandDefinition("SELECT Id FROM mkt.NurtureEnrollments WHERE SequenceId=@id AND Status='ACTIVE'",
                new { id }, tx, cancellationToken: ct))).ToList();
            foreach (var eid in active)
                exited += await NurtureExits.ExitEnrollmentAsync(c, tx, eid, NurtureCodes.ExitArchived, Trim(note, 500), now, _user.UserId, ct) ? 1 : 0;
        }
        await _audit.WriteAsync(c, tx, $"nurture_sequence.{to.ToLowerInvariant()}", "NURTURE_SEQUENCE", id, new { s.Status }, new { Status = to, note, exitedEnrollments = exited }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Nurture sequence {SequenceId} {From} → {To} by {UserId} ({Exited} enrollments exited)", id, s.Status, to, _user.UserId, exited);
    }

    // ============================================================================================ statistics
    public async Task<NurtureStats> StatsAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadSequenceAsync(c, null, id, ct);
        var counts = (await c.QueryAsync<(string Status, int N)>(new CommandDefinition(
            "SELECT Status, COUNT(*) FROM mkt.NurtureEnrollments WHERE SequenceId=@id GROUP BY Status", new { id }, cancellationToken: ct))).ToDictionary(x => x.Status, x => x.N);
        var reasons = (await c.QueryAsync<NurtureReasonCount>(new CommandDefinition(
            "SELECT ExitReason AS Reason, COUNT(*) AS Count FROM mkt.NurtureEnrollments WHERE SequenceId=@id AND Status='EXITED' GROUP BY ExitReason ORDER BY COUNT(*) DESC",
            new { id }, cancellationToken: ct))).ToList();
        var steps = (await c.QueryAsync<NurtureStepStats>(new CommandDefinition(@"
SELECT st.Id AS StepId, st.SortOrder, st.Name, st.Channel, st.IsDeleted,
  SUM(CASE WHEN r.Status='SENT' THEN 1 ELSE 0 END) AS Sent,
  SUM(CASE WHEN r.Status='SKIPPED' THEN 1 ELSE 0 END) AS Skipped,
  SUM(CASE WHEN r.Status='FAILED' THEN 1 ELSE 0 END) AS Failed,
  SUM(CASE WHEN r.FirstOpenedAt IS NOT NULL THEN 1 ELSE 0 END) AS Opened,
  SUM(CASE WHEN r.FirstClickedAt IS NOT NULL THEN 1 ELSE 0 END) AS Clicked,
  SUM(CASE WHEN r.RepliedAt IS NOT NULL THEN 1 ELSE 0 END) AS Replied,
  (SELECT COUNT(*) FROM mkt.NurtureEnrollments e WHERE e.NextStepId = st.Id AND e.Status='ACTIVE') AS Pending
FROM mkt.NurtureSteps st LEFT JOIN mkt.NurtureStepRuns r ON r.StepId = st.Id
WHERE st.SequenceId=@id AND (st.IsDeleted = 0 OR r.Id IS NOT NULL)
GROUP BY st.Id, st.SortOrder, st.Name, st.Channel, st.IsDeleted
ORDER BY st.IsDeleted, st.SortOrder, st.Id", new { id }, cancellationToken: ct))).ToList();
        return new NurtureStats
        {
            Active = counts.GetValueOrDefault(NurtureCodes.EnrollmentActive), Completed = counts.GetValueOrDefault(NurtureCodes.EnrollmentCompleted),
            Exited = counts.GetValueOrDefault(NurtureCodes.EnrollmentExited), ExitReasons = reasons, Steps = steps
        };
    }

    // ============================================================================================ enrollments
    private const string EnrollmentSql = @"
SELECT e.Id, e.SequenceId, s.Name AS SequenceName, s.Status AS SequenceStatus, e.LeadId, l.Code AS LeadCode, l.FullName AS LeadName, l.CompanyName,
  e.Status, e.Source, e.NextStepId, ns.Name AS NextStepName, ns.SortOrder AS NextStepOrder, ns.Channel AS NextStepChannel, e.NextDueAt, e.LastSentAt, e.RepliedAt,
  e.ExitReason, e.ExitNote, e.ExitedAt, e.CompletedAt, e.EnrolledAt, e.EnrolledBy,
  (SELECT COUNT(*) FROM mkt.NurtureStepRuns r WHERE r.EnrollmentId = e.Id AND r.Status = 'SENT') AS StepsSent,
  (SELECT COUNT(*) FROM mkt.NurtureSteps x WHERE x.SequenceId = e.SequenceId AND x.IsDeleted = 0) AS StepCount
FROM mkt.NurtureEnrollments e
JOIN mkt.NurtureSequences s ON s.Id = e.SequenceId
JOIN crm.Leads l ON l.Id = e.LeadId
LEFT JOIN mkt.NurtureSteps ns ON ns.Id = e.NextStepId";

    public async Task<PagedResult<NurtureEnrollmentDto>> EnrollmentsAsync(long sequenceId, PageRequest page, string? status, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        var where = new List<string> { "e.SequenceId = @sid", scope };
        p.Add("sid", sequenceId);
        if (CrmUpper(status) is { } st)
        {
            if (!NurtureCodes.EnrollmentStatuses.Contains(st)) throw ValidationException.For("status", "Unknown enrollment status.");
            where.Add("e.Status = @status"); p.Add("status", st);
        }
        if (Like(page.Search) is { } like) { where.Add(@"(l.Code LIKE @like ESCAPE '\' OR l.FullName LIKE @like ESCAPE '\' OR l.CompanyName LIKE @like ESCAPE '\')"); p.Add("like", like); }
        var w = string.Join(" AND ", where);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var c = await _db.OpenAsync(ct);
        await LoadSequenceAsync(c, null, sequenceId, ct);
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM mkt.NurtureEnrollments e JOIN crm.Leads l ON l.Id = e.LeadId WHERE {w}", p, cancellationToken: ct));
        var items = (await c.QueryAsync<NurtureEnrollmentDto>(new CommandDefinition(
            $"{EnrollmentSql} WHERE {w} ORDER BY CASE e.Status WHEN 'ACTIVE' THEN 0 ELSE 1 END, e.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<NurtureEnrollmentDto>(items, total, page.SafePage, page.SafePageSize);
    }

    private async Task EnsureLeadVisibleAsync(IDbConnection c, IDbTransaction? tx, long leadId, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        p.Add("leadId", leadId);
        var n = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Leads l WHERE l.Id=@leadId AND l.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct));
        if (n == 0) throw new NotFoundException("Lead", leadId);
    }

    public async Task<IReadOnlyList<NurtureEnrollmentDto>> LeadEnrollmentsAsync(long leadId, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await EnsureLeadVisibleAsync(c, null, leadId, ct);
        return (await c.QueryAsync<NurtureEnrollmentDto>(new CommandDefinition(
            $"{EnrollmentSql} WHERE e.LeadId=@leadId ORDER BY CASE e.Status WHEN 'ACTIVE' THEN 0 ELSE 1 END, e.Id DESC", new { leadId }, cancellationToken: ct))).ToList();
    }

    private async Task<NurtureEnrollmentDto> LoadEnrollmentScopedAsync(IDbConnection c, IDbTransaction? tx, long enrollmentId, CancellationToken ct)
    {
        var e = await c.QuerySingleOrDefaultAsync<NurtureEnrollmentDto>(new CommandDefinition($"{EnrollmentSql} WHERE e.Id=@enrollmentId",
            new { enrollmentId }, tx, cancellationToken: ct)) ?? throw new NotFoundException("NurtureEnrollment", enrollmentId);
        await EnsureLeadVisibleAsync(c, tx, e.LeadId, ct);
        return e;
    }

    public async Task<NurtureTimelineDto> TimelineAsync(long enrollmentId, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var e = await LoadEnrollmentScopedAsync(c, null, enrollmentId, ct);
        var events = (await c.QueryAsync<NurtureEventDto>(new CommandDefinition(@"
SELECT ev.Id, ev.EventType, ev.StepId, st.Name AS StepName, st.SortOrder AS StepOrder, ev.Detail, ev.UserId, u.FullName AS UserName, ev.OccurredAt
FROM mkt.NurtureEvents ev LEFT JOIN mkt.NurtureSteps st ON st.Id = ev.StepId LEFT JOIN sec.Users u ON u.Id = ev.UserId
WHERE ev.EnrollmentId=@enrollmentId ORDER BY ev.OccurredAt, ev.Id", new { enrollmentId }, cancellationToken: ct))).ToList();
        var runs = (await c.QueryAsync<NurtureStepRunDto>(new CommandDefinition(@"
SELECT r.Id, r.StepId, st.SortOrder AS StepOrder, st.Name AS StepName, r.Channel, r.Recipient, r.Status, r.SkipReason, r.Error, r.DeliveryLogId, r.ProcessedAt,
  r.FirstOpenedAt, r.OpenCount, r.FirstClickedAt, r.ClickCount, r.RepliedAt
FROM mkt.NurtureStepRuns r JOIN mkt.NurtureSteps st ON st.Id = r.StepId WHERE r.EnrollmentId=@enrollmentId ORDER BY r.ProcessedAt, r.Id",
            new { enrollmentId }, cancellationToken: ct))).ToList();
        return new NurtureTimelineDto { Enrollment = e, Events = events, Runs = runs };
    }

    /// <summary>
    /// Enrolls leads into an ACTIVE or PAUSED sequence: the given leads (each must be in the caller's data scope) or every lead of a LEAD segment
    /// (needs nurture.manage). Leads already active in the sequence, converted / unqualified / duplicate / merged leads are skipped with a reason.
    /// </summary>
    public async Task<NurtureEnrollResult> EnrollAsync(long sequenceId, NurtureEnrollInput input, CancellationToken ct)
    {
        var leadIds = (input.LeadIds ?? new()).Distinct().ToList();
        if (leadIds.Count == 0 && input.SegmentId is null) throw ValidationException.For("leadIds", "Select leads or a segment to enroll.");
        if (leadIds.Count > 0 && input.SegmentId is not null) throw ValidationException.For("segmentId", "Enroll either selected leads or a segment, not both.");
        if (leadIds.Count > 500) throw ValidationException.For("leadIds", "At most 500 leads per request; use a segment for larger audiences.");
        if (input.SegmentId is not null && !_user.Has(LeadNurturePermissions.NurtureManage) && !_user.Has("*"))
            throw new ForbiddenException("Enrolling a segment requires the nurture.manage permission.");

        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var s = await LoadSequenceAsync(c, tx, sequenceId, ct, forUpdate: true);
        if (s.Status is not (NurtureCodes.Active or NurtureCodes.Paused))
            throw new BusinessRuleException("nurture_sequence_inactive", $"Leads can only be enrolled into an ACTIVE or PAUSED sequence (status {s.Status}).");
        string source;
        if (input.SegmentId is { } segId)
        {
            var seg = await SegmentService.LoadAsync(c, tx, segId, ct);
            if (seg.EntityType != "LEAD") throw new BusinessRuleException("nurture_segment_not_lead", "Only a LEAD segment can be enrolled into a nurture sequence.");
            var compiled = SegmentRuleCompiler.Compile(new SegmentDefinition(seg.EntityType, seg.Match, seg.Rules), VietnamTime.Today(_clock));
            var rows = await AudienceQuery.AllAsync(c, tx, compiled, _opt.MaxAudience, ct);
            if (rows.Count > _opt.MaxAudience)
                throw new BusinessRuleException("audience_too_large", $"The segment matches more than {_opt.MaxAudience} leads (Marketing:MaxAudience). Narrow it down.");
            leadIds = rows.Select(r => r.LeadId ?? r.EntityId).Distinct().ToList();
            source = NurtureCodes.SourceSegment;
        }
        else
        {
            foreach (var id in leadIds) await EnsureLeadVisibleAsync(c, tx, id, ct);
            source = NurtureCodes.SourceManual;
        }
        var now = _clock.UtcNow;
        var enrolled = new List<long>();
        var skipped = new List<NurtureEnrollSkip>();
        foreach (var leadId in leadIds)
        {
            var (enrollmentId, reason) = await NurtureExits.EnrollAsync(c, tx, s, leadId, source, input.SegmentId, now, _user.UserId, _holidays, ct);
            if (enrollmentId is not null) enrolled.Add(enrollmentId.Value);
            else skipped.Add(new NurtureEnrollSkip(leadId, reason!));
        }
        await _audit.WriteAsync(c, tx, "nurture.enrolled", "NURTURE_SEQUENCE", sequenceId, null,
            new { source, segmentId = input.SegmentId, enrolled = enrolled.Count, skipped = skipped.Count, leadIds = leadIds.Take(50) }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Nurture sequence {SequenceId}: {Enrolled} leads enrolled ({Source}), {Skipped} skipped, by {UserId}",
            sequenceId, enrolled.Count, source, skipped.Count, _user.UserId);
        return new NurtureEnrollResult(enrolled.Count, enrolled, skipped);
    }

    public async Task<NurtureEnrollmentDto> ExitAsync(long enrollmentId, string? note, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var e = await LoadEnrollmentScopedAsync(c, tx, enrollmentId, ct);
        if (e.Status != NurtureCodes.EnrollmentActive)
            throw new BusinessRuleException("nurture_enrollment_closed", $"The enrollment is already {e.Status}.");
        var now = _clock.UtcNow;
        await NurtureExits.ExitEnrollmentAsync(c, tx, enrollmentId, NurtureCodes.ExitManual, Trim(note, 500), now, _user.UserId, ct);
        await _audit.WriteAsync(c, tx, "nurture.exited", "NURTURE_ENROLLMENT", enrollmentId, new { e.Status }, new { Status = NurtureCodes.EnrollmentExited, reason = NurtureCodes.ExitManual, note }, ct);
        await tx.CommitAsync(ct);
        return await LoadEnrollmentScopedAsync(c, null, enrollmentId, ct);
    }

    /// <summary>Records that the lead replied (call, e-mail, Zalo…): stamps the enrollment and its last sent step; exits when the sequence exits on reply.</summary>
    public async Task<NurtureEnrollmentDto> MarkRepliedAsync(long enrollmentId, string? note, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var e = await LoadEnrollmentScopedAsync(c, tx, enrollmentId, ct);
        if (e.Status != NurtureCodes.EnrollmentActive)
            throw new BusinessRuleException("nurture_enrollment_closed", $"The enrollment is already {e.Status}.");
        var now = _clock.UtcNow;
        var exited = await NurtureExits.RecordReplyAsync(c, tx, enrollmentId, Trim(note, 500) ?? "Marked as replied", now, _user.UserId, ct);
        await _audit.WriteAsync(c, tx, "nurture.replied", "NURTURE_ENROLLMENT", enrollmentId, null, new { note, exited }, ct);
        await tx.CommitAsync(ct);
        return await LoadEnrollmentScopedAsync(c, null, enrollmentId, ct);
    }

    // ============================================================================================ helpers
    private static string? Trim(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length > max ? s[..max] : s;
    }

    private static string? CrmUpper(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();

    private static List<string> Upper(IEnumerable<string>? l) =>
        (l ?? Array.Empty<string>()).Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();

    private static string? Like(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        var s = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
        return "%" + s + "%";
    }
}
