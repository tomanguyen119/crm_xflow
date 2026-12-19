using System.Data;
using DbUp;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace XFlow.Crm.Infrastructure.Data;

public interface IDbConnectionFactory
{
    /// <summary>Returns an OPEN SQL connection. Caller disposes.</summary>
    Task<SqlConnection> OpenAsync(CancellationToken ct = default);
}

public sealed class SqlConnectionFactory : IDbConnectionFactory
{
    private readonly string _cs;
    public SqlConnectionFactory(string connectionString) => _cs = connectionString;

    public async Task<SqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var c = new SqlConnection(_cs);
        await c.OpenAsync(ct);
        return c;
    }
}

/// <summary>Applies embedded SQL migrations (Database/Migrations/*.sql) in name order using DbUp. Idempotent.</summary>
public static class DatabaseMigrator
{
    public static void Migrate(string connectionString, ILogger logger, bool createDatabaseIfMissing = false)
    {
        if (createDatabaseIfMissing) EnsureDatabase.For.SqlDatabase(connectionString);
        var upgrader = DeployChanges.To
            .SqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(typeof(DatabaseMigrator).Assembly, s => s.Contains(".Database.Migrations.") && s.EndsWith(".sql"))
            .WithScript(MessagingWorkflowNodesScript.Name, new MessagingWorkflowNodesScript())
            .WithTransactionPerScript()
            .JournalToSqlTable("dbo", "SchemaVersions")
            .LogToNowhere()
            .Build();
        var result = upgrader.PerformUpgrade();
        if (!result.Successful)
        {
            logger.LogError(result.Error, "Database migration failed at {Script}", result.ErrorScript?.Name);
            throw new InvalidOperationException($"Database migration failed at {result.ErrorScript?.Name}: {result.Error?.Message}", result.Error);
        }
        foreach (var s in result.Scripts) logger.LogInformation("Applied migration {Script}", s.Name);
    }
}
