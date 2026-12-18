using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace XFlow.Crm.Tests.Infrastructure;

public sealed class SwaggerEnabledApiFactory : CrmApiFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?> { ["Swagger:Enabled"] = "true" };
}

/// <summary>The OpenAPI document must always generate (it feeds API_DOCUMENTATION.md and client generation).</summary>
public class OpenApiTests : IClassFixture<SwaggerEnabledApiFactory>
{
    private readonly SwaggerEnabledApiFactory _f;
    public OpenApiTests(SwaggerEnabledApiFactory f) => _f = f;

    [Fact]
    public async Task Swagger_document_generates_for_every_controller()
    {
        var res = await _f.CreateClient().GetAsync("/swagger/v1/swagger.json");
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, body.Length > 500 ? body[..500] : body);
        using var doc = JsonDocument.Parse(body);
        var paths = doc.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        paths.Should().Contain(new[] { "/api/v1/projects", "/api/v1/portal/dashboard", "/api/v1/tickets", "/api/v1/auth/login" });
        paths.Count.Should().BeGreaterThan(150);
    }
}
