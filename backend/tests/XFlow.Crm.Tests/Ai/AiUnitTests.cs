using System.Text.Json;
using FluentAssertions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Infrastructure.Ai;

namespace XFlow.Crm.Tests.Ai;

public class AiUnitTests
{
    [Fact]
    public void Anthropic_response_with_tool_use_is_parsed_with_usage()
    {
        const string json = """
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-sonnet-5-5","stop_reason":"tool_use",
         "content":[{"type":"thinking","thinking":"","signature":"sig"},{"type":"text","text":"Checking."},
                    {"type":"tool_use","id":"toolu_1","name":"get_lead","input":{"leadId":42}}],
         "usage":{"input_tokens":120,"output_tokens":30,"cache_read_input_tokens":1000,"cache_creation_input_tokens":50}}
        """;
        var r = AnthropicChatClient.Parse(json, "claude-sonnet-5-5");
        r.StopReason.Should().Be("tool_use");
        r.Usage.Should().Be(new AiUsage(120, 30, 1000, 50));
        r.ToolUses.Should().ContainSingle(u => u.Id == "toolu_1" && u.Name == "get_lead" && u.Input.GetProperty("leadId").GetInt64() == 42);
        r.Text.Should().Be("Checking.");
        r.Content.GetArrayLength().Should().Be(3, "thinking blocks are kept to be replayed unchanged");
    }

    [Fact]
    public void Anthropic_refusal_category_is_read_from_stop_details()
    {
        const string json = """
        {"model":"claude-sonnet-5-5","stop_reason":"refusal","stop_details":{"type":"refusal","category":"cyber"},
         "content":[],"usage":{"input_tokens":10,"output_tokens":0}}
        """;
        var r = AnthropicChatClient.Parse(json, "claude-sonnet-5-5");
        r.StopReason.Should().Be(StopReasons.Refusal);
        r.RefusalCategory.Should().Be("cyber");
        r.ToolUses.Should().BeEmpty();
    }

    [Fact]
    public void Citations_resolve_only_against_records_returned_by_tools()
    {
        var evidence = new[] { new RecordRef("LEAD", 7, "LD0000007", "An"), new RecordRef("CUSTOMER", 3, "KH0003", "Cty A") };
        var (verified, unverified) = AgentGrounding.ResolveCitations("Lead [LEAD#7] of [CUSTOMER#3]; also [LEAD#99].", evidence);
        verified.Select(v => (v.EntityType, v.Id)).Should().Equal(("LEAD", 7L), ("CUSTOMER", 3L));
        unverified.Should().Equal("LEAD#99");
    }

    [Fact]
    public void Numbers_not_found_in_tool_results_are_flagged()
    {
        var evidence = new[] { """{"total":12,"value":150000000.00,"code":"LD0000007"}""" };
        var flagged = AgentGrounding.UnverifiedNumbers("12 leads, pipeline 150.000.000 VND, lead LD0000007, growth 37%", evidence);
        flagged.Should().Equal("37");
    }

    [Fact]
    public void Model_cost_uses_configured_prices_per_million_tokens()
    {
        var p = new AiModelPricing { InputPerMTok = 2m, OutputPerMTok = 10m, CacheReadPerMTok = 0.1m, CacheWritePerMTok = 2.5m };
        p.Cost(new AiUsage(1_000_000, 100_000, 2_000_000, 0)).Should().Be(2m + 1m + 0.2m);
    }
}
