using FluentAssertions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Tests.Automation;

public class CampaignNodeCatalogTests
{
    private static WorkflowDefinition D(string type, string config, string? @else = "end") => WorkflowDefinition.Parse($$"""
        {"start":"n1","nodes":[{"id":"n1","type":"{{type}}","config":{{config}},"next":"end"{{(@else is null ? "" : $",\"else\":\"{@else}\"")}}},{"id":"end","type":"end"}]}
        """);

    [Fact]
    public void Valid_campaign_nodes_pass_validation()
    {
        WorkflowConfigValidator.Validate(D("wait_for_reply", """{"days":3,"channel":"EMAIL"}"""), "lead.created").Should().BeEmpty();
        WorkflowConfigValidator.Validate(D("wait_for_reply", """{"days":"","hours":6}"""), "campaign.sent").Should().BeEmpty();
        WorkflowConfigValidator.Validate(D("branch_field", """{"field":"lead.score","op":"gte","value":"60"}"""), "lead.created").Should().BeEmpty();
        WorkflowConfigValidator.Validate(D("branch_field", """{"field":"tag","op":"has","value":"vip"}"""), "customer.created").Should().BeEmpty();
        WorkflowConfigValidator.Validate(D("update_opportunity", """{"stage":"DEMO","estimatedValue":"150000000"}""", null), "lead.created").Should().BeEmpty();
        WorkflowConfigValidator.Validate(D("convert_lead", """{"createOpportunity":true}""", null), "campaign.link_clicked").Should().BeEmpty();
    }

    [Fact]
    public void Invalid_campaign_nodes_are_rejected_with_a_message_per_problem()
    {
        WorkflowConfigValidator.Validate(D("wait_for_reply", """{"days":0,"channel":"FAX"}"""), "lead.created")
            .Should().Contain(e => e.Contains("requires days or hours > 0")).And.Contain(e => e.Contains("channel must be"));
        WorkflowConfigValidator.Validate(D("wait_for_reply", """{"days":91}"""), "lead.created").Should().Contain(e => e.Contains("days must be 0..90"));
        WorkflowConfigValidator.Validate(D("wait_for_reply", """{"days":1}"""), "schedule.fired").Should().Contain(e => e.Contains("needs a person"));
        WorkflowConfigValidator.Validate(D("branch_field", """{"field":"lead.budget","op":"gte","value":"1"}"""), "lead.created")
            .Should().Contain(e => e.Contains("field must be one of"));
        WorkflowConfigValidator.Validate(D("branch_field", """{"field":"lead.score","op":"has","value":"150"}"""), "lead.created")
            .Should().Contain(e => e.Contains("op for lead.score")).And.Contain(e => e.Contains("0..100"));
        WorkflowConfigValidator.Validate(D("branch_field", """{"field":"lead.status","op":"in","value":"NEW,BOGUS"}"""), "lead.created")
            .Should().Contain(e => e.Contains("unknown lead status"));
        WorkflowConfigValidator.Validate(D("update_opportunity", """{"estimatedValue":"-1"}""", null), "lead.created")
            .Should().Contain(e => e.Contains("requires stage")).And.Contain(e => e.Contains("estimatedValue"));
        WorkflowConfigValidator.Validate(D("update_opportunity", """{"stage":"WON"}""", null), "lead.created").Should().Contain(e => e.Contains("open stage"));
        WorkflowConfigValidator.Validate(D("convert_lead", "{}", null), "customer.created").Should().Contain(e => e.Contains("convert_lead needs a lead trigger"));
    }

    [Fact]
    public void Builder_metadata_lists_the_campaign_nodes() =>
        AutomationCatalog.NodeTypes.Select(n => n.Type).Should().Contain(CampaignNodeTypes.All);

    [Theory]
    [InlineData("lead.score", "gte", "60", 72, true)]
    [InlineData("lead.score", "lt", "60", 72, false)]
    [InlineData("lead.score", "gte", "60", null, false)]
    [InlineData("lead.score", "neq", "60", null, true)]
    [InlineData("lead.status", "in", "new, contacted", "CONTACTED", true)]
    [InlineData("lead.status", "eq", "NEW", "QUALIFIED", false)]
    [InlineData("lead.grade", "neq", "COLD", "HOT", true)]
    public void Evaluate_compares_lead_fields(string field, string op, string value, object? actual, bool expected) =>
        CampaignNodeCatalog.Evaluate(field, op, value, actual, null).Should().Be(expected);

    [Fact]
    public void Evaluate_tags_case_insensitively()
    {
        CampaignNodeCatalog.Evaluate("tag", "has", " VIP ", null, new[] { "vip", "hr" }).Should().BeTrue();
        CampaignNodeCatalog.Evaluate("tag", "not_has", "vip", null, new[] { "hr" }).Should().BeTrue();
        CampaignNodeCatalog.Evaluate("tag", "has", "vip", null, null).Should().BeFalse();
    }

    [Fact]
    public void Wait_span_adds_days_and_hours()
    {
        var n = D("wait_for_reply", """{"days":2,"hours":5}""").Nodes[0];
        CampaignNodeCatalog.WaitSpan(n).Should().Be(TimeSpan.FromHours(53));
    }
}

public class ProductPackageRulesTests
{
    [Fact]
    public void Version_content_is_validated()
    {
        ProductPackageRules.ValidateVersion(1, 50, 120_000_000m, "VND", 18m, 3).Should().BeEmpty();
        var e = ProductPackageRules.ValidateVersion(60, 50, -1m, "vnd", 120m, 0);
        e.Keys.Should().BeEquivalentTo("maxUsers", "listPrice", "currency", "maintenancePercent", "moduleIds");
        ProductPackageRules.ValidateVersion(null, null, null, "VND", null, ProductPackageRules.MaxModules + 1).Keys
            .Should().BeEquivalentTo("listPrice", "moduleIds");
    }

    [Fact]
    public void Line_price_is_list_price_or_maintenance_share()
    {
        ProductPackageRules.LinePrice(SalesItemTypes.License, 120_000_000m, 18m, "VND").Should().Be(120_000_000m);
        ProductPackageRules.LinePrice(SalesItemTypes.Maintenance, 99_999_999m, 18m, "VND").Should().Be(18_000_000m);
        ProductPackageRules.LinePrice(SalesItemTypes.Maintenance, 1000.55m, 15m, "USD").Should().Be(150.08m);
        ProductPackageRules.LinePrice(SalesItemTypes.Maintenance, 1000m, null, "VND").Should().BeNull();
        ProductPackageRules.LinePrice(SalesItemTypes.Training, 1000m, 10m, "VND").Should().BeNull();
    }

    [Fact]
    public void Tier_label_and_content_change()
    {
        ProductPackageRules.TierLabel(1, 50).Should().Be("1–50 người dùng");
        ProductPackageRules.TierLabel(51, null, "en").Should().Be("from 51 users");
        ProductPackageRules.TierLabel(null, null).Should().Be("không giới hạn người dùng");
        ProductPackageRules.ContentChanged(1, 50, 10m, "VND", null, new long[] { 2, 1 }, 1, 50, 10m, "VND", null, new long[] { 1, 2, 2 }).Should().BeFalse();
        ProductPackageRules.ContentChanged(1, 50, 10m, "VND", null, new long[] { 1 }, 1, 50, 10m, "VND", 15m, new long[] { 1 }).Should().BeTrue();
    }
}
