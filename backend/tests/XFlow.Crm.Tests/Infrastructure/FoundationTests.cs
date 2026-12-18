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
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sec.Roles")).Should().Be(15);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationApplications")).Should().Be(4);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Products WHERE ProductLine IN ('XFLOW','HRONLINE','CONBASE','LANDCORE')")).Should().Be(4);
    }

    [Fact]
    public async Task Health_endpoint_is_up()
    {
        var res = await _f.CreateClient().GetAsync("/health");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
