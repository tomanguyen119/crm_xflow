using System.Net;
using System.Net.Http.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Identity.IdentityTestSupport;

namespace XFlow.Crm.Tests.Identity;

public class UserManagementTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _f;
    public UserManagementTests(IdentityApiFactory f) => _f = f;

    /// <summary>Concurrency token of a role (required by PUT roles/{id} and roles/{id}/permissions).</summary>
    private async Task<string> RoleRvAsync(long roleId)
    {
        await using var c = await _f.OpenAsync();
        return Convert.ToBase64String((await Dapper.SqlMapper.ExecuteScalarAsync<byte[]>(c, "SELECT RowVersion FROM sec.Roles WHERE Id=@roleId", new { roleId }))!);
    }

    [Fact]
    public async Task Endpoints_require_permissions()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        await sales.GetAsync("/api/v1/users").ShouldBe(HttpStatusCode.Forbidden);
        await sales.PostAsJsonAsync("/api/v1/roles", new { code = "X_ROLE", name = "x" }).ShouldBe(HttpStatusCode.Forbidden);
        await sales.GetAsync("/api/v1/audit-logs").ShouldBe(HttpStatusCode.Forbidden);
        await sales.PostAsJsonAsync("/api/v1/departments", new { code = "D1", name = "d" }).ShouldBe(HttpStatusCode.Forbidden);

        var (_, salesManager) = await _f.LoginAsAsync("SALES_MANAGER"); // users.view but not users.manage
        await salesManager.GetAsync("/api/v1/users").ShouldBe(HttpStatusCode.OK);
        await salesManager.PostAsJsonAsync("/api/v1/users", new { email = Email("x"), fullName = "x", password = "Abcdefghi12" })
            .ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Admin_creates_updates_and_lists_users()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var dept = await admin.PostAsJsonAsync("/api/v1/departments", new { code = "SALES-HN", name = "Kinh doanh Hà Nội" }).ShouldBe(HttpStatusCode.Created);
        var deptId = dept.GetProperty("id").GetInt64();

        var email = Email("new");
        await admin.PostAsJsonAsync("/api/v1/users", new { email, fullName = "Lê Văn Mới", password = "weak" }).ShouldBe(HttpStatusCode.BadRequest);
        await admin.PostAsJsonAsync("/api/v1/users", new { email, fullName = "Lê Văn Mới", password = "Abcdefghi12", roleCodes = new[] { "NOPE" } })
            .ShouldBe(HttpStatusCode.BadRequest);
        await admin.PostAsJsonAsync("/api/v1/users", new { email, fullName = "Lê Văn Mới", password = "Abcdefghi12", roleCodes = new[] { "CUSTOMER_USER" } })
            .ShouldBe(HttpStatusCode.BadRequest);

        var created = await admin.PostAsJsonAsync("/api/v1/users", new
        {
            email, fullName = "Lê Văn Mới", password = "Abcdefghi12", phone = "0901234567", departmentId = deptId, title = "Sales Executive",
            roleCodes = new[] { "SALES_STAFF" }
        }).ShouldBe(HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        created.GetProperty("departmentName").GetString().Should().Be("Kinh doanh Hà Nội");
        created.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Equal("SALES_STAFF");
        created.TryGetProperty("passwordHash", out _).Should().BeFalse();

        await admin.PostAsJsonAsync("/api/v1/users", new { email = email.ToUpperInvariant(), fullName = "Dup", password = "Abcdefghi12" })
            .ShouldBe(HttpStatusCode.Conflict);

        var list = await admin.GetAsync($"/api/v1/users?search=Mới&departmentId={deptId}&roleCode=SALES_STAFF&isActive=true").ShouldBe(HttpStatusCode.OK);
        list.GetProperty("total").GetInt32().Should().Be(1);
        list.GetProperty("items")[0].GetProperty("id").GetInt64().Should().Be(id);

        var rv = created.GetProperty("rowVersion").GetString();
        var updated = await admin.PutAsJsonAsync($"/api/v1/users/{id}", new
        {
            email, fullName = "Lê Văn Đã Sửa", phone = "0901234567", departmentId = deptId, title = "Senior", preferredLanguage = "en", rowVersion = rv
        }).ShouldBe(HttpStatusCode.OK);
        updated.GetProperty("fullName").GetString().Should().Be("Lê Văn Đã Sửa");
        updated.GetProperty("preferredLanguage").GetString().Should().Be("en");
        // stale rowVersion => 409
        await admin.PutAsJsonAsync($"/api/v1/users/{id}", new { email, fullName = "Stale", rowVersion = rv }).ShouldBe(HttpStatusCode.Conflict);

        // the new user can log in
        await _f.CreateClient().LoginRaw(email, "Abcdefghi12").ShouldBe(HttpStatusCode.OK);

        // department with users cannot be deleted
        await admin.DeleteAsync($"/api/v1/departments/{deptId}").ShouldBe(HttpStatusCode.Conflict);

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='user.created' AND EntityId=@id", new { id })).Should().Be(1);
    }

    [Fact]
    public async Task Customer_users_need_customer_and_customer_roles()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var customerId = await _f.CreateCustomerAsync();
        await admin.PostAsJsonAsync("/api/v1/users", new { email = Email("cu"), fullName = "KH", password = "Abcdefghi12", userType = "CUSTOMER" })
            .ShouldBe(HttpStatusCode.BadRequest);
        await admin.PostAsJsonAsync("/api/v1/users", new
        {
            email = Email("cu"), fullName = "KH", password = "Abcdefghi12", userType = "CUSTOMER", customerId, roleCodes = new[] { "SALES_STAFF" }
        }).ShouldBe(HttpStatusCode.BadRequest);
        await admin.PostAsJsonAsync("/api/v1/users", new { email = Email("st"), fullName = "NV", password = "Abcdefghi12", customerId })
            .ShouldBe(HttpStatusCode.BadRequest);

        var cu = await admin.PostAsJsonAsync("/api/v1/users", new
        {
            email = Email("cu"), fullName = "Khách hàng", password = "Abcdefghi12", userType = "CUSTOMER", customerId, roleCodes = new[] { "CUSTOMER_ADMIN" }
        }).ShouldBe(HttpStatusCode.Created);
        var id = cu.GetProperty("id").GetInt64();
        cu.GetProperty("customerId").GetInt64().Should().Be(customerId);
        await admin.PutAsJsonAsync($"/api/v1/users/{id}/roles", new { roleCodes = new[] { "ADMIN" } }).ShouldBe(HttpStatusCode.BadRequest);

        var portal = await _f.ClientForAsync(id);
        var me = await portal.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK);
        me.GetProperty("dataScope").GetString().Should().Be("CUSTOMER");
        await portal.GetAsync("/api/v1/users").ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Role_change_invalidates_existing_tokens()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (userId, userClient) = await _f.LoginAsAsync("SALES_STAFF");
        await userClient.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK);

        var res = await admin.PutAsJsonAsync($"/api/v1/users/{userId}/roles", new { roleCodes = new[] { "SALES_MANAGER" } }).ShouldBe(HttpStatusCode.OK);
        res.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Equal("SALES_MANAGER");

        await userClient.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.Unauthorized);
        var fresh = await _f.ClientForAsync(userId);
        (await fresh.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.OK)).GetProperty("roles")[0].GetString().Should().Be("SALES_MANAGER");

        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='user.roles_changed' AND EntityId=@userId", new { userId })).Should().Be(1);
    }

    [Fact]
    public async Task Deactivate_reset_password_and_self_protection()
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        var email = Email("deact");
        var userId = await _f.CreateUserAsync(email, roles: new[] { "SALES_STAFF" });
        var userClient = await _f.ClientForAsync(userId);
        var refresh = (await _f.CreateClient().LoginRaw(email, Password).ShouldBe(HttpStatusCode.OK)).GetProperty("refreshToken").GetString();

        var off = await admin.PutAsJsonAsync($"/api/v1/users/{userId}/active", new { isActive = false }).ShouldBe(HttpStatusCode.OK);
        off.GetProperty("isActive").GetBoolean().Should().BeFalse();
        await userClient.GetAsync("/api/v1/auth/me").ShouldBe(HttpStatusCode.Unauthorized);
        await _f.CreateClient().LoginRaw(email, Password).ShouldBe(HttpStatusCode.Unauthorized);
        await _f.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = refresh }).ShouldBe(HttpStatusCode.Unauthorized);

        await admin.PutAsJsonAsync($"/api/v1/users/{userId}/active", new { isActive = true }).ShouldBe(HttpStatusCode.OK);
        await admin.PostAsJsonAsync($"/api/v1/users/{userId}/reset-password", new { newPassword = "short" }).ShouldBe(HttpStatusCode.BadRequest);
        await admin.PostAsJsonAsync($"/api/v1/users/{userId}/reset-password", new { newPassword = "Reset-Passw0rd-1" }).ShouldBe(HttpStatusCode.NoContent);
        await _f.CreateClient().LoginRaw(email, Password).ShouldBe(HttpStatusCode.Unauthorized);
        await _f.CreateClient().LoginRaw(email, "Reset-Passw0rd-1").ShouldBe(HttpStatusCode.OK);

        var self = await admin.PutAsJsonAsync($"/api/v1/users/{adminId}/active", new { isActive = false }).ShouldBe((HttpStatusCode)422);
        self.GetProperty("code").GetString().Should().Be("cannot_deactivate_self");

        await admin.DeleteAsync($"/api/v1/users/{userId}").ShouldBe(HttpStatusCode.NoContent);
        await admin.GetAsync($"/api/v1/users/{userId}").ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Users_cannot_grant_permissions_they_do_not_hold()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var code = "USER_ADMIN_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await admin.PostAsJsonAsync("/api/v1/roles", new { code, name = "User admin", dataScope = "OWN", permissionCodes = new[] { "users.view", "users.manage" } })
            .ShouldBe(HttpStatusCode.Created);
        var (_, userAdmin) = await _f.LoginAsAsync(code);
        var targetId = await _f.CreateUserAsync(Email("target"));

        var denied = await userAdmin.PutAsJsonAsync($"/api/v1/users/{targetId}/roles", new { roleCodes = new[] { "ADMIN" } }).ShouldBe(HttpStatusCode.Forbidden);
        denied.GetProperty("code").GetString().Should().Be("forbidden");
        await userAdmin.PutAsJsonAsync($"/api/v1/users/{targetId}/roles", new { roleCodes = new[] { code } }).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Users_manage_cannot_act_on_accounts_holding_more_permissions()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var code = "HELPDESK_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await admin.PostAsJsonAsync("/api/v1/roles", new { code, name = "Helpdesk", dataScope = "OWN", permissionCodes = new[] { "users.view", "users.manage", "leads.view" } })
            .ShouldBe(HttpStatusCode.Created);
        var (helpdeskId, helpdesk) = await _f.LoginAsAsync(code);
        var adminEmail = Email("victim-admin");
        var adminId = await _f.CreateUserAsync(adminEmail, roles: new[] { "ADMIN" });
        var victim = await admin.GetAsync($"/api/v1/users/{adminId}").ShouldBe(HttpStatusCode.OK);

        async Task Denied(Task<HttpResponseMessage> call)
        {
            var problem = await call.ShouldBe(HttpStatusCode.Forbidden);
            problem.GetProperty("code").GetString().Should().Be("target_has_more_permissions");
        }
        await Denied(helpdesk.PostAsJsonAsync($"/api/v1/users/{adminId}/reset-password", new { newPassword = "Owned-Admin-2026" }));
        await Denied(helpdesk.PostAsync($"/api/v1/users/{adminId}/reset-2fa", null));
        await Denied(helpdesk.PutAsJsonAsync($"/api/v1/users/{adminId}", new
        {
            email = Email("attacker"), fullName = "x", rowVersion = victim.GetProperty("rowVersion").GetString()
        }));
        await Denied(helpdesk.PutAsJsonAsync($"/api/v1/users/{adminId}/active", new { isActive = false }));
        await Denied(helpdesk.PutAsJsonAsync($"/api/v1/users/{adminId}/roles", new { roleCodes = Array.Empty<string>() }));
        await Denied(helpdesk.PutAsJsonAsync($"/api/v1/users/{adminId}/skills", Array.Empty<object>()));
        await Denied(helpdesk.DeleteAsync($"/api/v1/users/{adminId}"));

        // nothing changed: the administrator still signs in with the original password and keeps the role
        var anon = _f.CreateClient();
        (await anon.PostAsJsonAsync("/api/v1/auth/login", new { email = adminEmail, password = "P@ssw0rd!2026" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await admin.GetAsync($"/api/v1/users/{adminId}").ShouldBe(HttpStatusCode.OK);
        after.GetProperty("isActive").GetBoolean().Should().BeTrue();
        after.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Contain("ADMIN");

        // a target whose permissions are a subset of the actor's can still be administered
        var juniorId = await _f.CreateUserAsync(Email("junior"));
        await helpdesk.PutAsJsonAsync($"/api/v1/users/{juniorId}/roles", new { roleCodes = new[] { code } }).ShouldBe(HttpStatusCode.OK);
        await helpdesk.PostAsJsonAsync($"/api/v1/users/{juniorId}/reset-password", new { newPassword = "Junior-Reset-2026" }).ShouldBe(HttpStatusCode.NoContent);
        await helpdesk.PutAsJsonAsync($"/api/v1/users/{juniorId}/active", new { isActive = false }).ShouldBe(HttpStatusCode.OK);
        // and the actor's own account is not affected by the rule
        await helpdesk.PostAsJsonAsync($"/api/v1/users/{helpdeskId}/reset-2fa", new { }).ShouldBe(HttpStatusCode.NoContent);
        // administrators keep full control
        await admin.PostAsJsonAsync($"/api/v1/users/{adminId}/reset-2fa", new { }).ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Role_management()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var perms = await admin.GetAsync("/api/v1/permissions").ShouldBe(HttpStatusCode.OK);
        perms.GetArrayLength().Should().BeGreaterThan(40);

        var roles = await admin.GetAsync("/api/v1/roles").ShouldBe(HttpStatusCode.OK);
        var adminRole = roles.EnumerateArray().First(r => r.GetProperty("code").GetString() == "ADMIN");
        adminRole.GetProperty("isSystem").GetBoolean().Should().BeTrue();
        var adminRoleId = adminRole.GetProperty("id").GetInt64();

        await admin.PostAsJsonAsync("/api/v1/roles", new { code = "bad code", name = "x" }).ShouldBe(HttpStatusCode.BadRequest);
        await admin.PostAsJsonAsync("/api/v1/roles", new { code = "PORTAL_X", name = "x", dataScope = "CUSTOMER" }).ShouldBe(HttpStatusCode.BadRequest);
        await admin.PostAsJsonAsync("/api/v1/roles", new { code = "ADMIN", name = "dup" }).ShouldBe(HttpStatusCode.Conflict);

        var created = await admin.PostAsJsonAsync("/api/v1/roles", new
        {
            code = "SALES_INTERN", name = "Thực tập sinh kinh doanh", dataScope = "OWN", permissionCodes = new[] { "leads.view" }
        }).ShouldBe(HttpStatusCode.Created);
        var roleId = created.GetProperty("id").GetInt64();
        created.GetProperty("permissionCodes").EnumerateArray().Select(p => p.GetString()).Should().Equal("leads.view");

        await admin.PutAsJsonAsync($"/api/v1/roles/{roleId}/permissions", new { permissionCodes = new[] { "nope.view" }, rowVersion = await RoleRvAsync(roleId) }).ShouldBe(HttpStatusCode.BadRequest);
        var withPerms = await admin.PutAsJsonAsync($"/api/v1/roles/{roleId}/permissions", new { permissionCodes = new[] { "leads.view", "tasks.view" }, rowVersion = await RoleRvAsync(roleId) })
            .ShouldBe(HttpStatusCode.OK);
        withPerms.GetProperty("permissionCount").GetInt32().Should().Be(2);
        var upd = await admin.PutAsJsonAsync($"/api/v1/roles/{roleId}", new { name = "Intern", description = "mô tả", dataScope = "DEPARTMENT", rowVersion = await RoleRvAsync(roleId) })
            .ShouldBe(HttpStatusCode.OK);
        upd.GetProperty("dataScope").GetString().Should().Be("DEPARTMENT");

        // system role: permissions editable, data scope locked, not deletable, ADMIN keeps admin permissions
        await admin.PutAsJsonAsync($"/api/v1/roles/{adminRoleId}", new { name = "Admin", dataScope = "OWN", rowVersion = await RoleRvAsync(adminRoleId) }).ShouldBe((HttpStatusCode)422);
        await admin.DeleteAsync($"/api/v1/roles/{adminRoleId}").ShouldBe((HttpStatusCode)422);
        await admin.PutAsJsonAsync($"/api/v1/roles/{adminRoleId}/permissions", new { permissionCodes = new[] { "leads.view" }, rowVersion = await RoleRvAsync(adminRoleId) }).ShouldBe((HttpStatusCode)422);
        var testerRole = roles.EnumerateArray().First(r => r.GetProperty("code").GetString() == "TESTER").GetProperty("id").GetInt64();
        await admin.PutAsJsonAsync($"/api/v1/roles/{testerRole}/permissions", new { permissionCodes = new[] { "tasks.view", "tasks.manage", "products.view" }, rowVersion = await RoleRvAsync(testerRole) })
            .ShouldBe(HttpStatusCode.OK);

        // role in use cannot be deleted; unused can
        var userId = await _f.CreateUserAsync(Email("intern"), roles: new[] { "SALES_INTERN" });
        await admin.DeleteAsync($"/api/v1/roles/{roleId}").ShouldBe(HttpStatusCode.Conflict);
        await admin.PutAsJsonAsync($"/api/v1/users/{userId}/roles", new { roleCodes = Array.Empty<string>() }).ShouldBe(HttpStatusCode.OK);
        await admin.DeleteAsync($"/api/v1/roles/{roleId}").ShouldBe(HttpStatusCode.NoContent);
        await admin.GetAsync($"/api/v1/roles/{roleId}").ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Department_crud()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var parent = await admin.PostAsJsonAsync("/api/v1/departments", new { code = "BOD", name = "Ban giám đốc" }).ShouldBe(HttpStatusCode.Created);
        var parentId = parent.GetProperty("id").GetInt64();
        var child = await admin.PostAsJsonAsync("/api/v1/departments", new { code = "MKT", name = "Marketing", parentId }).ShouldBe(HttpStatusCode.Created);
        var childId = child.GetProperty("id").GetInt64();
        child.GetProperty("parentName").GetString().Should().Be("Ban giám đốc");
        await admin.PostAsJsonAsync("/api/v1/departments", new { code = "mkt", name = "dup" }).ShouldBe(HttpStatusCode.Conflict);

        // cycle
        await admin.PutAsJsonAsync($"/api/v1/departments/{parentId}", new
        {
            code = "BOD", name = "Ban giám đốc", parentId = childId, rowVersion = parent.GetProperty("rowVersion").GetString()
        }).ShouldBe(HttpStatusCode.BadRequest);

        var renamed = await admin.PutAsJsonAsync($"/api/v1/departments/{childId}", new
        {
            code = "MKT", name = "Marketing & Truyền thông", parentId, rowVersion = child.GetProperty("rowVersion").GetString()
        }).ShouldBe(HttpStatusCode.OK);
        renamed.GetProperty("name").GetString().Should().Be("Marketing & Truyền thông");

        await admin.DeleteAsync($"/api/v1/departments/{parentId}").ShouldBe(HttpStatusCode.Conflict); // has child
        await admin.DeleteAsync($"/api/v1/departments/{childId}").ShouldBe(HttpStatusCode.NoContent);
        await admin.DeleteAsync($"/api/v1/departments/{parentId}").ShouldBe(HttpStatusCode.NoContent);
        var list = await admin.GetAsync("/api/v1/departments?search=BOD").ShouldBe(HttpStatusCode.OK);
        list.GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Skill_matrix_and_search()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var a = await _f.CreateUserAsync(Email("skill-a"), fullName: "Chuyên gia A");
        var b = await _f.CreateUserAsync(Email("skill-b"), fullName: "Chuyên gia B");

        await admin.PutAsJsonAsync($"/api/v1/users/{a}/skills", new[] { new { skillCode = "PAYROLL", level = 9 } }).ShouldBe(HttpStatusCode.BadRequest);
        await admin.PutAsJsonAsync($"/api/v1/users/{a}/skills", new[]
        {
            new { skillCode = "payroll", level = 5, yearsOfExperience = 6.5m, note = (string?)"Tính lương" },
            new { skillCode = "HRM", level = 3, yearsOfExperience = 2m, note = (string?)null }
        }).ShouldBe(HttpStatusCode.OK);
        await admin.PutAsJsonAsync($"/api/v1/users/{b}/skills", new[] { new { skillCode = "PAYROLL", level = 5, yearsOfExperience = 3m, note = "" } })
            .ShouldBe(HttpStatusCode.OK);

        var skills = await admin.GetAsync($"/api/v1/users/{a}/skills").ShouldBe(HttpStatusCode.OK);
        skills.GetArrayLength().Should().Be(2);
        skills[0].GetProperty("skillCode").GetString().Should().Be("PAYROLL");

        // b gets more open work than a => a is ranked first at equal level
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("INSERT INTO crm.Tasks (Title, AssigneeUserId) VALUES (N'Việc 1', @b), (N'Việc 2', @b)", new { b });

        var found = await admin.GetAsync("/api/v1/skills/search?skillCode=PAYROLL&minLevel=4").ShouldBe(HttpStatusCode.OK);
        found.GetArrayLength().Should().Be(2);
        found[0].GetProperty("userId").GetInt64().Should().Be(a);
        found[1].GetProperty("openTaskCount").GetInt32().Should().Be(2);
        await admin.GetAsync("/api/v1/skills/search").ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Audit_log_query()
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        await admin.PostAsJsonAsync("/api/v1/departments", new { code = "AUD", name = "Audit dept" }).ShouldBe(HttpStatusCode.Created);
        var logs = await admin.GetAsync($"/api/v1/audit-logs?action=department.created&userId={adminId}").ShouldBe(HttpStatusCode.OK);
        logs.GetProperty("total").GetInt32().Should().Be(1);
        var row = logs.GetProperty("items")[0];
        row.GetProperty("entityType").GetString().Should().Be("DEPARTMENT");
        row.GetProperty("newValues").GetString().Should().Contain("Audit dept");

        var byPrefix = await admin.GetAsync("/api/v1/audit-logs?action=department.&pageSize=5").ShouldBe(HttpStatusCode.OK);
        byPrefix.GetProperty("pageSize").GetInt32().Should().Be(5);
        await admin.GetAsync("/api/v1/audit-logs?from=2030-01-01&to=2020-01-01").ShouldBe(HttpStatusCode.BadRequest);
    }
}
