using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging.ZaloSms;

/// <param name="Mapped">The CRM ZALO template exists, is active and carries a ZNS template id.</param>
/// <param name="ZnsStatus">Status of that ZNS template at the last sync (ENABLE, PENDING_REVIEW, …); null when not synced.</param>
/// <param name="RequireMapping">false = the workflow may be active without the mapping (it falls back to SMS / email).</param>
public sealed record ZaloNoticeTemplateStatus(string NodeId, string TemplateCode, bool RequireMapping, bool TemplateExists, bool Mapped,
    string? ProviderTemplateId, string? ZnsStatus, string? OptInKind);

public sealed record ZaloNoticeWorkflow(long WorkflowId, string Code, string Name, string TriggerEvent, string? TriggerLabel, string Status, bool IsSystem,
    IReadOnlyList<ZaloNoticeTemplateStatus> Templates)
{
    /// <summary>Every send_zalo node has a usable (mapped, approved) ZNS template.</summary>
    public bool Ready => Templates.All(t => t.Mapped && t.ZnsStatus is null or "ENABLE");
}

/// <summary>
/// Which events send Zalo ZNS notices (workflows of the automation engine with send_zalo nodes) and whether their templates are mapped to an
/// approved ZNS template; plus the activation rule: a send_zalo node with <c>requireMapping</c> (default true) blocks activation until mapped.
/// </summary>
public sealed class ZaloNoticeWorkflowService
{
    private readonly IDbConnectionFactory _db;
    public ZaloNoticeWorkflowService(IDbConnectionFactory db) => _db = db;

    private sealed record TemplateRow(string Code, string? ProviderTemplateId, bool IsActive, string? ZnsStatus, bool? ZnsAvailable);

    private static async Task<List<TemplateRow>> TemplatesAsync(IDbConnection conn, IDbTransaction? tx, IEnumerable<string> codes, CancellationToken ct) =>
        (await conn.QueryAsync<TemplateRow>(new CommandDefinition(@"
SELECT t.Code, t.ProviderTemplateId, t.IsActive, z.Status AS ZnsStatus, z.IsAvailable AS ZnsAvailable
FROM mkt.MessageTemplates t LEFT JOIN mkt.ZnsTemplates z ON z.ZaloTemplateId = t.ProviderTemplateId
WHERE t.Channel='ZALO' AND t.IsDeleted=0 AND t.Code IN @codes", new { codes = codes.Distinct().ToArray() }, tx, cancellationToken: ct))).ToList();

    private static ZaloNoticeTemplateStatus Status(WorkflowNode n, IReadOnlyList<TemplateRow> rows)
    {
        var code = n.Str("template") ?? "";
        var mine = rows.Where(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase)).ToList();
        var mapped = mine.FirstOrDefault(r => r.IsActive && !string.IsNullOrWhiteSpace(r.ProviderTemplateId));
        var to = n.Str("to") ?? "";
        var kind = to.StartsWith("optIn.", StringComparison.OrdinalIgnoreCase) ? to.Split('.').ElementAtOrDefault(1) : to == "reminderPhone" ? "reminder" : null;
        return new ZaloNoticeTemplateStatus(n.Id, code, !string.Equals(n.Str("requireMapping"), "false", StringComparison.OrdinalIgnoreCase), mine.Count > 0,
            mapped is not null, mapped?.ProviderTemplateId, mapped is null ? null : mapped.ZnsAvailable == false ? "UNAVAILABLE" : mapped.ZnsStatus, kind);
    }

    /// <summary>Activation errors of a definition: send_zalo nodes that require a mapping but have no approved ZNS template.</summary>
    public static async Task<IReadOnlyList<string>> MappingErrorsAsync(SqlConnection conn, IDbTransaction? tx, WorkflowDefinition def, CancellationToken ct)
    {
        var nodes = def.Nodes.Where(n => n.Type == NodeTypes.SendZalo && n.Str("template") is not null).ToList();
        if (nodes.Count == 0) return Array.Empty<string>();
        var rows = await TemplatesAsync(conn, tx, nodes.Select(n => n.Str("template")!), ct);
        var errors = new List<string>();
        foreach (var st in nodes.Select(n => Status(n, rows)).Where(s => s.RequireMapping))
        {
            if (!st.Mapped)
                errors.Add($"Node '{st.NodeId}': Zalo template '{st.TemplateCode}' is not mapped to an approved ZNS template (Zalo OA > ZNS templates > map); " +
                           "map it before activating, or set requireMapping=false when the workflow has another channel");
            else if (st.ZnsStatus is not null and not "ENABLE")
                errors.Add($"Node '{st.NodeId}': the ZNS template {st.ProviderTemplateId} of '{st.TemplateCode}' is {st.ZnsStatus}; only approved (ENABLE) templates can be used");
        }
        return errors;
    }

    /// <summary>Every non-deleted workflow that sends Zalo notices, with the mapping status of each send_zalo node.</summary>
    public async Task<IReadOnlyList<ZaloNoticeWorkflow>> ListAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var workflows = (await conn.QueryAsync<(long Id, string Code, string Name, string TriggerEvent, string Status, bool IsSystem, string DefinitionJson)>(new CommandDefinition(@"
SELECT Id, Code, Name, TriggerEvent, Status, IsSystem, DefinitionJson FROM wf.Workflows
WHERE IsDeleted=0 AND DefinitionJson LIKE '%send_zalo%' ORDER BY IsSystem DESC, TriggerEvent, Code", cancellationToken: ct))).ToList();
        var parsed = new List<(long Id, string Code, string Name, string TriggerEvent, string Status, bool IsSystem, List<WorkflowNode> Nodes)>();
        foreach (var w in workflows)
        {
            WorkflowDefinition def;
            try { def = WorkflowDefinition.Parse(w.DefinitionJson); }
            catch (System.Text.Json.JsonException) { continue; }
            var nodes = def.Nodes.Where(n => n.Type == NodeTypes.SendZalo && n.Str("template") is not null).ToList();
            if (nodes.Count > 0) parsed.Add((w.Id, w.Code, w.Name, w.TriggerEvent, w.Status, w.IsSystem, nodes));
        }
        var rows = await TemplatesAsync(conn, null, parsed.SelectMany(p => p.Nodes).Select(n => n.Str("template")!).DefaultIfEmpty("-"), ct);
        var labels = AutomationCatalog.TriggerEvents.ToDictionary(e => e.Code, e => e.Label);
        return parsed.Select(p => new ZaloNoticeWorkflow(p.Id, p.Code, p.Name, p.TriggerEvent, labels.GetValueOrDefault(p.TriggerEvent), p.Status, p.IsSystem,
            p.Nodes.Select(n => Status(n, rows)).ToList())).ToList();
    }
}
