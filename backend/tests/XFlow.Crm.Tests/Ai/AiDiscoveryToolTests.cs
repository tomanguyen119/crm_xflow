using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Tests.Crm;
using static XFlow.Crm.Tests.Ai.ScriptedAiChatClient;

namespace XFlow.Crm.Tests.Ai;

/// <summary>Agent tools of the lead engine: discovery_lookup (read) and propose_discovery_campaign (human-confirmed DRAFT campaign).</summary>
public class AiDiscoveryToolTests : IClassFixture<AiFactory>, IAsyncLifetime
{
    private readonly AiFactory _f;
    public AiDiscoveryToolTests(AiFactory f) => _f = f;
    public Task InitializeAsync() { _f.Ai.Reset(); return Task.CompletedTask; }
    public Task DisposeAsync() => Task.CompletedTask;

    private static string U() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(IReadOnlyList<JsonElement> Results, JsonElement Turn, AiChatRequest First)> RunToolsAsync(HttpClient c, string agent,
        params (string Name, object Input)[] calls)
    {
        IReadOnlyList<JsonElement>? seen = null;
        _f.Ai.Enqueue(ToolUse(calls));
        _f.Ai.Enqueue(req => { seen = ToolResults(req); return Answer("Đã tra cứu."); });
        var conversation = (await c.PostJson("/api/v1/ai/conversations", new { agentType = agent, title = "discovery" }, 201)).GetProperty("conversation").Id("id");
        var turn = await c.PostJson($"/api/v1/ai/conversations/{conversation}/messages", new { message = "tìm khách hàng" });
        seen.Should().NotBeNull();
        AiChatRequest first;
        lock (_f.Ai.Requests) first = _f.Ai.Requests[^2];
        return (seen!, turn, first);
    }

    private static JsonElement Json(JsonElement toolResult) => JsonDocument.Parse(ResultText(toolResult)).RootElement;

    /// <summary>A discovery campaign (target websites only, no source needed) with two stored results.</summary>
    private async Task<(string TaxCode, string Name)> SeedAsync(HttpClient admin)
    {
        var campaign = await admin.PostJson("/api/v1/discovery/campaigns", new Dictionary<string, object?>
        {
            ["name"] = "Seed " + U(), ["productLine"] = "LANDCORE", ["targetWebsites"] = new[] { $"seed-{U()}.vn" }, ["targetCount"] = 5, ["dailyLimit"] = 5,
        }, 201);
        var tax = "03" + Random.Shared.Next(10000000, 99999999);
        var name = $"Công ty CP Địa ốc Nam Phát {U()}";
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync(@"
INSERT INTO discovery.Results (CampaignId, SourceCode, ExternalId, CompanyName, Province, TaxCode, IndustryGuess, RegistryVerified, RegistryName, Confidence, FitScore, FitGrade, Status)
VALUES (@id, 'BUSINESS_REGISTRY', @ext1, @name, N'TP. Hồ Chí Minh', @tax, N'Bất động sản', 1, @name, 0.9, 78, 'HOT', 'NEW'),
       (@id, 'SEARCH_ENGINE', @ext2, @other, N'Hà Nội', NULL, N'Bất động sản', NULL, NULL, 0.5, 40, 'COLD', 'NEW')",
            new { id = campaign.Id(), ext1 = "tax:" + tax, ext2 = "web:" + U(), name, tax, other = name + " Hà Nội" });
        return (tax, name);
    }

    [Fact]
    public async Task Discovery_lookup_is_offered_with_discovery_view_and_searches_stored_results()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (tax, name) = await SeedAsync(admin);
        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");

        var (r, _, first) = await RunToolsAsync(marketing, AgentTypes.Marketing,
            ("discovery_lookup", new { taxCode = tax }),
            ("discovery_lookup", new { query = name[..30], registryVerifiedOnly = true }),
            ("discovery_lookup", new { query = name[..30], region = "SOUTH" }),
            ("discovery_lookup", new { query = name[..30], region = "NORTH" }),
            ("discovery_lookup", new { }));
        first.Tools.Select(t => t.Name).Should().Contain(new[] { "discovery_lookup", "propose_discovery_campaign" });

