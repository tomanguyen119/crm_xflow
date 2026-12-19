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
using XFlow.Crm.Infrastructure.Sales;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>
/// Delivery spec gaps: portal member data, approval history / reminders / re-requests with document versions, contract acceptance
/// (portal + manual), project document folders and access lists, customer addresses, skill catalog and matrix.
/// </summary>
public class DeliveryGapsTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public DeliveryGapsTests(CrmApiFactory f) => _f = f;

    // ------------------------------------------------------------------ helpers
    private async Task<long> CustomerAsync(string name, long? ownerUserId = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name), @ownerUserId)",
            new { name, ownerUserId });
    }

    private async Task<long> SignedContractAsync(long customerId, long? ownerUserId = null)
    {
        await using var c = await _f.OpenAsync();
        var cid = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, OwnerUserId, TotalAmount, StartDate, DeploymentReadyAt)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', 'SIGNED', DATEADD(DAY, -30, SYSUTCDATETIME()), @ownerUserId, 100000000, CAST(SYSUTCDATETIME() AS DATE), SYSUTCDATETIME())",
            new { customerId, ownerUserId });
        await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @cid, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { cid });
        return cid;
    }

    private async Task<long> DeployAsync(long contractId, long pmId)
    {
        await using (var scope = ActorScope.Create(_f.Services, ActorScope.Automation))
        {
            var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().OfType<DeploymentReadyHandler>().Single();
            await handler.HandleAsync(new DomainEventEnvelope(1, "contract.deployment_ready", "CONTRACT", contractId, null, null, null, $"test:{contractId}", 0, DateTime.UtcNow), default);
        }
        await using var c = await _f.OpenAsync();
        var projectId = await c.ExecuteScalarAsync<long>("SELECT Id FROM prj.Projects WHERE ContractId=@contractId AND IsDeleted=0", new { contractId });
        await c.ExecuteAsync("UPDATE prj.Projects SET ProjectManagerId=@pmId WHERE Id=@projectId", new { pmId, projectId });
        return projectId;
    }

    private async Task<(long Id, HttpClient Client)> PortalUserAsync(long customerId, string role)
    {
        var id = await _f.CreateUserAsync($"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { role }, userType: "CUSTOMER", customerId: customerId,
            fullName: "Trần Thị Mai");
        return (id, await _f.ClientForAsync(id));
    }

    private async Task AddMemberAsync(long projectId, long userId, string role, int allocation = 50)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("INSERT INTO prj.ProjectMembers (ProjectId, UserId, ProjectRole, AllocationPercent) VALUES (@projectId, @userId, @role, @allocation)",
            new { projectId, userId, role, allocation });
    }

    private static HttpContent FileForm(string fileName, string? docType = null, long? folderId = null, long? previousFileId = null,
        string? entityType = null, long? entityId = null, bool customerVisible = false)
    {
        var form = new MultipartFormDataContent();
        if (docType is not null) form.Add(new StringContent(docType), "docType");
        if (folderId is not null) form.Add(new StringContent(folderId.ToString()!), "folderId");
        if (previousFileId is not null) form.Add(new StringContent(previousFileId.ToString()!), "previousFileId");
        if (entityType is not null) form.Add(new StringContent(entityType), "entityType");
        if (entityId is not null) form.Add(new StringContent(entityId.ToString()!), "entityId");
        if (customerVisible) form.Add(new StringContent("true"), "isCustomerVisible");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"Biên bản,{fileName}\n{Guid.NewGuid()}\n"));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", fileName);
        return form;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.GetAsync(url), e);
    private static async Task<JsonElement> Post(HttpClient c, string url, object? body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PostAsJsonAsync(url, body), e);
    private static async Task<JsonElement> Put(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PutAsJsonAsync(url, body), e);
    private static async Task<JsonElement> Upload(HttpClient c, string url, HttpContent form, HttpStatusCode e = HttpStatusCode.Created) => await Json(await c.PostAsync(url, form), e);
    private static string? Code(JsonElement e) => e.TryGetProperty("code", out var c) ? c.GetString() : null;

    // ------------------------------------------------------------------ 1. portal members
    [Fact]
    public async Task Portal_project_members_carry_no_staff_email_or_allocation()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP May Việt Tiến");
        var projectId = await DeployAsync(await SignedContractAsync(customer), pmId);
        var consultant = await _f.CreateUserAsync($"tv-{Guid.NewGuid():N}@xflow.vn", roles: new[] { "CONSULTANT" }, fullName: "Lê Văn Tư Vấn");
        await AddMemberAsync(projectId, consultant, "CONSULTANT", 60);
        var (_, portal) = await PortalUserAsync(customer, "CUSTOMER_USER");

        var staffMember = (await Get(pm, $"/api/v1/projects/{projectId}")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("userId").GetInt64() == consultant);
        staffMember.GetProperty("allocationPercent").GetInt32().Should().Be(60);
        staffMember.GetProperty("email").GetString().Should().Contain("@xflow.vn");

        var portalMember = (await Get(portal, $"/api/v1/portal/projects/{projectId}")).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("userId").GetInt64() == consultant);
        portalMember.GetProperty("fullName").GetString().Should().Be("Lê Văn Tư Vấn");
        portalMember.TryGetProperty("email", out _).Should().BeFalse();
        portalMember.TryGetProperty("allocationPercent", out _).Should().BeFalse();
    }

    // ------------------------------------------------------------------ 5. approvals: document version, reminders, re-request, history
    [Fact]
    public async Task Approval_uses_a_document_version_and_keeps_reminder_rerequest_history()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty TNHH Nhựa Bình Minh");
        var other = await CustomerAsync("Công ty TNHH Khác");
        var projectId = await DeployAsync(await SignedContractAsync(customer), pmId);
        var (adminId, portalAdmin) = await PortalUserAsync(customer, "CUSTOMER_ADMIN");
        var (_, otherAdmin) = await PortalUserAsync(other, "CUSTOMER_ADMIN");
        var (_, outsider) = await _f.LoginAsAsync("CONSULTANT");

        // a BRD document with two versions; the customer must approve version 2
        var v1 = (await Upload(pm, $"/api/v1/projects/{projectId}/documents", FileForm("brd.csv", "BRD"))).GetProperty("fileId").GetInt64();
        var v2Doc = await Upload(pm, $"/api/v1/projects/{projectId}/documents", FileForm("brd-v2.csv", previousFileId: v1));
        var v2 = v2Doc.GetProperty("fileId").GetInt64();
        await using (var c = await _f.OpenAsync()) await c.ExecuteAsync("UPDATE core.Files SET ScanStatus='CLEAN' WHERE Id IN (@v1, @v2)", new { v1, v2 });
        await Post(pm, $"/api/v1/projects/{projectId}/documents/{v2}/share", new { shared = true, rowVersion = v2Doc.GetProperty("rowVersion").GetString() });

        var approvalId = (await Post(pm, $"/api/v1/projects/{projectId}/approvals",
            new { approvalType = "BUSINESS_DOCUMENT", title = "Xác nhận tài liệu nghiệp vụ", content = "Phạm vi nhân sự - tiền lương", fileId = v2 })).GetProperty("id").GetInt64();
        var staffApproval = (await Get(pm, $"/api/v1/projects/{projectId}")).GetProperty("approvals").EnumerateArray().Single(a => a.GetProperty("id").GetInt64() == approvalId);
        staffApproval.GetProperty("fileVersionNo").GetInt32().Should().Be(2);
        staffApproval.GetProperty("fileName").GetString().Should().Be("brd-v2.csv");
        var portalApproval = (await Get(portalAdmin, $"/api/v1/portal/projects/{projectId}")).GetProperty("approvals").EnumerateArray().Single(a => a.GetProperty("id").GetInt64() == approvalId);
        portalApproval.GetProperty("fileVersionNo").GetInt32().Should().Be(2);

        // reminder: notifies the customer representative, at most once an hour
        await Post(pm, $"/api/v1/projects/{projectId}/approvals/{approvalId}/remind", new { note = "Kính nhờ anh/chị xác nhận trong tuần" }, HttpStatusCode.NoContent);
        Code(await Post(pm, $"/api/v1/projects/{projectId}/approvals/{approvalId}/remind", new { }, HttpStatusCode.UnprocessableEntity)).Should().Be("approval_reminded_recently");
        await Post(outsider, $"/api/v1/projects/{projectId}/approvals/{approvalId}/remind", new { }, HttpStatusCode.Forbidden);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@adminId AND Type='PORTAL_APPROVAL_REMINDER'", new { adminId })).Should().Be(1);

        // a pending request cannot be re-sent; the customer rejects; staff re-send it with the same file
        Code(await Post(pm, $"/api/v1/projects/{projectId}/approvals/{approvalId}/re-request", new { }, HttpStatusCode.UnprocessableEntity)).Should().Be("approval_not_rerequestable");
        await Post(portalAdmin, $"/api/v1/portal/projects/{projectId}/approvals/{approvalId}/respond", new { approve = false, note = "Thiếu quy trình tính thuế TNCN" }, HttpStatusCode.NoContent);
        var newId = (await Post(pm, $"/api/v1/projects/{projectId}/approvals/{approvalId}/re-request", new { content = "Đã bổ sung quy trình thuế TNCN" })).GetProperty("id").GetInt64();
        Code(await Post(pm, $"/api/v1/projects/{projectId}/approvals/{approvalId}/re-request", new { }, HttpStatusCode.UnprocessableEntity)).Should().Be("approval_already_rerequested");

        var history = await Get(pm, $"/api/v1/projects/{projectId}/approvals/{newId}/history");
        history.EnumerateArray().Select(h => h.GetProperty("eventType").GetString()).Should().Equal("REQUESTED", "REMINDED", "REJECTED", "RE_REQUESTED", "REQUESTED");
        var rejected = history.EnumerateArray().Single(h => h.GetProperty("eventType").GetString() == "REJECTED");
        rejected.GetProperty("actorIsCustomer").GetBoolean().Should().BeTrue();
        rejected.GetProperty("note").GetString().Should().Be("Thiếu quy trình tính thuế TNCN");
        history[0].GetProperty("fileVersionNo").GetInt32().Should().Be(2);

        // the customer sees the same history of its own project; another company and non-members do not
        (await Get(portalAdmin, $"/api/v1/portal/projects/{projectId}/approvals/{newId}/history")).GetArrayLength().Should().Be(5);
        await Get(otherAdmin, $"/api/v1/portal/projects/{projectId}/approvals/{newId}/history", HttpStatusCode.NotFound);
        await Get(outsider, $"/api/v1/projects/{projectId}/approvals/{newId}/history", HttpStatusCode.Forbidden);
        await Get(pm, $"/api/v1/projects/{projectId}/approvals/999999/history", HttpStatusCode.NotFound);
    }

    // ------------------------------------------------------------------ 2. contract acceptance
    [Fact]
    public async Task Customer_acceptance_on_the_portal_is_recorded_on_the_contract()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP Thép Hòa Phát Hưng Yên");
        var contractId = await SignedContractAsync(customer);
        var projectId = await DeployAsync(contractId, pmId);
        var (adminId, portalAdmin) = await PortalUserAsync(customer, "CUSTOMER_ADMIN");
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("INSERT INTO crm.Contacts (CustomerId, FullName, Email) SELECT @customer, N'Trần Thị Mai', Email FROM sec.Users WHERE Id=@adminId", new { customer, adminId });

        var fileId = (await Upload(pm, "/api/v1/files", FileForm("bien-ban-nghiem-thu.csv", entityType: "PROJECT", entityId: projectId, customerVisible: true))).GetProperty("id").GetInt64();
        var approvalId = (await Post(pm, $"/api/v1/projects/{projectId}/approvals", new { approvalType = "ACCEPTANCE", title = "Biên bản nghiệm thu", fileId })).GetProperty("id").GetInt64();
        (await Get(pm, $"/api/v1/contracts/{contractId}/acceptance")).GetProperty("accepted").GetBoolean().Should().BeFalse();

        await Post(portalAdmin, $"/api/v1/portal/projects/{projectId}/approvals/{approvalId}/respond", new { approve = true, note = "Đồng ý nghiệm thu" }, HttpStatusCode.NoContent);

        var acc = await Get(pm, $"/api/v1/contracts/{contractId}/acceptance");
        acc.GetProperty("accepted").GetBoolean().Should().BeTrue();
        acc.GetProperty("source").GetString().Should().Be("PORTAL");
        acc.GetProperty("approvalId").GetInt64().Should().Be(approvalId);
        acc.GetProperty("projectId").GetInt64().Should().Be(projectId);
        acc.GetProperty("fileId").GetInt64().Should().Be(fileId);
        acc.GetProperty("fileVersionNo").GetInt32().Should().Be(1);
        acc.GetProperty("acceptedByName").GetString().Should().Be("Trần Thị Mai");
        acc.GetProperty("acceptedByContactId").ValueKind.Should().Be(JsonValueKind.Number, "the customer user is matched to the contact by e-mail");
        acc.GetProperty("canRecord").GetBoolean().Should().BeFalse();
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='contract.accepted' AND EntityId=@contractId", new { contractId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='CONTRACT_ACCEPTED' AND EntityType='CONTRACT' AND EntityId=@contractId", new { contractId })).Should().Be(1);
        }
        // an acceptance already exists: a manual one is refused
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        Code(await Post(admin, $"/api/v1/contracts/{contractId}/acceptance",
            new { acceptedDate = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"), acceptedByName = "Ông A", fileId }, HttpStatusCode.UnprocessableEntity)).Should().Be("contract_already_accepted");
    }

    [Fact]
    public async Task Staff_record_a_manual_acceptance_with_the_signed_minutes()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        var customer = await CustomerAsync("Công ty CP Cao su Đà Nẵng");
        var contractId = await SignedContractAsync(customer);
        var url = $"/api/v1/contracts/{contractId}/acceptance";
        var fileId = (await Upload(admin, "/api/v1/files", FileForm("bb-nghiem-thu-scan.csv", entityType: "CONTRACT", entityId: contractId))).GetProperty("id").GetInt64();
        long contactId;
        await using (var c = await _f.OpenAsync())
            contactId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Contacts (CustomerId, FullName) OUTPUT INSERTED.Id VALUES (@customer, N'Nguyễn Văn Giám Đốc')", new { customer });
        var today = DateTime.UtcNow.AddHours(7).Date;

        (await Get(admin, url)).GetProperty("canRecord").GetBoolean().Should().BeTrue();
        await Post(sales, url, new { acceptedDate = today.ToString("yyyy-MM-dd"), contactId, fileId }, HttpStatusCode.Forbidden);
        await Post(admin, url, new { acceptedDate = today.ToString("yyyy-MM-dd"), contactId }, HttpStatusCode.BadRequest);                    // file required
        await Post(admin, url, new { acceptedDate = today.AddDays(2).ToString("yyyy-MM-dd"), contactId, fileId }, HttpStatusCode.BadRequest);   // future date
        await Post(admin, url, new { acceptedDate = today.AddDays(-90).ToString("yyyy-MM-dd"), contactId, fileId }, HttpStatusCode.BadRequest);  // before signing
        await Post(admin, url, new { acceptedDate = today.ToString("yyyy-MM-dd"), contactId = 999999, fileId }, HttpStatusCode.BadRequest);

        var acc = await Post(admin, url, new { acceptedDate = today.AddDays(-1).ToString("yyyy-MM-dd"), contactId, fileId, note = "Ký tại văn phòng khách hàng" });
        acc.GetProperty("source").GetString().Should().Be("MANUAL");
        acc.GetProperty("acceptedByName").GetString().Should().Be("Nguyễn Văn Giám Đốc");
        acc.GetProperty("acceptedDate").GetString().Should().StartWith(today.AddDays(-1).ToString("yyyy-MM-dd"));
        acc.GetProperty("fileName").GetString().Should().Be("bb-nghiem-thu-scan.csv");
        acc.GetProperty("note").GetString().Should().Be("Ký tại văn phòng khách hàng");
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='contract.accepted' AND EntityId=@contractId", new { contractId })).Should().Be(1);

        // a draft contract cannot be accepted
        long draft;
        await using (var c = await _f.OpenAsync())
            draft = await c.ExecuteScalarAsync<long>("INSERT INTO sales.Contracts (CustomerId, Title, Status, TotalAmount) OUTPUT INSERTED.Id VALUES (@customer, N'Nháp', 'DRAFT', 1000)", new { customer });
        var draftFile = (await Upload(admin, "/api/v1/files", FileForm("x.csv", entityType: "CONTRACT", entityId: draft))).GetProperty("id").GetInt64();
        Code(await Post(admin, $"/api/v1/contracts/{draft}/acceptance", new { acceptedDate = today.ToString("yyyy-MM-dd"), acceptedByName = "A", fileId = draftFile },
            HttpStatusCode.UnprocessableEntity)).Should().Be("contract_not_acceptable");
        // a file of another contract is refused
        var second = await SignedContractAsync(customer);
        await Post(admin, $"/api/v1/contracts/{second}/acceptance", new { acceptedDate = today.ToString("yyyy-MM-dd"), acceptedByName = "A", fileId }, HttpStatusCode.BadRequest);
    }

    // ------------------------------------------------------------------ 4. folders and document access
    [Fact]
    public async Task Document_folders_nest_three_levels_and_access_lists_hide_documents_from_other_roles()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty TNHH Điện tử Samsung Vina");
        var projectId = await DeployAsync(await SignedContractAsync(customer), pmId);
        var (devId, dev) = await _f.LoginAsAsync("DEVELOPER");
        var (testerId, tester) = await _f.LoginAsAsync("TESTER");
        await AddMemberAsync(projectId, devId, "DEVELOPER");
        await AddMemberAsync(projectId, testerId, "TESTER");
        var folders = $"/api/v1/projects/{projectId}/document-folders";

        var root = (await Post(pm, folders, new { name = "Hồ sơ pháp lý" }, HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var l2 = (await Post(pm, folders, new { name = "Hợp đồng", parentId = root }, HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var l3 = (await Post(pm, folders, new { name = "Phụ lục", parentId = l2 }, HttpStatusCode.Created));
        l3.GetProperty("depth").GetInt32().Should().Be(3);
        Code(await Post(pm, folders, new { name = "Quá sâu", parentId = l3.GetProperty("id").GetInt64() }, HttpStatusCode.UnprocessableEntity)).Should().Be("folder_too_deep");
        Code(await Post(pm, folders, new { name = "Hợp đồng", parentId = root }, HttpStatusCode.UnprocessableEntity)).Should().Be("folder_name_taken");
        await Post(dev, folders, new { name = "Của dev" }, HttpStatusCode.Forbidden);

        var doc = await Upload(pm, $"/api/v1/projects/{projectId}/documents", FileForm("thiet-ke-csdl.csv", "DESIGN", folderId: l2));
        var fileId = doc.GetProperty("fileId").GetInt64();
        doc.GetProperty("folderId").GetInt64().Should().Be(l2);
        doc.GetProperty("folderName").GetString().Should().Be("Hợp đồng");
        doc.GetProperty("isRestricted").GetBoolean().Should().BeFalse();
        (await Get(pm, $"/api/v1/projects/{projectId}/documents?folderId={l2}")).GetArrayLength().Should().Be(1);
        (await Get(pm, $"/api/v1/projects/{projectId}/documents?folderId={root}")).GetArrayLength().Should().Be(0);
        Code(await Json(await pm.DeleteAsync($"{folders}/{l2}"), HttpStatusCode.UnprocessableEntity)).Should().Be("folder_not_empty");

        // restricted to testers: the developer neither lists nor downloads it; the tester and the PM do
        var restricted = await Put(pm, $"/api/v1/projects/{projectId}/documents/{fileId}/access", new { roles = new[] { "TESTER" }, userIds = Array.Empty<long>() });
        restricted.GetProperty("isRestricted").GetBoolean().Should().BeTrue();
        restricted.GetProperty("accessRoles").EnumerateArray().Select(x => x.GetString()).Should().Equal("TESTER");
        (await Get(dev, $"/api/v1/projects/{projectId}/documents")).EnumerateArray().Select(d => d.GetProperty("fileId").GetInt64()).Should().NotContain(fileId);
        await Get(dev, $"/api/v1/files/{fileId}/download", HttpStatusCode.NotFound);
        (await Get(dev, $"/api/v1/files?entityType=PROJECT&entityId={projectId}")).EnumerateArray().Select(d => d.GetProperty("id").GetInt64()).Should().NotContain(fileId);
        await Get(dev, $"/api/v1/projects/{projectId}/documents/{fileId}/versions", HttpStatusCode.NotFound);
        (await Get(tester, $"/api/v1/projects/{projectId}/documents")).EnumerateArray().Select(d => d.GetProperty("fileId").GetInt64()).Should().Contain(fileId);
        (await tester.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await pm.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);

        // a named member gets access too; a non-member cannot be listed; the developer may not change access
        await Put(pm, $"/api/v1/projects/{projectId}/documents/{fileId}/access", new { roles = new[] { "TESTER" }, userIds = new[] { devId } });
        (await dev.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        var (outsiderId, _) = await _f.LoginAsAsync("DEVELOPER");
        await Put(pm, $"/api/v1/projects/{projectId}/documents/{fileId}/access", new { userIds = new[] { outsiderId } }, HttpStatusCode.BadRequest);
        await Put(pm, $"/api/v1/projects/{projectId}/documents/{fileId}/access", new { roles = new[] { "CUSTOMER" } }, HttpStatusCode.BadRequest);
        await Put(dev, $"/api/v1/projects/{projectId}/documents/{fileId}/access", new { roles = Array.Empty<string>() }, HttpStatusCode.Forbidden);
        // lifting the restriction; moving the document out lets the folder be deleted
        var lifted = await Put(pm, $"/api/v1/projects/{projectId}/documents/{fileId}/access", new { roles = Array.Empty<string>(), userIds = Array.Empty<long>() });
        lifted.GetProperty("isRestricted").GetBoolean().Should().BeFalse();
        // classification changes need the document's concurrency token (access rows do not change it)
        await Put(pm, $"/api/v1/projects/{projectId}/documents/{fileId}", new { docType = "DESIGN", folderId = (long?)null }, HttpStatusCode.BadRequest);
        await Put(pm, $"/api/v1/projects/{projectId}/documents/{fileId}", new { docType = "DESIGN", folderId = (long?)null, rowVersion = lifted.GetProperty("rowVersion").GetString() });
        await Json(await pm.DeleteAsync($"{folders}/{l3.GetProperty("id").GetInt64()}"), HttpStatusCode.NoContent);
        await Json(await pm.DeleteAsync($"{folders}/{l2}"), HttpStatusCode.NoContent);
        (await Get(pm, folders)).GetArrayLength().Should().Be(1);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='DOCUMENT_ACCESS_CHANGED' AND EntityId=@projectId", new { projectId })).Should().Be(3);
    }

    // ------------------------------------------------------------------ 6. customer addresses
    [Fact]
    public async Task Customer_addresses_keep_one_default_per_type_and_billing_feeds_sales_documents()
    {
        var (ownerId, owner) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, otherSales) = await _f.LoginAsAsync("SALES_STAFF");
        var created = await Post(owner, "/api/v1/customers", new { name = $"Công ty CP Địa Ốc {Guid.NewGuid():N}"[..40], address = "12 Lê Lợi", province = "Hà Nội" }, HttpStatusCode.Created);
        var customerId = created.GetProperty("id").GetInt64();
        var url = $"/api/v1/customers/{customerId}/addresses";

        // the address given at creation becomes the default head office
        var list = await Get(owner, url);
        list.GetArrayLength().Should().Be(1);
        list[0].GetProperty("addressType").GetString().Should().Be("HEADQUARTERS");
        list[0].GetProperty("isDefault").GetBoolean().Should().BeTrue();

        await Post(owner, url, new { addressType = "BILLING", line1 = "" }, HttpStatusCode.BadRequest);
        await Post(owner, url, new { addressType = "WAREHOUSE", line1 = "x" }, HttpStatusCode.BadRequest);
        await Get(otherSales, url, HttpStatusCode.NotFound);
        await Post(otherSales, url, new { addressType = "BILLING", line1 = "x" }, HttpStatusCode.NotFound);

        var b1 = await Post(owner, url, new { addressType = "BILLING", line1 = "Tầng 5, 25 Trần Duy Hưng", district = "Cầu Giấy", province = "Hà Nội" }, HttpStatusCode.Created);
        b1.GetProperty("isDefault").GetBoolean().Should().BeTrue("the first address of a type is its default");
        b1.GetProperty("fullAddress").GetString().Should().Be("Tầng 5, 25 Trần Duy Hưng, Cầu Giấy, Hà Nội");
        var b2 = await Post(owner, url, new { addressType = "BILLING", line1 = "88 Nguyễn Huệ", province = "TP Hồ Chí Minh", isDefault = true }, HttpStatusCode.Created);
        var rows = await Get(owner, url);
        rows.EnumerateArray().Where(a => a.GetProperty("addressType").GetString() == "BILLING" && a.GetProperty("isDefault").GetBoolean())
            .Select(a => a.GetProperty("id").GetInt64()).Should().Equal(b2.GetProperty("id").GetInt64());

        await using (var c = await _f.OpenAsync())
            (await SalesCrmSync.LoadCustomerAsync(c, null, customerId, default)).CustomerAddress.Should().Be("88 Nguyễn Huệ, TP Hồ Chí Minh");

        // deleting the default billing address promotes the other one
        await Json(await owner.DeleteAsync($"{url}/{b2.GetProperty("id").GetInt64()}"), HttpStatusCode.NoContent);
        await using (var c = await _f.OpenAsync())
            (await SalesCrmSync.LoadCustomerAsync(c, null, customerId, default)).CustomerAddress.Should().Be("Tầng 5, 25 Trần Duy Hưng, Cầu Giấy, Hà Nội");

        // editing the head office mirrors it into the customer record
        var hq = list[0].GetProperty("id").GetInt64();
        await Put(owner, $"{url}/{hq}", new { addressType = "HEADQUARTERS", line1 = "99 Láng Hạ", district = "Đống Đa", province = "Hà Nội", isDefault = true });
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<string>("SELECT Address FROM crm.Customers WHERE Id=@customerId", new { customerId })).Should().Be("99 Láng Hạ, Đống Đa, Hà Nội");
    }

    // ------------------------------------------------------------------ 3. skill catalog and matrix
    [Fact]
    public async Task Skill_catalog_and_matrix_edit_in_place()
    {
        var (_, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, dev) = await _f.LoginAsAsync("DEVELOPER");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var dept = 0L;
        await using (var c = await _f.OpenAsync())
            dept = await c.ExecuteScalarAsync<long>("INSERT INTO sec.Departments (Code, Name) OUTPUT INSERTED.Id VALUES (@code, N'Phòng Triển khai HR')", new { code = $"D{Guid.NewGuid():N}"[..12] });
        var expert = await _f.CreateUserAsync($"cb-{Guid.NewGuid():N}@xflow.vn", roles: new[] { "CONSULTANT" }, departmentId: dept, fullName: "Chuyên gia C&B");

        long portalCustomer;
        await using (var c = await _f.OpenAsync())
            portalCustomer = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'KH', N'KH')");
        var (_, portal) = await PortalUserAsync(portalCustomer, "CUSTOMER_ADMIN");
        await Get(portal, "/api/v1/skills/catalog", HttpStatusCode.Forbidden);
        var catalog = await Get(pm, "/api/v1/skills/catalog");
        var codes = catalog.EnumerateArray().Select(s => s.GetProperty("code").GetString()).ToList();
        codes.Should().Contain(new[] { "HRM", "TIMEKEEPING", "PAYROLL", "SOCIAL_INSURANCE", "CONBASE", "ESTIMATION", "CONSTRUCTION", "LANDCORE", "CRM",
            "DATABASE", "API_INTEGRATION", "INFRASTRUCTURE", "TRAINING" });

        // in-place edit (skills.manage), validation and removal
        await Put(pm, $"/api/v1/skills/matrix/{expert}/PAYROLL", new { level = 5, yearsOfExperience = 7.5m });
        await Put(pm, $"/api/v1/skills/matrix/{expert}/HRM", new { level = 3 });
        await Put(pm, $"/api/v1/skills/matrix/{expert}/PAYROLL", new { level = 9 }, HttpStatusCode.BadRequest);
        await Put(pm, $"/api/v1/skills/matrix/{expert}/NOT_A_SKILL", new { level = 2 }, HttpStatusCode.NotFound);
        await Put(dev, $"/api/v1/skills/matrix/{expert}/HRM", new { level = 1 }, HttpStatusCode.Forbidden);

        var matrix = await Get(pm, $"/api/v1/skills/matrix?departmentId={dept}&productLine=HRONLINE");
        matrix.GetProperty("skills").EnumerateArray().Select(s => s.GetProperty("productLine").GetString()).Should().OnlyContain(l => l == "HRONLINE");
        var person = matrix.GetProperty("people").EnumerateArray().Single();
        person.GetProperty("userId").GetInt64().Should().Be(expert);
        person.GetProperty("departmentName").GetString().Should().Be("Phòng Triển khai HR");
        person.GetProperty("skills").EnumerateArray().Single(s => s.GetProperty("skillCode").GetString() == "PAYROLL").GetProperty("level").GetInt32().Should().Be(5);
        (await Get(pm, $"/api/v1/skills/matrix?departmentId={dept}&skillCode=DATABASE")).GetProperty("people").GetArrayLength().Should().Be(0);
        await Get(dev, "/api/v1/skills/matrix", HttpStatusCode.Forbidden);

        await Json(await pm.PutAsJsonAsync($"/api/v1/skills/matrix/{expert}/HRM", new { level = 0 }), HttpStatusCode.NoContent);
        (await Get(admin, $"/api/v1/users/{expert}/skills")).EnumerateArray().Select(s => s.GetProperty("skillCode").GetString()).Should().Equal("PAYROLL");

        // catalog administration; person skills only from the catalog
        await Post(admin, "/api/v1/skills/catalog", new { code = "power bi", name = "Power BI", skillGroup = "TECHNICAL" }, HttpStatusCode.BadRequest);
        var created = await Post(admin, "/api/v1/skills/catalog", new { code = "POWER_BI", name = "Power BI", skillGroup = "TECHNICAL" }, HttpStatusCode.Created);
        created.GetProperty("isActive").GetBoolean().Should().BeTrue();
        await Post(admin, "/api/v1/skills/catalog", new { code = "POWER_BI", name = "Power BI", skillGroup = "TECHNICAL" }, HttpStatusCode.Conflict);
        await Post(dev, "/api/v1/skills/catalog", new { code = "X_SKILL", name = "X", skillGroup = "OTHER" }, HttpStatusCode.Forbidden);
        await Put(admin, "/api/v1/skills/catalog/POWER_BI", new { name = "Power BI", skillGroup = "TECHNICAL", isActive = false });
        Code(await Put(pm, $"/api/v1/skills/matrix/{expert}/POWER_BI", new { level = 2 }, HttpStatusCode.UnprocessableEntity)).Should().Be("skill_inactive");
        (await Get(pm, "/api/v1/skills/catalog")).EnumerateArray().Select(s => s.GetProperty("code").GetString()).Should().NotContain("POWER_BI");
        await Put(admin, $"/api/v1/users/{expert}/skills", new[] { new { skillCode = "FREE_TEXT_SKILL", level = 3 } }, HttpStatusCode.BadRequest);
    }
}
