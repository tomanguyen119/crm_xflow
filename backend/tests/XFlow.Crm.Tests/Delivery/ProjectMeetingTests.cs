using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>Project meetings & training sessions: staff API, customer portal and the customer's training history, through the HTTP API.</summary>
public class ProjectMeetingTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ProjectMeetingTests(CrmApiFactory f) => _f = f;

    // ------------------------------------------------------------------ helpers
    private async Task<long> CustomerAsync(string name, long? ownerUserId = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name), @ownerUserId)",
            new { name, ownerUserId });
    }

    private async Task<long> ContactAsync(long customerId, string fullName)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Contacts (CustomerId, FullName, Email) OUTPUT INSERTED.Id VALUES (@customerId, @fullName, @email)",
            new { customerId, fullName, email = $"{Guid.NewGuid():N}@khachhang.vn" });
    }

    private async Task<long> ProjectAsync(long customerId, long pmId)
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var body = await Json(await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Triển khai HrOnline", customerId, projectManagerId = pmId }), HttpStatusCode.Created);
        return body.GetProperty("project").GetProperty("id").GetInt64();
    }

    private async Task AddMemberAsync(long projectId, long userId)
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId, projectRole = "CONSULTANT" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task<HttpClient> PortalUserAsync(long customerId, string role = "CUSTOMER_USER")
    {
        var id = await _f.CreateUserAsync($"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { role }, userType: "CUSTOMER", customerId: customerId);
        return await _f.ClientForAsync(id);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.GetAsync(url), e);
    private static async Task<JsonElement> Post(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PostAsJsonAsync(url, body), e);
    private static async Task<JsonElement> Put(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PutAsJsonAsync(url, body), e);

    private async Task<int> NotificationsAsync(long userId, string type, long projectId)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@userId AND Type=@type AND EntityType='PROJECT' AND EntityId=@projectId",
            new { userId, type, projectId });
    }

    private async Task<int> EventsAsync(string type, long projectId)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType=@type AND EntityType='PROJECT' AND EntityId=@projectId", new { type, projectId });
    }

    private static object Meeting(string type, DateTime start, double hours = 2, string title = "Họp khảo sát nghiệp vụ nhân sự", long[]? staff = null, long[]? contacts = null,
        string? link = "https://meet.google.com/abc-defg-hij", string? location = null, bool visible = true, string? rowVersion = null) => new
    {
        meetingType = type, title, agenda = "1. Quy trình chấm công\n2. Tính lương", startAt = start, endAt = start.AddHours(hours), location, onlineUrl = link,
        isCustomerVisible = visible, staffUserIds = staff ?? Array.Empty<long>(), contactIds = contacts ?? Array.Empty<long>(), rowVersion
    };

    private static DateTime Hour(int fromNowHours) { var n = DateTime.UtcNow; return new DateTime(n.Year, n.Month, n.Day, n.Hour, 0, 0, DateTimeKind.Utc).AddHours(fromNowHours); }

    // ------------------------------------------------------------------ staff API
    [Fact]
    public async Task Pm_schedules_reschedules_and_cancels_with_validation_authorization_and_notifications()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (consultantId, consultant) = await _f.LoginAsAsync("CONSULTANT");
        var (_, outsider) = await _f.LoginAsAsync("CONSULTANT");
        var customer = await CustomerAsync("Công ty CP Dệt May Thành Công");
        var other = await CustomerAsync("Công ty TNHH Nhựa Bình Minh");
        var contact = await ContactAsync(customer, "Trần Thị Lan");
        var foreignContact = await ContactAsync(other, "Lê Văn Nam");
        var projectId = await ProjectAsync(customer, pmId);
        await AddMemberAsync(projectId, consultantId);
        var url = $"/api/v1/projects/{projectId}/meetings";
        var start = Hour(48);

        // validation
        await Post(pm, url, Meeting("MEETING", start, hours: -1, staff: new[] { consultantId }), HttpStatusCode.BadRequest);            // end <= start
        await Post(pm, url, Meeting("MEETING", start, link: "ftp://files.example.com/x"), HttpStatusCode.BadRequest);                  // link not http(s)
        await Post(pm, url, Meeting("MEETING", start, link: null, location: null), HttpStatusCode.BadRequest);                        // nowhere
        await Post(pm, url, Meeting("WORKSHOP", start), HttpStatusCode.BadRequest);
        await Post(pm, url, Meeting("MEETING", start, contacts: new[] { foreignContact }), HttpStatusCode.BadRequest);                 // other customer's contact
        await Post(pm, url, Meeting("MEETING", start, staff: new[] { 999_999L }), HttpStatusCode.BadRequest);

        // authorization: a member can view but not schedule; a non-member cannot view
        await Post(consultant, url, Meeting("MEETING", start), HttpStatusCode.Forbidden);
        await Get(outsider, url, HttpStatusCode.Forbidden);

        var created = await Post(pm, url, Meeting("MEETING", start, staff: new[] { consultantId, pmId }, contacts: new[] { contact }), HttpStatusCode.Created);
        var meetingId = created.GetProperty("id").GetInt64();
        created.GetProperty("status").GetString().Should().Be("SCHEDULED");
        created.GetProperty("staffAttendees").GetArrayLength().Should().Be(2);
        created.GetProperty("customerAttendees")[0].GetProperty("fullName").GetString().Should().Be("Trần Thị Lan");
        (await NotificationsAsync(consultantId, "PROJECT_MEETING_SCHEDULED", projectId)).Should().Be(1);
        (await NotificationsAsync(pmId, "PROJECT_MEETING_SCHEDULED", projectId)).Should().Be(0, "the organiser is not notified of their own action");
        (await EventsAsync("project.meeting_scheduled", projectId)).Should().Be(1);

        // overlapping duplicate refused; a different meeting at the same time is fine
        var dup = await Post(pm, url, Meeting("MEETING", start.AddMinutes(30), staff: new[] { consultantId }), HttpStatusCode.UnprocessableEntity);
        dup.GetProperty("code").GetString().Should().Be("meeting_duplicate");
        await Post(pm, url, Meeting("MEETING", start, title: "Họp rà soát dữ liệu"), HttpStatusCode.Created);

        // the member sees the list, filters work
        var list = await Get(consultant, $"{url}?type=MEETING&status=SCHEDULED");
        list.GetArrayLength().Should().Be(2);
        (await Get(consultant, $"{url}?type=TRAINING")).GetArrayLength().Should().Be(0);
        (await Get(consultant, $"{url}?from={start.AddDays(-3):yyyy-MM-dd}&to={start.AddDays(-2):yyyy-MM-dd}")).GetArrayLength().Should().Be(0);

        // optimistic concurrency, then reschedule notifies kept attendees
        var rv = created.GetProperty("rowVersion").GetString();
        var moved = await Put(pm, $"{url}/{meetingId}", Meeting("MEETING", start.AddDays(1), staff: new[] { consultantId }, contacts: new[] { contact }, rowVersion: rv));
        moved.GetProperty("staffAttendees").GetArrayLength().Should().Be(1);
        await Put(pm, $"{url}/{meetingId}", Meeting("MEETING", start.AddDays(2), staff: new[] { consultantId }, rowVersion: rv), HttpStatusCode.Conflict);
        (await NotificationsAsync(consultantId, "PROJECT_MEETING_RESCHEDULED", projectId)).Should().Be(1);
        await Put(consultant, $"{url}/{meetingId}", Meeting("MEETING", start.AddDays(2), rowVersion: moved.GetProperty("rowVersion").GetString()), HttpStatusCode.Forbidden);

        // cannot complete a meeting that has not started
        var early = await Post(pm, $"{url}/{meetingId}/complete", new { minutes = "Biên bản" }, HttpStatusCode.UnprocessableEntity);
        early.GetProperty("code").GetString().Should().Be("meeting_not_started");

        // cancel needs a reason, notifies, and freezes the meeting
        await Post(pm, $"{url}/{meetingId}/cancel", new { reason = " " }, HttpStatusCode.BadRequest);
        var cancelled = await Post(pm, $"{url}/{meetingId}/cancel", new { reason = "Khách đề nghị dời sang tuần sau" });
        cancelled.GetProperty("status").GetString().Should().Be("CANCELLED");
        cancelled.GetProperty("cancelReason").GetString().Should().Be("Khách đề nghị dời sang tuần sau");
        (await NotificationsAsync(consultantId, "PROJECT_MEETING_CANCELLED", projectId)).Should().Be(1);
        (await Post(pm, $"{url}/{meetingId}/cancel", new { reason = "lần nữa" }, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("meeting_not_scheduled");
        await Put(pm, $"{url}/{meetingId}", Meeting("MEETING", start, rowVersion: cancelled.GetProperty("rowVersion").GetString()), HttpStatusCode.UnprocessableEntity);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='PROJECT_MEETING' AND EntityId=@meetingId", new { meetingId })).Should().BeGreaterThanOrEqualTo(3);
    }

    // ------------------------------------------------------------------ completion, portal, training history
    [Fact]
    public async Task Training_completion_requires_minutes_and_attendance_and_feeds_portal_and_training_history()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        var customer = await CustomerAsync("Công ty CP Xây dựng Hòa Bình");
        var other = await CustomerAsync("Công ty TNHH Thép Việt");
        var hoa = await ContactAsync(customer, "Nguyễn Thị Hoa");
        var minh = await ContactAsync(customer, "Phạm Văn Minh");
        var projectId = await ProjectAsync(customer, pmId);
        var url = $"/api/v1/projects/{projectId}/meetings";

        var training = await Post(pm, url, Meeting("TRAINING", Hour(-3), title: "Đào tạo phân hệ tính lương", staff: new[] { pmId }, contacts: new[] { hoa, minh },
            link: null, location: "Phòng họp tầng 5"), HttpStatusCode.Created);
        var trainingId = training.GetProperty("id").GetInt64();
        var internalMeeting = await Post(pm, url, Meeting("MEETING", Hour(-5), title: "Họp nội bộ đánh giá rủi ro", visible: false), HttpStatusCode.Created);
        await Post(pm, url, Meeting("MEETING", Hour(72), title: "Họp UAT vòng 1"), HttpStatusCode.Created);

        // completion rules
        (await Post(pm, $"{url}/{trainingId}/complete", new { minutes = "  " }, HttpStatusCode.BadRequest))
            .GetProperty("errors").TryGetProperty("minutes", out _).Should().BeTrue();
        await Post(pm, $"{url}/{trainingId}/complete", new { minutes = "Nội dung: cấu hình bảng lương" }, HttpStatusCode.BadRequest);              // attendance missing
        await Post(pm, $"{url}/{trainingId}/complete", new { minutes = "Nội dung", attendedContactIds = new[] { hoa, 123_456L } }, HttpStatusCode.BadRequest);
        await Post(pm, $"{url}/{trainingId}/complete", new { minutes = "Nội dung", attendedContactIds = new[] { hoa }, minutesFileId = 987_654L }, HttpStatusCode.BadRequest);
        var done = await Post(pm, $"{url}/{trainingId}/complete", new { minutes = "Nội dung: cấu hình bảng lương, công thức thuế TNCN.", attendedContactIds = new[] { hoa }, attendedUserIds = new[] { pmId } });
        done.GetProperty("status").GetString().Should().Be("DONE");
        done.GetProperty("customerAttendees").EnumerateArray().Single(a => a.GetProperty("contactId").GetInt64() == minh).GetProperty("attended").GetBoolean().Should().BeFalse();
        (await EventsAsync("project.meeting_completed", projectId)).Should().Be(1);
        await Post(pm, $"{url}/{trainingId}/complete", new { minutes = "x", attendedContactIds = new[] { hoa } }, HttpStatusCode.UnprocessableEntity);

        // customer portal: own company's customer-visible meetings only, no internal fields
        var portal = await PortalUserAsync(customer);
        var stranger = await PortalUserAsync(other, "CUSTOMER_ADMIN");
        var seen = await Get(portal, $"/api/v1/portal/projects/{projectId}/meetings");
        seen.GetArrayLength().Should().Be(2);
        seen.EnumerateArray().Select(m => m.GetProperty("id").GetInt64()).Should().NotContain(internalMeeting.GetProperty("id").GetInt64());
        var t = seen.EnumerateArray().Single(m => m.GetProperty("id").GetInt64() == trainingId);
        t.GetProperty("minutes").GetString().Should().StartWith("Nội dung: cấu hình bảng lương");
        t.GetProperty("customerAttendees").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo("Nguyễn Thị Hoa", "Phạm Văn Minh");
        t.TryGetProperty("isCustomerVisible", out _).Should().BeFalse();
        t.TryGetProperty("rowVersion", out _).Should().BeFalse();
        t.TryGetProperty("cancelReason", out _).Should().BeFalse();
        var upcoming = await Get(portal, "/api/v1/portal/meetings/upcoming");
        upcoming.EnumerateArray().Select(m => m.GetProperty("title").GetString()).Should().Equal("Họp UAT vòng 1");
        await Get(stranger, $"/api/v1/portal/projects/{projectId}/meetings", HttpStatusCode.NotFound);
        (await Get(stranger, "/api/v1/portal/meetings/upcoming")).GetArrayLength().Should().Be(0);
        await Get(portal, url, HttpStatusCode.Forbidden);                                    // staff API is not for customers
        await Get(admin, $"/api/v1/portal/projects/{projectId}/meetings", HttpStatusCode.Forbidden);

        // training history per customer, within the caller's customer data scope
        var history = await Get(admin, $"/api/v1/customers/{customer}/trainings");
        history.GetArrayLength().Should().Be(1);
        history[0].GetProperty("title").GetString().Should().Be("Đào tạo phân hệ tính lương");
        history[0].GetProperty("trainees").GetArrayLength().Should().Be(2);
        history[0].GetProperty("trainers")[0].GetProperty("userId").GetInt64().Should().Be(pmId);
        (await Get(admin, $"/api/v1/customers/{other}/trainings")).GetArrayLength().Should().Be(0);
        await Get(sales, $"/api/v1/customers/{customer}/trainings", HttpStatusCode.NotFound);  // OWN scope, not the owner
        await Get(portal, $"/api/v1/customers/{customer}/trainings", HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Minutes_file_follows_meeting_access()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP Thực phẩm Á Châu");
        var other = await CustomerAsync("Công ty TNHH Giấy Sài Gòn");
        var projectId = await ProjectAsync(customer, pmId);
        var url = $"/api/v1/projects/{projectId}/meetings";
        var meeting = await Post(pm, url, Meeting("MEETING", Hour(-2), title: "Họp kick-off"), HttpStatusCode.Created);
        var meetingId = meeting.GetProperty("id").GetInt64();

        var form = new MultipartFormDataContent
        {
            { new StringContent("PROJECT_MEETING"), "entityType" }, { new StringContent(meetingId.ToString()), "entityId" },
            { new StringContent("MINUTES"), "category" }, { new StringContent("true"), "isCustomerVisible" },
            { new ByteArrayContent("Biên bản họp kick-off: thống nhất phạm vi."u8.ToArray()), "file", "bien-ban.txt" }
        };
        var file = await Json(await pm.PostAsync("/api/v1/files", form), HttpStatusCode.Created);
        var fileId = file.GetProperty("id").GetInt64();
        var done = await Post(pm, $"{url}/{meetingId}/complete", new { minutes = "Thống nhất phạm vi và kế hoạch.", minutesFileId = fileId });
        done.GetProperty("minutesFileName").GetString().Should().Be("bien-ban.txt");

        var portal = await PortalUserAsync(customer);
        var seen = await Get(portal, $"/api/v1/portal/projects/{projectId}/meetings");
        seen[0].GetProperty("minutesFileId").GetInt64().Should().Be(fileId);
        (await portal.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        var stranger = await PortalUserAsync(other);
        (await stranger.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (_, outsider) = await _f.LoginAsAsync("CONSULTANT");
        (await outsider.GetAsync($"/api/v1/files?entityType=PROJECT_MEETING&entityId={meetingId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
