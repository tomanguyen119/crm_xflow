using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Sales.SalesTestKit;

namespace XFlow.Crm.Tests.Security;

/// <summary>Optimistic concurrency (RowVersion) on price lists, SLA policies, roles, checklist templates and settings (ETag / If-Match).</summary>
public class ConcurrencyTokenTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ConcurrencyTokenTests(CrmApiFactory f) => _f = f;

    private static async Task<JsonElement> Problem(HttpResponseMessage res, HttpStatusCode expected)
    {
        res.StatusCode.Should().Be(expected, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Price_list_update_requires_the_current_row_version()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var pl = await PostAsync(admin, "/api/v1/price-lists", new { code = "PL-RV-" + Guid.NewGuid().ToString("N")[..6], name = "Bảng giá RV",
            effectiveFrom = VietnamTime.Today(DateTime.UtcNow) }, HttpStatusCode.Created);
        var id = pl.GetProperty("id").GetInt64();
        var rv = pl.GetProperty("rowVersion").GetString()!;
        var body = new { code = pl.GetProperty("code").GetString(), name = "Bảng giá RV 2", effectiveFrom = VietnamTime.Today(DateTime.UtcNow) };

        (await Problem(await admin.PutAsJsonAsync($"/api/v1/price-lists/{id}", body), HttpStatusCode.BadRequest))
            .GetProperty("errors").TryGetProperty("rowVersion", out _).Should().BeTrue();
        var updated = await PutAsync(admin, $"/api/v1/price-lists/{id}", new { body.code, body.name, body.effectiveFrom, rowVersion = rv });
        updated.GetProperty("rowVersion").GetString().Should().NotBe(rv);
        // a second editor still holding the old version gets 409
        (await Problem(await admin.PutAsJsonAsync($"/api/v1/price-lists/{id}", new { body.code, name = "Ghi đè", body.effectiveFrom, rowVersion = rv }),
            HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("conflict");
        // replacing the items also bumps the version
        var afterItems = await PutAsync(admin, $"/api/v1/price-lists/{id}/items", Array.Empty<object>());
        afterItems.GetProperty("rowVersion").GetString().Should().NotBe(updated.GetProperty("rowVersion").GetString());
        // unauthorised editors are still refused first
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        (await staff.PutAsJsonAsync($"/api/v1/price-lists/{id}", new { body.code, body.name, body.effectiveFrom, rowVersion = rv })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Sla_policy_update_detects_concurrent_changes()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var policy = new { name = "SLA RV", priority = "HIGH", firstResponseMinutes = 60, resolutionMinutes = 480, warningPercent = 80, isActive = true, businessHoursOnly = false };
        var id = (await PostAsync(admin, "/api/v1/sla-policies", policy)).GetProperty("id").GetInt64();
        string Rv(JsonElement list) => list.EnumerateArray().Single(p => p.GetProperty("id").GetInt64() == id).GetProperty("rowVersion").GetString()!;
        var rv = Rv(await GetAsync(admin, "/api/v1/sla-policies"));

        (await admin.PutAsJsonAsync($"/api/v1/sla-policies/{id}", policy)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await PutAsync(admin, $"/api/v1/sla-policies/{id}", new { policy.name, policy.priority, policy.firstResponseMinutes, resolutionMinutes = 600,
            policy.warningPercent, policy.isActive, policy.businessHoursOnly, rowVersion = rv });
        (await admin.PutAsJsonAsync($"/api/v1/sla-policies/{id}", new { policy.name, policy.priority, policy.firstResponseMinutes, resolutionMinutes = 700,
            policy.warningPercent, policy.isActive, policy.businessHoursOnly, rowVersion = rv })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        Rv(await GetAsync(admin, "/api/v1/sla-policies")).Should().NotBe(rv);
        (await admin.PutAsJsonAsync("/api/v1/sla-policies/999999999", new { policy.name, policy.priority, policy.firstResponseMinutes,
            policy.resolutionMinutes, policy.warningPercent, policy.isActive, policy.businessHoursOnly, rowVersion = rv })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Role_edits_and_permission_changes_use_the_row_version()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var role = await PostAsync(admin, "/api/v1/roles", new { code = "RV_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Vai trò RV",
            dataScope = "OWN", permissionCodes = new[] { "leads.view" } }, HttpStatusCode.Created);
        var id = role.GetProperty("id").GetInt64();
        var rv = role.GetProperty("rowVersion").GetString()!;

        var perms = await PutAsync(admin, $"/api/v1/roles/{id}/permissions", new { permissionCodes = new[] { "leads.view", "tasks.view" }, rowVersion = rv });
        (await admin.PutAsJsonAsync($"/api/v1/roles/{id}", new { name = "Ghi đè", rowVersion = rv })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await admin.PutAsJsonAsync($"/api/v1/roles/{id}", new { name = "Không có phiên bản" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync($"/api/v1/roles/{id}", new { name = "Sai định dạng", rowVersion = "%%%" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var renamed = await PutAsync(admin, $"/api/v1/roles/{id}", new { name = "Vai trò RV 2", rowVersion = perms.GetProperty("rowVersion").GetString() });
        renamed.GetProperty("name").GetString().Should().Be("Vai trò RV 2");
    }

    [Fact]
    public async Task Checklist_template_update_rejects_a_stale_version()
    {
        var (_, pm) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var code = "RV" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        object Item(string title) => new { phaseCode = "SURVEY", title, durationDays = 1, isMilestone = false, requiresCustomerApproval = false, isCustomerVisible = true };
        var id = (await PostAsync(pm, "/api/v1/projects/checklist-templates", new { code, name = "Mẫu RV", productLine = "CUSTOM", isActive = true,
            items = new[] { Item("Khảo sát") } })).GetProperty("id").GetInt64();
        var rv = (await GetAsync(pm, $"/api/v1/projects/checklist-templates/{id}")).GetProperty("rowVersion").GetString();
        await PutAsync(pm, $"/api/v1/projects/checklist-templates/{id}", new { name = "Mẫu RV 2", productLine = "CUSTOM", isActive = true, items = new[] { Item("A") }, rowVersion = rv });
        (await pm.PutAsJsonAsync($"/api/v1/projects/checklist-templates/{id}", new { name = "Mẫu RV 3", productLine = "CUSTOM", isActive = true,
            items = new[] { Item("B") }, rowVersion = rv })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Settings_screens_get_an_etag_and_if_match_detects_concurrent_saves()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var body = new { paymentDueDays = new[] { 3, 1 }, notifyAccountants = true, defaultActivityReminderMinutes = 15 };
        // first save (no row yet) needs no token and returns the new ETag
        var first = await admin.PutAsJsonAsync("/api/v1/settings/reminders", body);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var etag1 = first.Headers.ETag!.Tag;

        var get = await admin.GetAsync("/api/v1/settings/reminders");
        get.Headers.ETag!.Tag.Should().Be(etag1);

        var put = new HttpRequestMessage(HttpMethod.Put, "/api/v1/settings/reminders") { Content = JsonContent.Create(body) };
        put.Headers.TryAddWithoutValidation("If-Match", etag1);
        var second = await admin.SendAsync(put);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Headers.ETag!.Tag.Should().NotBe(etag1);

        // another tab still holding etag1 → 409
        var stale = new HttpRequestMessage(HttpMethod.Put, "/api/v1/settings/reminders") { Content = JsonContent.Create(body) };
        stale.Headers.TryAddWithoutValidation("If-Match", etag1);
        (await Problem(await admin.SendAsync(stale), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("conflict");

        // provider settings (secrets) follow the same rule
        var p1 = await admin.PutAsJsonAsync("/api/v1/messaging/providers/webhook", new Dictionary<string, string?> { ["secret"] = "webhook-secret-0123456789" });
        p1.StatusCode.Should().Be(HttpStatusCode.OK);
        var providerEtag = p1.Headers.ETag!.Tag;
        (await p1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rowVersion").GetString().Should().Be(providerEtag.Trim('"'));
        // the list of every provider has no single ETag, but each entry carries its rowVersion
        var list = await admin.GetAsync("/api/v1/messaging/providers");
        list.Headers.ETag.Should().BeNull();
        (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Single(p => p.GetProperty("channel").GetString() == "webhook")
            .GetProperty("rowVersion").GetString().Should().Be(providerEtag.Trim('"'));
        await admin.PutAsJsonAsync("/api/v1/messaging/providers/webhook", new Dictionary<string, string?> { ["secret"] = "webhook-secret-9876543210" });
        var staleProvider = new HttpRequestMessage(HttpMethod.Put, "/api/v1/messaging/providers/webhook")
        { Content = JsonContent.Create(new Dictionary<string, string?> { ["secret"] = "webhook-secret-abcdefghij" }) };
        staleProvider.Headers.TryAddWithoutValidation("If-Match", providerEtag);
        (await admin.SendAsync(staleProvider)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
