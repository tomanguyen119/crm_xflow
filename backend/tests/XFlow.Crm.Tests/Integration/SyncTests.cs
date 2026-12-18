using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Tests.Integration;

public class SyncTests : IClassFixture<IntegrationApiFactory>, IAsyncLifetime
{
    private const string CallbackUrl = "https://hooks.xflow.example/crm/callback";
    private readonly IntegrationApiFactory _f;
    private long _appId;
    private string _callbackSecret = null!;
    public SyncTests(IntegrationApiFactory f) => _f = f;

    public async Task InitializeAsync()
    {
        if (_appId != 0) return;
        _appId = await _f.AppIdAsync("xflow");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var app = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/integration/applications/{_appId}");
        var put = await admin.PutAsJsonAsync($"/api/v1/integration/applications/{_appId}", new
        {
            name = app.GetProperty("name").GetString(), website = "https://xflow.vn", productLine = "XFLOW", requireSignature = true,
            rateLimitPerMinute = 120, callbackUrl = CallbackUrl, syncEnabled = true, isActive = true,
            rowVersion = app.GetProperty("rowVersion").GetString()
        });
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var secret = await admin.PostAsync($"/api/v1/integration/applications/{_appId}/rotate-callback-secret", null);
        _callbackSecret = (await secret.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("callbackSecret").GetString()!;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(long LeadId, string ExternalRef)> CreateWebsiteLeadAsync(long? appId = null)
    {
        var externalRef = "ext-" + Guid.NewGuid().ToString("N")[..10];
        var id = await _f.ScalarAsync<long>(@"INSERT INTO crm.Leads (FullName, Phone, RequestType, SourceChannel, SourceApplicationId, SourceWebsite, ProductLine, ExternalRef)
OUTPUT INSERTED.Id VALUES (N'Phạm Thu', '0911111111', 'DEMO', 'WEBSITE', @app, 'xflow', 'XFLOW', @externalRef)", new { app = appId ?? _appId, externalRef });
        return (id, externalRef);
    }

    private static long _eventSeq = 1_000_000;
    private static DomainEventEnvelope Envelope(string type, string entityType, long entityId, object? payload = null, long? origin = null) =>
        new(Interlocked.Increment(ref _eventSeq), type, entityType, entityId, payload is null ? null : JsonSerializer.Serialize(payload), null, origin,
            null, 0, DateTime.UtcNow);

    private async Task HandleAsync(DomainEventEnvelope evt)
    {
        using var scope = _f.Services.CreateScope();
        var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().Single(h => h.Name == "integration-sync");
        handler.CanHandle(evt.EventType).Should().BeTrue();
        await handler.HandleAsync(evt, CancellationToken.None);
    }

    private async Task<int> DeliverAsync()
    {
        using var scope = _f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SyncDeliveryService>().DeliverDueAsync();
    }

    [Fact]
    public async Task Lead_status_change_is_queued_once_and_delivered_signed()
    {
        var (leadId, externalRef) = await CreateWebsiteLeadAsync();
        var evt = Envelope("lead.status_changed", "LEAD", leadId, new { oldStatus = "NEW", newStatus = "CONTACTED" });
        await HandleAsync(evt);
        await HandleAsync(evt); // redelivery of the same event is idempotent

        await using var c = await _f.OpenAsync();
        var logs = (await c.QueryAsync("SELECT * FROM intg.IntegrationSyncLogs WHERE EntityId=@leadId AND EventType='lead.status_changed'", new { leadId })).ToList();
        logs.Should().HaveCount(1);
        ((string)logs[0].Status).Should().Be("PENDING");
        string payload = logs[0].PayloadJson;
        payload.Should().Contain("\"status\":\"contacted\"").And.Contain(externalRef).And.NotContain("ownerUserId").And.NotContain("score");

        _f.Callbacks.Requests.Clear();
        _f.Callbacks.ResponseStatus = HttpStatusCode.OK;
        (await DeliverAsync()).Should().BeGreaterThan(0);

        var deliveryId = ((long)logs[0].Id).ToString();
        var sent = _f.Callbacks.Requests.Should().ContainSingle(r => r.Headers["X-XFlow-Delivery"] == deliveryId).Subject;
        sent.Uri.ToString().Should().Be(CallbackUrl);
        sent.Headers["X-XFlow-Event"].Should().Be("lead.status_changed");
        sent.Headers["X-XFlow-Origin"].Should().Be("crm");
        RequestSigning.Verify(_callbackSecret, sent.Headers["X-Timestamp"], "POST", "/crm/callback", sent.Body, sent.Headers["X-Signature"], DateTimeOffset.UtcNow)
            .Should().BeTrue();
        var body = JsonDocument.Parse(sent.Body).RootElement;
        body.GetProperty("externalRef").GetString().Should().Be(externalRef);
        body.GetProperty("event").GetString().Should().Be("lead.status_changed");

        (await c.ExecuteScalarAsync<string>("SELECT Status FROM intg.IntegrationSyncLogs WHERE Id=@id", new { id = (long)logs[0].Id })).Should().Be("SENT");
    }

    [Fact]
    public async Task Loop_guard_skips_changes_originating_from_the_same_application()
    {
        var (leadId, _) = await CreateWebsiteLeadAsync();
        await HandleAsync(Envelope("lead.status_changed", "LEAD", leadId, new { newStatus = "QUALIFIED" }, origin: _appId));
        var row = await _f.ScalarAsync<string>("SELECT Status FROM intg.IntegrationSyncLogs WHERE EntityId=@leadId AND EventType='lead.status_changed'", new { leadId });
        row.Should().Be("SKIPPED");

        _f.Callbacks.Requests.Clear();
        await DeliverAsync();
        _f.Callbacks.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Events_are_not_synced_when_application_sync_is_disabled_or_event_not_selected()
    {
        var otherApp = await _f.AppIdAsync("landcore"); // seeded with SyncEnabled = 0
        var (leadId, _) = await CreateWebsiteLeadAsync(otherApp);
        await HandleAsync(Envelope("lead.converted", "LEAD", leadId));
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationSyncLogs WHERE EntityId=@leadId", new { leadId })).Should().Be(0);

        await _f.ExecAsync("UPDATE intg.IntegrationApplications SET SyncEnabled=1, CallbackUrl=@cb, SyncEventsCsv='contract.signed' WHERE Id=@otherApp",
            new { cb = CallbackUrl, otherApp });
        await HandleAsync(Envelope("lead.converted", "LEAD", leadId));
        (await _f.ScalarAsync<int>("SELECT COUNT(*) FROM intg.IntegrationSyncLogs WHERE EntityId=@leadId", new { leadId })).Should().Be(0);
    }

    [Fact]
    public async Task Opportunity_contract_and_payment_events_resolve_the_source_lead()
    {
        var (leadId, externalRef) = await CreateWebsiteLeadAsync();
        var customerId = await _f.ScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName) OUTPUT INSERTED.Id VALUES (N'Công ty Phạm Thu', 'pham thu')");
        await _f.ExecAsync("UPDATE crm.Leads SET CustomerId=@customerId WHERE Id=@leadId", new { customerId, leadId });
        var oppId = await _f.ScalarAsync<long>("INSERT INTO crm.Opportunities (Name, CustomerId, LeadId, Stage) OUTPUT INSERTED.Id VALUES (N'xFlow cho Phạm Thu', @customerId, @leadId, 'DEMO')",
            new { customerId, leadId });
        // contract without opportunity link → falls back to the customer's website lead
        var contractId = await _f.ScalarAsync<long>("INSERT INTO sales.Contracts (CustomerId, Title, TotalAmount) OUTPUT INSERTED.Id VALUES (@customerId, N'HĐ xFlow', 150000000)",
            new { customerId });
        var paymentId = await _f.ScalarAsync<long>(@"INSERT INTO sales.Payments (ContractId, CustomerId, Amount, PaidAt, Status)
OUTPUT INSERTED.Id VALUES (@contractId, @customerId, 50000000, SYSUTCDATETIME(), 'CONFIRMED')", new { contractId, customerId });

        await HandleAsync(Envelope("opportunity.stage_changed", "OPPORTUNITY", oppId, new { oldStage = "CONSULTED", newStage = "DEMO" }));
        await HandleAsync(Envelope("contract.signed", "CONTRACT", contractId));
        await HandleAsync(Envelope("payment.confirmed", "PAYMENT", paymentId));

        await using var c = await _f.OpenAsync();
        var rows = (await c.QueryAsync<(string EventType, string PayloadJson)>(
            "SELECT EventType, PayloadJson FROM intg.IntegrationSyncLogs WHERE ExternalRef=@externalRef ORDER BY Id", new { externalRef })).ToList();
        rows.Select(r => r.EventType).Should().Equal("opportunity.stage_changed", "contract.signed", "payment.confirmed");
        rows[0].PayloadJson.Should().Contain("\"status\":\"demo\"");
        rows[1].PayloadJson.Should().Contain("\"status\":\"contract_signed\"").And.NotContain("150000000");
        rows[2].PayloadJson.Should().Contain("\"status\":\"payment_confirmed\"").And.NotContain("50000000");
    }

    [Fact]
    public async Task Failed_delivery_backs_off_exponentially_and_becomes_dead_after_max_attempts()
    {
        var (leadId, _) = await CreateWebsiteLeadAsync();
        await HandleAsync(Envelope("lead.status_changed", "LEAD", leadId, new { newStatus = "NURTURING" }));
        var id = await _f.ScalarAsync<long>("SELECT Id FROM intg.IntegrationSyncLogs WHERE EntityId=@leadId AND EventType='lead.status_changed'", new { leadId });
        _f.Callbacks.ResponseStatus = HttpStatusCode.InternalServerError;
        try
        {
            var before = DateTime.UtcNow;
            await DeliverAsync();
            await using var c = await _f.OpenAsync();
            var row = await c.QuerySingleAsync("SELECT Status, Attempts, NextAttemptAt, ResponseStatus FROM intg.IntegrationSyncLogs WHERE Id=@id", new { id });
            ((string)row.Status).Should().Be("FAILED");
            ((int)row.Attempts).Should().Be(1);
            ((int)row.ResponseStatus).Should().Be(500);
            ((DateTime)row.NextAttemptAt).Should().BeCloseTo(before.AddMinutes(1), TimeSpan.FromSeconds(30));

            await DeliverAsync(); // not due yet → untouched
            (await c.ExecuteScalarAsync<int>("SELECT Attempts FROM intg.IntegrationSyncLogs WHERE Id=@id", new { id })).Should().Be(1);

            await c.ExecuteAsync("UPDATE intg.IntegrationSyncLogs SET NextAttemptAt = DATEADD(SECOND,-1,SYSUTCDATETIME()) WHERE Id=@id", new { id });
            before = DateTime.UtcNow;
            await DeliverAsync();
            row = await c.QuerySingleAsync("SELECT Status, Attempts, NextAttemptAt FROM intg.IntegrationSyncLogs WHERE Id=@id", new { id });
            ((int)row.Attempts).Should().Be(2);
            ((DateTime)row.NextAttemptAt).Should().BeCloseTo(before.AddMinutes(5), TimeSpan.FromSeconds(30));

            await c.ExecuteAsync("UPDATE intg.IntegrationSyncLogs SET Attempts = 7, NextAttemptAt = DATEADD(SECOND,-1,SYSUTCDATETIME()) WHERE Id=@id", new { id });
            await DeliverAsync();
            (await c.ExecuteScalarAsync<string>("SELECT Status FROM intg.IntegrationSyncLogs WHERE Id=@id", new { id })).Should().Be("DEAD");

            // Admin retry re-queues a DEAD delivery with a fresh attempt budget
            _f.Callbacks.ResponseStatus = HttpStatusCode.NoContent;
            var (_, admin) = await _f.LoginAsAsync("ADMIN");
            var retry = await admin.PostAsync($"/api/v1/integration/sync-logs/{id}/retry", null);
            retry.StatusCode.Should().Be(HttpStatusCode.OK);
            (await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString().Should().Be("PENDING");
            await DeliverAsync();
            (await c.ExecuteScalarAsync<string>("SELECT Status FROM intg.IntegrationSyncLogs WHERE Id=@id", new { id })).Should().Be("SENT");
            (await admin.PostAsync($"/api/v1/integration/sync-logs/{id}/retry", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

            var list = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/integration/sync-logs?applicationId={_appId}&status=SENT");
            list.GetProperty("total").GetInt32().Should().BeGreaterThan(0);
        }
        finally { _f.Callbacks.ResponseStatus = HttpStatusCode.OK; }
    }

    [Fact]
    public void Handler_ignores_unrelated_events()
    {
        using var scope = _f.Services.CreateScope();
        var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().Single(h => h.Name == "integration-sync");
        handler.CanHandle("website.event_received").Should().BeFalse();
        handler.CanHandle("lead.created").Should().BeFalse();
        handler.CanHandle("contract.deployment_ready").Should().BeTrue();
    }
}
