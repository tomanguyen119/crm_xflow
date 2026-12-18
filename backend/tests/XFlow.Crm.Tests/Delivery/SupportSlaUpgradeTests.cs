using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Delivery;

/// <summary>
/// Support / SLA improvements (migration 0950) through the HTTP API: SLA by support package, warning + escalation (once each),
/// agreed ticket deadline (portal answer / staff record, overdue alert) and ticket → upgrade opportunity / change request links.
/// </summary>
public class SupportSlaUpgradeTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public SupportSlaUpgradeTests(CrmApiFactory f) => _f = f;

    private async Task<long> CustomerAsync(string name, long? ownerUserId = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId) OUTPUT INSERTED.Id VALUES (@name, UPPER(@name), @ownerUserId)",
            new { name, ownerUserId });
    }

    private async Task<long> ContractAsync(long customerId, string status = "SIGNED", long? ownerUserId = null, DateTime? maintenanceEnd = null)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, SignedAt, OwnerUserId, TotalAmount, MaintenanceEndDate)
OUTPUT INSERTED.Id VALUES (@customerId, N'Bảo trì phần mềm', @status, SYSUTCDATETIME(), @ownerUserId, 50000000, @maintenanceEnd)", new { customerId, status, ownerUserId, maintenanceEnd });
    }

    private async Task<HttpClient> PortalUserAsync(long customerId)
    {
        var id = await _f.CreateUserAsync($"kh-{Guid.NewGuid():N}@khachhang.vn", roles: new[] { "CUSTOMER_ADMIN" }, userType: "CUSTOMER", customerId: customerId);
        return await _f.ClientForAsync(id);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(expected, body);
        return string.IsNullOrEmpty(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> Get(HttpClient c, string url, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.GetAsync(url), e);
    private static async Task<JsonElement> Post(HttpClient c, string url, object? body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PostAsJsonAsync(url, body ?? new { }), e);
    private static async Task<JsonElement> Put(HttpClient c, string url, object body, HttpStatusCode e = HttpStatusCode.OK) => await Json(await c.PutAsJsonAsync(url, body), e);

    private static async Task<string> ErrorCode(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("code").GetString()!;
    }

    private static string Today() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, XFlow.Crm.Core.Common.VietnamTime.Zone).ToString("yyyy-MM-dd");
    private static string InDays(int d) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, XFlow.Crm.Core.Common.VietnamTime.Zone).AddDays(d).ToString("yyyy-MM-dd");

    private async Task<long> TicketAsync(HttpClient staff, long customerId, string type, string priority = "HIGH")
    {
        var created = await Post(staff, "/api/v1/tickets", new { customerId, ticketType = type, title = $"Ticket {type}", description = "Mô tả lỗi chi tiết", impact = priority, priority },
            HttpStatusCode.Created);
        return created.GetProperty("ticket").GetProperty("id").GetInt64();
    }

    // ------------------------------------------------------------------ 1. SLA by support package
    [Fact]
    public async Task Support_package_on_the_contract_selects_the_package_policy_and_falls_back_to_the_default_rule()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, salesStaff) = await _f.LoginAsAsync("SALES_STAFF");
        var premium = await CustomerAsync("Công ty Premium");
        var plain = await CustomerAsync("Công ty Thường");
        var expired = await CustomerAsync("Công ty Hết bảo trì");
        var contract = await ContractAsync(premium);
        var expiredContract = await ContractAsync(expired, maintenanceEnd: DateTime.UtcNow.Date.AddDays(-10));

        var defaultPolicy = (await Post(admin, "/api/v1/sla-policies", new { name = "Mặc định tích hợp", ticketType = "INTEGRATION", priority = "HIGH", firstResponseMinutes = 240,
            resolutionMinutes = 2880, businessHoursOnly = false, warningPercent = 80, isActive = true })).GetProperty("id").GetInt64();
        var premiumPolicy = (await Post(admin, "/api/v1/sla-policies", new { name = "Gói Premium", ticketType = "INTEGRATION", priority = "HIGH", firstResponseMinutes = 30,
            resolutionMinutes = 240, businessHoursOnly = false, warningPercent = 75, isActive = true, supportPackage = "PREMIUM" })).GetProperty("id").GetInt64();
        await Post(admin, "/api/v1/sla-policies", new { name = "Sai gói", priority = "HIGH", firstResponseMinutes = 30, resolutionMinutes = 240, businessHoursOnly = false,
            warningPercent = 75, isActive = true, supportPackage = "GOLD" }, HttpStatusCode.BadRequest);
        (await Get(admin, "/api/v1/sla-policies")).EnumerateArray().Single(p => p.GetProperty("id").GetInt64() == premiumPolicy)
            .GetProperty("supportPackage").GetString().Should().Be("PREMIUM");

        // the package is edited on the contract: contracts.update + data scope; validation; audit
        await Put(support, $"/api/v1/contracts/{contract}/support-package", new { supportPackage = "PREMIUM" }, HttpStatusCode.Forbidden);
        await Put(salesStaff, $"/api/v1/contracts/{contract}/support-package", new { supportPackage = "PREMIUM" }, HttpStatusCode.NotFound);   // not the owner (OWN scope)
        await Put(admin, $"/api/v1/contracts/{contract}/support-package", new { supportPackage = "GOLD" }, HttpStatusCode.BadRequest);
        var pkg = await Put(admin, $"/api/v1/contracts/{contract}/support-package", new { supportPackage = "PREMIUM", reason = "Gia hạn gói cao cấp" });
        pkg.GetProperty("supportPackage").GetString().Should().Be("PREMIUM");
        pkg.GetProperty("coverageActive").GetBoolean().Should().BeTrue();
        pkg.GetProperty("policyCount").GetInt32().Should().BeGreaterThan(0);
        await Put(admin, $"/api/v1/contracts/{expiredContract}/support-package", new { supportPackage = "PREMIUM" });
        (await Get(admin, $"/api/v1/contracts/{expiredContract}/support-package")).GetProperty("coverageActive").GetBoolean().Should().BeFalse();
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='SUPPORT_PACKAGE' AND EntityType='CONTRACT' AND EntityId=@contract", new { contract })).Should().Be(1);

        var withPackage = await Get(support, $"/api/v1/tickets/{await TicketAsync(support, premium, "INTEGRATION")}");
        withPackage.GetProperty("ticket").GetProperty("slaPolicyId").GetInt64().Should().Be(premiumPolicy);
        withPackage.GetProperty("ticket").GetProperty("supportPackage").GetString().Should().Be("PREMIUM");
        (await Get(support, $"/api/v1/tickets/{await TicketAsync(support, plain, "INTEGRATION")}")).GetProperty("ticket").GetProperty("slaPolicyId").GetInt64()
            .Should().Be(defaultPolicy, "no package: the default selection rule applies");
        (await Get(support, $"/api/v1/tickets/{await TicketAsync(support, expired, "INTEGRATION")}")).GetProperty("ticket").GetProperty("slaPolicyId").GetInt64()
            .Should().Be(defaultPolicy, "the package of a contract whose maintenance expired does not apply");

        // a cancelled contract's package can no longer change
        var cancelled = await ContractAsync(plain, status: "CANCELLED");
        (await ErrorCode(await admin.PutAsJsonAsync($"/api/v1/contracts/{cancelled}/support-package", new { supportPackage = "BASIC" }))).Should().Be("contract_closed");
    }

    // ------------------------------------------------------------------ 2. warning + escalation
    [Fact]
    public async Task Sla_warning_goes_to_the_assignee_and_breach_escalates_to_support_managers_once_each()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var (assigneeId, support) = await _f.LoginAsAsync("SUPPORT");
        var (managerId, manager) = await _f.LoginAsAsync("SUPPORT_MANAGER");
        var customer = await CustomerAsync("Công ty Cảnh báo SLA");
        await Post(admin, "/api/v1/sla-policies", new { name = "Bảo trì 24/7", ticketType = "MAINTENANCE", priority = "CRITICAL", firstResponseMinutes = 100,
            resolutionMinutes = 6000, businessHoursOnly = false, warningPercent = 75, isActive = true });
        var ticketId = await TicketAsync(support, customer, "MAINTENANCE", "CRITICAL");
        await Post(support, $"/api/v1/tickets/{ticketId}/assign", new { assigneeUserId = assigneeId });

        // 80 of 100 minutes used → first-response warning (≥ 75 %), resolution far away
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync(@"UPDATE sup.Tickets SET CreatedAt=DATEADD(MINUTE,-80,SYSUTCDATETIME()), FirstResponseDueAt=DATEADD(MINUTE,20,SYSUTCDATETIME()),
  ResolutionDueAt=DATEADD(MINUTE,5920,SYSUTCDATETIME()) WHERE Id=@ticketId", new { ticketId });
        await Post(support, "/api/v1/sla-policies/scan", null, HttpStatusCode.Forbidden);   // SUPPORT has no sla.manage
        (await Post(manager, "/api/v1/sla-policies/scan", null)).GetProperty("events").GetInt32().Should().BeGreaterThan(0);
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='ticket.sla_warning' AND EntityId=@ticketId", new { ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@assigneeId AND Type='TICKET_SLA_WARNING' AND EntityId=@ticketId", new { assigneeId, ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sup.TicketSlaAlerts WHERE TicketId=@ticketId AND Kind='RESPONSE' AND Level='WARNING'", new { ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@managerId AND EntityId=@ticketId", new { managerId, ticketId })).Should().Be(0,
                "a warning is for the assignee only");
            // first response missed
            await c.ExecuteAsync("UPDATE sup.Tickets SET FirstResponseDueAt=DATEADD(MINUTE,-1,SYSUTCDATETIME()) WHERE Id=@ticketId", new { ticketId });
        }
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='ticket.sla_breached' AND EntityId=@ticketId", new { ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='ticket.sla_escalated' AND EntityId=@ticketId", new { ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@managerId AND Type='TICKET_SLA_ESCALATED' AND EntityId=@ticketId", new { managerId, ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@assigneeId AND Type='TICKET_SLA_BREACHED' AND EntityId=@ticketId", new { assigneeId, ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<bool>("SELECT ResponseBreached FROM sup.Tickets WHERE Id=@ticketId", new { ticketId })).Should().BeTrue();

            // resolution: warning then escalation, each once
            await c.ExecuteAsync("UPDATE sup.Tickets SET FirstRespondedAt=SYSUTCDATETIME(), CreatedAt=DATEADD(MINUTE,-90,SYSUTCDATETIME()), ResolutionDueAt=DATEADD(MINUTE,10,SYSUTCDATETIME()) WHERE Id=@ticketId", new { ticketId });
        }
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sup.Tickets SET ResolutionDueAt=DATEADD(MINUTE,-1,SYSUTCDATETIME()) WHERE Id=@ticketId", new { ticketId });
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await using (var c = await _f.OpenAsync())
        {
            (await c.QueryAsync<(string, string)>("SELECT Kind, Level FROM sup.TicketSlaAlerts WHERE TicketId=@ticketId ORDER BY Id", new { ticketId })).Should().Equal(
                ("RESPONSE", "WARNING"), ("RESPONSE", "ESCALATION"), ("RESOLUTION", "WARNING"), ("RESOLUTION", "ESCALATION"));
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='ticket.sla_escalated' AND EntityId=@ticketId", new { ticketId })).Should().Be(2);
        }
        // the new events can trigger workflows
        (await Get(admin, "/api/v1/automation/meta")).ToString().Should().Contain("ticket.sla_escalated").And.Contain("ticket.agreed_due_overdue");
    }

    // ------------------------------------------------------------------ 3. agreed deadline
    [Fact]
    public async Task Agreed_deadline_is_proposed_by_staff_answered_by_the_customer_and_overdue_notifies_the_assignee_once()
    {
        var (assigneeId, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, manager) = await _f.LoginAsAsync("SUPPORT_MANAGER");
        var (_, viewer) = await _f.LoginAsAsync("EXECUTIVE");
        var customer = await CustomerAsync("Công ty Hạn thống nhất");
        var other = await CustomerAsync("Công ty Khác");
        var portal = await PortalUserAsync(customer);
        var otherPortal = await PortalUserAsync(other);
        var ticketId = await TicketAsync(support, customer, "SUPPORT");
        await Post(support, $"/api/v1/tickets/{ticketId}/assign", new { assigneeUserId = assigneeId });
        var url = $"/api/v1/tickets/{ticketId}/due-date-proposals";

        // validation and authorization
        await Post(support, url, new { proposedDate = InDays(-1), reason = "Quá khứ" }, HttpStatusCode.BadRequest);
        await Post(support, url, new { proposedDate = InDays(5), reason = "" }, HttpStatusCode.BadRequest);
        await Post(viewer, url, new { proposedDate = InDays(5), reason = "Không có quyền" }, HttpStatusCode.Forbidden);
        await Post(portal, url, new { proposedDate = InDays(5), reason = "Khách không đề xuất qua API nhân viên" }, HttpStatusCode.Forbidden);

        var first = (await Post(support, url, new { proposedDate = InDays(5), reason = "Cần phối hợp với đội phát triển" })).GetProperty("id").GetInt64();
        var second = (await Post(support, url, new { proposedDate = InDays(7), reason = "Bổ sung kiểm thử hồi quy" })).GetProperty("id").GetInt64();
        var portalList = await Get(portal, $"/api/v1/portal/tickets/{ticketId}/due-date-proposals");
        portalList.EnumerateArray().Select(p => p.GetProperty("status").GetString()).Should().Equal("PENDING", "SUPERSEDED");
        await Get(otherPortal, $"/api/v1/portal/tickets/{ticketId}/due-date-proposals", HttpStatusCode.NotFound);
        await Post(otherPortal, $"/api/v1/portal/tickets/{ticketId}/due-date-proposals/{second}/respond", new { accepted = true }, HttpStatusCode.NotFound);
        await Post(support, $"/api/v1/portal/tickets/{ticketId}/due-date-proposals/{second}/respond", new { accepted = true }, HttpStatusCode.Forbidden);

        // declining needs a reason; a replaced proposal cannot be answered
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/due-date-proposals/{second}/respond", new { accepted = false }, HttpStatusCode.BadRequest);
        (await ErrorCode(await portal.PostAsJsonAsync($"/api/v1/portal/tickets/{ticketId}/due-date-proposals/{first}/respond", new { accepted = true })))
            .Should().Be("proposal_not_pending");
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/due-date-proposals/{second}/respond", new { accepted = false, note = "Chúng tôi cần sớm hơn" }, HttpStatusCode.NoContent);
        (await Get(support, $"/api/v1/tickets/{ticketId}")).GetProperty("ticket").GetProperty("agreedDueDate").ValueKind.Should().Be(JsonValueKind.Null);

        // the customer accepts on the portal → agreed date on the ticket, visible on the portal, assignee notified, audited
        var third = (await Post(support, url, new { proposedDate = InDays(3), reason = "Ưu tiên xử lý trong tuần" })).GetProperty("id").GetInt64();
        await Post(portal, $"/api/v1/portal/tickets/{ticketId}/due-date-proposals/{third}/respond", new { accepted = true }, HttpStatusCode.NoContent);
        (await Get(portal, $"/api/v1/portal/tickets/{ticketId}")).GetProperty("ticket").GetProperty("agreedDueDate").GetString().Should().StartWith(InDays(3));
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@assigneeId AND Type='TICKET_DUE_DATE_ACCEPTED' AND EntityId=@ticketId", new { assigneeId, ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action IN ('DUE_DATE_PROPOSED','DUE_DATE_ACCEPTED','DUE_DATE_DECLINED') AND EntityId=@ticketId", new { ticketId })).Should().Be(5);
        }

        // staff record the customer's agreement given by phone (who answered is mandatory); withdraw a pending one
        var fourth = (await Post(support, url, new { proposedDate = InDays(4), reason = "Chờ bản vá từ nhà cung cấp" })).GetProperty("id").GetInt64();
        await Post(support, $"{url}/{fourth}/record", new { accepted = true, customerContact = "" }, HttpStatusCode.BadRequest);
        await Post(support, $"{url}/{fourth}/record", new { accepted = true, customerContact = "Chị Lan - kế toán trưởng", note = "Đồng ý qua điện thoại" }, HttpStatusCode.NoContent);
        var staffList = await Get(support, url);
        staffList.EnumerateArray().First().GetProperty("responseChannel").GetString().Should().Be("STAFF");
        staffList.EnumerateArray().First().GetProperty("customerContact").GetString().Should().Be("Chị Lan - kế toán trưởng");
        var fifth = (await Post(support, url, new { proposedDate = InDays(6), reason = "Dự phòng" })).GetProperty("id").GetInt64();
        await Post(support, $"{url}/{fifth}/withdraw", null, HttpStatusCode.NoContent);
        (await ErrorCode(await support.PostAsJsonAsync($"{url}/{fifth}/withdraw", new { }))).Should().Be("proposal_not_pending");

        // overdue agreed deadline: assignee notified once per agreed date
        await using (var c = await _f.OpenAsync())
            await c.ExecuteAsync("UPDATE sup.Tickets SET AgreedDueDate=DATEADD(DAY,-1,CAST(@today AS DATE)) WHERE Id=@ticketId", new { ticketId, today = Today() });
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await Post(manager, "/api/v1/sla-policies/scan", null);
        await using (var c = await _f.OpenAsync())
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.Notifications WHERE UserId=@assigneeId AND Type='TICKET_AGREED_DUE_OVERDUE' AND EntityId=@ticketId", new { assigneeId, ticketId })).Should().Be(1);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='ticket.agreed_due_overdue' AND EntityId=@ticketId", new { ticketId })).Should().Be(1);
        }

        // nothing can be agreed on a resolved ticket
        await Post(support, $"/api/v1/tickets/{ticketId}/status", new { status = "IN_PROGRESS" });
        await Post(support, $"/api/v1/tickets/{ticketId}/status", new { status = "RESOLVED" });
        (await ErrorCode(await support.PostAsJsonAsync(url, new { proposedDate = InDays(2), reason = "Muộn" }))).Should().Be("ticket_not_open");
    }

    // ------------------------------------------------------------------ 4. conversion to upgrade / change
    [Fact]
    public async Task Ticket_converts_to_an_upgrade_opportunity_or_upgrade_project_change_request_linked_both_ways()
    {
        var (salesId, sales) = await _f.LoginAsAsync("SALES_MANAGER");
        var (_, support) = await _f.LoginAsAsync("SUPPORT");
        var (_, manager) = await _f.LoginAsAsync("SUPPORT_MANAGER");
        var (_, salesStaff) = await _f.LoginAsAsync("SALES_STAFF");
        var customer = await CustomerAsync("Công ty Nâng cấp", ownerUserId: salesId);
        var ticketId = await TicketAsync(support, customer, "UPGRADE", "MEDIUM");

        await Post(support, $"/api/v1/tickets/{ticketId}/opportunity", new { }, HttpStatusCode.Forbidden);              // no opportunities.create
        await Post(manager, $"/api/v1/tickets/{ticketId}/opportunity", new { estimatedValue = -1 }, HttpStatusCode.BadRequest);
        var oppId = (await Post(manager, $"/api/v1/tickets/{ticketId}/opportunity", new { name = "Nâng cấp module lương 2027", estimatedValue = 120000000m, note = "Khách cần thêm phân hệ" }))
            .GetProperty("id").GetInt64();
        (await ErrorCode(await manager.PostAsJsonAsync($"/api/v1/tickets/{ticketId}/opportunity", new { }))).Should().Be("ticket_already_converted");

        var opp = await Get(sales, $"/api/v1/opportunities/{oppId}");
        opp.GetProperty("ownerUserId").GetInt64().Should().Be(salesId, "the customer's account owner gets the upgrade sale");
        opp.GetProperty("stage").GetString().Should().Be("NEW");
        var sources = await Get(sales, $"/api/v1/opportunities/{oppId}/source-tickets");
        sources.EnumerateArray().Single().GetProperty("ticketId").GetInt64().Should().Be(ticketId);
        await Get(salesStaff, $"/api/v1/opportunities/{oppId}/source-tickets", HttpStatusCode.NotFound);                  // outside the owner's scope

        // change request flow, kind upgrade project
        var crId = (await Post(support, $"/api/v1/tickets/{ticketId}/change-request", new { title = "Dự án nâng cấp lương", isBillable = true, kind = "UPGRADE_PROJECT" })).GetProperty("id").GetInt64();
        await Post(support, $"/api/v1/tickets/{ticketId}/change-request", new { isBillable = true, kind = "MIGRATION" }, HttpStatusCode.BadRequest);
        (await Get(support, "/api/v1/change-requests")).EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == crId).GetProperty("kind").GetString().Should().Be("UPGRADE_PROJECT");

        var links = await Get(support, $"/api/v1/tickets/{ticketId}/conversions");
        links.EnumerateArray().Select(x => (x.GetProperty("targetType").GetString(), x.GetProperty("targetId").GetInt64())).Should()
            .BeEquivalentTo(new[] { ("OPPORTUNITY", oppId), ("CHANGE_REQUEST", crId) });
        links.EnumerateArray().Single(x => x.GetProperty("targetType").GetString() == "CHANGE_REQUEST").GetProperty("targetKind").GetString().Should().Be("UPGRADE_PROJECT");

        // work covered by the contract is never sold as an upgrade
        var covered = await TicketAsync(support, customer, "BUG", "MEDIUM");
        await Post(support, $"/api/v1/tickets/{covered}/scope", new { scopeDecision = "IN_SCOPE", scopeNote = "Trong bảo hành" });
        (await ErrorCode(await manager.PostAsJsonAsync($"/api/v1/tickets/{covered}/opportunity", new { }))).Should().Be("ticket_in_scope");
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='CONVERT_OPPORTUNITY' AND EntityId=@ticketId", new { ticketId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='opportunity.created' AND EntityId=@oppId", new { oppId })).Should().Be(1);
    }
}
