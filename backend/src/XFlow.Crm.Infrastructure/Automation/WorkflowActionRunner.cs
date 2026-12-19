using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Ai;
using XFlow.Crm.Infrastructure.Ai.Tools;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Sales;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>
/// Runs the record-creating and AI actions (<see cref="ExtNodeTypes"/>) through the real module services.
/// <para>Permission model: these actions run AS THE USER WHO APPROVED (activated) THE WORKFLOW (<c>wf.Workflows.ApprovedBy</c>), with that
/// user's current permissions and data scope (<see cref="StoredUserPrincipal"/>). A workflow approved by someone who may not create
/// quotations cannot create quotations; an inactive approver stops the action until somebody re-activates the workflow.</para>
/// <para>Events published by the services get the execution's causation depth + 1 (<see cref="CausationOverride"/>), so the
/// infinite-loop guard applies. Each action records its result in wf.WorkflowActionResults; a resumed or retried node that already
/// produced its record does not create a second one.</para>
/// </summary>
internal sealed class WorkflowActionRunner
{
    private readonly IServiceProvider _sp;
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ILogger<WorkflowActionRunner> _log;

    public WorkflowActionRunner(IServiceProvider sp, IDbConnectionFactory db, IClock clock, ILogger<WorkflowActionRunner> log)
    { _sp = sp; _db = db; _clock = clock; _log = log; }

    private sealed class ActionFailed : Exception { public ActionFailed(string m) : base(m) { } }

    private sealed record PriorResult(string ResultType, long ResultId, string? Summary);

