using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Tests.Crm;
using static XFlow.Crm.Tests.Ai.ScriptedAiChatClient;

namespace XFlow.Crm.Tests.Ai;

/// <summary>
/// Migration 1133: propose_ticket_classification (Support agent) and propose_meeting_minutes (Project agent). The model is scripted; the proposals
/// change nothing until a human with the operation's permission confirms, then the module services apply them.
/// </summary>
public class AiClassificationMinutesTests : IClassFixture<AiFactory>, IAsyncLifetime
{
    private readonly AiFactory _f;
    public AiClassificationMinutesTests(AiFactory f) => _f = f;
    public Task InitializeAsync() { _f.Ai.Reset(); return Task.CompletedTask; }
    public Task DisposeAsync() => Task.CompletedTask;

    private static string U() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(IReadOnlyList<JsonElement> Results, JsonElement Turn)> RunToolsAsync(HttpClient c, string agent, params (string Name, object Input)[] calls)
    {
        IReadOnlyList<JsonElement>? seen = null;
        _f.Ai.Enqueue(ToolUse(calls));
        _f.Ai.Enqueue(req => { seen = ToolResults(req); return Answer("Đã đề xuất."); });
        var conversation = (await c.PostJson("/api/v1/ai/conversations", new { agentType = agent, title = "test" }, 201)).GetProperty("conversation").Id("id");
        var turn = await c.PostJson($"/api/v1/ai/conversations/{conversation}/messages", new { message = "test" });
        seen.Should().NotBeNull();
        return (seen!, turn);
    }

    [Fact]
    public async Task Ticket_classification_is_applied_through_the_support_service_only_after_confirmation()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await admin.PostJson("/api/v1/customers", new { name = "Công ty Phân Loại " + U() }, 201);
        var ticketId = (await admin.PostJson("/api/v1/tickets", new
        {
            customerId = customer.Id("id"), ticketType = "HOWTO", title = "Không tính được lương tháng 6", description = "Toàn bộ bảng lương báo lỗi khi tính.",
            impact = "LOW", priority = "LOW"
        }, 201)).GetProperty("ticket").Id("id");
        var (_, sup) = await _f.LoginAsAsync("SUPPORT");

