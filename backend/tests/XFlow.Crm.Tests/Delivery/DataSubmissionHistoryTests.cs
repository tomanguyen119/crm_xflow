using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>Customer Data Center: version chain, action history, re-submission rules, notifications and access, through the HTTP API.</summary>
public class DataSubmissionHistoryTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public DataSubmissionHistoryTests(CrmApiFactory f) => _f = f;

    // ------------------------------------------------------------------ helpers
    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    private async Task<long> ProjectAsync(long customerId, long pmId)
    {
        await using (var c = await _f.OpenAsync())
        {
            var cid = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, OwnerUserId, TotalAmount, StartDate, DeploymentReadyAt)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', 'SIGNED', SYSUTCDATETIME(), @pmId, 100000000, CAST(SYSUTCDATETIME() AS DATE), SYSUTCDATETIME())", new { customerId, pmId });
            await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @cid, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { cid });
            await using var scope = ActorScope.Create(_f.Services, ActorScope.Automation);
            var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().OfType<DeploymentReadyHandler>().Single();
            await handler.HandleAsync(new DomainEventEnvelope(1, "contract.deployment_ready", "CONTRACT", cid, null, null, null, $"test:{cid}", 0, DateTime.UtcNow), default);
            var projectId = await c.ExecuteScalarAsync<long>("SELECT Id FROM prj.Projects WHERE ContractId=@cid AND IsDeleted=0", new { cid });
            var (_, head) = await _f.LoginAsAsync("ADMIN");
            (await head.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = pmId, projectRole = "PM" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
            return projectId;
        }
    }

    private async Task<(long Id, HttpClient Client)> PortalUserAsync(long customerId, string role = "CUSTOMER_USER")
    {
        var id = await _f.CreateUserAsync($"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { role }, userType: "CUSTOMER", customerId: customerId);
        return (id, await _f.ClientForAsync(id));
    }

    private static async Task<long> UploadAsync(HttpClient client, long projectId, string name, string content)
    {
        var form = new MultipartFormDataContent { { new StringContent("PROJECT"), "entityType" }, { new StringContent(projectId.ToString()), "entityId" } };
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(content));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", name);
        return (await Json(await client.PostAsync("/api/v1/files", form), HttpStatusCode.Created)).GetProperty("id").GetInt64();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.GetAsync(url), e);
    private static async Task<JsonElement> Post(HttpClient c, string url, object? body, HttpStatusCode e = HttpStatusCode.OK) =>
        await Json(await c.PostAsJsonAsync(url, body ?? new { }), e);

    private static async Task<string?> ErrorCode(HttpResponseMessage r)
    {
        var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        return doc.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    // ------------------------------------------------------------------ tests
    [Fact]
    public async Task Correction_cycle_keeps_every_version_and_action_and_notifies_both_sides()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP May mặc Việt Tiến Nam");
        var projectId = await ProjectAsync(customer, pmId);
        var (submitterId, portal) = await PortalUserAsync(customer);
        var (colleagueId, _) = await PortalUserAsync(customer, "CUSTOMER_ADMIN");
        var basePortal = $"/api/v1/portal/projects/{projectId}/data-submissions";
        var baseStaff = $"/api/v1/projects/{projectId}/data-submissions";

        var file1 = await UploadAsync(portal, projectId, "bang-luong-t11.csv", "MaNV,Luong\nNV001,15000000\n");
        var v1 = (await Post(portal, basePortal, new { fileId = file1, category = "EMPLOYEES", title = "Bảng lương tháng 11", note = "Bản đầu" })).GetProperty("id").GetInt64();

        // the PM is notified of the submission
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@pmId AND Type='PROJECT_DATA_SUBMITTED'", new { pmId })).Should().Be(1);

        // not yet reviewed → cannot be corrected
        var file2 = await UploadAsync(portal, projectId, "bang-luong-t11-v2.csv", "MaNV,Luong\nNV001,15500000\n");
        var early = await portal.PostAsJsonAsync($"{basePortal}/{v1}/resubmit", new { fileId = file2, note = "sửa" });
        early.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(early)).Should().Be("data_submission_not_reviewed");

        // review needs a reason for NEEDS_INFO; internal note kept for staff only
        await Post(pm, $"{baseStaff}/{v1}/review", new { status = "NEEDS_INFO" }, HttpStatusCode.BadRequest);
        await Post(pm, $"{baseStaff}/{v1}/review", new { status = "NEEDS_INFO", reviewNote = "Thiếu cột phòng ban", internalNote = "Khách hay gửi thiếu" }, HttpStatusCode.NoContent);

        // every active user of the submitter's company is notified of the result
        await using (var c = await _f.OpenAsync())
        {
            var notified = (await c.QueryAsync<(long UserId, string? Body, string? Link)>(
                "SELECT UserId, Body, Link FROM core.Notifications WHERE Type='PORTAL_DATA_REVIEWED' AND UserId IN @ids", new { ids = new[] { submitterId, colleagueId } })).ToList();
            notified.Select(n => n.UserId).Should().BeEquivalentTo(new[] { submitterId, colleagueId });
            notified.Should().OnlyContain(n => n.Body == "Thiếu cột phòng ban" && n.Link == $"/portal/projects/{projectId}?tab=data");
        }

        // the same file cannot be re-used as the correction
        await Post(portal, $"{basePortal}/{v1}/resubmit", new { fileId = file1 }, HttpStatusCode.BadRequest);
        var v2 = (await Post(portal, $"{basePortal}/{v1}/resubmit", new { fileId = file2, note = "Đã bổ sung phòng ban" })).GetProperty("id").GetInt64();
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@pmId AND Type='PROJECT_DATA_RESUBMITTED'", new { pmId })).Should().Be(1);

        // the old version is closed: it can neither be corrected again nor reviewed
        var again = await portal.PostAsJsonAsync($"{basePortal}/{v1}/resubmit", new { fileId = file2 });
        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(again)).Should().Be("data_submission_superseded");
        var oldReview = await pm.PostAsJsonAsync($"{baseStaff}/{v1}/review", new { status = "VALID" });
        oldReview.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(oldReview)).Should().Be("data_submission_superseded");

        // the list shows the latest version only
        var list = await Get(portal, basePortal);
        var row = list.EnumerateArray().Single();
        row.GetProperty("id").GetInt64().Should().Be(v2);
        row.GetProperty("versionNo").GetInt32().Should().Be(2);
        row.GetProperty("versionCount").GetInt32().Should().Be(2);
        row.GetProperty("previousSubmissionId").GetInt64().Should().Be(v1);
        row.GetProperty("title").GetString().Should().Be("Bảng lương tháng 11");

        await Post(pm, $"{baseStaff}/{v2}/review", new { status = "VALID", reviewNote = "Dữ liệu hợp lệ" }, HttpStatusCode.NoContent);

        // accepted data cannot be re-submitted
        var file3 = await UploadAsync(portal, projectId, "bang-luong-t11-v3.csv", "MaNV,Luong\nNV001,16000000\n");
        var accepted = await portal.PostAsJsonAsync($"{basePortal}/{v2}/resubmit", new { fileId = file3 });
        accepted.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(accepted)).Should().Be("data_submission_accepted");

        // history: staff sees internal notes, the portal never does; both see every version (old file still downloadable)
        var staffHistory = await Get(pm, $"{baseStaff}/{v1}/history");
        staffHistory.GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("versionNo").GetInt32()).Should().Equal(2, 1);
        var actions = staffHistory.GetProperty("history").EnumerateArray().ToList();
        actions.Select(a => a.GetProperty("action").GetString()).Should().Equal("SUBMITTED", "REVIEWED", "RESUBMITTED", "REVIEWED");
        actions[1].GetProperty("fromStatus").GetString().Should().Be("SUBMITTED");
        actions[1].GetProperty("toStatus").GetString().Should().Be("NEEDS_INFO");
        actions[1].GetProperty("internalNote").GetString().Should().Be("Khách hay gửi thiếu");
        actions[2].GetProperty("fromStatus").GetString().Should().Be("NEEDS_INFO");
        actions[2].GetProperty("fileId").GetInt64().Should().Be(file2);
        actions[3].GetProperty("toStatus").GetString().Should().Be("VALID");

        var portalHistory = await Get(portal, $"{basePortal}/{v2}/history");
        portalHistory.GetProperty("history").EnumerateArray().Should().HaveCount(4)
            .And.OnlyContain(a => a.GetProperty("internalNote").ValueKind == JsonValueKind.Null);
        portalHistory.GetProperty("history")[1].GetProperty("note").GetString().Should().Be("Thiếu cột phòng ban");
        (await portal.GetAsync($"/api/v1/files/{file1}/download")).StatusCode.Should().Be(HttpStatusCode.OK);

        // audit rows written with the actions
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='PROJECT' AND EntityId=@projectId AND Action IN ('SUBMIT_DATA','RESUBMIT_DATA','REVIEW_DATA')",
                new { projectId })).Should().Be(4);
    }

    [Fact]
    public async Task Other_company_gets_404_and_staff_without_project_access_gets_403()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty TNHH Gỗ Minh Phát");
        var other = await CustomerAsync("Công ty CP Nhựa Bình Minh Tây");
        var projectId = await ProjectAsync(customer, pmId);
        var otherProjectId = await ProjectAsync(other, pmId);
        var (_, portal) = await PortalUserAsync(customer);
        var (_, stranger) = await PortalUserAsync(other);
        var (_, outsiderPm) = await _f.LoginAsAsync("PROJECT_MANAGER");

        var fileId = await UploadAsync(portal, projectId, "phong-ban.csv", "Ma,Ten\nPB01,Kế toán\n");
        var subId = (await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions", new { fileId, category = "DEPARTMENTS", title = "Phòng ban" })).GetProperty("id").GetInt64();
        await Post(pm, $"/api/v1/projects/{projectId}/data-submissions/{subId}/review", new { status = "REJECTED", reviewNote = "Sai định dạng" }, HttpStatusCode.NoContent);

        // another company: project and submission do not exist for them
        var strangerFile = await UploadAsync(stranger, otherProjectId, "x.csv", "a\n");
        await Get(stranger, $"/api/v1/portal/projects/{projectId}/data-submissions/{subId}/history", HttpStatusCode.NotFound);
        await Post(stranger, $"/api/v1/portal/projects/{projectId}/data-submissions/{subId}/resubmit", new { fileId = strangerFile }, HttpStatusCode.NotFound);
        // the submission id through the stranger's own project: not found either
        await Post(stranger, $"/api/v1/portal/projects/{otherProjectId}/data-submissions/{subId}/resubmit", new { fileId = strangerFile }, HttpStatusCode.NotFound);
        // a file of another project / not uploaded by the customer cannot be used for the correction
        await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions/{subId}/resubmit", new { fileId = strangerFile }, HttpStatusCode.NotFound);
        var staffFile = await UploadAsync(pm, projectId, "noi-bo.csv", "a\n");
        await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions/{subId}/resubmit", new { fileId = staffFile }, HttpStatusCode.NotFound);

        // staff without access to the project
        await Get(outsiderPm, $"/api/v1/projects/{projectId}/data-submissions/{subId}/history", HttpStatusCode.Forbidden);
        await Post(outsiderPm, $"/api/v1/projects/{projectId}/data-submissions/{subId}/review", new { status = "VALID" }, HttpStatusCode.Forbidden);
        // staff cannot use the portal re-submission
        await Post(pm, $"/api/v1/portal/projects/{projectId}/data-submissions/{subId}/resubmit", new { fileId = staffFile }, HttpStatusCode.Forbidden);

        // a rejected submission can be corrected by its company
        var fixedFile = await UploadAsync(portal, projectId, "phong-ban-v2.csv", "Ma,Ten\nPB01,Kế toán\nPB02,Nhân sự\n");
        var v2 = (await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions/{subId}/resubmit", new { fileId = fixedFile, title = "Phòng ban (bản sửa)" })).GetProperty("id").GetInt64();
        var history = await Get(pm, $"/api/v1/projects/{projectId}/data-submissions/{v2}/history");
        history.GetProperty("rootSubmissionId").GetInt64().Should().Be(subId);
        history.GetProperty("versions")[0].GetProperty("title").GetString().Should().Be("Phòng ban (bản sửa)");
        history.GetProperty("versions")[1].GetProperty("supersededById").GetInt64().Should().Be(v2);
    }
}