    public async Task<NodeOutcome> ExecuteAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        try
        {
            if (!exec.IsTestRun)
            {
                await using var c = await _db.OpenAsync(ct);
                var prior = (await c.QueryAsync<PriorResult>(new CommandDefinition(
                    "SELECT ResultType, ResultId, Summary FROM wf.WorkflowActionResults WHERE ExecutionId=@Id AND NodeId=@node ORDER BY Id",
                    new { exec.Id, node = n.Id }, cancellationToken: ct))).ToList();
                if (prior.Count > 0)
                {
                    foreach (var p in prior) state.Vars[$"{n.Id}_{p.ResultType.ToLowerInvariant()}Id"] = p.ResultId.ToString(CultureInfo.InvariantCulture);
                    return new NodeOutcome("SKIPPED", "Already done in this execution: " + string.Join("; ", prior.Select(p => p.Summary ?? $"{p.ResultType} #{p.ResultId}")), n.Next);
                }
            }
            return n.Type switch
            {
                ExtNodeTypes.CreateQuotation => await QuotationAsync(n, exec, state, ctx, ct),
                ExtNodeTypes.CreateContract => await ContractAsync(n, exec, state, ctx, ct),
                ExtNodeTypes.CreateProjectTask => await ProjectTaskAsync(n, exec, state, ctx, ct),
                ExtNodeTypes.CreateProject => await ProjectAsync(n, exec, state, ctx, ct),
                ExtNodeTypes.CreateTicket => await TicketAsync(n, exec, state, ctx, ct),
                ExtNodeTypes.CreateReminder => await ReminderAsync(n, exec, state, ctx, ct),
                ExtNodeTypes.RunAiAgent => await AiAgentAsync(n, exec, state, ctx, ct),
                _ => new NodeOutcome("FAILED", $"Unsupported node type '{n.Type}'", null, Fail: true)
            };
        }
        catch (ActionFailed ex) { return new NodeOutcome("FAILED", $"{n.Type}: {ex.Message}", null, Fail: true); }
        catch (AppException ex)
        {
            _log.LogWarning("Workflow execution {ExecutionId} node {NodeId} ({Type}) refused by the module: {Code} {Message}", exec.Id, n.Id, n.Type, ex.Code, ex.Message);
            return new NodeOutcome("FAILED", $"{n.Type}: {Describe(ex)}", null, Fail: true);
        }
    }

    /// <summary>Readable failure text for the execution log (validation details and business error codes included).</summary>
    internal static string Describe(Exception ex) => ex switch
    {
        ValidationException v when v.Errors.Count > 0 => $"{ex.Message} ({string.Join("; ", v.Errors.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}"))})",
        AppException a => $"[{a.Code}] {a.Message}",
        _ => ex.Message
    };

    // ------------------------------------------------------------------ helpers
    private static long? Id(Dictionary<string, object?> ctx, string? path) =>
        path is null ? null : ToLong(TemplateRenderer.Resolve(ctx, path)) ?? (long.TryParse(path, out var l) && l > 0 ? l : null);

    private static long? ToLong(object? v) => ConditionEvaluator.Normalize(v) switch
    {
        decimal d when d > 0 && d == Math.Floor(d) => (long)d,
        string s when long.TryParse(s, out var l) && l > 0 => l,
        _ => null
    };

    private static string? Render(string? template, IReadOnlyDictionary<string, object?> ctx) =>
        template is null ? null : TemplateRenderer.Render(template, ctx);

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>The approver of the workflow as a principal (current roles, permissions and data scope).</summary>
    /// <remarks>The approver must hold <paramref name="permission"/> (the permission of the matching screen); data scope is enforced by the module service.</remarks>
    private async Task<StoredUserPrincipal> ApproverAsync(long workflowId, string permission, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var approver = await c.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT ApprovedBy FROM wf.Workflows WHERE Id=@workflowId", new { workflowId }, cancellationToken: ct));
        if (approver is null)
            throw new ActionFailed("the workflow has no approver; actions that create records run with the permissions of the user who activated the workflow — activate it again");
        var principal = await StoredUserPrincipal.LoadAsync(c, approver.Value, ct)
               ?? throw new ActionFailed($"the workflow's approver (user {approver}) is inactive or not staff; another approver must activate the workflow again");
        if (!((ICurrentUser)principal).Has(permission))
            throw new ActionFailed($"the workflow's approver (user {approver}) does not have permission '{permission}'; a user with that permission must activate the workflow");
        return principal;
    }

    /// <summary>DI scope acting as <paramref name="principal"/>; events published inside get the execution's causation.</summary>
    private AsyncServiceScope ActionScope(ICurrentUser principal, ExecutionState state, ExecRow exec)
    {
        var scope = ActorScope.Create(_sp, principal);
        var causation = scope.ServiceProvider.GetRequiredService<CausationOverride>();
        causation.MinDepth = (state.Event?.CausationDepth ?? 0) + 1;
        causation.CorrelationId = state.Event?.CorrelationId ?? $"wf:{exec.Id}";
        return scope;
    }

    private static Task RecordAsync(SqlConnection c, SqlTransaction tx, ExecRow exec, WorkflowNode n, string type, long id, string summary, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(@"INSERT INTO wf.WorkflowActionResults (ExecutionId, NodeId, NodeType, ResultType, ResultId, Summary)
VALUES (@execId, @nodeId, @nodeType, @type, @id, @summary)", new { execId = exec.Id, nodeId = n.Id, nodeType = n.Type, type, id, summary = Cut(summary, 500) }, tx, cancellationToken: ct));

    private NodeOutcome Recorded(WorkflowNode n, ExecRow exec, ExecutionState state, string type, long id, string summary)
    {
        state.Vars[$"{n.Id}_{type.ToLowerInvariant()}Id"] = id.ToString(CultureInfo.InvariantCulture);
        _log.LogInformation("Workflow execution {ExecutionId} node {NodeId} created {Type} {Id}", exec.Id, n.Id, type, id);
        return new NodeOutcome("OK", summary, n.Next, Effect: async (c, tx, t) => { await RecordAsync(c, tx, exec, n, type, id, summary, t); return summary; });
    }

    // ------------------------------------------------------------------ create_quotation (draft from the opportunity in context)
    private async Task<NodeOutcome> QuotationAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var oppId = Id(ctx, n.Str("opportunity") ?? "opportunity.id") ?? throw new ActionFailed("no opportunity in the execution context");
        await using var c = await _db.OpenAsync(ct);
        var opp = await c.QueryFirstOrDefaultAsync<(long Id, string Name, long? CustomerId, long? ContactId, long? ProductId, decimal? EstimatedValue, string? Currency,
            long? OwnerUserId, string Stage)>(new CommandDefinition(@"SELECT Id, Name, CustomerId, ContactId, ProductId, EstimatedValue, Currency, OwnerUserId, Stage
FROM crm.Opportunities WHERE Id=@oppId AND IsDeleted=0", new { oppId }, cancellationToken: ct));
        if (opp.Id == 0) throw new ActionFailed($"opportunity {oppId} not found");
        if (opp.Stage is "WON" or "LOST") return new NodeOutcome("SKIPPED", $"Opportunity {oppId} is {opp.Stage}; no quotation created", n.Next);
        if (opp.CustomerId is null) throw new ActionFailed($"opportunity {oppId} has no customer");
        if (!string.Equals(n.Str("skipIfOpenQuotation"), "false", StringComparison.OrdinalIgnoreCase)
            && await c.ExecuteScalarAsync<string?>(new CommandDefinition(@"SELECT TOP 1 Code FROM sales.Quotations WHERE OpportunityId=@oppId AND IsDeleted=0
  AND Status IN ('DRAFT','PENDING_APPROVAL','APPROVED','SENT') ORDER BY Id DESC", new { oppId }, cancellationToken: ct)) is { } open)
            return new NodeOutcome("SKIPPED", $"Opportunity {oppId} already has open quotation {open}", n.Next);
        if (opp.ProductId is null && opp.EstimatedValue is not > 0)
            throw new ActionFailed($"opportunity {oppId} has neither a product (priced from the price list) nor an estimated value");

        var title = Cut(Render(n.Str("title"), ctx)!.Trim(), 300);
        var vat = (decimal)(n.Int("vatPercent") ?? 10);
        var item = opp.ProductId is { } pid
            ? new QuotationItemRequest(pid, null, SalesItemTypes.License, null, null, 1, null, null, 0, vat)
            : new QuotationItemRequest(null, null, SalesItemTypes.Other, Cut(opp.Name, 1000), null, 1, Cut(n.Str("unit") ?? "Gói", 50), opp.EstimatedValue, 0, vat);
        var request = new QuotationRequest(opp.CustomerId.Value, opp.ContactId, opp.Id, QuotationTypes.New, title, opp.Currency, null,
            VietnamTime.Today(_clock).AddDays(n.Int("validDays") ?? 30), null, null, Render(n.Str("notes"), ctx), opp.OwnerUserId, new List<QuotationItemRequest> { item }, null);
        if (exec.IsTestRun)
            return new NodeOutcome("SKIPPED", $"Test run: would create draft quotation '{title}' for opportunity {oppId} (customer {opp.CustomerId})", n.Next);

        var approver = await ApproverAsync(exec.WorkflowId, Permissions.QuotationsCreate, ct);
        // created inside the step transaction: the quotation, its audit row, the step log and the result commit together
        return new NodeOutcome("OK", null, n.Next, Effect: async (cx, tx, t) =>
        {
            await using var scope = ActionScope(approver, state, exec);
            var quotations = scope.ServiceProvider.GetRequiredService<IQuotationService>();
            var id = await quotations.CreateInTransactionAsync(cx, tx, request, null, t);
            var dto = await quotations.LoadAsync(cx, tx, id, false, t);
            var summary = $"Draft quotation {dto.Code} ({dto.TotalAmount:N0} {dto.Currency}) created for opportunity {oppId} as user {approver.UserId}";
            await RecordAsync(cx, tx, exec, n, "QUOTATION", id, summary, t);
            state.Vars[$"{n.Id}_quotationId"] = id.ToString(CultureInfo.InvariantCulture);
            return summary;
        });
    }

    // ------------------------------------------------------------------ create_contract (draft from an ACCEPTED quotation)
    private async Task<NodeOutcome> ContractAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var qid = Id(ctx, n.Str("quotation") ?? "quotation.id") ?? throw new ActionFailed("no quotation in the execution context");
        await using (var c = await _db.OpenAsync(ct))
        {
            var q = await c.QueryFirstOrDefaultAsync<(long Id, string Code, string Status)>(new CommandDefinition(
                "SELECT Id, Code, Status FROM sales.Quotations WHERE Id=@qid AND IsDeleted=0", new { qid }, cancellationToken: ct));
            if (q.Id == 0) throw new ActionFailed($"quotation {qid} not found");
            if (q.Status != QuotationStatuses.Accepted)
                return new NodeOutcome("SKIPPED", $"Quotation {q.Code} is {q.Status}; a contract draft is only created from an ACCEPTED quotation", n.Next);
            if (await c.ExecuteScalarAsync<string?>(new CommandDefinition(
                    "SELECT TOP 1 Code FROM sales.Contracts WHERE QuotationId=@qid AND IsDeleted=0 AND Status<>'CANCELLED'", new { qid }, cancellationToken: ct)) is { } existing)
                return new NodeOutcome("SKIPPED", $"Contract {existing} already exists for quotation {q.Code}", n.Next);
        }
        var percents = ExtNodeCatalog.ParseInstallments(n.Str("installments")) ?? throw new ActionFailed("invalid installments");
        var installments = percents.Select((p, i) => new InstallmentRequest($"Đợt {i + 1}", p, null, null, i == 0)).ToList();
        var start = VietnamTime.Today(_clock).AddDays(n.Int("startInDays") ?? 0);
        var title = Render(n.Str("title"), ctx)?.Trim();
        var request = new CreateContractRequest(qid, string.IsNullOrWhiteSpace(title) ? null : Cut(title, 300), null, start, null,
            n.Int("warrantyMonths"), n.Int("maintenanceMonths"), null, null, installments);
        if (exec.IsTestRun)
            return new NodeOutcome("SKIPPED", $"Test run: would create a draft contract from quotation {qid} starting {start:dd/MM/yyyy} ({string.Join("/", percents)}%)", n.Next);

        var approver = await ApproverAsync(exec.WorkflowId, Permissions.ContractsCreate, ct);
        await using var scope = ActionScope(approver, state, exec);
        var contract = await scope.ServiceProvider.GetRequiredService<IContractService>().CreateFromQuotationAsync(request, ct);
        return Recorded(n, exec, state, "CONTRACT", contract.Id,
            $"Draft contract {contract.Code} ({contract.TotalAmount:N0} {contract.Currency}) created from quotation {qid} as user {approver.UserId}");
    }

    // ------------------------------------------------------------------ create_project (deployment project of a ready contract)
    /// <summary>
    /// Creates the deployment project of the contract in context through <see cref="ProjectService.CreateFromContractAsync"/> - the same path as
    /// the default contract.deployment_ready handler: the contract must be deployment-ready (signed + deployment installment paid) and a
    /// contract has at most one project (an existing one is reported, not duplicated). Runs as the workflow's approver (projects.manage).
    /// </summary>
    private async Task<NodeOutcome> ProjectAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var contractId = Id(ctx, n.Str("contract") ?? "contract.id") ?? throw new ActionFailed("no contract in the execution context");
        await using (var c = await _db.OpenAsync(ct))
        {
            var code = await c.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Code FROM sales.Contracts WHERE Id=@contractId AND IsDeleted=0",
                new { contractId }, cancellationToken: ct)) ?? throw new ActionFailed($"contract {contractId} not found");
            if (await c.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT TOP 1 Code FROM prj.Projects WHERE ContractId=@contractId AND IsDeleted=0",
                    new { contractId }, cancellationToken: ct)) is { } existing)
                return new NodeOutcome("SKIPPED", $"Contract {code} already has deployment project {existing}", n.Next);
            await using var tx = await c.BeginTransactionAsync(ct);
            var (ready, reason) = await ContractDeployment.CheckReadinessAsync(c, tx, contractId, ct);
            await tx.RollbackAsync(ct);
            if (!ready) return new NodeOutcome("SKIPPED", $"No project created: {reason}", n.Next);
            if (exec.IsTestRun) return new NodeOutcome("SKIPPED", $"Test run: would create the deployment project of contract {code}", n.Next);
        }
        var approver = await ApproverAsync(exec.WorkflowId, ProjectPermissions.Manage, ct);
        await using var scope = ActionScope(approver, state, exec);
        var projectId = await scope.ServiceProvider.GetRequiredService<ProjectService>().CreateFromContractAsync(contractId, ct, throwWhenNotReady: true)
                        ?? throw new ActionFailed($"contract {contractId}: project not created");
        return Recorded(n, exec, state, "PROJECT", projectId, $"Deployment project #{projectId} created for contract {contractId} as user {approver.UserId}");
    }

    // ------------------------------------------------------------------ create_project_task
    private async Task<NodeOutcome> ProjectTaskAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var projectId = (n.Str("project") is { } path ? Id(ctx, path) : Id(ctx, "project.id") ?? Id(ctx, "ticket.projectId"))
                        ?? throw new ActionFailed("no project in the execution context");
        var title = Cut(Render(n.Str("title"), ctx)!.Trim(), 300);
        var assignee = (n.Str("assignee") is { } ap ? ToLong(TemplateRenderer.Resolve(ctx, ap)) : null) ?? ToLong(n.Str("assigneeUserId"));
        var today = VietnamTime.Today(_clock);
        var due = today.AddDays(n.Int("dueInDays") ?? 3);
        var request = new UpsertTaskRequest(title, Render(n.Str("description"), ctx), null, null, null, assignee, null, null, null, today, due,
            n.Str("priority") ?? "MEDIUM", false, string.Equals(n.Str("isCustomerVisible"), "true", StringComparison.OrdinalIgnoreCase), false, null, null,
            $"Tạo tự động bởi quy trình (thực thi #{exec.Id})", null, null);
        if (exec.IsTestRun)
            return new NodeOutcome("SKIPPED", $"Test run: would create project task '{title}' in project {projectId} for user {assignee?.ToString() ?? "(unassigned)"}, due {due:dd/MM/yyyy}", n.Next);

        var approver = await ApproverAsync(exec.WorkflowId, ProjectPermissions.Manage, ct);
        await using var scope = ActionScope(approver, state, exec);
        var id = await scope.ServiceProvider.GetRequiredService<ProjectService>().CreateTaskAsync(projectId, request, ct);
        return Recorded(n, exec, state, "PROJECT_TASK", id, $"Project task #{id} '{title}' in project {projectId} → user {assignee?.ToString() ?? "(unassigned)"}, due {due:dd/MM/yyyy}");
    }

    // ------------------------------------------------------------------ create_ticket
    private async Task<NodeOutcome> TicketAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var customerId = Id(ctx, n.Str("customer") ?? "customer.id") ?? throw new ActionFailed("no customer in the execution context");
        var title = Cut(Render(n.Str("title"), ctx)!.Trim(), 300);
        var description = Render(n.Str("description"), ctx)!;
        var priority = n.Str("priority") ?? "MEDIUM";
        var request = new CreateTicketRequest(customerId, Id(ctx, n.Str("contract")), Id(ctx, n.Str("project")), null, null, n.Str("ticketType") ?? "SUPPORT",
            title, description, priority, priority, null);
        if (exec.IsTestRun)
            return new NodeOutcome("SKIPPED", $"Test run: would create {request.TicketType} ticket '{title}' ({priority}) for customer {customerId}", n.Next);

        var approver = await ApproverAsync(exec.WorkflowId, SupportPermissions.TicketsManage, ct);
        await using var scope = ActionScope(approver, state, exec);
        var id = await scope.ServiceProvider.GetRequiredService<SupportService>().CreateAsync(request, ct);
        return Recorded(n, exec, state, "TICKET", id, $"Ticket #{id} '{title}' ({priority}) created for customer {customerId} as user {approver.UserId}");
    }

    // ------------------------------------------------------------------ create_reminder (notification at a relative time)
    private async Task<NodeOutcome> ReminderAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var userId = (n.Str("user") is { } up ? ToLong(TemplateRenderer.Resolve(ctx, up)) : null) ?? ToLong(n.Str("userId"));
        if (userId is null) return new NodeOutcome("SKIPPED", "No reminder recipient resolved", n.Next);
        var title = Cut(Render(n.Str("title"), ctx)!.Trim(), 300);
        var body = Render(n.Str("body"), ctx);
        var link = Render(n.Str("link"), ctx);
        var dueAt = DueAt(n, ctx);
        if (exec.IsTestRun) return new NodeOutcome("SKIPPED", $"Test run: would remind user {userId} at {dueAt:yyyy-MM-dd HH:mm} UTC: {title}", n.Next);
        await using (var c = await _db.OpenAsync(ct))
            if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Users WHERE Id=@userId AND IsActive=1 AND IsDeleted=0 AND UserType='STAFF'",
                    new { userId }, cancellationToken: ct)) == 0)
                throw new ActionFailed($"reminder recipient {userId} is not an active staff user");
        return new NodeOutcome("OK", null, n.Next, Effect: async (c, tx, t) =>
        {
            var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO wf.WorkflowReminders (ExecutionId, WorkflowId, NodeId, UserId, Title, Body, Link, EntityType, EntityId, DueAt)
OUTPUT INSERTED.Id VALUES (@execId, @wf, @nodeId, @userId, @title, @body, @link, @et, @eid, @dueAt)",
                new { execId = exec.Id, wf = exec.WorkflowId, nodeId = n.Id, userId, title, body = body is null ? null : Cut(body, 2000), link = link is null ? null : Cut(link, 500),
                    et = exec.EntityType, eid = exec.EntityId, dueAt }, tx, cancellationToken: t));
            var summary = $"Reminder #{id} for user {userId} at {VietnamTime.ToLocal(dueAt):dd/MM/yyyy HH:mm} (giờ VN): {title}";
            await RecordAsync(c, tx, exec, n, "REMINDER", id, summary, t);
            state.Vars[$"{n.Id}_reminderId"] = id.ToString(CultureInfo.InvariantCulture);
            return summary;
        });
    }

    /// <summary>Delay from now, or a date/time of the context shifted by offsetDays (a calendar date is taken at atTime, Vietnam time).</summary>
    private DateTime DueAt(WorkflowNode n, Dictionary<string, object?> ctx)
    {
        if (n.Str("relativeTo") is { } path)
        {
            var raw = TemplateRenderer.Resolve(ctx, path);
            DateTime? at = raw switch
            {
                DateTime d => d,
                DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } j when DateTime.TryParse(j.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var p) => p,
                string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var p) => p,
                _ => null
            };
            if (at is null) throw new ActionFailed($"relativeTo '{path}' is not a date in the execution context");
            var offset = n.Int("offsetDays") ?? 0;
            if (at.Value.TimeOfDay == TimeSpan.Zero) // a calendar day (DATE column): Vietnamese day at atTime
                return VietnamTime.StartOfDayUtc(at.Value.Date.AddDays(offset)) + (TriggerConfig.ParseTime(n.Str("atTime")) ?? TimeSpan.FromHours(9));
            return DateTime.SpecifyKind(at.Value, DateTimeKind.Utc).AddDays(offset);
        }
        return _clock.UtcNow.AddMinutes(n.Int("delayMinutes") ?? 0).AddHours(n.Int("delayHours") ?? 0).AddDays(n.Int("delayDays") ?? 0);
    }

    // ------------------------------------------------------------------ run_ai_agent
    private async Task<NodeOutcome> AiAgentAsync(WorkflowNode n, ExecRow exec, ExecutionState state, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var agentType = n.Str("agentType")!;
        var prompt = Cut(Render(n.Str("prompt"), ctx)!.Trim(), 8000);
        if (exec.IsTestRun) return new NodeOutcome("SKIPPED", $"Test run: {agentType} agent not called (prompt: {Cut(prompt, 300)})", n.Next);
        var approver = await ApproverAsync(exec.WorkflowId, AiPermissions.Use, ct);
        await using var scope = ActionScope(approver, state, exec);
        var conversations = scope.ServiceProvider.GetRequiredService<AgentConversationService>();
        // the conversation belongs to the approver (visible in their AI history); budgets (user + organisation) are checked by the service
        var conv = await conversations.CreateAsync(agentType, Cut($"Quy trình tự động – thực thi #{exec.Id}", 200), null, ct);
        TurnResultDto turn;
        try { turn = await conversations.SendAsync(conv.Id, prompt, ct); }
        catch (AppException ex)
        {
            // budget used up, provider not configured, missing agent permission ...: re-run the execution once it is resolved
            return new NodeOutcome("FAILED", $"run_ai_agent: {Describe(ex)} (conversation #{conv.Id})", null, Fail: true);
        }
        var answer = turn.Answer;
        var usable = !answer.Withheld && answer.Outcome is AgentOutcomes.Completed or AgentOutcomes.MaxTokens;
        if (n.Str("outputKey") is { } key && usable) state.Vars[key] = answer.Text;
        state.Vars[$"{n.Id}_conversationId"] = conv.Id.ToString(CultureInfo.InvariantCulture);
        var proposals = turn.ProposedActions.Select(a => (a.Id, a.Code)).ToList();

        if (usable && string.Equals(n.Str("proposeTask"), "true", StringComparison.OrdinalIgnoreCase))
        {
            // never executed automatically: a person with ai.actions.confirm + tasks.manage confirms or rejects it in the AI action centre
            var assignee = n.Str("taskAssignee") is { } tp ? ToLong(TemplateRenderer.Resolve(ctx, tp)) : null;
            var due = VietnamTime.StartOfDayUtc(VietnamTime.Today(_clock).AddDays(n.Int("taskDueInDays") ?? 2)).AddHours(17);
            var proposalTitle = Cut($"Việc đề xuất bởi AI ({agentType}) cho {exec.EntityType} #{exec.EntityId}", 300);
            var draft = new ProposalDraft(AgentActionTypes.CreateTask, exec.EntityType, exec.EntityId, null, proposalTitle,
                $"Đề xuất từ quy trình tự động (thực thi #{exec.Id}); cần người có thẩm quyền xác nhận.",
                new CreateTaskPayload(proposalTitle, Cut(answer.Text, 4000), "FOLLOWUP", "MEDIUM", due, assignee, null, exec.EntityType, exec.EntityId));
            var action = await scope.ServiceProvider.GetRequiredService<AgentActionService>()
                .ProposeAsync(draft, new AgentToolContext(conv.Id, agentType, turn.TurnId, 0, $"workflow:{exec.Id}:{n.Id}"), ct);
            proposals.Add((action.Id, action.Code));
        }

        var tokens = turn.Usage.InputTokens + turn.Usage.OutputTokens;
        var summary = $"{agentType} agent as user {approver.UserId}, conversation #{conv.Id}, outcome {answer.Outcome}, {tokens} tokens"
                      + (proposals.Count > 0 ? $", proposals awaiting confirmation: {string.Join(", ", proposals.Select(p => p.Code))}" : "")
                      + $": {Cut(answer.Text, 1200)}";
        // a budget that ran out mid-turn fails the step (re-run later); a refused / withheld / truncated answer is logged as a warning,
        // the flow goes on without vars.<outputKey> and without a proposal
        var fail = answer.Outcome == AgentOutcomes.BudgetExceeded;
        return new NodeOutcome(usable ? "OK" : fail ? "FAILED" : "WARNING", summary, fail ? null : n.Next, Fail: fail, Effect: async (c, tx, t) =>
        {
            await RecordAsync(c, tx, exec, n, "AI_CONVERSATION", conv.Id, $"AI conversation #{conv.Id} ({answer.Outcome})", t);
            foreach (var (id, code) in proposals) await RecordAsync(c, tx, exec, n, "AI_ACTION", id, $"AI proposal {code} (awaiting confirmation)", t);
            return summary;
        });
    }
}
