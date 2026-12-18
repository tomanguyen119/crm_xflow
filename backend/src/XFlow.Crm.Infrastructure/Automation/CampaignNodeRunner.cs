using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Ai;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>The person a campaign node acts on: the lead of the context, else the contact, else the customer.</summary>
internal sealed record CampaignRecipient(string Type, long Id, string? Name, long? LeadId, long? ContactId, long? CustomerId, string? Email, string? Phone);

/// <summary>
/// Runs the campaign builder nodes (<see cref="CampaignNodeTypes"/>): wait_for_reply, branch_field, update_opportunity, convert_lead.
/// <para>Every visit is logged per recipient in wf.CampaignNodeOutcomes inside the step transaction (per-node statistics).</para>
/// <para>Record-changing nodes go through the CRM services (OpportunityService, LeadService) acting as the campaign owner when the
/// execution was started by a campaign event of a campaign with an owner, otherwise as the user who activated the workflow; that user
/// needs the permission of the matching screen and the record must be within the user's data scope.</para>
/// <para>Idempotency: a node with a recorded result (wf.WorkflowActionResults) is not executed again for the same execution; opportunities
/// are matched before creating (an open deal of the recipient is moved instead), and a converted lead is never converted twice.</para>
/// </summary>
internal sealed class CampaignNodeRunner
{
    private readonly IServiceProvider _sp;
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ILogger<CampaignNodeRunner> _log;

    public CampaignNodeRunner(IServiceProvider sp, IDbConnectionFactory db, IClock clock, ILogger<CampaignNodeRunner> log)
    { _sp = sp; _db = db; _clock = clock; _log = log; }

    private sealed class ActionFailed : Exception { public ActionFailed(string m) : base(m) { } }

