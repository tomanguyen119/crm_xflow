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

/// <summary>Deployment projects, customer portal and support desk, end to end through the HTTP API.</summary>
public class DeliveryTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public DeliveryTests(CrmApiFactory f) => _f = f;

    // ------------------------------------------------------------------ helpers
    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    /// <summary>
    /// A signed HrOnline contract whose deployment conditions are met (DeploymentReadyAt set, as Sales does when the
    /// deployment-trigger installment is confirmed). Inserted directly: the sales flow itself is covered by the Sales tests.
    /// </summary>
    private async Task<long> SignedContractAsync(long customerId, long? ownerUserId = null)
    {
        await using var c = await _f.OpenAsync();
        var cid = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, OwnerUserId, TotalAmount, StartDate, DeploymentReadyAt)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', 'SIGNED', SYSUTCDATETIME(), @ownerUserId, 100000000, CAST(SYSUTCDATETIME() AS DATE), SYSUTCDATETIME())", new { customerId, ownerUserId });
        await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @cid, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { cid });
        return cid;
    }

    private async Task<long> DeployAsync(long contractId)
    {
        await using var scope = ActorScope.Create(_f.Services, ActorScope.Automation);
        var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().OfType<DeploymentReadyHandler>().Single();
        await handler.HandleAsync(new DomainEventEnvelope(1, "contract.deployment_ready", "CONTRACT", contractId, null, null, null, $"test:{contractId}", 0, DateTime.UtcNow), default);
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("SELECT Id FROM prj.Projects WHERE ContractId=@contractId AND IsDeleted=0", new { contractId });
    }

    /// <summary>Auto-created projects have no PM yet: the delivery head (ALL scope) assigns one.</summary>
    private async Task AssignPmAsync(long projectId, long pmId)
    {
        var (_, head) = await _f.LoginAsAsync("ADMIN");
        (await head.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = pmId, projectRole = "PM" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task<HttpClient> PortalUserAsync(long customerId, string role)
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

    private static Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => c.GetAsync(url).ContinueWith(t => Json(t.Result, e)).Unwrap();
    private static Task<JsonElement> Post(HttpClient c, string url, object? body, HttpStatusCode e = HttpStatusCode.OK) =>
        c.PostAsJsonAsync(url, body ?? new { }).ContinueWith(t => Json(t.Result, e)).Unwrap();

    // ------------------------------------------------------------------ projects
    [Fact]
    public async Task Deployment_ready_creates_one_project_with_template_plan_and_critical_path()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("INSERT INTO sec.EmployeeSkills (UserId, SkillCode, Level, YearsOfExperience) VALUES (@pmId, 'HRONLINE', 5, 6)", new { pmId });
        var customer = await CustomerAsync("Công ty CP Dệt May Hòa Bình");
        var contract = await SignedContractAsync(customer, null);

        var projectId = await DeployAsync(contract);
        projectId.Should().BePositive();
        (await DeployAsync(contract)).Should().Be(projectId, "the handler is idempotent per contract");
        // the PROJECT_MANAGER with the HRONLINE skill is assigned automatically and notified
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<long?>("SELECT ProjectManagerId FROM prj.Projects WHERE Id=@projectId", new { projectId })).Should().Be(pmId);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@pmId AND EntityType='PROJECT' AND EntityId=@projectId", new { pmId, projectId })).Should().Be(1);
        }

        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<string>("SELECT Status FROM sales.Contracts WHERE Id=@contract", new { contract })).Should().Be("IN_PROGRESS");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM prj.Projects WHERE ContractId=@contract", new { contract })).Should().Be(1);
            (await c.ExecuteScalarAsync<string>("SELECT ProductLine FROM prj.Projects WHERE Id=@projectId", new { projectId })).Should().Be("HRONLINE");
        }

        var tasks = await Get(pm, $"/api/v1/projects/{projectId}/tasks");
        tasks.GetArrayLength().Should().BeGreaterThan(5, "the HRONLINE_STD checklist is expanded into tasks");
        var gantt = await Get(pm, $"/api/v1/projects/{projectId}/gantt");
        gantt.GetProperty("bars").GetArrayLength().Should().Be(tasks.GetArrayLength());
        gantt.GetProperty("criticalTaskCount").GetInt32().Should().BeGreaterThan(0);
        gantt.GetProperty("links").GetArrayLength().Should().BeGreaterThan(0);

        // a dependency that closes a loop is refused
        var links = gantt.GetProperty("links");
        var first = links[0];
        await Post(pm, $"/api/v1/projects/{projectId}/dependencies",
            new { predecessorId = first.GetProperty("successorId").GetInt64(), successorId = first.GetProperty("predecessorId").GetInt64(), type = "FS", lagDays = 0 },
            HttpStatusCode.UnprocessableEntity);

        var list = await Get(pm, "/api/v1/projects?pageSize=50");
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).Should().Contain(projectId);
    }

    [Fact]
    public async Task Unsigned_contract_does_not_create_a_project()
    {
        var customer = await CustomerAsync("Công ty TNHH Gỗ Phú Tài");
        var contract = await SignedContractAsync(customer);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sales.Contracts SET Status='PENDING_SIGNATURE' WHERE Id=@contract", new { contract });
        (await DeployAsync(contract)).Should().Be(0);
    }

    [Fact]
    public async Task Customer_portal_is_isolated_and_acceptance_needs_customer_approval()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customerA = await CustomerAsync("Công ty CP Xây dựng Sông Đà 9");
        var customerB = await CustomerAsync("Công ty TNHH Bất động sản Hưng Thịnh");
        var projectId = await DeployAsync(await SignedContractAsync(customerA, pmId));
        await AssignPmAsync(projectId, pmId);

        var aAdmin = await PortalUserAsync(customerA, "CUSTOMER_ADMIN");
        var aUser = await PortalUserAsync(customerA, "CUSTOMER_USER");
        var bAdmin = await PortalUserAsync(customerB, "CUSTOMER_ADMIN");

        // isolation
        var dash = await Get(aAdmin, "/api/v1/portal/dashboard");
        dash.GetProperty("projects").EnumerateArray().Select(p => p.GetProperty("id").GetInt64()).Should().Contain(projectId);
        (await Get(bAdmin, "/api/v1/portal/dashboard")).GetProperty("projects").GetArrayLength().Should().Be(0);
        await Get(bAdmin, $"/api/v1/portal/projects/{projectId}", HttpStatusCode.NotFound);
        await Get(aAdmin, $"/api/v1/projects/{projectId}", HttpStatusCode.Forbidden);   // staff API is not for customers
        await Get(admin, "/api/v1/portal/dashboard", HttpStatusCode.Forbidden);          // portal API is not for staff

        // internal comments never reach the customer
        await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Ghi chú nội bộ: khách chậm gửi dữ liệu", isInternal = true });
        await Post(pm, $"/api/v1/projects/{projectId}/comments", new { body = "Kính gửi anh/chị, lịch khảo sát là thứ Hai.", isInternal = false });
        await Post(aUser, $"/api/v1/portal/projects/{projectId}/comments", new { body = "Chúng tôi xác nhận lịch khảo sát." });
        var seen = await Get(aUser, $"/api/v1/portal/projects/{projectId}/comments");
        seen.EnumerateArray().Select(x => x.GetProperty("body").GetString()).Should()
            .Contain("Chúng tôi xác nhận lịch khảo sát.").And.Contain("Kính gửi anh/chị, lịch khảo sát là thứ Hai.").And.NotContain(s => s!.StartsWith("Ghi chú nội bộ"));
        (await Get(pm, $"/api/v1/projects/{projectId}/comments")).GetArrayLength().Should().Be(3);

        // acceptance gate
        await Post(pm, $"/api/v1/projects/{projectId}/status", new { status = "WARRANTY" }, HttpStatusCode.UnprocessableEntity);
        var approval = await Post(pm, $"/api/v1/projects/{projectId}/approvals",
            new { approvalType = "ACCEPTANCE", title = "Biên bản nghiệm thu HrOnline", content = "Nghiệm thu toàn bộ phân hệ nhân sự, chấm công, tính lương." });
        var approvalId = approval.GetProperty("id").GetInt64();
        (await Get(aAdmin, "/api/v1/portal/dashboard")).GetProperty("pendingApprovals").GetArrayLength().Should().Be(1);
        await Post(aUser, $"/api/v1/portal/projects/{projectId}/approvals/{approvalId}/respond", new { approve = true }, HttpStatusCode.Forbidden);
        await Post(bAdmin, $"/api/v1/portal/projects/{projectId}/approvals/{approvalId}/respond", new { approve = true }, HttpStatusCode.NotFound);
        await Post(aAdmin, $"/api/v1/portal/projects/{projectId}/approvals/{approvalId}/respond", new { approve = true, note = "Đồng ý nghiệm thu" }, HttpStatusCode.NoContent);
        await Post(aAdmin, $"/api/v1/portal/projects/{projectId}/approvals/{approvalId}/respond", new { approve = false, note = "Đổi ý" }, HttpStatusCode.UnprocessableEntity);

        await using (var c = await _f.OpenAsync())
        {
            var row = await c.QuerySingleAsync<(string Status, string ContentHash, long? RespondedBy)>("SELECT Status, ContentHash, RespondedBy FROM prj.ProjectApprovals WHERE Id=@approvalId", new { approvalId });
            row.Status.Should().Be("APPROVED");
            row.ContentHash.Should().HaveLength(64);
            row.RespondedBy.Should().NotBeNull();
        }
        await Post(pm, $"/api/v1/projects/{projectId}/status", new { status = "WARRANTY" });
    }

    [Fact]
    public async Task Customer_uploads_project_data_through_the_portal()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP Thực phẩm Sao Mai");
        var other = await CustomerAsync("Công ty TNHH Cơ khí Tân Phát");
        var projectId = await DeployAsync(await SignedContractAsync(customer, pmId));
        await AssignPmAsync(projectId, pmId);
        var portal = await PortalUserAsync(customer, "CUSTOMER_USER");
        var stranger = await PortalUserAsync(other, "CUSTOMER_ADMIN");

        HttpContent Form()
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent("PROJECT"), "entityType" }, { new StringContent(projectId.ToString()), "entityId" }, { new StringContent("DATA"), "category" }
            };
            var file = new ByteArrayContent("MaNV,HoTen,PhongBan\nNV001,Nguyễn Thị Hoa,Kế toán\n"u8.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            form.Add(file, "file", "nhan-vien.csv");
            return form;
        }
        (await stranger.PostAsync("/api/v1/files", Form())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var uploaded = await Json(await portal.PostAsync("/api/v1/files", Form()), HttpStatusCode.Created);
        var fileId = uploaded.GetProperty("id").GetInt64();
        uploaded.GetProperty("isCustomerVisible").GetBoolean().Should().BeTrue();
        (await portal.DeleteAsync($"/api/v1/files/{fileId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions", new { fileId = 999999, category = "EMPLOYEES", title = "x" }, HttpStatusCode.NotFound);

        // staff files of the project – even ones shared with the customer – cannot be submitted as customer data (404, nothing changes)
        HttpContent StaffForm(bool visible)
        {
            var form = (MultipartFormDataContent)Form();
            form.Add(new StringContent(visible ? "true" : "false"), "isCustomerVisible");
            return form;
        }
        var shared = (await Json(await pm.PostAsync("/api/v1/files", StaffForm(true)), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var internalFile = (await Json(await pm.PostAsync("/api/v1/files", StaffForm(false)), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions", new { fileId = shared, category = "OTHER", title = "x" }, HttpStatusCode.NotFound);
        await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions", new { fileId = internalFile, category = "OTHER", title = "x" }, HttpStatusCode.NotFound);
        (await portal.GetAsync($"/api/v1/files/{internalFile}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // approvals may only reference a customer-visible file of the same project
        await Post(pm, $"/api/v1/projects/{projectId}/approvals", new { approvalType = "BUSINESS_DOCUMENT", title = "Duyệt tài liệu", fileId = internalFile }, HttpStatusCode.UnprocessableEntity);
        await Post(pm, $"/api/v1/projects/{projectId}/approvals", new { approvalType = "BUSINESS_DOCUMENT", title = "Duyệt tài liệu", fileId = 999999 }, HttpStatusCode.BadRequest);
        await Post(pm, $"/api/v1/projects/{projectId}/approvals", new { approvalType = "BUSINESS_DOCUMENT", title = "Duyệt tài liệu", fileId = shared });

        var sub = await Post(portal, $"/api/v1/portal/projects/{projectId}/data-submissions", new { fileId, category = "EMPLOYEES", title = "Danh sách nhân viên" });
        var subId = sub.GetProperty("id").GetInt64();
        await Post(pm, $"/api/v1/projects/{projectId}/data-submissions/{subId}/review", new { status = "VALID", reviewNote = "Dữ liệu hợp lệ" }, HttpStatusCode.NoContent);
        var subs = await Get(portal, $"/api/v1/portal/projects/{projectId}/data-submissions");
        subs.EnumerateArray().Single().GetProperty("status").GetString().Should().Be("VALID");
    }

    // ------------------------------------------------------------------ support
    [Fact]
    public async Task Ticket_lifecycle_with_sla_internal_notes_and_customer_confirmation()
    {
        var (supportId, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customer = await CustomerAsync("Công ty CP Dược phẩm Hà Tây");
        var other = await CustomerAsync("Công ty TNHH Logistics Bắc Nam");
        var portal = await PortalUserAsync(customer, "CUSTOMER_USER");
        var stranger = await PortalUserAsync(other, "CUSTOMER_USER");

        await Post(admin, "/api/v1/sla-policies", new { name = "SLA chuẩn - High", priority = "HIGH", firstResponseMinutes = 60, resolutionMinutes = 480, warningPercent = 80, isActive = true });

        var created = await Json(await portal.PostAsJsonAsync("/api/v1/portal/tickets", new
        {
            ticketType = "BUG", title = "Không tính được lương tháng 11", description = "Bấm Tính lương báo lỗi timeout với phòng ban Sản xuất.", impact = "HIGH"
        }), HttpStatusCode.Created);
        var ticketId = created.GetProperty("ticket").GetProperty("id").GetInt64();
        created.GetProperty("ticket").GetProperty("firstResponseDueAt").ValueKind.Should().NotBe(JsonValueKind.Null);

        await using (var c = await _f.OpenAsync())
        {
            var t = await c.QuerySingleAsync<(long? AssigneeUserId, long CustomerId, string Priority)>("SELECT AssigneeUserId, CustomerId, Priority FROM sup.Tickets WHERE Id=@ticketId", new { ticketId });
            t.CustomerId.Should().Be(customer, "portal users can only file tickets for their own company");
            t.Priority.Should().Be("HIGH");
            t.AssigneeUserId.Should().NotBeNull();
        }

        await Get(stranger, $"/api/v1/portal/tickets/{ticketId}", HttpStatusCode.NotFound);
        await Post(support, $"/api/v1/tickets/{ticketId}/comments", new { body = "Nghi do index bảng chấm công", isInternal = true });
        await Post(support, $"/api/v1/tickets/{ticketId}/comments", new { body = "Chúng tôi đã tiếp nhận và đang kiểm tra.", isInternal = false });
        var view = await Get(portal, $"/api/v1/portal/tickets/{ticketId}");
        view.GetProperty("comments").EnumerateArray().Select(x => x.GetProperty("body").GetString()).Should().NotContain("Nghi do index bảng chấm công");

        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<DateTime?>("SELECT FirstRespondedAt FROM sup.Tickets WHERE Id=@ticketId", new { ticketId })).Should().NotBeNull();

        // workflow: invalid jump refused, customer cannot close before resolution
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/confirm", new { resolved = true }, HttpStatusCode.UnprocessableEntity);
        await Post(support, $"/api/v1/tickets/{ticketId}/status", new { status = "IN_PROGRESS" });
        await Post(support, $"/api/v1/tickets/{ticketId}/status", new { status = "CLOSED" }, HttpStatusCode.UnprocessableEntity);
        await Post(support, $"/api/v1/tickets/{ticketId}/status", new { status = "RESOLVED", note = "Đã tối ưu truy vấn" });
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/confirm", new { resolved = true }, HttpStatusCode.NoContent);
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/rating", new { score = 5, note = "Xử lý nhanh" }, HttpStatusCode.NoContent);
        (await Get(support, $"/api/v1/tickets/{ticketId}")).GetProperty("ticket").GetProperty("status").GetString().Should().Be("CLOSED");

        // portal users cannot use the staff ticket API
        await Get(portal, "/api/v1/tickets", HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Sla_scan_raises_breach_once_and_free_work_needs_scope_decision()
    {
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP Nhựa Bình Minh");
        var created = await Post(support, "/api/v1/tickets", new
        {
            customerId = customer, ticketType = "FEATURE_REQUEST", title = "Thêm báo cáo tồn kho theo lô", description = "Cần báo cáo tồn kho chi tiết theo lô sản xuất.", impact = "MEDIUM"
        }, HttpStatusCode.Created);
        var ticketId = created.GetProperty("ticket").GetProperty("id").GetInt64();

        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sup.Tickets SET FirstResponseDueAt=DATEADD(HOUR,-2,SYSUTCDATETIME()), ResolutionDueAt=DATEADD(HOUR,-1,SYSUTCDATETIME()) WHERE Id=@ticketId", new { ticketId });
        (await Post(pm, "/api/v1/sla-policies/scan", null)).GetProperty("events").GetInt32().Should().BeGreaterThan(0);
        await Post(pm, "/api/v1/sla-policies/scan", null);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='ticket.sla_breached' AND EntityId=@ticketId", new { ticketId })).Should().Be(2,
                "one breach for first response and one for resolution, each raised once");
            (await c.ExecuteScalarAsync<bool>("SELECT ResolutionBreached FROM sup.Tickets WHERE Id=@ticketId", new { ticketId })).Should().BeTrue();
        }

        // a non-billable change request requires the ticket to be judged IN_SCOPE (no free work by default)
        await Post(support, $"/api/v1/tickets/{ticketId}/change-request", new { isBillable = false }, HttpStatusCode.UnprocessableEntity);
        var cr = await Post(support, $"/api/v1/tickets/{ticketId}/change-request", new { estimatedEffortDays = 5m, estimatedCost = 25000000m, isBillable = true });
        var crId = cr.GetProperty("id").GetInt64();
        (await Get(support, $"/api/v1/change-requests?customerId={customer}")).EnumerateArray().Select(x => (long)x.GetProperty("id").GetInt64()).Should().Contain(crId);
        await (await support.PutAsJsonAsync($"/api/v1/change-requests/{crId}", new
        {
            title = "Báo cáo tồn kho theo lô", estimatedEffortDays = 5m, estimatedCost = 25000000m, isBillable = true, status = "IN_PROGRESS"
        })).Content.ReadAsStringAsync();
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<string>("SELECT Status FROM sup.ChangeRequests WHERE Id=@crId", new { crId })).Should().NotBe("IN_PROGRESS", "billable work starts only after approval");
    }

    [Fact]
    public async Task Knowledge_base_shows_customers_only_published_public_articles()
    {
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var portal = await PortalUserAsync(await CustomerAsync("Công ty TNHH May Việt Tiến 2"), "CUSTOMER_USER");
        var pub = (await Post(support, "/api/v1/kb", new { title = "Cách khai báo ca làm việc", body = "Vào Chấm công > Ca làm việc > Thêm mới.", productLine = "HRONLINE", tags = "chấm công", isPublic = true, status = "PUBLISHED" })).GetProperty("id").GetInt64();
        var internalId = (await Post(support, "/api/v1/kb", new { title = "Cách khai báo ca làm việc (nội bộ)", body = "Script sửa dữ liệu ca.", productLine = "HRONLINE", tags = "chấm công", isPublic = false, status = "PUBLISHED" })).GetProperty("id").GetInt64();
        var ids = (await Get(portal, "/api/v1/portal/kb?q=ca%20l%C3%A0m")).EnumerateArray().Select(a => a.GetProperty("id").GetInt64()).ToList();
        ids.Should().Contain(pub).And.NotContain(internalId);
        await Get(portal, $"/api/v1/portal/kb/{internalId}", HttpStatusCode.NotFound);
        await Post(portal, "/api/v1/kb", new { title = "x", body = "y", isPublic = true, status = "PUBLISHED" }, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Delivery_dashboard_reports_real_project_and_ticket_figures_within_scope()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, exec) = await _f.LoginAsAsync("EXECUTIVE");
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        var customer = await CustomerAsync("Công ty CP Cảng Hải Phòng Xanh");
        var projectId = await DeployAsync(await SignedContractAsync(customer, pmId));
        await AssignPmAsync(projectId, pmId);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE prj.ProjectTasks SET StartDate=DATEADD(DAY,-5,CAST(SYSUTCDATETIME() AS DATE)), DueDate=DATEADD(DAY,-3,CAST(SYSUTCDATETIME() AS DATE)) WHERE Id=(SELECT MIN(Id) FROM prj.ProjectTasks WHERE ProjectId=@projectId)", new { projectId });
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        await Post(support, "/api/v1/tickets", new { customerId = customer, ticketType = "SUPPORT", title = "Hướng dẫn chốt công", description = "Cần hướng dẫn chốt công cuối tháng.", impact = "LOW" }, HttpStatusCode.Created);

        var d = await Get(exec, "/api/v1/dashboard/delivery");
        d.GetProperty("delayedProjects").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Contain(projectId);
        d.GetProperty("delayedProjects").EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == projectId).GetProperty("overdueTasks").GetInt32().Should().Be(1);
        d.GetProperty("openTickets").GetInt32().Should().BeGreaterThan(0);

        var mine = await Get(pm, "/api/v1/dashboard/delivery");
        mine.GetProperty("delayedProjects").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).Should().Equal(projectId);

        await Get(sales, "/api/v1/dashboard/delivery", HttpStatusCode.Forbidden);
    }
}
