using System.Data;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Crm;

/// <summary>
/// CrmApiFactory plus a simple INotificationWriter (the real one belongs to another module) that writes core.Notifications
/// inside the caller's transaction, so tests can verify owner notifications.
/// </summary>
public class CrmFactory : CrmApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s => s.AddScoped<INotificationWriter, SqlNotificationWriter>());
    }

    private sealed class SqlNotificationWriter : INotificationWriter
    {
        public Task<long> NotifyAsync(IDbConnection conn, IDbTransaction? tx, long userId, string type, string title, string? body = null,
            string? link = null, string? entityType = null, long? entityId = null, CancellationToken ct = default) =>
            conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO core.Notifications (UserId, Type, Title, Body, Link, EntityType, EntityId) OUTPUT INSERTED.Id
VALUES (@userId, @type, @title, @body, @link, @entityType, @entityId)", new { userId, type, title, body, link, entityType, entityId }, tx, cancellationToken: ct));
    }

    /// <summary>Runs an intake as the integration hub / discovery would (no HTTP user).</summary>
    public async Task<LeadIntakeResult> IntakeAsync(LeadIntakeCommand cmd)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ILeadIntakeService>().IntakeAsync(cmd);
    }

    public async Task<long> AppIdAsync(string code)
    {
        await using var c = await OpenAsync();
        return await c.ExecuteScalarAsync<long>("SELECT Id FROM intg.IntegrationApplications WHERE Code=@code", new { code });
    }

    public async Task AddSkillAsync(long userId, string skill)
    {
        await using var c = await OpenAsync();
        // skills reference the skill catalog (sec.SkillCatalog)
        await c.ExecuteAsync("IF NOT EXISTS (SELECT 1 FROM sec.SkillCatalog WHERE Code=@skill) INSERT INTO sec.SkillCatalog (Code, Name, SkillGroup) VALUES (@skill, @skill, 'OTHER')", new { skill });
        await c.ExecuteAsync("INSERT INTO sec.EmployeeSkills (UserId, SkillCode) VALUES (@userId, @skill)", new { userId, skill });
    }

    /// <summary>Deactivates every sales user created by earlier tests so assignment tests start from a known pool.</summary>
    public async Task DeactivateAllSalesUsersAsync()
    {
        await using var c = await OpenAsync();
        await c.ExecuteAsync(@"UPDATE sec.Users SET IsActive=0 WHERE Id IN (SELECT ur.UserId FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId
WHERE r.Code IN ('SALES_STAFF','SALES_MANAGER'))");
    }
}

internal static class Http
{
    public static async Task<JsonElement> Json(this HttpResponseMessage res, int expectedStatus)
    {
        var body = await res.Content.ReadAsStringAsync();
        ((int)res.StatusCode).Should().Be(expectedStatus, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    public static async Task<JsonElement> PostJson(this HttpClient c, string url, object body, int expected = 200) =>
        await (await c.PostAsJsonAsync(url, body)).Json(expected);

    public static async Task<JsonElement> PutJson(this HttpClient c, string url, object body, int expected = 200) =>
        await (await c.PutAsJsonAsync(url, body)).Json(expected);

    public static async Task<JsonElement> GetJson(this HttpClient c, string url, int expected = 200) =>
        await (await c.GetAsync(url)).Json(expected);

    public static long Id(this JsonElement e, string prop = "id") => e.GetProperty(prop).GetInt64();
    public static string Str(this JsonElement e, string prop) => e.GetProperty(prop).GetString()!;
}
