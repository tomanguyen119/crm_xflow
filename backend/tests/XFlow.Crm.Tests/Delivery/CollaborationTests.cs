using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Identity;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>
/// Collaboration in project discussions and ticket conversations: comment attachments (access follows the comment, internal
/// comments' files never reach customers, infected uploads refused), @mentions limited to the people the author may see,
/// task discussions, and customer evidence on portal tickets.
/// </summary>
public class CollaborationTests : IClassFixture<CollaborationTests.Factory>
{
    /// <summary>Full API with a (fake) ClamAV scanner so infected uploads can be exercised.</summary>
    public class Factory : CrmApiFactory
    {
        public FakeClamd Clamd { get; } = new();
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
        {
            ["Storage:ClamAv:Host"] = "127.0.0.1",
            ["Storage:ClamAv:Port"] = Clamd.Port.ToString(),
        };
        protected override void Dispose(bool disposing) { if (disposing) Clamd.Dispose(); base.Dispose(disposing); }
    }

    private readonly Factory _f;
    public CollaborationTests(Factory f) => _f = f;

    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1 };
    private static readonly byte[] Eicar = Encoding.ASCII.GetBytes(@"X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");

    // ------------------------------------------------------------------ helpers
    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    /// <summary>A project of <paramref name="customerId"/> managed by <paramref name="pmId"/> with one customer-visible and one hidden task.</summary>
    private async Task<(long ProjectId, long VisibleTask, long HiddenTask)> ProjectAsync(long customerId, long pmId)
    {
        await using var c = await _f.OpenAsync();
        var projectId = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.Projects (Name, CustomerId, ProjectManagerId, Status, ProductLine)
OUTPUT INSERTED.Id VALUES (N'Triển khai HrOnline', @customerId, @pmId, 'CONFIGURATION', 'HRONLINE')", new { customerId, pmId });
        await c.ExecuteAsync("INSERT INTO prj.ProjectMembers (ProjectId, UserId, ProjectRole, AllocationPercent) VALUES (@projectId, @pmId, 'PM', 100)", new { projectId, pmId });
        var visible = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.ProjectTasks (ProjectId, Title, Status, IsCustomerVisible)
OUTPUT INSERTED.Id VALUES (@projectId, N'Khảo sát chấm công', 'IN_PROGRESS', 1)", new { projectId });
        var hidden = await c.ExecuteScalarAsync<long>(@"INSERT INTO prj.ProjectTasks (ProjectId, Title, Status, IsCustomerVisible)
OUTPUT INSERTED.Id VALUES (@projectId, N'Rà soát nội bộ', 'IN_PROGRESS', 0)", new { projectId });
        return (projectId, visible, hidden);
    }

    private async Task AddMemberAsync(long projectId, long userId, string role)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("INSERT INTO prj.ProjectMembers (ProjectId, UserId, ProjectRole, AllocationPercent) VALUES (@projectId, @userId, @role, 50)", new { projectId, userId, role });
    }

    private async Task<(long Id, HttpClient Client)> PortalUserAsync(long customerId, string role = "CUSTOMER_USER")
    {
        var id = await _f.CreateUserAsync($"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { role }, userType: "CUSTOMER", customerId: customerId);
        return (id, await _f.ClientForAsync(id));
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.GetAsync(url), e);
    private static async Task<JsonElement> Post(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PostAsJsonAsync(url, body), e);
    private static async Task<long> Upload(HttpClient c, string entityType, long entityId, string name, byte[] content, string type, HttpStatusCode e = HttpStatusCode.Created, bool visible = false)
    {
        var json = await Json(await c.Upload(entityType, entityId, name, content, type, customerVisible: visible, category: null), e);
        return e == HttpStatusCode.Created ? json.GetProperty("id").GetInt64() : 0;
    }

    private static IReadOnlyList<long> AttachmentIds(JsonElement comment)
    {
        var json = comment.GetProperty("attachmentsJson");
        if (json.ValueKind == JsonValueKind.Null) return Array.Empty<long>();
        return JsonDocument.Parse(json.GetString()!).RootElement.EnumerateArray().Select(a => a.GetProperty("Id").GetInt64()).ToList();
    }

    private async Task<int> NotificationsAsync(long userId, string type)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND Type=@type", new { userId, type });
    }

    // ------------------------------------------------------------------ project discussion
    [Fact]
    public async Task Project_comment_attachments_follow_the_comment_and_never_leak_internal_files()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, outsider) = await _f.LoginAsAsync("CONSULTANT");   // projects.view but not a member
        var customer = await CustomerAsync("Công ty CP Thép Việt Ý");
        var (projectId, _, _) = await ProjectAsync(customer, pmId);
        var (_, portal) = await PortalUserAsync(customer);
        var (_, stranger) = await PortalUserAsync(await CustomerAsync("Công ty TNHH Gạch Đồng Tâm"));

        var publicComment = (await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Gửi anh/chị ảnh màn hình cấu hình ca." })).GetProperty("id").GetInt64();
        var internalComment = (await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Nội bộ: log lỗi", isInternal = true })).GetProperty("id").GetInt64();

        var shared = await Upload(pm, "PROJECT_COMMENT", publicComment, "ca-lam-viec.png", Png, "image/png");
        // the internal comment's file stays internal even if the client claims otherwise
        var secret = await Upload(pm, "PROJECT_COMMENT", internalComment, "log.txt", "stack trace"u8.ToArray(), "text/plain", visible: true);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<bool>("SELECT IsCustomerVisible FROM core.Files WHERE Id=@secret", new { secret })).Should().BeFalse();

        // the customer sees the public comment's attachment and can download it; the internal one is invisible (404)
        var seen = await Get(portal, $"/api/v1/portal/projects/{projectId}/comments");
        AttachmentIds(seen.EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == publicComment)).Should().Equal(shared);
        seen.EnumerateArray().Should().NotContain(x => x.GetProperty("id").GetInt64() == internalComment);
        (await portal.GetAsync($"/api/v1/files/{shared}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await portal.GetAsync($"/api/v1/files/{secret}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await portal.GetAsync($"/api/v1/files?entityType=PROJECT_COMMENT&entityId={internalComment}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // other companies and non-member staff cannot reach the files
        (await stranger.GetAsync($"/api/v1/files/{shared}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await outsider.GetAsync($"/api/v1/files/{shared}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        AttachmentIds((await Get(pm, $"/api/v1/projects/{projectId}/comments")).EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == internalComment))
            .Should().Equal(secret);

        // only the author attaches files to a comment: the customer cannot add files to the PM's comment nor to an internal one
        await Upload(portal, "PROJECT_COMMENT", publicComment, "x.png", Png, "image/png", HttpStatusCode.Forbidden);
        await Upload(portal, "PROJECT_COMMENT", internalComment, "x.png", Png, "image/png", HttpStatusCode.NotFound);
        var own = (await Post(portal, $"/api/v1/portal/projects/{projectId}/comments", new { body = "Ảnh lỗi khi chấm công" })).GetProperty("id").GetInt64();
        var evidence = await Upload(portal, "PROJECT_COMMENT", own, "loi.png", Png, "image/png");
        await Upload(stranger, "PROJECT_COMMENT", own, "x.png", Png, "image/png", HttpStatusCode.NotFound);
        (await pm.GetAsync($"/api/v1/files/{evidence}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await pm.DeleteAsync($"/api/v1/files/{evidence}")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only the author removes a comment's files");

        // infected uploads are refused and nothing is stored
        var refused = await Json(await portal.Upload("PROJECT_COMMENT", own, "virus.txt", Eicar, "text/plain", category: null), (HttpStatusCode)422);
        refused.GetProperty("code").GetString().Should().Be("file_infected");
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Files WHERE EntityType='PROJECT_COMMENT' AND EntityId=@own", new { own })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='file.rejected_infected' AND EntityId=@own", new { own })).Should().Be(1);
        }
    }

    [Fact]
    public async Task Mentions_are_limited_to_the_project_team_the_author_can_see()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (consultantId, _) = await _f.LoginAsAsync("CONSULTANT");
        var (observerId, _) = await _f.LoginAsAsync("CONSULTANT");
        var (outsiderId, _) = await _f.LoginAsAsync("CONSULTANT");
        var customer = await CustomerAsync("Công ty CP Sữa Ba Vì");
        var (projectId, _, _) = await ProjectAsync(customer, pmId);
        await AddMemberAsync(projectId, consultantId, "CONSULTANT");
        await AddMemberAsync(projectId, observerId, "OBSERVER");
        var (_, portal) = await PortalUserAsync(customer);
        var (_, stranger) = await PortalUserAsync(await CustomerAsync("Công ty TNHH Nước Suối Khoáng"));

        var staffList = (await Get(pm, $"/api/v1/projects/{projectId}/mentionable")).EnumerateArray().Select(x => x.GetProperty("userId").GetInt64()).ToList();
        staffList.Should().BeEquivalentTo(new[] { pmId, consultantId, observerId });
        var portalList = (await Get(portal, $"/api/v1/portal/projects/{projectId}/mentionable")).EnumerateArray().Select(x => x.GetProperty("userId").GetInt64()).ToList();
        portalList.Should().BeEquivalentTo(new[] { pmId, consultantId }, "observers are not shown on the portal");
        await Get(stranger, $"/api/v1/portal/projects/{projectId}/mentionable", HttpStatusCode.NotFound);

        // a customer cannot mention staff outside the team shown to them
        await Post(portal, $"/api/v1/portal/projects/{projectId}/comments", new { body = "@x", mentionUserIds = new[] { outsiderId } }, HttpStatusCode.BadRequest);
        await Post(portal, $"/api/v1/portal/projects/{projectId}/comments", new { body = "@x", mentionUserIds = new[] { observerId } }, HttpStatusCode.BadRequest);
        await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "@x", mentionUserIds = new[] { outsiderId } }, HttpStatusCode.BadRequest);

        await Post(portal, $"/api/v1/portal/projects/{projectId}/comments", new { body = "Nhờ anh tư vấn kiểm tra giúp", mentionUserIds = new[] { consultantId } });
        (await NotificationsAsync(consultantId, "PROJECT_MENTION")).Should().Be(1);
        (await NotificationsAsync(pmId, "PROJECT_CUSTOMER_MESSAGE")).Should().Be(1, "the rest of the team is told about the customer's message");
        await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Nhờ quan sát viên theo dõi", isInternal = true, mentionUserIds = new[] { observerId } });
        (await NotificationsAsync(observerId, "PROJECT_MENTION")).Should().Be(1);
    }

    [Fact]
    public async Task Task_discussion_is_filtered_by_task_and_hidden_tasks_stay_internal()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP Bao bì Tân Tiến");
        var (projectId, visibleTask, hiddenTask) = await ProjectAsync(customer, pmId);
        var (_, portal) = await PortalUserAsync(customer);

        await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Chung cho dự án" });
        await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Lịch khảo sát chấm công", taskId = visibleTask });
        await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Rà soát nội bộ xong", taskId = hiddenTask });
        await Post(portal, $"/api/v1/portal/projects/{projectId}/comments", new { body = "Đồng ý lịch", taskId = visibleTask });
        await Post(portal, $"/api/v1/portal/projects/{projectId}/comments", new { body = "x", taskId = hiddenTask }, HttpStatusCode.BadRequest);

        var staffTask = await Get(pm, $"/api/v1/projects/{projectId}/comments?taskId={visibleTask}");
        staffTask.EnumerateArray().Select(x => x.GetProperty("body").GetString()).Should().BeEquivalentTo(new[] { "Lịch khảo sát chấm công", "Đồng ý lịch" });
        (await Get(portal, $"/api/v1/portal/projects/{projectId}/comments?taskId={visibleTask}")).GetArrayLength().Should().Be(2);
        (await Get(portal, $"/api/v1/portal/projects/{projectId}/comments?taskId={hiddenTask}")).GetArrayLength().Should().Be(0);

        // a reply must belong to the same project; customers cannot answer comments they cannot see
        var hiddenComment = (await Get(pm, $"/api/v1/projects/{projectId}/comments?taskId={hiddenTask}")).EnumerateArray().Single().GetProperty("id").GetInt64();
        await Post(portal, $"/api/v1/portal/projects/{projectId}/comments", new { body = "x", parentId = hiddenComment }, HttpStatusCode.BadRequest);
        // a comment on a hidden task (and its files) is not reachable by the customer
        var hiddenFile = await Upload(pm, "PROJECT_COMMENT", hiddenComment, "noi-bo.png", Png, "image/png");
        (await portal.GetAsync($"/api/v1/files/{hiddenFile}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ------------------------------------------------------------------ tickets
    [Fact]
    public async Task Ticket_evidence_comment_files_and_mentions_respect_the_customer_boundary()
    {
        var (supportId, support) = await _f.LoginAsAsync("SUPPORT");
        var (colleagueId, _) = await _f.LoginAsAsync("SUPPORT");
        var customer = await CustomerAsync("Công ty CP Vận tải Phương Trang");
        var (_, portal) = await PortalUserAsync(customer);
        var (_, stranger) = await PortalUserAsync(await CustomerAsync("Công ty TNHH Taxi Mai Linh"));

        var created = await Json(await portal.PostAsJsonAsync("/api/v1/portal/tickets",
            new { ticketType = "BUG", title = "Lỗi xuất bảng lương", description = "Xuất Excel bảng lương bị trống.", impact = "MEDIUM" }), HttpStatusCode.Created);
        var ticketId = created.GetProperty("ticket").GetProperty("id").GetInt64();
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sup.Tickets SET AssigneeUserId=@supportId WHERE Id=@ticketId", new { supportId, ticketId });

        // evidence attached when the ticket is filed (screenshot) is listed to the customer and the support desk
        var screenshot = await Upload(portal, "TICKET", ticketId, "man-hinh.png", Png, "image/png");
        (await Get(portal, $"/api/v1/files?entityType=TICKET&entityId={ticketId}")).EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(screenshot);
        (await Get(support, $"/api/v1/files?entityType=TICKET&entityId={ticketId}")).EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(screenshot);
        (await stranger.GetAsync($"/api/v1/files?entityType=TICKET&entityId={ticketId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var internalNote = (await Post(support, $"/api/v1/tickets/{ticketId}/comments", new { body = "Nội bộ: lỗi template", isInternal = true })).GetProperty("id").GetInt64();
        var reply = (await Post(support, $"/api/v1/tickets/{ticketId}/comments", new { body = "Chúng tôi đang kiểm tra", isInternal = false })).GetProperty("id").GetInt64();
        var internalFile = await Upload(support, "TICKET_COMMENT", internalNote, "debug.txt", "sql log"u8.ToArray(), "text/plain");
        var replyFile = await Upload(support, "TICKET_COMMENT", reply, "huong-dan.png", Png, "image/png");

        var view = await Get(portal, $"/api/v1/portal/tickets/{ticketId}");
        var comments = view.GetProperty("comments").EnumerateArray().ToList();
        comments.Should().NotContain(x => x.GetProperty("id").GetInt64() == internalNote);
        AttachmentIds(comments.Single(x => x.GetProperty("id").GetInt64() == reply)).Should().Equal(replyFile);
        (await portal.GetAsync($"/api/v1/files/{replyFile}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await portal.GetAsync($"/api/v1/files/{internalFile}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await Upload(portal, "TICKET_COMMENT", reply, "x.png", Png, "image/png", HttpStatusCode.Forbidden);

        // customer reply with a video, and an infected file refused
        var customerReply = (await Post(portal, $"/api/v1/portal/tickets/{ticketId}/comments", new { body = "Video thao tác lỗi" })).GetProperty("id").GetInt64();
        var mp4 = new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2', 0, 0, 0, 0 };
        await Upload(portal, "TICKET_COMMENT", customerReply, "thao-tac.mp4", mp4, "video/mp4");
        var refused = await Json(await portal.Upload("TICKET_COMMENT", customerReply, "eicar.txt", Eicar, "text/plain", category: null), (HttpStatusCode)422);
        refused.GetProperty("code").GetString().Should().Be("file_infected");

        // mentions: the customer only reaches the support staff shown on the ticket
        var portalMentionable = (await Get(portal, $"/api/v1/portal/tickets/{ticketId}/mentionable")).EnumerateArray().Select(x => x.GetProperty("userId").GetInt64()).ToList();
        portalMentionable.Should().Equal(supportId);
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/comments", new { body = "@x", mentionUserIds = new[] { colleagueId } }, HttpStatusCode.BadRequest);
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/comments", new { body = "Nhờ anh xem giúp", mentionUserIds = new[] { supportId } });
        (await NotificationsAsync(supportId, "TICKET_MENTION")).Should().Be(1);
        (await Get(support, $"/api/v1/tickets/{ticketId}/mentionable")).EnumerateArray().Select(x => x.GetProperty("userId").GetInt64()).Should().Contain(new[] { supportId, colleagueId });
        await Post(support, $"/api/v1/tickets/{ticketId}/comments", new { body = "Nhờ hỗ trợ", isInternal = true, mentionUserIds = new[] { colleagueId } });
        (await NotificationsAsync(colleagueId, "TICKET_MENTION")).Should().Be(1);
        await Get(stranger, $"/api/v1/portal/tickets/{ticketId}/mentionable", HttpStatusCode.NotFound);
    }
}
