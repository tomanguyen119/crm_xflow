using System.Text.Json;

namespace XFlow.Crm.Infrastructure.Data;

/// <summary>
/// Nests child rows into parent rows as a JSON array string. Gives the same result as a correlated
/// <c>(SELECT ... FOR JSON PATH)</c> sub-query, which SQL Server 2014 does not have:
/// column names as keys, NULL columns left out, and NULL (not "[]") when a parent has no children.
/// </summary>
public static class ChildRowsJson
{
    /// <summary>
    /// For each parent row (a Dapper dynamic row) sets <paramref name="column"/> to the JSON array of the child rows whose
    /// <paramref name="childKey"/> equals the parent's <paramref name="parentKey"/>. Child order is kept; the key column is not output.
    /// </summary>
    public static List<dynamic> Attach(IEnumerable<dynamic> parents, IEnumerable<dynamic> children, string parentKey, string childKey, string column)
    {
        var byParent = new Dictionary<long, List<Dictionary<string, object>>>();
        foreach (IDictionary<string, object?> child in children)
        {
            var key = Convert.ToInt64(child[childKey]);
            var item = new Dictionary<string, object>();
            foreach (var (name, value) in child)
                if (name != childKey && value is not null && value is not DBNull) item[name] = value;
            if (!byParent.TryGetValue(key, out var list)) byParent[key] = list = new List<Dictionary<string, object>>();
            list.Add(item);
        }
        var result = parents.ToList();
        foreach (IDictionary<string, object?> parent in result)
            parent[column] = byParent.TryGetValue(Convert.ToInt64(parent[parentKey]), out var items) ? JsonSerializer.Serialize(items) : null;
        return result;
    }
}
