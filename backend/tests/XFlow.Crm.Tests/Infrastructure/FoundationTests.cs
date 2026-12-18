using System.Net;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Infrastructure;

public class FoundationTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public FoundationTests(CrmApiFactory f) => _f = f;

    [Fact]
    public async Task Migrations_create_schema_and_reference_data()
    {
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sec.Roles")).Should().Be(16, "15 seed roles + SUPPORT_MANAGER (migration 0950)");
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationApplications")).Should().Be(4);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Products WHERE ProductLine IN ('XFLOW','HRONLINE','CONBASE','LANDCORE')")).Should().Be(4);
    }

    [Fact]
    public async Task Health_endpoint_is_up()
    {
        var res = await _f.CreateClient().GetAsync("/health");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Business_errors_are_rfc7807_problem_json()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var res = await admin.GetAsync("/api/v1/leads/987654321");
        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var body = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<System.Text.Json.JsonElement>(res.Content);
        body.GetProperty("status").GetInt32().Should().Be(404);
        body.TryGetProperty("code", out _).Should().BeTrue();
    }
}