        var (r, turn) = await RunToolsAsync(sup, AgentTypes.Support,
            ("propose_ticket_classification", new { ticketId, ticketType = "BUG", priority = "CRITICAL", impact = "HIGH", reason = $"Toàn bộ khách không tính được lương [TICKET#{ticketId}]" }),
            ("propose_ticket_classification", new { ticketId, ticketType = "HOWTO", reason = "Không đổi" }),
            ("propose_ticket_classification", new { ticketId, priority = "URGENT", reason = "Sai mức" }));
        IsError(r[0]).Should().BeFalse(ResultText(r[0]));
        IsError(r[1]).Should().BeTrue("the same classification is not a proposal");
        IsError(r[2]).Should().BeTrue("unknown priority");
        var action = turn.GetProperty("proposedActions").EnumerateArray().Single();
        action.Str("actionType").Should().Be("TICKET_CLASSIFY");
        (await admin.GetJson($"/api/v1/tickets/{ticketId}")).GetProperty("ticket").Str("priority").Should().Be("LOW", "nothing changes before confirmation");

        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.PostAsJsonAsync($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { })).StatusCode
            .Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (await sup.PostJson($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { })).Str("status").Should().Be("EXECUTED");
        var t = (await admin.GetJson($"/api/v1/tickets/{ticketId}")).GetProperty("ticket");
        t.Str("ticketType").Should().Be("BUG");
        t.Str("priority").Should().Be("CRITICAL");
        t.Str("impact").Should().Be("HIGH");
        t.Str("title").Should().Be("Không tính được lương tháng 6", "other fields are kept");

        // a proposal made stale by a manual reclassification fails instead of overwriting it
        _f.Ai.Reset();
        var (_, turn2) = await RunToolsAsync(sup, AgentTypes.Support, ("propose_ticket_classification", new { ticketId, priority = "MEDIUM", reason = "Đã có cách khắc phục tạm" }));
        var stale = turn2.GetProperty("proposedActions").EnumerateArray().Single();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sup.Tickets SET Priority='HIGH' WHERE Id=@ticketId", new { ticketId });
        (await sup.PostJson($"/api/v1/ai/actions/{stale.Id("id")}/confirm", new { })).Str("status").Should().Be("FAILED");
        (await admin.GetJson($"/api/v1/tickets/{ticketId}")).GetProperty("ticket").Str("priority").Should().Be("HIGH");
    }

    [Fact]
    public async Task Meeting_minutes_are_written_by_the_project_meeting_service_for_the_pm_only_after_confirmation()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await admin.PostJson("/api/v1/customers", new { name = "Công ty Biên Bản " + U() }, 201);
        var projectId = (await admin.PostJson("/api/v1/projects", new { name = "Triển khai HrOnline", customerId = customer.Id("id"), projectManagerId = pmId }, 201))
            .GetProperty("project").Id("id");
        var start = DateTime.UtcNow.Date.AddDays(2).AddHours(3);
        object Meeting(string title) => new
        {
            meetingType = "MEETING", title, agenda = "1. Quy trình chấm công\n2. Kế hoạch go-live", startAt = start, endAt = start.AddHours(2),
            onlineUrl = "https://meet.google.com/abc-defg-hij", isCustomerVisible = true, staffUserIds = new[] { pmId }, contactIds = Array.Empty<long>()
        };
        var meetingId = (await pm.PostJson($"/api/v1/projects/{projectId}/meetings", Meeting("Họp khảo sát " + U()), 201)).Id("id");
        var cancelledId = (await pm.PostJson($"/api/v1/projects/{projectId}/meetings", Meeting("Họp bị hủy " + U()), 201)).Id("id");
        (await pm.PostAsJsonAsync($"/api/v1/projects/{projectId}/meetings/{cancelledId}/cancel", new { reason = "Khách dời lịch" })).EnsureSuccessStatusCode();

        const string minutes = "Thành phần: PM, kế toán trưởng.\nKết luận: chốt quy trình chấm công 3 ca.\nViệc cần làm: PM gửi kế hoạch go-live trước 30/6.";
        var (r, turn) = await RunToolsAsync(pm, AgentTypes.Project,
            ("propose_meeting_minutes", new { projectId, meetingId, minutes, reason = "Theo ghi chú thảo luận người dùng cung cấp" }),
            ("propose_meeting_minutes", new { projectId, meetingId = cancelledId, minutes, reason = "x" }));
        IsError(r[0]).Should().BeFalse(ResultText(r[0]));
        IsError(r[1]).Should().BeTrue("a cancelled meeting gets no minutes");
        var action = turn.GetProperty("proposedActions").EnumerateArray().Single();
        action.Str("actionType").Should().Be("MEETING_MINUTES");
        (await pm.GetJson($"/api/v1/projects/{projectId}/meetings/{meetingId}")).GetProperty("minutes").ValueKind.Should().Be(JsonValueKind.Null);

        var (_, outsider) = await _f.LoginAsAsync("SUPPORT");
        (await outsider.PostAsJsonAsync($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { })).StatusCode
            .Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (await pm.PostJson($"/api/v1/ai/actions/{action.Id("id")}/confirm", new { })).Str("status").Should().Be("EXECUTED");
        var m = await pm.GetJson($"/api/v1/projects/{projectId}/meetings/{meetingId}");
        m.Str("minutes").Should().Be(minutes);
        m.Str("status").Should().Be("SCHEDULED", "writing minutes does not complete the meeting");
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='PROJECT_MEETING' AND EntityId=@meetingId AND Action='MINUTES'", new { meetingId }))
            .Should().Be(1);
    }
}
