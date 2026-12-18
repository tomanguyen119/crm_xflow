using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Integration;
using XFlow.Crm.Tests.Sales;

namespace XFlow.Crm.Tests.Integration;

/// <summary>Application registration + scopes, key rotation with overlap, webhook subscriptions, trials and licence activation.</summary>
public class IntegrationExtrasTests : IClassFixture<IntegrationApiFactory>
{
    private readonly IntegrationApiFactory _f;
    private readonly SalesTestKit _kit;
    public IntegrationExtrasTests(IntegrationApiFactory f) { _f = f; _kit = new SalesTestKit(f); }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(AppCredentials App, JsonElement Body)> RegisterAsync(string[] scopes, string? code = null)
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        code ??= "partner-" + Guid.NewGuid().ToString("N")[..8];
        var res = await admin.PostAsJsonAsync("/api/v1/integration/applications", new
        {
            code, name = "Đối tác " + code, website = "https://partner.example.vn", productLine = "HRONLINE", scopes, rateLimitPerMinute = 600,
            description = "Website đối tác phân phối"
        }, Json);
        var body = await SalesTestKit.ReadAsync(res, HttpStatusCode.Created);
        res.Headers.CacheControl!.NoStore.Should().BeTrue();
        var creds = body.GetProperty("credentials");
        return (new AppCredentials(body.GetProperty("application").GetProperty("id").GetInt64(), code, creds.GetProperty("apiKey").GetString()!,
            creds.GetProperty("hmacSecret").GetString()!), body);
    }

    private static object Lead(string email, string? externalRef = null, int? trialDays = null) => new
    {
        fullName = "Trần Thị Bình", email, phone = "0987" + Random.Shared.Next(100000, 999999), companyName = "CTCP ABC",
        externalRef = externalRef ?? "ref-" + Guid.NewGuid().ToString("N")[..10], trialDays, trialPlan = "STANDARD"
    };

    private async Task RunSyncHandlerAsync(string eventType, long entityId)
    {
        await using var c = await _f.OpenAsync();
        var rows = (await c.QueryAsync(@"SELECT Id, EventType, EntityType, EntityId, PayloadJson, ActorUserId, OriginApplicationId, OccurredAt
FROM wf.DomainEvents WHERE EventType = @eventType AND EntityId = @entityId ORDER BY Id", new { eventType, entityId })).ToList();
        rows.Should().NotBeEmpty($"{eventType} #{entityId} should have been published");
        using var scope = _f.Services.CreateScope();
        var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().Single(h => h.Name == IntegrationSyncHandler.HandlerName);
        foreach (var r in rows)
            await handler.HandleAsync(new DomainEventEnvelope((long)r.Id, (string)r.EventType, (string)r.EntityType, (long)r.EntityId, (string?)r.PayloadJson,
                (long?)r.ActorUserId, (long?)r.OriginApplicationId, null, 0, (DateTime)r.OccurredAt), CancellationToken.None);
    }

    /// <summary>GET with a query string: the signature covers the path only (docs/INTEGRATION_GUIDE.md).</summary>
    private static Task<HttpResponseMessage> GetSignedAsync(HttpClient client, AppCredentials app, string path, string query)
    {
        var ts = SignedRequests.Now();
        var req = new HttpRequestMessage(HttpMethod.Get, path + query);
        req.Headers.Add("X-Api-Key", app.ApiKey);
        req.Headers.Add("X-Timestamp", ts);
        req.Headers.Add("X-Signature", RequestSigning.Sign(app.HmacSecret, ts, "GET", path, Array.Empty<byte>()));
        return client.SendAsync(req);
    }

    private async Task<int> DeliverAsync()
    {
        using var scope = _f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SyncDeliveryService>().DeliverDueAsync();
    }

    // ------------------------------------------------------------------ registration & scopes
    [Fact]
    public async Task Registered_application_gets_credentials_once_and_scopes_are_enforced()
    {
        var (app, body) = await RegisterAsync(new[] { "lead.write" });
        body.GetProperty("application").GetProperty("scopes").EnumerateArray().Select(x => x.GetString()).Should().Equal("lead.write");
        body.GetProperty("application").GetProperty("hasApiKey").GetBoolean().Should().BeTrue();
        var client = _f.CreateClient();

        var ok = await client.PostSignedAsync(app, "/api/integration/v1/leads", Lead("a@abc.vn"));
        ok.StatusCode.Should().Be(HttpStatusCode.Created);

        var denied = await client.PostSignedAsync(app, "/api/integration/v1/trial-requests", Lead("b@abc.vn"));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await denied.JsonAsync()).GetProperty("code").GetString().Should().Be("insufficient_scope");
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationRequests WHERE ApplicationId=@id AND Endpoint='trial-requests' AND Status='REJECTED'",
            new { id = app.Id })).Should().Be(1);

        (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/customers/status", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // last use of the key is tracked
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var keys = await SalesTestKit.GetAsync(admin, $"/api/v1/integration/applications/{app.Id}/keys");
        keys.EnumerateArray().Should().ContainSingle().Which.GetProperty("lastUsedAt").ValueKind.Should().Be(JsonValueKind.String);

        // grant the scope → allowed
        var current = await SalesTestKit.GetAsync(admin, $"/api/v1/integration/applications/{app.Id}");
        await SalesTestKit.PutAsync(admin, $"/api/v1/integration/applications/{app.Id}", new
        {
            name = current.GetProperty("name").GetString(), website = "https://partner.example.vn", productLine = "HRONLINE", requireSignature = true,
            rateLimitPerMinute = 600, isActive = true, scopes = new[] { "lead.write", "trial.write" }, rowVersion = current.GetProperty("rowVersion").GetString()
        });
        (await client.PostSignedAsync(app, "/api/integration/v1/trial-requests", Lead("c@abc.vn"))).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Registration_validates_input_and_requires_integration_manage()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var bad = await admin.PostAsJsonAsync("/api/v1/integration/applications",
            new { code = "Bad Code!", name = "", scopes = new[] { "lead.write", "everything" }, website = "not-a-url", rateLimitPerMinute = 0 }, Json);
        var problem = await SalesTestKit.ReadAsync(bad, HttpStatusCode.BadRequest);
        var errors = problem.GetProperty("errors");
        foreach (var f in new[] { "code", "name", "scopes", "website", "rateLimitPerMinute" }) errors.TryGetProperty(f, out _).Should().BeTrue(f);

        var dup = await admin.PostAsJsonAsync("/api/v1/integration/applications", new { code = "xflow", name = "Dup", scopes = new[] { "lead.write" } }, Json);
        (await SalesTestKit.ReadAsync(dup, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("code", out _).Should().BeTrue();

        var (_, sales) = await _f.LoginAsAsync("SALES_MANAGER");
        (await sales.PostAsJsonAsync("/api/v1/integration/applications", new { code = "abc", name = "x", scopes = new[] { "lead.write" } }, Json))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.GetAsync("/api/v1/integration/catalog")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var catalog = await SalesTestKit.GetAsync(admin, "/api/v1/integration/catalog");
        catalog.GetProperty("scopes").EnumerateArray().Select(s => s.GetProperty("code").GetString()).Should().Contain(new[] { "lead.write", "license.activate" });
        catalog.GetProperty("outboundEvents").EnumerateArray().Select(s => s.GetProperty("code").GetString())
            .Should().Contain(new[] { "project.status_changed", "trial.status_changed", "license.status_changed" });
    }

    // ------------------------------------------------------------------ key rotation
    [Fact]
    public async Task Rotation_with_overlap_keeps_the_previous_key_until_revoked()
    {
        var (app, _) = await RegisterAsync(new[] { "lead.write" });
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.PostAsync($"/api/v1/integration/applications/{app.Id}/rotate-key?overlapHours=500", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var rotated = await SalesTestKit.ReadAsync(await admin.PostAsync($"/api/v1/integration/applications/{app.Id}/rotate-key?overlapHours=24", null));
        rotated.GetProperty("previousKeysValidUntil").ValueKind.Should().Be(JsonValueKind.String);
        var fresh = app with { ApiKey = rotated.GetProperty("apiKey").GetString()!, HmacSecret = rotated.GetProperty("hmacSecret").GetString()! };
        var client = _f.CreateClient();

        (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null)).StatusCode.Should().Be(HttpStatusCode.OK, "old key valid during overlap");
        (await client.SendAsync(fresh, HttpMethod.Get, "/api/integration/v1/ping", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        // the old key must be used with its own HMAC secret
        (await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null, secretOverride: fresh.HmacSecret)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var keys = (await SalesTestKit.GetAsync(admin, $"/api/v1/integration/applications/{app.Id}/keys")).EnumerateArray().ToList();
        keys.Select(k => k.GetProperty("status").GetString()).Should().BeEquivalentTo(new[] { "ACTIVE", "EXPIRING" });
        var oldKeyId = keys.Single(k => k.GetProperty("status").GetString() == "EXPIRING").GetProperty("id").GetInt64();

        (await admin.PostAsJsonAsync($"/api/v1/integration/applications/{app.Id}/keys/{oldKeyId}/revoke", new { reason = "Đã chuyển xong" }, Json))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var res = await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null);
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await res.JsonAsync()).GetProperty("code").GetString().Should().Be("api_key_revoked");
        (await admin.PostAsJsonAsync($"/api/v1/integration/applications/{app.Id}/keys/{oldKeyId}/revoke", new { }, Json)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // expired overlap
        await _f.ExecAsync("UPDATE intg.IntegrationApiKeys SET ExpiresAt = DATEADD(MINUTE,-1,SYSUTCDATETIME()), Status='ACTIVE' WHERE Id=@oldKeyId", new { oldKeyId });
        var expired = await client.SendAsync(app, HttpMethod.Get, "/api/integration/v1/ping", null);
        (await expired.JsonAsync()).GetProperty("code").GetString().Should().Be("api_key_expired");

        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='INTEGRATION_APPLICATION' AND EntityId=@id AND Action IN ('ROTATE_API_KEY','REVOKE_API_KEY')",
            new { id = app.Id })).Should().Be(2);
    }

    // ------------------------------------------------------------------ subscriptions
    [Fact]
    public async Task Subscription_test_project_and_trial_events_are_delivered_signed_and_can_be_redelivered()
    {
        var (app, _) = await RegisterAsync(new[] { "trial.write", "events.write" });
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        const string url = "https://partner.example.vn/hooks/crm";

        var invalid = await admin.PostAsJsonAsync($"/api/v1/integration/applications/{app.Id}/subscriptions",
            new { name = "x", url = "http://insecure.example", eventTypes = new[] { "lead.deleted" } }, Json);
        var errs = (await SalesTestKit.ReadAsync(invalid, HttpStatusCode.BadRequest)).GetProperty("errors");
        errs.TryGetProperty("url", out _).Should().BeTrue();
        errs.TryGetProperty("eventTypes", out _).Should().BeTrue();

        var created = await SalesTestKit.PostAsync(admin, $"/api/v1/integration/applications/{app.Id}/subscriptions",
            new { name = "Đồng bộ trạng thái", url, eventTypes = new[] { "project.status_changed", "trial.status_changed" } });
        var secret = created.GetProperty("secret").GetString()!;
        var subId = created.GetProperty("subscription").GetProperty("id").GetInt64();
        secret.Should().StartWith("xws_");

        // test ping, signed with the subscription secret
        _f.Callbacks.Requests.Clear();
        _f.Callbacks.ResponseStatus = HttpStatusCode.OK;
        var ping = await SalesTestKit.PostAsync(admin, $"/api/v1/integration/applications/{app.Id}/subscriptions/{subId}/test");
        ping.GetProperty("status").GetString().Should().Be("SENT");
        var sentPing = _f.Callbacks.Requests.Should().ContainSingle().Subject;
        sentPing.Headers["X-XFlow-Event"].Should().Be("integration.ping");
        sentPing.Headers["X-XFlow-Subscription"].Should().Be(subId.ToString());
        RequestSigning.Verify(secret, sentPing.Headers["X-Timestamp"], "POST", "/hooks/crm", sentPing.Body, sentPing.Headers["X-Signature"], DateTimeOffset.UtcNow)
            .Should().BeTrue();

        // website trial request → trial REQUESTED → loop guard (originated from the same app)
        var client = _f.CreateClient();
        var trialRes = await client.PostSignedAsync(app, "/api/integration/v1/trial-requests", Lead("trial@abc.vn", "tenant-abc", 30));
        var trialBody = await SalesTestKit.ReadAsync(trialRes, HttpStatusCode.Created);
        var trialCode = trialBody.GetProperty("trialCode").GetString()!;
        var trialId = await _f.ScalarAsync<long>("SELECT Id FROM crm.ProductTrials WHERE Code=@trialCode", new { trialCode });
        await RunSyncHandlerAsync("trial.status_changed", trialId);
        (await _f.ScalarAsync<string>("SELECT Status FROM intg.IntegrationSyncLogs WHERE SubscriptionId=@subId AND EntityId=@trialId AND EventType='trial.status_changed'", new { subId, trialId }))
            .Should().Be("SKIPPED");

        // staff cancels it → delivered
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        await SalesTestKit.PostAsync(manager, $"/api/v1/trials/{trialId}/cancel", new { reason = "Khách không còn nhu cầu" });
        await RunSyncHandlerAsync("trial.status_changed", trialId);
        _f.Callbacks.Requests.Clear();
        await DeliverAsync();
        var trialSent = _f.Callbacks.Requests.Should().ContainSingle(r => r.Headers["X-XFlow-Event"] == "trial.status_changed").Subject;
        var payload = JsonDocument.Parse(trialSent.Body).RootElement;
        payload.GetProperty("status").GetString().Should().Be("trial_cancelled");
        payload.GetProperty("externalRef").GetString().Should().Be("tenant-abc");
        payload.GetProperty("data").GetProperty("trialCode").GetString().Should().Be(trialCode);
        Encoding(trialSent.Body).Should().NotContain("reason").And.NotContain("ownerUserId");

        // project of the same customer → delivered to the app the customer registered through
        var customerId = await _kit.InsertCustomerAsync("Công ty Dự Án " + Guid.NewGuid().ToString("N")[..6]);
        await _f.ExecAsync("UPDATE crm.Leads SET CustomerId=@customerId WHERE SourceApplicationId=@app", new { customerId, app = app.Id });
        var projectId = await _f.ScalarAsync<long>("INSERT INTO prj.Projects (Name, CustomerId, Status) OUTPUT INSERTED.Id VALUES (N'Triển khai HR', @customerId, 'GO_LIVE')",
            new { customerId });
        using (var scope = _f.Services.CreateScope())
        {
            var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().Single(h => h.Name == IntegrationSyncHandler.HandlerName);
            await handler.HandleAsync(new DomainEventEnvelope(9_000_001, "project.status_changed", "PROJECT", projectId,
                JsonSerializer.Serialize(new { from = "UAT", to = "GO_LIVE" }), null, null, null, 0, DateTime.UtcNow), CancellationToken.None);
        }
        _f.Callbacks.Requests.Clear();
        await DeliverAsync();
        var projSent = _f.Callbacks.Requests.Should().ContainSingle(r => r.Headers["X-XFlow-Event"] == "project.status_changed").Subject;
        var projPayload = JsonDocument.Parse(projSent.Body).RootElement;
        projPayload.GetProperty("status").GetString().Should().Be("project_go_live");
        projPayload.GetProperty("externalRef").GetString().Should().Be("tenant-abc");

        // delivery log filter + redelivery of a SENT delivery keeps the original
        var logs = await SalesTestKit.GetAsync(admin, $"/api/v1/integration/sync-logs?subscriptionId={subId}&status=SENT");
        var projLog = logs.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("eventType").GetString() == "project.status_changed");
        var origId = projLog.GetProperty("id").GetInt64();
        _f.Callbacks.Requests.Clear();
        var re = await SalesTestKit.PostAsync(admin, $"/api/v1/integration/sync-logs/{origId}/redeliver");
        re.GetProperty("redeliveryOfId").GetInt64().Should().Be(origId);
        re.GetProperty("status").GetString().Should().Be("SENT");
        _f.Callbacks.Requests.Should().ContainSingle();
        (await _f.ScalarAsync<string>("SELECT Status FROM intg.IntegrationSyncLogs WHERE Id=@origId", new { origId })).Should().Be("SENT");

        // disabled subscription receives nothing new
        var sub = (await SalesTestKit.GetAsync(admin, $"/api/v1/integration/applications/{app.Id}/subscriptions")).EnumerateArray().Single();
        await SalesTestKit.PutAsync(admin, $"/api/v1/integration/applications/{app.Id}/subscriptions/{subId}", new
        {
            name = "Đồng bộ trạng thái", url, eventTypes = new[] { "project.status_changed" }, isActive = false, rowVersion = sub.GetProperty("rowVersion").GetString()
        });
        (await admin.PostAsync($"/api/v1/integration/applications/{app.Id}/subscriptions/{subId}/test", null)).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    private static string Encoding(byte[] b) => System.Text.Encoding.UTF8.GetString(b);

    // ------------------------------------------------------------------ trials
    [Fact]
    public async Task Website_trial_is_created_activated_by_event_visible_in_scope_and_expires()
    {
        var (app, _) = await RegisterAsync(new[] { "trial.write", "events.write", "customer.read" });
        var client = _f.CreateClient();
        var res = await client.PostSignedAsync(app, "/api/integration/v1/trial-requests", Lead("expire@abc.vn", "tenant-exp", 7));
        var trialCode = (await SalesTestKit.ReadAsync(res, HttpStatusCode.Created)).GetProperty("trialCode").GetString()!;
        var trial = (await _f.OpenAsync()).QuerySingle("SELECT Id, LeadId, Status, DurationDays, ProductLine FROM crm.ProductTrials WHERE Code=@trialCode", new { trialCode });
        ((string)trial.Status).Should().Be("REQUESTED");
        ((int)trial.DurationDays).Should().Be(7);
        ((string)trial.ProductLine).Should().Be("HRONLINE");
        long trialId = trial.Id, leadId = trial.LeadId;

        var badDays = await client.PostSignedAsync(app, "/api/integration/v1/trial-requests", Lead("x@abc.vn", trialDays: 400));
        (await SalesTestKit.ReadAsync(badDays, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("trialDays", out _).Should().BeTrue();

        // trial.activated website event → ACTIVE
        var evt = await client.PostSignedAsync(app, "/api/integration/v1/webhook/events", new
        {
            eventId = Guid.NewGuid().ToString(), eventType = "trial.activated", occurredAt = DateTimeOffset.UtcNow,
            data = new { externalRef = "tenant-exp", instanceUrl = "https://abc.hronline.vn" }
        });
        evt.StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var dto = await SalesTestKit.GetAsync(manager, $"/api/v1/trials/{trialId}");
        dto.GetProperty("status").GetString().Should().Be("ACTIVE");
        dto.GetProperty("instanceRef").GetString().Should().Be("https://abc.hronline.vn");
        var today = VietnamTime.Today(DateTime.UtcNow);
        dto.GetProperty("endDate").GetDateTime().Date.Should().Be(today.AddDays(6));
        (await SalesTestKit.GetAsync(manager, $"/api/v1/trials?leadId={leadId}")).GetProperty("total").GetInt32().Should().Be(1);

        // the website can read the sync-safe status
        var status = await SalesTestKit.ReadAsync(await GetSignedAsync(client, app, "/api/integration/v1/customers/status", "?externalRef=tenant-exp"));
        status.GetProperty("trials").EnumerateArray().Single().GetProperty("status").GetString().Should().Be("trial_active");
        status.GetRawText().Should().NotContain("owner").And.NotContain("score");
        (await GetSignedAsync(client, app, "/api/integration/v1/customers/status", "?externalRef=unknown-ref")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // OWN-scope staff who does not own the lead cannot see it; no trials.manage → 403
        var (_, staff) = await _f.LoginAsAsync("SALES_STAFF");
        (await staff.GetAsync($"/api/v1/trials/{trialId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (_, consultant) = await _f.LoginAsAsync("CONSULTANT");
        (await consultant.PostAsJsonAsync($"/api/v1/trials/{trialId}/extend", new { endDate = today.AddDays(30) }, Json)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // validation + business rules
        (await manager.PostAsJsonAsync($"/api/v1/trials/{trialId}/extend", new { endDate = today.AddDays(1) }, Json)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var act = await manager.PostAsJsonAsync($"/api/v1/trials/{trialId}/activate", new { }, Json);
        (await SalesTestKit.ReadAsync(act, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("trial_invalid_transition");
        (await manager.PostAsJsonAsync($"/api/v1/trials/{trialId}/cancel", new { reason = "" }, Json)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // expiry job
        await _f.ExecAsync("UPDATE crm.ProductTrials SET StartDate = DATEADD(DAY,-10,StartDate), EndDate = DATEADD(DAY,-8,EndDate) WHERE Id=@trialId", new { trialId });
        using (var scope = _f.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<TrialService>().ExpireDueAsync()).Should().BeGreaterThan(0);
        (await SalesTestKit.GetAsync(manager, $"/api/v1/trials/{trialId}")).GetProperty("status").GetString().Should().Be("EXPIRED");

        // extend an expired trial → ACTIVE again with an "extended" event
        var ext = await SalesTestKit.PostAsync(manager, $"/api/v1/trials/{trialId}/extend", new { endDate = today.AddDays(14), reason = "Khách cần thêm thời gian" });
        ext.GetProperty("status").GetString().Should().Be("ACTIVE");
        (await _kit.LastEventPayloadAsync("trial.status_changed", "TRIAL", trialId)).Should().Contain("extended");
    }

    [Fact]
    public async Task Staff_create_trial_for_customer_and_convert_to_contract_of_the_same_customer()
    {
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty Dùng Thử " + Guid.NewGuid().ToString("N")[..6], ownerUserId: staffId);
        var otherCustomer = await _kit.InsertCustomerAsync("Công ty Khác " + Guid.NewGuid().ToString("N")[..6]);
        var productId = await _kit.ProductIdAsync("XFLOW-PLATFORM");

        (await staff.PostAsJsonAsync("/api/v1/trials", new { customerId = otherCustomer, productId }, Json)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await staff.PostAsJsonAsync("/api/v1/trials", new { customerId }, Json)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var created = await SalesTestKit.PostAsync(staff, "/api/v1/trials", new { customerId, productId, durationDays = 10, notes = "Demo nội bộ" });
        var trialId = created.GetProperty("id").GetInt64();
        created.GetProperty("status").GetString().Should().Be("REQUESTED");
        var started = await SalesTestKit.PostAsync(staff, $"/api/v1/trials/{trialId}/activate", new { });
        started.GetProperty("daysRemaining").GetInt32().Should().Be(9);
        (await SalesTestKit.GetAsync(staff, $"/api/v1/trials?customerId={customerId}")).GetProperty("items").GetArrayLength().Should().Be(1);

        var (otherContract, _, _, _) = await _kit.SignedContractAsync(staff, manager, await _kit.InsertCustomerAsync("KH HĐ khác", ownerUserId: staffId));
        var mismatch = await staff.PostAsJsonAsync($"/api/v1/trials/{trialId}/convert", new { contractId = otherContract }, Json);
        (await SalesTestKit.ReadAsync(mismatch, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("trial_contract_mismatch");
        var (contractId, contractCode, _, _) = await _kit.SignedContractAsync(staff, manager, customerId);
        var converted = await SalesTestKit.PostAsync(staff, $"/api/v1/trials/{trialId}/convert", new { contractId });
        converted.GetProperty("status").GetString().Should().Be("CONVERTED");
        converted.GetProperty("convertedContractCode").GetString().Should().Be(contractCode);
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE EntityType='TRIAL' AND EntityId=@trialId", new { trialId })).Should().Be(3);
    }

    // ------------------------------------------------------------------ licences
    [Fact]
    public async Task Licence_keys_are_issued_for_signed_contracts_and_activated_by_the_website()
    {
        var (app, _) = await RegisterAsync(new[] { "license.activate", "license.read" });
        var (other, _) = await RegisterAsync(new[] { "license.activate" });
        var (staffId, staff) = await _f.LoginAsAsync("SALES_STAFF");
        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerId = await _kit.InsertCustomerAsync("Công ty Bản Quyền " + Guid.NewGuid().ToString("N")[..6], ownerUserId: staffId);
        var productId = await _kit.ProductIdAsync("XFLOW-PLATFORM");

        // not signed yet
        var draftId = await _f.ScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, OwnerUserId) OUTPUT INSERTED.Id
VALUES (@customerId, N'HĐ nháp', 'DRAFT', @staffId)", new { customerId, staffId });
        var notSigned = await manager.PostAsJsonAsync("/api/v1/licenses", new { contractId = draftId, productId }, Json);
        (await SalesTestKit.ReadAsync(notSigned, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("license_contract_not_signed");

        var (contractId, _, _, _) = await _kit.SignedContractAsync(staff, manager, customerId);
        (await staff.PostAsJsonAsync("/api/v1/licenses", new { contractId, productId }, Json)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "no licenses.manage");
        var issued = await SalesTestKit.PostAsync(manager, "/api/v1/licenses", new { contractId, productId, applicationId = app.Id, notes = "Máy chủ chính" });
        var key = issued.GetProperty("activationKey").GetString()!;
        var licId = issued.GetProperty("license").GetProperty("id").GetInt64();
        key.Should().MatchRegex("^XFL(-[A-Z0-9]{5}){4}$");
        issued.GetProperty("license").GetProperty("status").GetString().Should().Be("ISSUED");
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM sales.LicenseActivations WHERE KeyEnc LIKE '%' + @key + '%'", new { key })).Should().Be(0, "key stored encrypted");

        // staff (contracts.view, own customer) sees it on the contract; reveal needs licenses.manage
        (await SalesTestKit.GetAsync(staff, $"/api/v1/licenses?contractId={contractId}")).GetArrayLength().Should().Be(1);
        (await staff.PostAsync($"/api/v1/licenses/{licId}/reveal", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SalesTestKit.PostAsync(manager, $"/api/v1/licenses/{licId}/reveal")).GetProperty("activationKey").GetString().Should().Be(key);
        var (_, outsider) = await _f.LoginAsAsync("SALES_STAFF");
        (await outsider.GetAsync($"/api/v1/licenses/{licId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var client = _f.CreateClient();
        // bound to `app`: another application cannot see it
        (await client.PostSignedAsync(other, "/api/integration/v1/licenses/activate", new { activationKey = key, instanceId = "srv-1" })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        var activated = await SalesTestKit.ReadAsync(await client.PostSignedAsync(app, "/api/integration/v1/licenses/activate",
            new { activationKey = key.ToLowerInvariant(), instanceId = "srv-1", domain = "erp.khachhang.vn" }));
        activated.GetProperty("status").GetString().Should().Be("license_active");
        activated.GetProperty("domain").GetString().Should().Be("erp.khachhang.vn");
        // idempotent for the same instance; refused for another one
        (await client.PostSignedAsync(app, "/api/integration/v1/licenses/activate", new { activationKey = key, instanceId = "srv-1" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var second = await client.PostSignedAsync(app, "/api/integration/v1/licenses/activate", new { activationKey = key, instanceId = "srv-2" });
        (await SalesTestKit.ReadAsync(second, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("license_already_activated");
        (await client.PostSignedAsync(app, "/api/integration/v1/licenses/activate", new { instanceId = "srv-1", domain = "bad domain" })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        var verify = await SalesTestKit.ReadAsync(await client.PostSignedAsync(app, "/api/integration/v1/licenses/verify", new { activationKey = key, instanceId = "srv-1" }));
        verify.GetProperty("valid").GetBoolean().Should().BeTrue();
        // the activation key never reaches the request log in clear text
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationRequests WHERE PayloadJson LIKE '%' + @key + '%'", new { key })).Should().Be(0);
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationRequests WHERE ApplicationId=@id AND Endpoint='licenses/activate'", new { id = app.Id }))
            .Should().BeGreaterThanOrEqualTo(3);

        // suspend → verify invalid, activation refused; reinstate → active again on the bound instance
        (await manager.PostAsJsonAsync($"/api/v1/licenses/{licId}/suspend", new { reason = "" }, Json)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await SalesTestKit.PostAsync(manager, $"/api/v1/licenses/{licId}/suspend", new { reason = "Quá hạn thanh toán" });
        (await SalesTestKit.ReadAsync(await client.PostSignedAsync(app, "/api/integration/v1/licenses/verify", new { activationKey = key, instanceId = "srv-1" })))
            .GetProperty("valid").GetBoolean().Should().BeFalse();
        var refused = await client.PostSignedAsync(app, "/api/integration/v1/licenses/activate", new { activationKey = key, instanceId = "srv-1" });
        (await SalesTestKit.ReadAsync(refused, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("license_not_active");
        (await SalesTestKit.PostAsync(manager, $"/api/v1/licenses/{licId}/reinstate")).GetProperty("status").GetString().Should().Be("ACTIVE");

        // reset binding → can be activated on a new server
        var reset = await SalesTestKit.PostAsync(manager, $"/api/v1/licenses/{licId}/reset", new { reason = "Chuyển máy chủ" });
        reset.GetProperty("status").GetString().Should().Be("ISSUED");
        reset.GetProperty("instanceId").ValueKind.Should().Be(JsonValueKind.Null);
        (await client.PostSignedAsync(app, "/api/integration/v1/licenses/activate", new { activationKey = key, instanceId = "srv-2" })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _kit.EventCountAsync("license.status_changed", "LICENSE_ACTIVATION", licId)).Should().Be(6);
        var origins = await (await _f.OpenAsync()).QueryAsync<long?>(
            "SELECT OriginApplicationId FROM wf.DomainEvents WHERE EventType='license.status_changed' AND EntityId=@licId AND PayloadJson LIKE '%\"to\":\"ACTIVE\"%' ORDER BY Id",
            new { licId });
        origins.First().Should().Be(app.Id, "website activation carries the loop-guard origin");

        // revoke is final; expiry job
        await SalesTestKit.PostAsync(manager, $"/api/v1/licenses/{licId}/revoke", new { reason = "Thanh lý hợp đồng" });
        (await manager.PostAsJsonAsync($"/api/v1/licenses/{licId}/revoke", new { reason = "lại" }, Json)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var second2 = await SalesTestKit.PostAsync(manager, "/api/v1/licenses", new { contractId, productId, expiresAt = VietnamTime.Today(DateTime.UtcNow).AddDays(5) });
        var lic2 = second2.GetProperty("license").GetProperty("id").GetInt64();
        await _f.ExecAsync("UPDATE sales.LicenseActivations SET ExpiresAt = DATEADD(DAY,-1,CAST(SYSUTCDATETIME() AS DATE)) WHERE Id=@lic2", new { lic2 });
        using (var scope = _f.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<LicenseActivationService>().ExpireDueAsync()).Should().BeGreaterThan(0);
        (await SalesTestKit.GetAsync(manager, $"/api/v1/licenses/{lic2}")).GetProperty("status").GetString().Should().Be("EXPIRED");
    }
}
