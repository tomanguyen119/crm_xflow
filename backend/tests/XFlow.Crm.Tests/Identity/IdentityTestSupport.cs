using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Identity;

/// <summary>Test host with a generous login rate limit (the limit itself is tested separately).</summary>
public class IdentityApiFactory : CrmApiFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["RateLimiting:Login:PermitLimit"] = "10000",
        ["Identity:StampCacheSeconds"] = "60",
    };
}

public static class IdentityTestSupport
{
    public const string Password = "P@ssw0rd!2026";

    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static async Task<JsonElement> ShouldBe(this Task<HttpResponseMessage> call, HttpStatusCode status)
    {
        var res = await call;
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(status, body);
        var isJson = res.Content.Headers.ContentType?.MediaType?.Contains("json") == true;
        return string.IsNullOrEmpty(body) || !isJson ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    public static Task<HttpResponseMessage> LoginRaw(this HttpClient c, string email, string password, string? totp = null) =>
        c.PostAsJsonAsync("/api/v1/auth/login", new { email, password, totpCode = totp });

    public static HttpClient WithBearer(this HttpClient c, string token)
    {
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    public static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@test.local";

    public static async Task<long> CreateCustomerAsync(this CrmApiFactory f, string name = "Công ty TNHH Thử Nghiệm")
    {
        await using var c = await f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(
            "INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    public static async Task<long> CreateLeadAsync(this CrmApiFactory f, long? ownerUserId)
    {
        await using var c = await f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(
            "INSERT INTO crm.Leads (FullName, OwnerUserId) OUTPUT INSERTED.Id VALUES (N'Nguyễn Văn A', @ownerUserId)", new { ownerUserId });
    }
}
