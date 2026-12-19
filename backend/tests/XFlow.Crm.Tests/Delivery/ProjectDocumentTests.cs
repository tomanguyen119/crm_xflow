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

/// <summary>Project document management (type / phase / versions / sharing) and the portal documents tab, through the HTTP API.</summary>
public class ProjectDocumentTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ProjectDocumentTests(CrmApiFactory f) => _f = f;

    // ------------------------------------------------------------------ helpers
    private async Task<long> CustomerAsync(string name)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    /// <summary>A deployment project of a ready HrOnline contract (generated plan with phases), managed by <paramref name="pmId"/>.</summary>
    private async Task<long> ProjectAsync(long customerId, long pmId)
    {
        long contractId;
        await using (var c = await _f.OpenAsync())
        {
            contractId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, OwnerUserId, TotalAmount, StartDate, DeploymentReadyAt)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', 'SIGNED', SYSUTCDATETIME(), NULL, 100000000, CAST(SYSUTCDATETIME() AS DATE), SYSUTCDATETIME())", new { customerId });
            await c.ExecuteAsync(@"INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ItemType, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatPercent,
  LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @contractId, 1, Id, 'LICENSE', N'Bản quyền HrOnline', 1, N'bộ', 100000000, 0, 0, 100000000, 0, 0, 100000000 FROM crm.Products WHERE Code='HRONLINE'", new { contractId });
        }
        await using (var scope = ActorScope.Create(_f.Services, ActorScope.Automation))
        {
            var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().OfType<DeploymentReadyHandler>().Single();
            await handler.HandleAsync(new DomainEventEnvelope(1, "contract.deployment_ready", "CONTRACT", contractId, null, null, null, $"test:{contractId}", 0, DateTime.UtcNow), default);
        }
        await using var conn = await _f.OpenAsync();
        var projectId = await conn.ExecuteScalarAsync<long>("SELECT Id FROM prj.Projects WHERE ContractId=@contractId AND IsDeleted=0", new { contractId });
        await conn.ExecuteAsync("UPDATE prj.Projects SET ProjectManagerId=@pmId WHERE Id=@projectId", new { pmId, projectId });
        return projectId;
    }

    /// <summary>Current concurrency token of a document's classification row (null while unclassified).</summary>
    private async Task<string?> RvAsync(long fileId)
    {
        await using var c = await _f.OpenAsync();
        var rv = await c.ExecuteScalarAsync<byte[]?>("SELECT RowVersion FROM prj.ProjectDocuments WHERE FileId=@fileId", new { fileId });
        return rv is null ? null : Convert.ToBase64String(rv);
    }

    private async Task<long[]> PhasesAsync(long projectId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<long>("SELECT Id FROM prj.ProjectPhases WHERE ProjectId=@projectId ORDER BY SortOrder", new { projectId })).ToArray();
    }

    private async Task SetScanAsync(long fileId, string status)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE core.Files SET ScanStatus=@status WHERE Id=@fileId", new { status, fileId });
    }

    private async Task<HttpClient> PortalUserAsync(long customerId)
    {
        var id = await _f.CreateUserAsync($"customer_user-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { "CUSTOMER_USER" }, userType: "CUSTOMER", customerId: customerId);
        return await _f.ClientForAsync(id);
    }

    private static HttpContent Form(string fileName, string? docType, long? phaseId = null, long? previousFileId = null, string? title = null)
    {
        var form = new MultipartFormDataContent();
        if (docType is not null) form.Add(new StringContent(docType), "docType");
        if (phaseId is not null) form.Add(new StringContent(phaseId.ToString()!), "phaseId");
        if (previousFileId is not null) form.Add(new StringContent(previousFileId.ToString()!), "previousFileId");
        if (title is not null) form.Add(new StringContent(title), "title");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"MaNV,HoTen\nNV001,Nguyễn Thị Hoa\n# {fileName}\n"));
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
    private static async Task<JsonElement> Post(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PostAsJsonAsync(url, body), e);
    private static async Task<JsonElement> Put(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PutAsJsonAsync(url, body), e);
    private static async Task<JsonElement> Upload(HttpClient c, long projectId, HttpContent form, HttpStatusCode e = HttpStatusCode.Created) =>
        await Json(await c.PostAsync($"/api/v1/projects/{projectId}/documents", form), e);

    // ------------------------------------------------------------------ tests
    [Fact]
    public async Task Documents_are_classified_versioned_and_only_clean_shared_ones_reach_the_portal()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP Dược phẩm Hậu Giang 2");
        var projectId = await ProjectAsync(customer, pmId);
        var phases = await PhasesAsync(projectId);
        phases.Length.Should().BeGreaterThan(1);
        var portal = await PortalUserAsync(customer);

        var contract = await Upload(pm, projectId, Form("hop-dong.csv", "CONTRACT", phases[0], title: "Hợp đồng triển khai"));
        var contractId = contract.GetProperty("fileId").GetInt64();
        contract.GetProperty("docType").GetString().Should().Be("CONTRACT");
        contract.GetProperty("phaseId").GetInt64().Should().Be(phases[0]);
        contract.GetProperty("visibility").GetString().Should().Be("INTERNAL");
        var brd = (await Upload(pm, projectId, Form("brd.csv", "brd", phases[1]))).GetProperty("fileId").GetInt64();

        // the file scan of the test environment is SKIPPED: not CLEAN, so it cannot be shared
        (await Post(pm, $"/api/v1/projects/{projectId}/documents/{contractId}/share", new { shared = true, rowVersion = await RvAsync(contractId) }, HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("document_not_clean");
        (await Get(portal, $"/api/v1/portal/projects/{projectId}/documents")).GetArrayLength().Should().Be(0);

        await SetScanAsync(contractId, "CLEAN");
        await SetScanAsync(brd, "CLEAN");
        var shared = await Post(pm, $"/api/v1/projects/{projectId}/documents/{contractId}/share", new { shared = true, rowVersion = await RvAsync(contractId) });
        shared.GetProperty("visibility").GetString().Should().Be("CUSTOMER");
        shared.GetProperty("sharedAt").ValueKind.Should().Be(JsonValueKind.String);

        // the customer sees the shared contract only (the CLEAN BRD stays internal) and downloads it through the secured file API
        var portalDocs = await Get(portal, $"/api/v1/portal/projects/{projectId}/documents");
        portalDocs.EnumerateArray().Select(d => d.GetProperty("fileId").GetInt64()).Should().Equal(contractId);
        portalDocs[0].GetProperty("title").GetString().Should().Be("Hợp đồng triển khai");
        portalDocs[0].TryGetProperty("scanStatus", out _).Should().BeFalse();
        (await portal.GetAsync($"/api/v1/files/{contractId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await portal.GetAsync($"/api/v1/files/{brd}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // a new version keeps type / phase / title; it is not CLEAN, so it is not shared and the portal keeps the shared version
        var v2 = await Upload(pm, projectId, Form("hop-dong-v2.csv", null, previousFileId: contractId));
        var v2Id = v2.GetProperty("fileId").GetInt64();
        v2.GetProperty("versionNo").GetInt32().Should().Be(2);
        v2.GetProperty("docType").GetString().Should().Be("CONTRACT");
        v2.GetProperty("phaseId").GetInt64().Should().Be(phases[0]);
        v2.GetProperty("title").GetString().Should().Be("Hợp đồng triển khai");
        v2.GetProperty("visibility").GetString().Should().Be("INTERNAL");
        (await Get(portal, $"/api/v1/portal/projects/{projectId}/documents"))[0].GetProperty("fileId").GetInt64().Should().Be(contractId);

        var list = await Get(pm, $"/api/v1/projects/{projectId}/documents");
        list.EnumerateArray().Select(d => d.GetProperty("fileId").GetInt64()).Should().BeEquivalentTo(new[] { v2Id, brd }, "only the latest version is listed");
        (await Get(pm, $"/api/v1/projects/{projectId}/documents?docType=BRD")).EnumerateArray().Single().GetProperty("fileId").GetInt64().Should().Be(brd);
        (await Get(pm, $"/api/v1/projects/{projectId}/documents?phaseId={phases[0]}")).EnumerateArray().Single().GetProperty("fileId").GetInt64().Should().Be(v2Id);
        var versions = await Get(pm, $"/api/v1/projects/{projectId}/documents/{v2Id}/versions");
        versions.EnumerateArray().Select(d => d.GetProperty("versionNo").GetInt32()).Should().Equal(2, 1);

        // once v2 is CLEAN and shared, the portal shows v2 instead of v1
        await SetScanAsync(v2Id, "CLEAN");
        await Post(pm, $"/api/v1/projects/{projectId}/documents/{v2Id}/share", new { shared = true, rowVersion = await RvAsync(v2Id) });
        (await Get(portal, $"/api/v1/portal/projects/{projectId}/documents")).EnumerateArray().Single().GetProperty("fileId").GetInt64().Should().Be(v2Id);

        // re-classifying moves every version; unsharing hides it from the customer again
        var moved = await Put(pm, $"/api/v1/projects/{projectId}/documents/{v2Id}", new { docType = "APPENDIX", phaseId = phases[1], title = "Phụ lục 01", rowVersion = await RvAsync(v2Id) });
        moved.GetProperty("docType").GetString().Should().Be("APPENDIX");
        (await Get(pm, $"/api/v1/projects/{projectId}/documents/{v2Id}/versions")).EnumerateArray()
            .Should().OnlyContain(d => d.GetProperty("docType").GetString() == "APPENDIX" && d.GetProperty("phaseId").GetInt64() == phases[1]);
        await Post(pm, $"/api/v1/projects/{projectId}/documents/{v2Id}/share", new { shared = false, rowVersion = await RvAsync(v2Id) });
        await Post(pm, $"/api/v1/projects/{projectId}/documents/{contractId}/share", new { shared = false, rowVersion = await RvAsync(contractId) });
        (await Get(portal, $"/api/v1/portal/projects/{projectId}/documents")).GetArrayLength().Should().Be(0);

        await using var c = await _f.OpenAsync();
        var actions = (await c.QueryAsync<string>("SELECT Action FROM core.AuditLogs WHERE EntityType='PROJECT' AND EntityId=@projectId AND Action LIKE 'DOCUMENT%'",
            new { projectId })).ToList();
        actions.Should().Contain(new[] { "DOCUMENT_UPLOADED", "DOCUMENT_SHARED", "DOCUMENT_UNSHARED", "DOCUMENT_CLASSIFIED" });
    }

    [Fact]
    public async Task Infected_pending_and_unclassified_files_cannot_be_shared_and_input_is_validated()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var projectId = await ProjectAsync(await CustomerAsync("Công ty TNHH Nhựa Bình Minh 3"), pmId);
        var otherProject = await ProjectAsync(await CustomerAsync("Công ty TNHH Thép Pomina 4"), pmId);
        var otherPhase = (await PhasesAsync(otherProject))[0];

        var doc = (await Upload(pm, projectId, Form("bien-ban.csv", "MEETING_MINUTES"))).GetProperty("fileId").GetInt64();
        foreach (var status in new[] { "INFECTED", "PENDING", "ERROR" })
        {
            await SetScanAsync(doc, status);
            (await Post(pm, $"/api/v1/projects/{projectId}/documents/{doc}/share", new { shared = true, rowVersion = await RvAsync(doc) }, HttpStatusCode.UnprocessableEntity))
                .GetProperty("code").GetString().Should().Be("document_not_clean");
        }

        // a project file uploaded outside the documents screen is listed as unclassified and must be classified before sharing
        var form = new MultipartFormDataContent { { new StringContent("PROJECT"), "entityType" }, { new StringContent(projectId.ToString()), "entityId" } };
        var bytes = new ByteArrayContent("a,b\n1,2\n"u8.ToArray());
        bytes.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(bytes, "file", "raw.csv");
        var raw = (await Json(await pm.PostAsync("/api/v1/files", form), HttpStatusCode.Created)).GetProperty("id").GetInt64();
        await SetScanAsync(raw, "CLEAN");
        (await Get(pm, $"/api/v1/projects/{projectId}/documents?unclassified=true")).EnumerateArray().Single().GetProperty("fileId").GetInt64().Should().Be(raw);
        (await Post(pm, $"/api/v1/projects/{projectId}/documents/{raw}/share", new { shared = true, rowVersion = await RvAsync(raw) }, HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("document_unclassified");
        await Put(pm, $"/api/v1/projects/{projectId}/documents/{raw}", new { docType = "SAMPLE_DATA" });
        await Post(pm, $"/api/v1/projects/{projectId}/documents/{raw}/share", new { shared = true, rowVersion = await RvAsync(raw) });

        // validation
        await Upload(pm, projectId, Form("x.csv", "NOT_A_TYPE"), HttpStatusCode.BadRequest);
        await Upload(pm, projectId, Form("x.csv", null), HttpStatusCode.BadRequest);
        await Upload(pm, projectId, Form("x.csv", "DESIGN", otherPhase), HttpStatusCode.BadRequest);
        await Put(pm, $"/api/v1/projects/{projectId}/documents/{doc}", new { docType = "DESIGN", phaseId = otherPhase }, HttpStatusCode.BadRequest);
        await Put(pm, $"/api/v1/projects/{otherProject}/documents/{doc}", new { docType = "DESIGN" }, HttpStatusCode.NotFound);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Files WHERE EntityType='PROJECT' AND EntityId=@projectId AND FileName='x.csv'", new { projectId }))
            .Should().Be(0, "nothing is stored when the metadata is invalid");
    }

    [Fact]
    public async Task Access_rules_for_staff_and_portal_users()
    {
        var (pmId, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customer = await CustomerAsync("Công ty CP Sữa Mộc Châu 5");
        var other = await CustomerAsync("Công ty CP Cao su Đà Nẵng 6");
        var projectId = await ProjectAsync(customer, pmId);
        var doc = (await Upload(pm, projectId, Form("thiet-ke.csv", "DESIGN"))).GetProperty("fileId").GetInt64();
        await SetScanAsync(doc, "CLEAN");
        await Post(pm, $"/api/v1/projects/{projectId}/documents/{doc}/share", new { shared = true, rowVersion = await RvAsync(doc) });

        // a portal user of another company: 404; the customer cannot use the staff endpoints
        var stranger = await PortalUserAsync(other);
        await Get(stranger, $"/api/v1/portal/projects/{projectId}/documents", HttpStatusCode.NotFound);
        var portal = await PortalUserAsync(customer);
        await Get(portal, $"/api/v1/projects/{projectId}/documents", HttpStatusCode.Forbidden);
        (await portal.PostAsJsonAsync($"/api/v1/projects/{projectId}/documents/{doc}/share", new { shared = false, rowVersion = await RvAsync(doc) })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // staff accounts cannot use the portal endpoint
        await Get(pm, $"/api/v1/portal/projects/{projectId}/documents", HttpStatusCode.Forbidden);

        // a project manager who is not on this project: 403
        var (_, outsider) = await _f.LoginAsAsync("PROJECT_MANAGER");
        await Get(outsider, $"/api/v1/projects/{projectId}/documents", HttpStatusCode.Forbidden);
        await Post(outsider, $"/api/v1/projects/{projectId}/documents/{doc}/share", new { shared = false, rowVersion = await RvAsync(doc) }, HttpStatusCode.Forbidden);

        // a consultant member reads but cannot share or classify
        var (consultantId, consultant) = await _f.LoginAsAsync("CONSULTANT");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = consultantId, projectRole = "CONSULTANT" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Get(consultant, $"/api/v1/projects/{projectId}/documents")).GetArrayLength().Should().Be(1);
        await Post(consultant, $"/api/v1/projects/{projectId}/documents/{doc}/share", new { shared = false, rowVersion = await RvAsync(doc) }, HttpStatusCode.Forbidden);
        await Put(consultant, $"/api/v1/projects/{projectId}/documents/{doc}", new { docType = "BRD" }, HttpStatusCode.Forbidden);

        // ... unless they are the project's manager (PM without projects.manage may classify and share)
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE prj.Projects SET ProjectManagerId=@consultantId WHERE Id=@projectId", new { consultantId, projectId });
        await Put(consultant, $"/api/v1/projects/{projectId}/documents/{doc}", new { docType = "BRD", rowVersion = await RvAsync(doc) });
        await Post(consultant, $"/api/v1/projects/{projectId}/documents/{doc}/share", new { shared = false, rowVersion = await RvAsync(doc) });
        (await Get(portal, $"/api/v1/portal/projects/{projectId}/documents")).GetArrayLength().Should().Be(0);
    }
}
