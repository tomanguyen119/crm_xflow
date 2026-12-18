using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>A status / outcome code and its count (a list, so codes are not renamed by the JSON key policy).</summary>
public sealed record CodeCount(string Code, int Count);

public sealed record NodeStatItem(string NodeId, string NodeType, int Visits, int Executions, IReadOnlyList<CodeCount> LogStatuses,
    IReadOnlyList<CodeCount> Outcomes, int WaitingNow);

public sealed record NodeStatsResult(long WorkflowId, DateTime? From, DateTime? To, bool IncludeTestRuns, IReadOnlyList<NodeStatItem> Nodes);

public sealed record NodeRecipientItem(long Id, long ExecutionId, string ExecutionStatus, string? RecipientType, long? RecipientId, string? RecipientName,
    string Outcome, string? Detail, bool IsTestRun, DateTime CreatedAt, long? WaitId, string? WaitStatus, DateTime? WaitDeadlineAt);

/// <summary>Per-node statistics of a workflow (every node: execution log; campaign nodes: per-recipient outcomes) and the recipients of a node.</summary>
public sealed class CampaignNodeAdminService
{
    private readonly IDbConnectionFactory _db;
    public CampaignNodeAdminService(IDbConnectionFactory db) => _db = db;

    private static (DateTime? From, DateTime? To) Range(DateTime? from, DateTime? to)
    {
        if (from is not null && to is not null && to < from) throw ValidationException.For("to", "to must be on or after from.");
        return (from is null ? null : VietnamTime.StartOfDayUtc(from.Value.Date), to is null ? null : VietnamTime.StartOfDayUtc(to.Value.Date.AddDays(1)));
    }

    /// <summary>The current definition of the workflow (404 when missing).</summary>
    private async Task<string?> EnsureWorkflowAsync(System.Data.IDbConnection c, long workflowId, CancellationToken ct)
    {
        var row = await c.QueryFirstOrDefaultAsync<(long Id, string? DefinitionJson)>(new CommandDefinition(
            "SELECT Id, DefinitionJson FROM wf.Workflows WHERE Id=@workflowId AND IsDeleted=0", new { workflowId }, cancellationToken: ct));
        if (row.Id == 0) throw new NotFoundException("Workflow", workflowId);
        return row.DefinitionJson;
    }