    /// <summary>Match between a reply (alias r) and a wait (alias w); shared by the node and by <c>MessageReplyService</c> (wake-up).</summary>
    internal const string ReplyMatchSql = @"r.ReceivedAt >= w.SinceAt AND (w.Channel = 'ANY' OR w.Channel = r.Channel) AND (
       (w.LeadId IS NOT NULL AND r.LeadId = w.LeadId) OR (w.ContactId IS NOT NULL AND r.ContactId = w.ContactId)
    OR (w.Email IS NOT NULL AND r.Sender = w.Email) OR (w.Phone IS NOT NULL AND r.Sender = w.Phone)
    OR (w.LeadId IS NULL AND w.ContactId IS NULL AND w.CustomerId IS NOT NULL AND r.CustomerId = w.CustomerId))";

    public async Task<NodeOutcome> ExecuteAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        try
        {
            return n.Type switch
            {
                CampaignNodeTypes.WaitForReply => await WaitForReplyAsync(n, exec, state, ctx, ct),
                CampaignNodeTypes.BranchField => await BranchAsync(n, exec, ctx, ct),
                CampaignNodeTypes.UpdateOpportunity => await UpdateOpportunityAsync(n, exec, state, ctx, ct),
                CampaignNodeTypes.ConvertLead => await ConvertLeadAsync(n, exec, state, ctx, ct),
                _ => new NodeOutcome("FAILED", $"Unsupported node type '{n.Type}'", null, Fail: true)
            };
        }
        catch (ActionFailed ex) { return new NodeOutcome("FAILED", $"{n.Type}: {ex.Message}", null, Fail: true); }
        catch (AppException ex)
        {
            _log.LogWarning("Workflow execution {ExecutionId} node {NodeId} ({Type}) refused by the module: {Code} {Message}", exec.Id, n.Id, n.Type, ex.Code, ex.Message);
            return new NodeOutcome("FAILED", $"{n.Type}: {WorkflowActionRunner.Describe(ex)}", null, Fail: true);
        }
    }

    // ------------------------------------------------------------------ helpers
    private static Dictionary<string, object?>? Dict(Dictionary<string, object?> ctx, string key) => ctx.GetValueOrDefault(key) as Dictionary<string, object?>;

    private static long? L(object? v) => ConditionEvaluator.Normalize(v) switch
    {
        decimal d when d > 0 && d == Math.Floor(d) => (long)d,
        string s when long.TryParse(s, out var l) && l > 0 => l,
        _ => null
    };

    private static string? S(Dictionary<string, object?>? d, string key) => d?.GetValueOrDefault(key) is { } v ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    internal static CampaignRecipient? Recipient(Dictionary<string, object?> ctx)
    {
        if (Dict(ctx, "lead") is { } lead && L(lead.GetValueOrDefault("id")) is { } leadId)
            return new CampaignRecipient(EntityTypes.Lead, leadId, S(lead, "fullName") ?? S(lead, "companyName") ?? S(lead, "code"), leadId,
                L(lead.GetValueOrDefault("contactId")), L(lead.GetValueOrDefault("customerId")), S(lead, "email"), S(lead, "phone"));
        if (Dict(ctx, "contact") is { } contact && L(contact.GetValueOrDefault("id")) is { } contactId)
            return new CampaignRecipient(EntityTypes.Contact, contactId, S(contact, "fullName"), null, contactId, L(contact.GetValueOrDefault("customerId")),
                S(contact, "email"), S(contact, "phone"));
        if (Dict(ctx, "customer") is { } cu && L(cu.GetValueOrDefault("id")) is { } customerId)
            return new CampaignRecipient(EntityTypes.Customer, customerId, S(cu, "name"), null, null, customerId,
                S(cu, "primaryEmail") ?? S(cu, "email"), S(cu, "primaryPhone") ?? S(cu, "phone"));
        return null;
    }

    private static Task LogOutcomeAsync(SqlConnection c, SqlTransaction tx, ExecRow exec, WorkflowNode n, CampaignRecipient? r, string outcome, string? detail,
        CancellationToken ct, long? waitId = null) =>
        c.ExecuteAsync(new CommandDefinition(@"INSERT INTO wf.CampaignNodeOutcomes
(ExecutionId, WorkflowId, NodeId, NodeType, RecipientType, RecipientId, RecipientName, Outcome, Detail, ReplyWaitId, IsTestRun)
VALUES (@execId, @wf, @nodeId, @nodeType, @rt, @rid, @rname, @outcome, @detail, @waitId, @test)",
            new
            {
                execId = exec.Id, wf = exec.WorkflowId, nodeId = n.Id, nodeType = n.Type, rt = r?.Type, rid = r?.Id, rname = Cut(r?.Name, 300),
                outcome, detail = Cut(detail, 1000), waitId, test = exec.IsTestRun
            }, tx, cancellationToken: ct));

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    /// <summary>A step outcome that also logs the per-recipient row (and optionally runs <paramref name="extra"/>) in the step transaction.</summary>
    private static NodeOutcome Logged(string logStatus, string message, string? next, ExecRow exec, WorkflowNode n, CampaignRecipient? r, string outcome,
        DateTime? waitUntil = null, bool stay = false, bool complete = false,
        Func<SqlConnection, SqlTransaction, CancellationToken, Task>? extra = null) =>
        new(logStatus, message, next, WaitUntil: waitUntil, StayOnNode: stay, Complete: complete || (next is null && waitUntil is null && !stay),
            Effect: async (c, tx, t) =>
            {
                if (extra is not null) await extra(c, tx, t);
                await LogOutcomeAsync(c, tx, exec, n, r, outcome, message, t);
                return message;
            });

    /// <summary>The user the record-changing nodes act as (campaign owner or workflow approver), with the required permission.</summary>
    private async Task<StoredUserPrincipal> ActorAsync(ExecRow exec, Dictionary<string, object?> ctx, string permission, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        long? userId;
        string who;
        if (exec.EntityType == EntityTypes.Campaign && L(Dict(ctx, "campaign")?.GetValueOrDefault("ownerUserId")) is { } owner)
        {
            userId = owner;
            who = "campaign owner";
        }
        else
        {
            userId = await c.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT ApprovedBy FROM wf.Workflows WHERE Id=@WorkflowId", new { exec.WorkflowId }, cancellationToken: ct));
            who = "workflow approver";
            if (userId is null)
                throw new ActionFailed("the workflow has no approver; this action runs with the permissions of the user who activated the workflow — activate it again");
        }
        var principal = await StoredUserPrincipal.LoadAsync(c, userId.Value, ct)
                        ?? throw new ActionFailed($"the {who} (user {userId}) is inactive or not staff");
        if (!((ICurrentUser)principal).Has(permission))
            throw new ActionFailed($"the {who} (user {userId}) does not have permission '{permission}'");
        return principal;
    }

    private AsyncServiceScope ActionScope(ICurrentUser principal, ExecutionState state, ExecRow exec)
    {
        var scope = ActorScope.Create(_sp, principal);
        var causation = scope.ServiceProvider.GetRequiredService<CausationOverride>();
        causation.MinDepth = (state.Event?.CausationDepth ?? 0) + 1;
        causation.CorrelationId = state.Event?.CorrelationId ?? $"wf:{exec.Id}";
        return scope;
    }

    private async Task<string?> PriorResultAsync(ExecRow exec, WorkflowNode n, CancellationToken ct)
    {
        if (exec.IsTestRun) return null;
        await using var c = await _db.OpenAsync(ct);
        var prior = (await c.QueryAsync<string>(new CommandDefinition(
            "SELECT COALESCE(Summary, ResultType + ' #' + CAST(ResultId AS VARCHAR(20))) FROM wf.WorkflowActionResults WHERE ExecutionId=@Id AND NodeId=@node ORDER BY Id",
            new { exec.Id, node = n.Id }, cancellationToken: ct))).ToList();
        return prior.Count == 0 ? null : string.Join("; ", prior);
    }

    private static Task RecordResultAsync(SqlConnection c, SqlTransaction tx, ExecRow exec, WorkflowNode n, string type, long id, string summary, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(@"INSERT INTO wf.WorkflowActionResults (ExecutionId, NodeId, NodeType, ResultType, ResultId, Summary)
VALUES (@execId, @nodeId, @nodeType, @type, @id, @summary)", new { execId = exec.Id, nodeId = n.Id, nodeType = n.Type, type, id, summary = Cut(summary, 500) }, tx, cancellationToken: ct));

    // ------------------------------------------------------------------ wait_for_reply
    private sealed record WaitRow(long Id, string Status, DateTime DeadlineAt, string Channel);

    private async Task<NodeOutcome> WaitForReplyAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var key = $"{n.Id}_waitId";
        var r = Recipient(ctx);
        var span = CampaignNodeCatalog.WaitSpan(n);
        var channel = n.Str("channel") is { Length: > 0 } ch ? ch : "ANY";
        var now = _clock.UtcNow;
        if (exec.IsTestRun)
            return Logged("SKIPPED", $"Test run: would wait up to {span.TotalDays:0.##} day(s) for a {channel} reply of {r?.Type ?? "nobody"} {r?.Id}; continues on the 'no reply' branch",
                n.Else, exec, n, r, CampaignNodeOutcomes.TestRun);

        var waitId = L(state.Vars.GetValueOrDefault(key));
        if (waitId is null)
        {
            if (r is null)
                return Logged("SKIPPED", "No lead, contact or customer in the context: nobody to wait for; continues on the 'no reply' branch", n.Else, exec, n, null,
                    CampaignNodeOutcomes.NoRecipient);
            await using var c = await _db.OpenAsync(ct);
            // replies count from the last message this execution sent (the message being answered); campaign triggers: from the campaign event
            var lastMessage = await c.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
                "SELECT MAX(COALESCE(SentAt, CreatedAt)) FROM mkt.MessageDeliveryLogs WHERE WorkflowExecutionId=@Id", new { exec.Id }, cancellationToken: ct));
            var since = lastMessage ?? (exec.EntityType == EntityTypes.Campaign && state.Event is { } e ? e.OccurredAt : now);
            if (since > now) since = now;
            var deadline = now.Add(span);
            var email = Core.Messaging.RecipientNormalizer.Normalize(Core.Messaging.Channels.Email, r.Email);
            var phone = Core.Messaging.RecipientNormalizer.Normalize(Core.Messaging.Channels.Sms, r.Phone);
            var msg = $"Waiting until {deadline:yyyy-MM-dd HH:mm} UTC for a {channel} reply of {r.Type} {r.Id} ({r.Name})";
            // the wait row is committed with this step; the execution resumes at once to check replies that arrived meanwhile,
            // later replies wake it up through MessageReplyService
            return new NodeOutcome("WAITING", msg, n.Next, WaitUntil: now, StayOnNode: true, Effect: async (cx, tx, t) =>
            {
                var id = await cx.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO wf.ReplyWaits
(ExecutionId, WorkflowId, NodeId, Channel, LeadId, ContactId, CustomerId, Email, Phone, SinceAt, StartedAt, DeadlineAt)
OUTPUT INSERTED.Id VALUES (@execId, @wf, @nodeId, @channel, @LeadId, @ContactId, @CustomerId, @email, @phone, @since, @now, @deadline)",
                    new { execId = exec.Id, wf = exec.WorkflowId, nodeId = n.Id, channel, r.LeadId, r.ContactId, r.CustomerId, email, phone, since, now, deadline },
                    tx, cancellationToken: t));
                state.Vars[key] = id.ToString(CultureInfo.InvariantCulture);
                await LogOutcomeAsync(cx, tx, exec, n, r, CampaignNodeOutcomes.Waiting, msg, t, id);
                return msg;
            });
        }

        await using (var c = await _db.OpenAsync(ct))
        {
            var wait = await c.QueryFirstOrDefaultAsync<WaitRow>(new CommandDefinition(
                "SELECT Id, Status, DeadlineAt, Channel FROM wf.ReplyWaits WHERE Id=@waitId AND ExecutionId=@execId", new { waitId, execId = exec.Id }, cancellationToken: ct));
            if (wait is null) throw new ActionFailed($"wait {waitId} of this execution not found");
            var reply = await c.QueryFirstOrDefaultAsync<(long Id, string Channel, DateTime ReceivedAt, string Source)?>(new CommandDefinition($@"
SELECT TOP 1 r.Id, r.Channel, r.ReceivedAt, r.Source FROM mkt.MessageReplies r JOIN wf.ReplyWaits w ON w.Id = @waitId AND {ReplyMatchSql}
ORDER BY r.ReceivedAt, r.Id", new { waitId }, cancellationToken: ct));
            if (reply is { } rp)
            {
                state.Vars.Remove(key);
                state.Vars[$"{n.Id}_replied"] = "true";
                state.Vars[$"{n.Id}_replyChannel"] = rp.Channel;
                return Logged("OK", $"{rp.Channel} reply #{rp.Id} received {rp.ReceivedAt:yyyy-MM-dd HH:mm} UTC ({rp.Source})", n.Next, exec, n, r, CampaignNodeOutcomes.Replied,
                    extra: (cx, tx, t) => cx.ExecuteAsync(new CommandDefinition(
                        "UPDATE wf.ReplyWaits SET Status='REPLIED', ReplyId=@replyId, ResolvedAt=@now WHERE Id=@waitId AND Status='WAITING'",
                        new { replyId = rp.Id, now, waitId }, tx, cancellationToken: t)));
            }
            if (now >= wait.DeadlineAt || wait.Status != "WAITING")
            {
                state.Vars.Remove(key);
                state.Vars[$"{n.Id}_replied"] = "false";
                return Logged("OK", $"No reply until {wait.DeadlineAt:yyyy-MM-dd HH:mm} UTC → 'no reply' branch", n.Else, exec, n, r, CampaignNodeOutcomes.TimedOut,
                    extra: (cx, tx, t) => cx.ExecuteAsync(new CommandDefinition(
                        "UPDATE wf.ReplyWaits SET Status='TIMED_OUT', ResolvedAt=@now WHERE Id=@waitId AND Status='WAITING'", new { now, waitId }, tx, cancellationToken: t)));
            }
            return new NodeOutcome("WAITING", $"No reply yet; waiting until {wait.DeadlineAt:yyyy-MM-dd HH:mm} UTC", n.Next, WaitUntil: wait.DeadlineAt, StayOnNode: true);
        }
    }

    // ------------------------------------------------------------------ branch_field
    private async Task<NodeOutcome> BranchAsync(WorkflowNode n, ExecRow exec, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var field = n.Str("field")!;
        var op = n.Str("op")!;
        var value = n.Str("value")!;
        var r = Recipient(ctx);
        object? actual = null;
        IReadOnlyCollection<string>? tags = null;
        if (field == "tag")
        {
            if (r is not null)
            {
                await using var c = await _db.OpenAsync(ct);
                tags = (await c.QueryAsync<string>(new CommandDefinition(@"SELECT Tag FROM mkt.EntityTags WHERE
    (EntityType='LEAD' AND EntityId=@lead) OR (EntityType='CONTACT' AND EntityId=@contact) OR (EntityType='CUSTOMER' AND EntityId=@customer)",
                    new { lead = r.LeadId, contact = r.ContactId, customer = r.CustomerId }, cancellationToken: ct))).ToList();
            }
        }
        else actual = Dict(ctx, "lead")?.GetValueOrDefault(field["lead.".Length..]);
        var ok = CampaignNodeCatalog.Evaluate(field, op, value, actual, tags);
        var shown = field == "tag" ? $"tags [{string.Join(", ", tags ?? Array.Empty<string>())}]" : $"{field} = '{TemplateRenderer.Format(actual)}'";
        var msg = $"{shown} {op} {value} → {(ok ? "true" : "false")}";
        var target = ok ? n.Next : n.Else;
        return Logged("OK", target is null ? msg + " (no else branch: finished)" : msg, target, exec, n, r, ok ? CampaignNodeOutcomes.True : CampaignNodeOutcomes.False);
    }

    // ------------------------------------------------------------------ update_opportunity
    private sealed record LeadRow(long Id, string Status, long? CustomerId, long? ContactId, long? ProductId, long? OwnerUserId, string? FullName, decimal? Budget);
    private sealed record OppRow(long Id, string Code, string Stage);

    private async Task<NodeOutcome> UpdateOpportunityAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        if (await PriorResultAsync(exec, n, ct) is { } done) return new NodeOutcome("SKIPPED", "Already done in this execution: " + done, n.Next);
        var r = Recipient(ctx);
        var stage = n.Str("stage")!;
        long? customerId = r?.CustomerId, contactId = r?.ContactId, productId = null, ownerId = null, leadId = r?.LeadId;
        decimal? budget = null;
        string? leadName = null;
        OppRow? open;
        long? customerOwner;
        string? customerName;
        await using (var c = await _db.OpenAsync(ct))
        {
            if (leadId is not null)
            {
                // fresh: an earlier convert_lead node of this run may have attached the lead to a customer
                var lead = await c.QueryFirstOrDefaultAsync<LeadRow>(new CommandDefinition(
                    "SELECT Id, Status, CustomerId, ContactId, ProductId, OwnerUserId, FullName, Budget FROM crm.Leads WHERE Id=@leadId AND IsDeleted=0",
                    new { leadId }, cancellationToken: ct));
                if (lead is not null)
                {
                    customerId = lead.CustomerId; contactId = lead.ContactId; productId = lead.ProductId; ownerId = lead.OwnerUserId;
                    leadName = lead.FullName; budget = lead.Budget;
                }
            }
            if (customerId is null)
                return Logged("SKIPPED", $"{r?.Type ?? "Recipient"} {r?.Id} has no customer yet (convert the lead first); no opportunity created", n.Next, exec, n, r,
                    CampaignNodeOutcomes.NoCustomer);
            (customerOwner, customerName) = await c.QueryFirstOrDefaultAsync<(long?, string?)>(new CommandDefinition(
                "SELECT OwnerUserId, Name FROM crm.Customers WHERE Id=@customerId AND IsDeleted=0", new { customerId }, cancellationToken: ct));
            open = await c.QueryFirstOrDefaultAsync<OppRow>(new CommandDefinition(@"
SELECT TOP 1 Id, Code, Stage FROM crm.Opportunities
WHERE IsDeleted=0 AND Stage NOT IN ('WON','LOST') AND ((@leadId IS NOT NULL AND LeadId=@leadId) OR CustomerId=@customerId)
ORDER BY CASE WHEN @leadId IS NOT NULL AND LeadId=@leadId THEN 0 ELSE 1 END, Id DESC", new { leadId, customerId }, cancellationToken: ct));
            if (ownerId is not null && await c.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT COUNT(*) FROM sec.Users WHERE Id=@ownerId AND IsActive=1 AND IsDeleted=0 AND UserType='STAFF'", new { ownerId }, cancellationToken: ct)) == 0)
                ownerId = null;
        }

        if (open is not null)
        {
            var from = Array.FindIndex(OpportunityStages.Pipeline, p => p.Code == open.Stage);
            var to = Array.FindIndex(OpportunityStages.Pipeline, p => p.Code == stage);
            if (open.Stage == stage)
                return Logged("SKIPPED", $"Opportunity {open.Code} is already in stage {stage}", n.Next, exec, n, r, CampaignNodeOutcomes.Unchanged);
            if (to < from && !string.Equals(n.Str("onlyForward"), "false", StringComparison.OrdinalIgnoreCase))
                return Logged("SKIPPED", $"Opportunity {open.Code} is in stage {open.Stage}, past {stage}; not moved back", n.Next, exec, n, r, CampaignNodeOutcomes.Unchanged);
            if (exec.IsTestRun)
                return Logged("SKIPPED", $"Test run: would move opportunity {open.Code} {open.Stage} → {stage}", n.Next, exec, n, r, CampaignNodeOutcomes.TestRun);
            var actor = await ActorAsync(exec, ctx, Permissions.OpportunitiesUpdate, ct);
            await using (var scope = ActionScope(actor, state, exec))
                await scope.ServiceProvider.GetRequiredService<OpportunityService>().ChangeStageAsync(open.Id,
                    new StageChangeInput(stage, $"Quy trình tự động (workflow #{exec.WorkflowId}, lần chạy #{exec.Id}, bước {n.Id})", null), ct);
            var summary = $"Opportunity {open.Code}: {open.Stage} → {stage} as user {actor.UserId}";
            state.Vars[$"{n.Id}_opportunityId"] = open.Id.ToString(CultureInfo.InvariantCulture);
            _log.LogInformation("Workflow execution {ExecutionId} node {NodeId} moved opportunity {OpportunityId} to {Stage}", exec.Id, n.Id, open.Id, stage);
            return Logged("OK", summary, n.Next, exec, n, r, CampaignNodeOutcomes.Moved,
                extra: (cx, tx, t) => RecordResultAsync(cx, tx, exec, n, "OPPORTUNITY", open.Id, summary, t));
        }

        if (string.Equals(n.Str("createIfMissing"), "false", StringComparison.OrdinalIgnoreCase))
            return Logged("SKIPPED", $"Customer {customerId} has no open opportunity and createIfMissing is off", n.Next, exec, n, r, CampaignNodeOutcomes.NoOpportunity);
        var campaignName = S(Dict(ctx, "campaign"), "name");
        var name = Cut(n.Str("name") is { Length: > 0 } tpl ? TemplateRenderer.Render(tpl, ctx).Trim() : null, 300);
        if (string.IsNullOrWhiteSpace(name)) name = Cut($"{customerName ?? leadName ?? "Khách hàng"}{(campaignName is null ? "" : " - " + campaignName)}", 300)!;
        decimal? value = n.Str("estimatedValue") is { Length: > 0 } ev && decimal.TryParse(ev, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : budget;
        if (exec.IsTestRun)
            return Logged("SKIPPED", $"Test run: would create opportunity '{name}' in stage {stage} for customer {customerId}", n.Next, exec, n, r, CampaignNodeOutcomes.TestRun);
        var creator = await ActorAsync(exec, ctx, Permissions.OpportunitiesCreate, ct);
        OpportunityDto created;
        await using (var scope = ActionScope(creator, state, exec))
            created = await scope.ServiceProvider.GetRequiredService<OpportunityService>().CreateAsync(new OpportunityInput(name, customerId.Value, contactId, productId,
                stage, value, null, null, null, ownerId ?? customerOwner, null, null, null), ct);
        var text = $"Opportunity {created.Code} '{created.Name}' created in stage {stage} for customer {customerId} as user {creator.UserId}";
        state.Vars[$"{n.Id}_opportunityId"] = created.Id.ToString(CultureInfo.InvariantCulture);
        _log.LogInformation("Workflow execution {ExecutionId} node {NodeId} created opportunity {OpportunityId}", exec.Id, n.Id, created.Id);
        return Logged("OK", text, n.Next, exec, n, r, CampaignNodeOutcomes.Created, extra: async (cx, tx, t) =>
        {
            if (leadId is not null) // keep the link to the campaign lead so the next update_opportunity finds this deal
                await cx.ExecuteAsync(new CommandDefinition("UPDATE crm.Opportunities SET LeadId=@leadId WHERE Id=@id AND LeadId IS NULL",
                    new { leadId, id = created.Id }, tx, cancellationToken: t));
            await RecordResultAsync(cx, tx, exec, n, "OPPORTUNITY", created.Id, text, t);
        });
    }

    // ------------------------------------------------------------------ convert_lead
    private async Task<NodeOutcome> ConvertLeadAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        if (await PriorResultAsync(exec, n, ct) is { } done) return new NodeOutcome("SKIPPED", "Already done in this execution: " + done, n.Next);
        var r = Recipient(ctx);
        if (r?.LeadId is not { } leadId)
            return Logged("SKIPPED", "No lead in the context; nothing to convert", n.Next, exec, n, r, CampaignNodeOutcomes.NoLead);
        LeadRow? lead;
        await using (var c = await _db.OpenAsync(ct))
            lead = await c.QueryFirstOrDefaultAsync<LeadRow>(new CommandDefinition(
                "SELECT Id, Status, CustomerId, ContactId, ProductId, OwnerUserId, FullName, Budget FROM crm.Leads WHERE Id=@leadId AND IsDeleted=0", new { leadId }, cancellationToken: ct));
        if (lead is null) return Logged("SKIPPED", $"Lead {leadId} no longer exists", n.Next, exec, n, r, CampaignNodeOutcomes.NoLead);
        if (lead.Status == LeadStatuses.Converted)
            return Logged("SKIPPED", $"Lead {leadId} is already converted (customer {lead.CustomerId})", n.Next, exec, n, r, CampaignNodeOutcomes.AlreadyConverted);
        if (lead.Status is LeadStatuses.Duplicate or LeadStatuses.Unqualified)
            return Logged("SKIPPED", $"Lead {leadId} is {lead.Status} and cannot be converted", n.Next, exec, n, r, CampaignNodeOutcomes.NotConvertible);
        var createOpp = string.Equals(n.Str("createOpportunity"), "true", StringComparison.OrdinalIgnoreCase);
        var oppName = n.Str("opportunityName") is { Length: > 0 } tpl ? Cut(TemplateRenderer.Render(tpl, ctx).Trim(), 300) : null;
        if (exec.IsTestRun)
            return Logged("SKIPPED", $"Test run: would convert lead {leadId}{(createOpp ? " with an opportunity" : "")}", n.Next, exec, n, r, CampaignNodeOutcomes.TestRun);

        var actor = await ActorAsync(exec, ctx, Permissions.LeadsConvert, ct);
        LeadConvertResult result;
        await using (var scope = ActionScope(actor, state, exec))
            result = await scope.ServiceProvider.GetRequiredService<LeadService>().ConvertAsync(leadId,
                new LeadConvertInput(null, createOpp, string.IsNullOrWhiteSpace(oppName) ? null : oppName, null, null), ct);
        var summary = $"Lead {leadId} converted: customer {result.CustomerId}{(result.CustomerCreated ? " (new)" : "")}, contact {result.ContactId}"
                      + (result.OpportunityId is { } o ? $", opportunity {o}" : "") + $" as user {actor.UserId}";
        state.Vars[$"{n.Id}_customerId"] = result.CustomerId.ToString(CultureInfo.InvariantCulture);
        if (result.OpportunityId is { } oid) state.Vars[$"{n.Id}_opportunityId"] = oid.ToString(CultureInfo.InvariantCulture);
        // later nodes of this step loop see the converted lead
        if (Dict(ctx, "lead") is { } leadCtx)
        {
            leadCtx["status"] = LeadStatuses.Converted; leadCtx["customerId"] = result.CustomerId; leadCtx["contactId"] = result.ContactId;
        }
        _log.LogInformation("Workflow execution {ExecutionId} node {NodeId} converted lead {LeadId} to customer {CustomerId}", exec.Id, n.Id, leadId, result.CustomerId);
        return Logged("OK", summary, n.Next, exec, n, r, CampaignNodeOutcomes.Converted, extra: async (cx, tx, t) =>
        {
            await RecordResultAsync(cx, tx, exec, n, "CUSTOMER", result.CustomerId, summary, t);
            if (result.OpportunityId is { } o) await RecordResultAsync(cx, tx, exec, n, "OPPORTUNITY", o, $"Opportunity {o} created by the conversion of lead {leadId}", t);
        });
    }
}
