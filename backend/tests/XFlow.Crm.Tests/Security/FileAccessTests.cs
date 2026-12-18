using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Security;

/// <summary>Files follow the access rule of the record they are attached to (contacts, projects, tickets).</summary>
public class FileAccessTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public FileAccessTests(CrmApiFactory f) => _f = f;

    private static MultipartFormDataContent Form(string entityType, long entityId)
    {
        var form = new MultipartFormDataContent { { new StringContent(entityType), "entityType" }, { new StringContent(entityId.ToString()), "entityId" } };
        var file = new ByteArrayContent("a,b\n1,2\n"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "data.csv");
        return form;
    }

    private static async Task<long> UploadAsync(HttpClient c, string entityType, long entityId)
    {
        var res = await c.PostAsync("/api/v1/files", Form(entityType, entityId));
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt64();
    }

    private async Task<long> CustomerAsync()
    {
        await using var c = await _f.OpenAsync();
        var name = "KH " + Guid.NewGuid().ToString("N")[..8];
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name))", new { name });
    }

    [Fact]
    public async Task Contact_files_are_available_to_the_customer_owner_and_all_scope_users()
    {
        var (_, owner) = await _f.LoginAsAsync("SALES_STAFF");
        var cust = JsonDocument.Parse(await (await owner.PostAsJsonAsync("/api/v1/customers", new { name = "KH " + Guid.NewGuid().ToString("N")[..8] })).Content.ReadAsStringAsync());
        var customerId = cust.RootElement.GetProperty("id").GetInt64();
        var contact = JsonDocument.Parse(await (await owner.PostAsJsonAsync("/api/v1/contacts", new { customerId, fullName = "Le Thi B" })).Content.ReadAsStringAsync());
        var contactId = contact.RootElement.GetProperty("id").GetInt64();
        var fileId = await UploadAsync(owner, "CONTACT", contactId);

        (await owner.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.GetAsync($"/api/v1/files?entityType=CONTACT&entityId={contactId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, other) = await _f.LoginAsAsync("SALES_STAFF");
        (await other.PostAsync("/api/v1/files", Form("CONTACT", contactId))).StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Project_files_are_available_to_members_but_not_to_other_staff_of_the_same_department()
    {
        long dept;
        await using (var c = await _f.OpenAsync())
            dept = await c.ExecuteScalarAsync<long>("INSERT INTO sec.Departments (Code, Name) OUTPUT INSERTED.Id VALUES (@code, N'Trien khai')",
                new { code = "D" + Guid.NewGuid().ToString("N")[..8] });
        var pm = await _f.CreateUserAsync($"pm-{Guid.NewGuid():N}@x.vn", roles: new[] { "PROJECT_MANAGER" }, departmentId: dept);
        var member = await _f.CreateUserAsync($"cons-{Guid.NewGuid():N}@x.vn", roles: new[] { "CONSULTANT" }, departmentId: dept);
        var outsider = await _f.CreateUserAsync($"pm2-{Guid.NewGuid():N}@x.vn", roles: new[] { "PROJECT_MANAGER" }, departmentId: dept);
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var created = JsonDocument.Parse(await (await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Du an C", customerId = await CustomerAsync(), projectManagerId = pm }))
            .Content.ReadAsStringAsync()).RootElement;
        var projectId = created.GetProperty("project").GetProperty("id").GetInt64();
        (await admin.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = member, projectRole = "CONSULTANT" })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var pmClient = await _f.ClientForAsync(pm);
        var fileId = await UploadAsync(pmClient, "PROJECT", projectId);
        var memberClient = await _f.ClientForAsync(member);
        (await memberClient.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await memberClient.GetAsync($"/api/v1/files?entityType=PROJECT&entityId={projectId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        var outsiderClient = await _f.ClientForAsync(outsider);
        (await outsiderClient.GetAsync($"/api/v1/files?entityType=PROJECT&entityId={projectId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await outsiderClient.PostAsync("/api/v1/files", Form("PROJECT", projectId))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Ticket_files_follow_ticket_visibility_for_support_staff()
    {
        var customer = await CustomerAsync();
        long ticketId;
        await using (var c = await _f.OpenAsync())
            ticketId = await c.ExecuteScalarAsync<long>(@"INSERT INTO sup.Tickets (CustomerId, TicketType, Title, Description)
OUTPUT INSERTED.Id VALUES (@customer, 'SUPPORT', N'Loi dang nhap', N'mo ta')", new { customer });
        var (_, assigneeless) = await _f.LoginAsAsync("SUPPORT");
        var fileId = await UploadAsync(assigneeless, "TICKET", ticketId);
        var (_, colleague) = await _f.LoginAsAsync("SUPPORT");
        (await colleague.GetAsync($"/api/v1/tickets/{ticketId}")).StatusCode.Should().Be(HttpStatusCode.OK, "tickets are visible to all support staff by design");
        (await colleague.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync($"/api/v1/files/{fileId}/download")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