    public async Task<NodeStatsResult> StatsAsync(long workflowId, DateTime? from, DateTime? to, bool includeTestRuns, CancellationToken ct = default)
    {
        var (f, t) = Range(from, to);
        await using var c = await _db.OpenAsync(ct);
        var definitionJson = await EnsureWorkflowAsync(c, workflowId, ct);
        var p = new { workflowId, f, t, test = includeTestRuns };
        var logs = (await c.QueryAsync<(string NodeId, string NodeType, string Status, int Count, int Execs)>(new CommandDefinition(@"
SELECT l.NodeId, MAX(l.NodeType) AS NodeType, l.Status, COUNT(*) AS Count, COUNT(DISTINCT l.ExecutionId) AS Execs
FROM wf.WorkflowExecutionLogs l JOIN wf.WorkflowExecutions e ON e.Id = l.ExecutionId
WHERE e.WorkflowId=@workflowId AND (@test = 1 OR e.IsTestRun = 0) AND (@f IS NULL OR l.CreatedAt >= @f) AND (@t IS NULL OR l.CreatedAt < @t)
  AND l.NodeType NOT IN ('engine','cancel')
GROUP BY l.NodeId, l.Status", p, cancellationToken: ct))).ToList();
        var execs = (await c.QueryAsync<(string NodeId, int Execs)>(new CommandDefinition(@"
SELECT l.NodeId, COUNT(DISTINCT l.ExecutionId) FROM wf.WorkflowExecutionLogs l JOIN wf.WorkflowExecutions e ON e.Id = l.ExecutionId
WHERE e.WorkflowId=@workflowId AND (@test = 1 OR e.IsTestRun = 0) AND (@f IS NULL OR l.CreatedAt >= @f) AND (@t IS NULL OR l.CreatedAt < @t)
GROUP BY l.NodeId", p, cancellationToken: ct))).ToDictionary(x => x.NodeId, x => x.Execs);
        var outcomes = (await c.QueryAsync<(string NodeId, string NodeType, string Outcome, int Count)>(new CommandDefinition(@"
SELECT NodeId, MAX(NodeType), Outcome, COUNT(*) FROM wf.CampaignNodeOutcomes
WHERE WorkflowId=@workflowId AND (@test = 1 OR IsTestRun = 0) AND (@f IS NULL OR CreatedAt >= @f) AND (@t IS NULL OR CreatedAt < @t)
GROUP BY NodeId, Outcome", p, cancellationToken: ct))).ToList();
        var waiting = (await c.QueryAsync<(string NodeId, int Count)>(new CommandDefinition(@"
SELECT w.NodeId, COUNT(*) FROM wf.ReplyWaits w JOIN wf.WorkflowExecutions e ON e.Id = w.ExecutionId
WHERE w.WorkflowId=@workflowId AND w.Status='WAITING' AND e.Status='WAITING' GROUP BY w.NodeId", p, cancellationToken: ct))).ToDictionary(x => x.NodeId, x => x.Count);

        // every node of the current definition (in definition order), then nodes only found in history (removed in a later version)
        var defined = new List<(string NodeId, string NodeType)>();
        if (!string.IsNullOrWhiteSpace(definitionJson))
        {
            try { defined.AddRange(Core.Automation.WorkflowDefinition.Parse(definitionJson).Nodes.Select(n => (n.Id, n.Type))); }
            catch (System.Text.Json.JsonException) { /* a stored definition is validated on save; history still gives the nodes */ }
        }
        var nodes = defined.Concat(logs.Select(l => (l.NodeId, l.NodeType))).Concat(outcomes.Select(o => (o.NodeId, o.NodeType))).DistinctBy(x => x.NodeId)
            .Select(x => new NodeStatItem(x.NodeId, x.NodeType,
                logs.Where(l => l.NodeId == x.NodeId).Sum(l => l.Count), execs.GetValueOrDefault(x.NodeId),
                logs.Where(l => l.NodeId == x.NodeId).OrderBy(l => l.Status, StringComparer.Ordinal).Select(l => new CodeCount(l.Status, l.Count)).ToList(),
                outcomes.Where(o => o.NodeId == x.NodeId).OrderBy(o => o.Outcome, StringComparer.Ordinal).Select(o => new CodeCount(o.Outcome, o.Count)).ToList(),
                waiting.GetValueOrDefault(x.NodeId)))
            .ToList();
        return new NodeStatsResult(workflowId, from?.Date, to?.Date, includeTestRuns, nodes);
    }

    public async Task<PagedResult<NodeRecipientItem>> RecipientsAsync(long workflowId, string nodeId, string? outcome, bool includeTestRuns, PageRequest page,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || nodeId.Length > 50) throw ValidationException.For("nodeId", "nodeId is required (max 50 characters).");
        await using var c = await _db.OpenAsync(ct);
        await EnsureWorkflowAsync(c, workflowId, ct);
        var p = new { workflowId, nodeId, outcome = outcome?.Trim().ToUpperInvariant(), test = includeTestRuns, offset = page.Offset, size = page.SafePageSize };
        const string where = "o.WorkflowId=@workflowId AND o.NodeId=@nodeId AND (@outcome IS NULL OR o.Outcome=@outcome) AND (@test = 1 OR o.IsTestRun = 0)";
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM wf.CampaignNodeOutcomes o WHERE {where}", p, cancellationToken: ct));
        var items = (await c.QueryAsync<NodeRecipientItem>(new CommandDefinition($@"
SELECT o.Id, o.ExecutionId, e.Status AS ExecutionStatus, o.RecipientType, o.RecipientId, o.RecipientName, o.Outcome, o.Detail, o.IsTestRun, o.CreatedAt,
       w.Id AS WaitId, w.Status AS WaitStatus, w.DeadlineAt AS WaitDeadlineAt
FROM wf.CampaignNodeOutcomes o
JOIN wf.WorkflowExecutions e ON e.Id = o.ExecutionId
LEFT JOIN wf.ReplyWaits w ON w.Id = o.ReplyWaitId
WHERE {where}
ORDER BY o.CreatedAt DESC, o.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<NodeRecipientItem>(items, total, page.SafePage, page.SafePageSize);
    }
}
