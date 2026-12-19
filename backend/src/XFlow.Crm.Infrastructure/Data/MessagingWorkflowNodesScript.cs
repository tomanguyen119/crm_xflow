using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbUp.Engine;

namespace XFlow.Crm.Infrastructure.Data;

/// <summary>
/// Migration 1121b (after 1121_Messaging_System_Workflows.sql): puts the opted-in Zalo / SMS steps in front of the system workflows
/// PAYMENT_CONFIRMED_FLOW and CONTRACT_MAINTENANCE_RENEWAL, then saves the result as a new workflow version.
/// The definitions are edited here rather than with JSON_MODIFY because SQL Server 2014 has no JSON functions.
/// A workflow that already has the steps, or whose definition is not a JSON object with a start node, is left as it is.
/// </summary>
public sealed class MessagingWorkflowNodesScript : IScript
{
    public const string Name = "XFlow.Crm.Infrastructure.Database.Migrations.1121b_Messaging_Workflow_Nodes.cs";

    public string ProvideScript(Func<IDbCommand> dbCommandFactory)
    {
        var sql = new StringBuilder();
        Prepend(dbCommandFactory, sql, "PAYMENT_CONFIRMED_FLOW", "pz_c1", start => new[]
        {
            $$"""{"id": "pz_c1", "type": "condition", "config": {"field": "optIn.payment.zalo", "op": "eq", "value": true}, "next": "pz_z", "else": "{{start}}"}""",
            $$"""{"id": "pz_z", "type": "send_zalo", "config": {"to": "optIn.payment.phone", "template": "PAYMENT_CONFIRMED", "purpose": "TRANSACTIONAL", "requireMapping": false}, "next": "{{start}}"}""",
        });
        Prepend(dbCommandFactory, sql, "CONTRACT_MAINTENANCE_RENEWAL", "rn_c1", start => new[]
        {
            $$"""{"id": "rn_c1", "type": "condition", "config": {"field": "optIn.service.phone", "op": "exists"}, "next": "rn_c2", "else": "{{start}}"}""",
            """{"id": "rn_c2", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "rn_z", "else": "rn_s"}""",
            """{"id": "rn_z", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL", "requireMapping": false}, "next": "rn_c3"}""",
            $$"""{"id": "rn_c3", "type": "condition", "config": {"field": "vars.rn_z_status", "op": "eq", "value": "SENT"}, "next": "{{start}}", "else": "rn_c4"}""",
            $$"""{"id": "rn_c4", "type": "condition", "config": {"field": "optIn.service.sms", "op": "eq", "value": true}, "next": "rn_s", "else": "{{start}}"}""",
            $$"""{"id": "rn_s", "type": "send_sms", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL"}, "next": "{{start}}"}""",
        });
        return sql.Length == 0 ? "SELECT 1;" : sql.ToString();
    }

    private static void Prepend(Func<IDbCommand> commands, StringBuilder sql, string code, string firstNode, Func<string, string[]> nodes)
    {
        long id; int version; string def;
        using (var cmd = commands())
        {
            cmd.CommandText = "SELECT Id, VersionNo, DefinitionJson FROM wf.Workflows WHERE Code = '" + code + "' AND IsDeleted = 0";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return;
            (id, version, def) = (r.GetInt64(0), r.GetInt32(1), r.GetString(2));
        }
        if (def.Contains($"\"{firstNode}\"", StringComparison.Ordinal)) return;
        JsonObject root;
        try { if (JsonNode.Parse(def) is not JsonObject o) return; root = o; }
        catch (JsonException) { return; }
        if (root["start"] is not JsonValue sv || !sv.TryGetValue<string>(out var start) || string.IsNullOrEmpty(start)) return;
        if (root["nodes"] is not JsonArray list) root["nodes"] = list = new JsonArray();
        foreach (var n in nodes(JsonEncodedText.Encode(start).ToString())) list.Add(JsonNode.Parse(n));
        root["start"] = firstNode;
        var json = root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        sql.Append($@"
UPDATE wf.Workflows SET DefinitionJson = N'{json.Replace("'", "''")}', VersionNo = {version + 1}, UpdatedAt = SYSUTCDATETIME() WHERE Id = {id};
INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, TriggerConfigJson, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt, PublishedBy)
SELECT Id, VersionNo, TriggerEvent, TriggerConfigJson, DefinitionJson, Name, MaxRunsPerEntityPerDay,
    CASE WHEN Status = 'ACTIVE' THEN SYSUTCDATETIME() END, CASE WHEN Status = 'ACTIVE' THEN ApprovedBy END FROM wf.Workflows WHERE Id = {id};
");
    }
}