        IsError(r[0]).Should().BeFalse(ResultText(r[0]));
        var byTax = Json(r[0]).GetProperty("results").EnumerateArray().Single();
        byTax.Str("companyName").Should().Be(name);
        byTax.Str("region").Should().Be("SOUTH");
        byTax.GetProperty("registryVerified").GetBoolean().Should().BeTrue();
        byTax.GetProperty("fitScore").GetInt32().Should().Be(78);
        Json(r[1]).GetProperty("count").GetInt32().Should().Be(1, "the second company is not registry-verified");
        Json(r[2]).GetProperty("results").EnumerateArray().Should().ContainSingle().Which.Str("taxCode").Should().Be(tax);
        Json(r[3]).GetProperty("results").EnumerateArray().Should().ContainSingle().Which.Str("province").Should().Be("Hà Nội");
        Json(r[4]).GetProperty("results").EnumerateArray().Select(x => x.GetProperty("fitScore").GetInt32()).Should().BeInDescendingOrder();

        // SALES_STAFF has no discovery.view: the tools are not offered and a forced call is refused
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        var (sr, _, salesFirst) = await RunToolsAsync(sales, AgentTypes.Sales, ("discovery_lookup", new { taxCode = tax }));
        salesFirst.Tools.Select(t => t.Name).Should().NotContain("discovery_lookup").And.NotContain("propose_discovery_campaign");
        IsError(sr[0]).Should().BeTrue();
        ResultText(sr[0]).Should().NotContain(name);
    }

    [Fact]
    public async Task Proposed_discovery_campaign_is_created_as_draft_only_after_confirmation_by_discovery_manage()
    {
        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");
        var name = "Chiến dịch AI tìm khách " + U();
        var site = $"dia-oc-{U()}.vn";

        var (r, turn, _) = await RunToolsAsync(marketing, AgentTypes.Marketing,
            ("propose_discovery_campaign", new
            {
                name, productLine = "LANDCORE", regions = new[] { "SOUTH" }, businessTypes = new[] { "CO_PHAN" }, softwareNeeds = new[] { "quản lý bán hàng dự án" },
                targetWebsites = new[] { site }, aiResearch = true, reason = "Các chủ đầu tư phía Nam tìm thấy qua discovery_lookup"
            }),
            ("propose_discovery_campaign", new { name = "Không nguồn", productLine = "LANDCORE", keywords = new[] { "bất động sản" }, reason = "x" }),
            ("propose_discovery_campaign", new { name = "Sai miền", productLine = "LANDCORE", regions = new[] { "WEST" }, targetWebsites = new[] { site }, reason = "x" }));

        IsError(r[0]).Should().BeFalse(ResultText(r[0]));
        IsError(r[1]).Should().BeTrue("no search source is active for keyword search");
        ResultText(r[1]).Should().Contain("No discovery search source is active");
        IsError(r[2]).Should().BeTrue();
        var action = turn.GetProperty("proposedActions").EnumerateArray().Single();
        action.Str("actionType").Should().Be("DISCOVERY_CAMPAIGN_DRAFT");
        action.GetProperty("requiredPermissions").EnumerateArray().Select(x => x.GetString()).Should().Contain("discovery.manage");

        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM discovery.Campaigns WHERE Name=@name", new { name })).Should().Be(0);

        (await marketing.PostAsJsonAsync($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var confirmed = await admin.PostJson($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { });
        confirmed.Str("status").Should().Be("EXECUTED", confirmed.ToString());

        await using (var c = await _f.OpenAsync())
        {
            var row = await c.QuerySingleAsync("SELECT Id, Status, RegionsJson, BusinessTypesJson, TargetWebsitesJson, AiResearch, ScheduleType FROM discovery.Campaigns WHERE Name=@name",
                new { name });
            ((string)row.Status).Should().Be("DRAFT");
            ((string)row.ScheduleType).Should().Be("MANUAL");
            ((string)row.RegionsJson).Should().Contain("SOUTH");
            ((string)row.BusinessTypesJson).Should().Contain("CO_PHAN");
            ((string)row.TargetWebsitesJson).Should().Contain(site);
            ((bool)row.AiResearch).Should().BeTrue();
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='discovery.campaign.created' AND EntityId=@id", new { id = (long)row.Id }))
                .Should().Be(1);
        }
    }
}
