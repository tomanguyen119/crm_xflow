using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Integration;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Integration;

/// <summary>
/// Test-only ILeadIntakeService (the real one is owned by the CRM module): inserts a minimal crm.Leads row and flags
/// duplicates by normalised email/phone so the integration hub can be tested in isolation.
/// </summary>
public sealed class TestLeadIntakeService : ILeadIntakeService
{
    private readonly IDbConnectionFactory _db;
    public TestLeadIntakeService(IDbConnectionFactory db) => _db = db;

    public async Task<LeadIntakeResult> IntakeAsync(LeadIntakeCommand cmd, CancellationToken ct = default)
    {
        var email = ContactNormalizer.NormalizeEmail(cmd.Email);
        var phone = ContactNormalizer.NormalizePhone(cmd.Phone);
        await using var conn = await _db.OpenAsync(ct);
        var dupOf = await conn.QueryFirstOrDefaultAsync<long?>(
            "SELECT TOP 1 Id FROM crm.Leads WHERE (@email IS NOT NULL AND NormalizedEmail=@email) OR (@phone IS NOT NULL AND NormalizedPhone=@phone) ORDER BY Id",
            new { email, phone });
        var id = await conn.ExecuteScalarAsync<long>(@"
INSERT INTO crm.Leads (FullName, Phone, NormalizedPhone, Email, NormalizedEmail, CompanyName, ProductLine, Needs, Message, RequestType, SourceChannel,
    SourceApplicationId, SourceWebsite, LandingPage, UtmSource, UtmMedium, UtmCampaign, MarketingConsent, ExternalRef, Status, DuplicateOfLeadId, OwnerUserId)
OUTPUT INSERTED.Id
VALUES (@FullName, @Phone, @nPhone, @Email, @nEmail, @CompanyName, @ProductLine, @Needs, @Message, @RequestType, @SourceChannel,
    @SourceApplicationId, @SourceWebsite, @LandingPage, @UtmSource, @UtmMedium, @UtmCampaign, @MarketingConsent, @ExternalRef, @status, @dupOf, @DefaultOwnerUserId)",
            new
            {
                cmd.FullName, cmd.Phone, nPhone = phone, cmd.Email, nEmail = email, cmd.CompanyName, cmd.ProductLine, cmd.Needs, cmd.Message, cmd.RequestType,
                cmd.SourceChannel, cmd.SourceApplicationId, cmd.SourceWebsite, cmd.LandingPage, cmd.UtmSource, cmd.UtmMedium, cmd.UtmCampaign,
                cmd.MarketingConsent, cmd.ExternalRef, status = dupOf is null ? "NEW" : "DUPLICATE", dupOf, cmd.DefaultOwnerUserId
            });
        var code = await conn.ExecuteScalarAsync<string>("SELECT Code FROM crm.Leads WHERE Id=@id", new { id });
        return new LeadIntakeResult(id, code!, dupOf is not null, dupOf, null, 42, "WARM", cmd.DefaultOwnerUserId, null);
    }
}

public sealed record RecordedCallback(Uri Uri, Dictionary<string, string> Headers, byte[] Body);

/// <summary>Stub for the outbound callback HTTP client: records requests and replies with a configurable status.</summary>
public sealed class StubCallbackHandler : HttpMessageHandler
{
    public ConcurrentQueue<RecordedCallback> Requests { get; } = new();
    public HttpStatusCode ResponseStatus { get; set; } = HttpStatusCode.OK;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(ct);
        Requests.Enqueue(new RecordedCallback(request.RequestUri!, headers, body));
        return new HttpResponseMessage(ResponseStatus) { Content = new StringContent("{}") };
    }
}

/// <summary>CrmApiFactory + test lead intake + stubbed callback HTTP + trusted forwarded headers (for IP allowlist tests).</summary>
public class IntegrationApiFactory : CrmApiFactory
{
    public StubCallbackHandler Callbacks { get; } = new();

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Integration:TrustForwardedHeaders"] = "true",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            s.AddScoped<ILeadIntakeService, TestLeadIntakeService>();
            s.AddHttpClient(SyncDeliveryService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Callbacks);
        });
    }

    public async Task<long> AppIdAsync(string code)
    {
        await using var c = await OpenAsync();
        return await c.ExecuteScalarAsync<long>("SELECT Id FROM intg.IntegrationApplications WHERE Code=@code", new { code });
    }

    /// <summary>Rotates the app key through the admin API (as ADMIN) and returns the one-time credentials.</summary>
    public async Task<AppCredentials> ProvisionAsync(string code)
    {
        var id = await AppIdAsync(code);
        var (_, admin) = await LoginAsAsync("ADMIN");
        var res = await admin.PostAsync($"/api/v1/integration/applications/{id}/rotate-key", null);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return new AppCredentials(id, code, body.GetProperty("apiKey").GetString()!, body.GetProperty("hmacSecret").GetString()!);
    }

    public async Task ExecAsync(string sql, object? args = null)
    {
        await using var c = await OpenAsync();
        await c.ExecuteAsync(sql, args);
    }

    public async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var c = await OpenAsync();
        return (await c.ExecuteScalarAsync<T>(sql, args))!;
    }
}

public sealed record AppCredentials(long Id, string Code, string ApiKey, string HmacSecret);

public static class SignedRequests
{
    public static string Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    /// <summary>Sends a request signed exactly as documented in docs/INTEGRATION_GUIDE.md.</summary>
    public static Task<HttpResponseMessage> SendAsync(this HttpClient client, AppCredentials app, HttpMethod method, string path, string? json,
        string? idempotencyKey = null, string? timestamp = null, string? secretOverride = null, string? apiKeyOverride = null,
        IDictionary<string, string>? headers = null)
    {
        var body = json is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(json);
        var ts = timestamp ?? Now();
        var req = new HttpRequestMessage(method, path);
        if (json is not null) req.Content = new ByteArrayContent(body) { Headers = { { "Content-Type", "application/json; charset=utf-8" } } };
        req.Headers.Add("X-Api-Key", apiKeyOverride ?? app.ApiKey);
        req.Headers.Add("X-Timestamp", ts);
        req.Headers.Add("X-Signature", RequestSigning.Sign(secretOverride ?? app.HmacSecret, ts, method.Method, path, body));
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        foreach (var h in headers ?? new Dictionary<string, string>()) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
        return client.SendAsync(req);
    }

    public static Task<HttpResponseMessage> PostSignedAsync(this HttpClient client, AppCredentials app, string path, object payload,
        string? idempotencyKey = null, IDictionary<string, string>? headers = null) =>
        client.SendAsync(app, HttpMethod.Post, path, JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            idempotencyKey ?? Guid.NewGuid().ToString("N"), headers: headers);

    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();
}
