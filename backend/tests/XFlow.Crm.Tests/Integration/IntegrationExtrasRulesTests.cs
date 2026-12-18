using System.Net;
using System.Text.Json;
using FluentAssertions;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Integration;

public class IntegrationExtrasRulesTests
{
    [Theory]
    [InlineData("leads", "lead.write")]
    [InlineData("trial-requests", "trial.write")]
    [InlineData("webhook/events", "events.write")]
    [InlineData("customers/status", "customer.read")]
    [InlineData("licenses/activate", "license.activate")]
    [InlineData("LICENSES/VERIFY/", "license.read")]
    [InlineData("ping", null)]
    public void Every_public_endpoint_maps_to_its_scope(string endpoint, string? scope) => IntegrationScopes.RequiredFor(endpoint).Should().Be(scope);

    [Fact]
    public void Activation_keys_are_random_well_formed_and_normalised_before_hashing()
    {
        var keys = Enumerable.Range(0, 200).Select(_ => ActivationKeys.Generate()).ToList();
        keys.Should().OnlyHaveUniqueItems().And.AllSatisfy(k => k.Should().MatchRegex("^XFL(-[A-HJ-NP-Z2-9]{5}){4}$"));
        var k0 = keys[0];
        ActivationKeys.Normalize(" " + k0.ToLowerInvariant() + " ").Should().Be(k0);
        ActivationKeys.Hash(ActivationKeys.Normalize(k0.ToLowerInvariant())!).Should().Be(ActivationKeys.Hash(k0));
        ActivationKeys.Normalize("x").Should().BeNull();
        ActivationKeys.Normalize("XFL-<script>-AAAAA").Should().BeNull();
    }

    [Fact]
    public void Outbound_statuses_have_labels_and_map_project_trial_licence_states()
    {
        ProjectSyncStatus.From("GO_LIVE").Should().Be("project_go_live");
        ProjectSyncStatus.From("UNKNOWN").Should().BeNull();
        TrialStatuses.SyncStatus("ACTIVE", extended: true).Should().Be("trial_extended");
        TrialStatuses.All.Select(s => TrialStatuses.SyncStatus(s, false)).Should().OnlyContain(s => TrialStatuses.SyncLabels.ContainsKey(s));
        LicenseStatuses.All.Select(LicenseStatuses.SyncStatus).Should().OnlyContain(s => LicenseStatuses.SyncLabels.ContainsKey(s));
        OutboundEvents.IsSubscribable("lead.status_changed").Should().BeTrue();
        OutboundEvents.IsSubscribable(OutboundEvents.Ping).Should().BeFalse();
        IntegrationScopes.Parse(" lead.write, trial.write ,lead.write").Should().Equal("lead.write", "trial.write");
    }
}

/// <summary>The Integration Hub is grouped in the OpenAPI document (tags + x-tagGroups).</summary>
public class IntegrationOpenApiTests : IClassFixture<SwaggerEnabledApiFactory>
{
    private readonly SwaggerEnabledApiFactory _f;
    public IntegrationOpenApiTests(SwaggerEnabledApiFactory f) => _f = f;

    [Fact]
    public async Task Integration_endpoints_are_tagged_and_grouped()
    {
        var res = await _f.CreateClient().GetAsync("/swagger/v1/swagger.json");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var group = root.GetProperty("x-tagGroups").EnumerateArray().Single(g => g.GetProperty("name").GetString() == "Integration Hub");
        group.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Contain("Integration · Public website API");
        var activate = root.GetProperty("paths").GetProperty("/api/integration/v1/licenses/activate").GetProperty("post");
        activate.GetProperty("tags").EnumerateArray().Single().GetString().Should().Be("Integration · Public website API");
        root.GetProperty("paths").GetProperty("/api/v1/trials").GetProperty("get").GetProperty("tags")[0].GetString().Should().Be("Integration · Trials");
    }
}
