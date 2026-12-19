using System.Net.Http.Headers;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Api.Security;

namespace XFlow.Crm.Tests.Infrastructure;

/// <summary>
/// Boots the real API against a real, freshly created SQL Server database (dropped on dispose).
/// Set CRM_TEST_SQL to a server connection string WITHOUT Database, e.g.
///   Server=localhost,1433;User Id=sa;Password=...;TrustServerCertificate=true
/// Each test class gets its own database via IClassFixture&lt;CrmApiFactory&gt;.
/// </summary>
public class CrmApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("CRM_TEST_SQL")
        ?? "Server=localhost,1433;User Id=sa;Password=Dev_Passw0rd!;TrustServerCertificate=true;Encrypt=false";

    public string DatabaseName { get; } = "crm_test_" + Guid.NewGuid().ToString("N")[..12];
    public string ConnectionString => new SqlConnectionStringBuilder(ServerConnectionString) { InitialCatalog = DatabaseName }.ConnectionString;

    /// <summary>Extra configuration a derived fixture can add (e.g. provider settings).</summary>
    protected virtual IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>();

    // The first request of a test class boots the host and runs every migration on a fresh database.
    // Under a loaded CI runner that can exceed HttpClient's default 100 s timeout, so allow longer.
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.Timeout = TimeSpan.FromMinutes(5);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // UseSetting (not ConfigureAppConfiguration) so values are visible while Program.cs builds the app
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Crm"] = ConnectionString,
                ["Database:MigrateOnStartup"] = "true",
                ["Database:CreateIfMissing"] = "true",
                ["Jwt:SigningKey"] = "test-signing-key-0123456789-abcdefghijklmnop",
                ["Security:DataEncryptionKey"] = "test-data-key-0123456789-abcdefghijklmnopq",
                ["Workers:Enabled"] = "false",          // background workers are driven explicitly in tests
                ["Storage:RootPath"] = Path.Combine(Path.GetTempPath(), DatabaseName),
                // marketing email needs a verified sending domain in production; suites that do not test sending domains run without the check
                ["Email:RequireVerifiedDomainForMarketing"] = "false",
                // all anonymous test traffic shares one "IP": the global API limiter is exercised by Security/SecurityHardeningTests only
                ["RateLimiting:Api:Enabled"] = "false",
            };
            foreach (var kv in ExtraSettings) settings[kv.Key] = kv.Value;
            foreach (var kv in settings) builder.UseSetting(kv.Key, kv.Value);
        }
    }

    public Task InitializeAsync()
    {
        _ = Server; // force host start => runs migrations
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        SqlConnection.ClearAllPools();
        await using var c = new SqlConnection(ServerConnectionString);
        await c.ExecuteAsync($"IF DB_ID('{DatabaseName}') IS NOT NULL BEGIN ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}]; END");
    }

    public async Task<SqlConnection> OpenAsync()
    {
        var c = new SqlConnection(ConnectionString);
        await c.OpenAsync();
        return c;
    }

    /// <summary>Creates an active staff user with the given role codes. Returns the user id.</summary>
    public async Task<long> CreateUserAsync(string email, string password = "P@ssw0rd!2026", string[]? roles = null,
        string userType = "STAFF", long? customerId = null, long? departmentId = null, string? fullName = null)
    {
        var hash = new PasswordHasher<object>().HashPassword(new object(), password);
        await using var c = await OpenAsync();
        var id = await c.ExecuteScalarAsync<long>(@"
INSERT INTO sec.Users (Email, NormalizedEmail, FullName, PasswordHash, UserType, CustomerId, DepartmentId)
OUTPUT INSERTED.Id VALUES (@email, @norm, @name, @hash, @userType, @customerId, @departmentId)",
            new { email, norm = email.ToUpperInvariant(), name = fullName ?? email, hash, userType, customerId, departmentId });
        foreach (var r in roles ?? Array.Empty<string>())
            await c.ExecuteAsync("INSERT INTO sec.UserRoles (UserId, RoleId) SELECT @id, Id FROM sec.Roles WHERE Code=@r", new { id, r });
        return id;
    }

    /// <summary>HttpClient authenticated as the given user (token issued by the real token service).</summary>
    public async Task<HttpClient> ClientForAsync(long userId)
    {
        var tokens = Services.GetRequiredService<IJwtTokenService>();
        var t = await tokens.IssueAsync(userId);
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", t.Token);
        return client;
    }

    /// <summary>Shortcut: create a user with roles and return an authenticated client.</summary>
    public async Task<(long UserId, HttpClient Client)> LoginAsAsync(params string[] roles)
    {
        var id = await CreateUserAsync($"{string.Join('-', roles).ToLowerInvariant()}-{Guid.NewGuid():N}@test.local", roles: roles);
        return (id, await ClientForAsync(id));
    }
}
