using System.Net;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Crm;

/// <summary>LeadScorer's QUALIFIED / UNQUALIFIED verdict is stored on crm.Leads, returned by the API and filterable (migration 0455).</summary>
public class LeadQualificationTests : IClassFixture<CrmFactory>
{
    private readonly CrmFactory _f;
    public LeadQualificationTests(CrmFactory f) => _f = f;
    private static string Phone() => "09" + Random.Shared.Next(10000000, 99999999);
    private static string U() => Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task Qualification_is_persisted_returned_filtered_and_recomputed()
    {
        var (_, s1) = await _f.LoginAsAsync("SALES_STAFF");
        var u = U();
        var strong = (await s1.PostJson("/api/v1/leads", new
        {
            fullName = "Trần Minh", phone = Phone(), email = $"minh@cty{u}.vn", companyName = "Cty Minh " + u, productLine = "HRONLINE", requestType = "DEMO",
            employeeCount = 300, budget = 150_000_000, needs = "phần mềm chấm công, tính lương", jobTitle = "Giám đốc nhân sự",
        }, 201)).Id("leadId");
        var weak = (await s1.PostJson("/api/v1/leads", new { fullName = "Khách lẻ " + u, email = $"khach{u}@gmail.com" }, 201)).Id("leadId");

        var a = await s1.GetJson($"/api/v1/leads/{strong}");
        a.Str("qualification").Should().Be("QUALIFIED");
        a.GetProperty("score").GetInt32().Should().BeGreaterThanOrEqualTo(45);
        var b = await s1.GetJson($"/api/v1/leads/{weak}");
        b.Str("qualification").Should().Be("UNQUALIFIED");

        var qualified = await s1.GetJson("/api/v1/leads?qualification=qualified&pageSize=200");
        qualified.GetProperty("items").EnumerateArray().Select(e => e.Id("id")).Should().Contain(strong).And.NotContain(weak);
        qualified.GetProperty("items").EnumerateArray().Should().OnlyContain(e => e.Str("qualification") == "QUALIFIED");
        var unqualified = await s1.GetJson("/api/v1/leads?qualification=UNQUALIFIED&pageSize=200");
        unqualified.GetProperty("items").EnumerateArray().Select(e => e.Id("id")).Should().Contain(weak).And.NotContain(strong);
        (await s1.GetAsync("/api/v1/leads?qualification=MAYBE")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // editing the weak lead with real buying facts re-qualifies it, and the audit records the new verdict
        var upd = await s1.PutJson($"/api/v1/leads/{weak}", new
        {
            fullName = "Khách lẻ " + u, phone = Phone(), email = $"ketoan@cty{u}.vn", companyName = "Cty Khách " + u, productLine = "HRONLINE", employeeCount = 120,
            budget = 80_000_000, needs = "cần phần mềm tính lương, bảo hiểm", jobTitle = "Kế toán trưởng", taxCode = "0" + Random.Shared.NextInt64(100_000_000, 999_999_999),
            marketingConsent = false, rowVersion = b.Str("rowVersion"),
        });
        upd.Str("qualification").Should().Be("QUALIFIED");
        (await s1.PostJson($"/api/v1/leads/{weak}/rescore", new { })).Str("qualification").Should().Be("QUALIFIED");

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Qualification FROM crm.Leads WHERE Id = @strong", new { strong })).Should().Be("QUALIFIED");
        (await c.ExecuteScalarAsync<string>("SELECT TOP 1 NewValues FROM core.AuditLogs WHERE Action = 'lead.updated' AND EntityId = @weak ORDER BY Id DESC", new { weak }))
            .Should().Contain(":\"QUALIFIED\"");
        var payload = await c.ExecuteScalarAsync<string>("SELECT PayloadJson FROM wf.DomainEvents WHERE EventType = 'lead.created' AND EntityId = @strong", new { strong });
        System.Text.Json.JsonDocument.Parse(payload!).RootElement.GetProperty("qualification").GetString().Should().Be("QUALIFIED");

        // data scope still applies to the filter: another sales user does not see these leads
        var (_, s2) = await _f.LoginAsAsync("SALES_STAFF");
        (await s2.GetJson("/api/v1/leads?qualification=QUALIFIED&pageSize=200")).GetProperty("items").EnumerateArray()
            .Select(e => e.Id("id")).Should().NotContain(strong);
    }
}
