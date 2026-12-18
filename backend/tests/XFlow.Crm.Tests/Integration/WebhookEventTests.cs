using System.Net;
using Dapper;
using FluentAssertions;

namespace XFlow.Crm.Tests.Integration;

public class WebhookEventTests : IClassFixture<IntegrationApiFactory>, IAsyncLifetime
{
    private readonly IntegrationApiFactory _f;
    private AppCredentials _app = null!;
    public WebhookEventTests(IntegrationApiFactory f) => _f = f;

    public async Task InitializeAsync() => _app ??= await _f.ProvisionAsync("conbase");
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Known_event_links_lead_writes_activity_and_publishes_event_once()
    {
        var client = _f.CreateClient();
        var email = $"trial.{Guid.NewGuid():N}@xaydung.vn";
        var lead = await client.PostSignedAsync(_app, "/api/integration/v1/trial-requests", new { fullName = "Lê Minh", email });
        lead.StatusCode.Should().Be(HttpStatusCode.Created);
        var leadCode = (await lead.JsonAsync()).GetProperty("leadCode").GetString();
        var leadId = await _f.ScalarAsync<long>("SELECT Id FROM crm.Leads WHERE Code=@leadCode", new { leadCode });

        var eventId = "evt-" + Guid.NewGuid().ToString("N");
        var evt = new { eventId, eventType = "trial.activated", occurredAt = "2026-12-01T08:30:00+07:00", data = new { email = email.ToUpperInvariant(), plan = "TRIAL_14D", apiToken = "zzz" } };
        var res = await client.PostSignedAsync(_app, "/api/integration/v1/webhook/events", evt);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await res.JsonAsync();
        json.GetProperty("status").GetString().Should().Be("processed");
        json.GetProperty("duplicate").GetBoolean().Should().BeFalse();

        await using var c = await _f.OpenAsync();
        var row = await c.QuerySingleAsync("SELECT * FROM intg.WebhookEvents WHERE ApplicationId=@app AND EventId=@eventId", new { app = _app.Id, eventId });
        ((string)row.Status).Should().Be("PROCESSED");
        ((long)row.LeadId).Should().Be(leadId);
        ((string)row.PayloadJson).Should().NotContain("zzz");
        ((DateTime)row.OccurredAt).Should().Be(new DateTime(2026, 12, 1, 1, 30, 0));

        var activity = await c.QuerySingleAsync("SELECT * FROM crm.Activities WHERE EntityType='LEAD' AND EntityId=@leadId", new { leadId });
        ((string)activity.ActivityType).Should().Be("SYSTEM");
        ((string)activity.Subject).Should().Contain("trial.activated");

        var domainEvent = await c.QuerySingleAsync("SELECT * FROM wf.DomainEvents WHERE EventType='website.event_received' AND EntityType='LEAD' AND EntityId=@leadId", new { leadId });
        ((long)domainEvent.OriginApplicationId).Should().Be(_app.Id);
        ((string)domainEvent.EntityType).Should().Be("LEAD");

        var audit = await c.QuerySingleAsync("SELECT ActorType, ActorName FROM core.AuditLogs WHERE Action='WEBHOOK_EVENT_RECEIVED' AND EntityId=@id", new { id = (long)row.Id });
        ((string)audit.ActorType).Should().Be("INTEGRATION");
        ((string)audit.ActorName).Should().Be("conbase");

        // Same eventId again (new Idempotency-Key, e.g. website retry after timeout) → duplicate, nothing new
        var again = await client.PostSignedAsync(_app, "/api/integration/v1/webhook/events", evt);
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await again.JsonAsync()).GetProperty("duplicate").GetBoolean().Should().BeTrue();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM intg.WebhookEvents WHERE EventId=@eventId", new { eventId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Activities WHERE EntityId=@leadId AND EntityType='LEAD'", new { leadId })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM wf.DomainEvents WHERE EventType='website.event_received' AND EntityType='LEAD' AND EntityId=@leadId", new { leadId })).Should().Be(1);
    }

    [Fact]
    public async Task Without_idempotency_header_the_event_id_is_the_idempotency_key()
    {
        var client = _f.CreateClient();
        var body = $"{{\"eventId\":\"evt-{Guid.NewGuid():N}\",\"eventType\":\"account.created\",\"data\":{{\"phone\":\"0999999999\"}}}}";
        var first = await client.SendAsync(_app, HttpMethod.Post, "/api/integration/v1/webhook/events", body);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var second = await client.SendAsync(_app, HttpMethod.Post, "/api/integration/v1/webhook/events", body);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        (await second.JsonAsync()).GetProperty("idempotentReplay").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Unknown_event_type_is_stored_as_ignored()
    {
        var eventId = "evt-" + Guid.NewGuid().ToString("N");
        var res = await _f.CreateClient().PostSignedAsync(_app, "/api/integration/v1/webhook/events",
            new { eventId, eventType = "page.viewed", data = new { url = "https://conbase.vn" } });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        (await res.JsonAsync()).GetProperty("status").GetString().Should().Be("ignored");
        (await _f.ScalarAsync<string>("SELECT Status FROM intg.WebhookEvents WHERE EventId=@eventId", new { eventId })).Should().Be("IGNORED");
    }

    [Fact]
    public async Task Invalid_event_returns_400()
    {
        var res = await _f.CreateClient().PostSignedAsync(_app, "/api/integration/v1/webhook/events", new { eventType = "trial.activated", data = "x" });
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await res.JsonAsync()).GetProperty("errors");
        errors.TryGetProperty("eventId", out _).Should().BeTrue();
        errors.TryGetProperty("data", out _).Should().BeTrue();
    }
}
