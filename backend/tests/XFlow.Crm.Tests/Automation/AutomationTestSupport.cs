using System.Collections.Concurrent;
using System.Data;
using System.Net;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Automation;

/// <summary>Records emails instead of sending them.</summary>
public sealed class StubEmailProvider : IEmailProvider
{
    public ConcurrentQueue<EmailEnvelope> Sent { get; } = new();
    public Task<ProviderSendResult> SendAsync(EmailEnvelope email, CancellationToken ct = default)
    {
        Sent.Enqueue(email);
        return Task.FromResult(new ProviderSendResult("STUB_EMAIL", Guid.NewGuid().ToString("N")));
    }
}

public sealed class StubZaloProvider : IZaloProvider
{
    public ConcurrentQueue<ZaloEnvelope> Sent { get; } = new();
    public Task<ProviderSendResult> SendAsync(ZaloEnvelope message, CancellationToken ct = default)
    {
        Sent.Enqueue(message);
        return Task.FromResult(new ProviderSendResult("STUB_ZALO", Guid.NewGuid().ToString("N")));
    }
}

public sealed class StubSmsProvider : ISmsProvider
{
    public ConcurrentQueue<SmsEnvelope> Sent { get; } = new();
    public int? DailyLimit { get; set; }
    public Task<int?> GetDailyLimitAsync(CancellationToken ct = default) => Task.FromResult(DailyLimit);
    public Task<ProviderSendResult> SendAsync(SmsEnvelope message, CancellationToken ct = default)
    {
        Sent.Enqueue(message);
        return Task.FromResult(new ProviderSendResult("STUB_SMS", Guid.NewGuid().ToString("N")));
    }
}

public sealed class StubAiTextGenerator : IAiTextGenerator
{
    public Task<AiTextResult> GenerateAsync(AiTextRequest request, CancellationToken ct = default) =>
        Task.FromResult(new AiTextResult("AI: " + request.Prompt, "stub-model", 1, 1));
}

/// <summary>Test implementation of the CRM module's ITaskWriter (idempotent by SourceKey).</summary>
public sealed class TestTaskWriter : ITaskWriter
{
    public async Task<long> CreateAsync(IDbConnection conn, IDbTransaction? tx, CreateTaskCommand cmd, CancellationToken ct = default)
    {
        if (cmd.SourceKey is not null)
        {
            var existing = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT Id FROM crm.Tasks WHERE SourceKey=@SourceKey", new { cmd.SourceKey }, tx, cancellationToken: ct));
            if (existing is not null) return existing.Value;
        }
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Tasks (Title, Description, TaskType, EntityType, EntityId, AssigneeUserId, DueAt, Priority, SourceKey)
OUTPUT INSERTED.Id VALUES (@Title, @Description, @TaskType, @EntityType, @EntityId, @AssigneeUserId, @DueAt, @Priority, @SourceKey)", cmd, tx, cancellationToken: ct));
    }
}

public sealed class TestNotificationWriter : INotificationWriter
{
    public Task<long> NotifyAsync(IDbConnection conn, IDbTransaction? tx, long userId, string type, string title, string? body = null, string? link = null,
        string? entityType = null, long? entityId = null, CancellationToken ct = default) =>
        conn.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO core.Notifications (UserId, Type, Title, Body, Link, EntityType, EntityId)
OUTPUT INSERTED.Id VALUES (@userId, @type, @title, @body, @link, @entityType, @entityId)", new { userId, type, title, body, link, entityType, entityId }, tx, cancellationToken: ct));
}

/// <summary>Webhook endpoint stub: returns the queued status codes in order (then 200) and records requests.</summary>
public sealed class StubWebhookHandler : HttpMessageHandler
{
    public ConcurrentQueue<HttpStatusCode> Responses { get; } = new();
    public ConcurrentQueue<(HttpRequestMessage Request, byte[] Body)> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Enqueue((request, await request.Content!.ReadAsByteArrayAsync(ct)));
        return new HttpResponseMessage(Responses.TryDequeue(out var s) ? s : HttpStatusCode.OK);
    }
}

/// <summary>Second event consumer used to test dispatcher retries: fails when the payload contains "fail":true.</summary>
public sealed class FlakyHandler : IDomainEventHandler
{
    public string Name => "test.flaky";
    public bool CanHandle(string eventType) => eventType == "website.event_received";
    public Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct) =>
        evt.PayloadJson?.Contains("\"fail\":true") == true ? throw new InvalidOperationException("flaky handler failed") : Task.CompletedTask;
}

/// <summary>API factory with stub message providers and test task/notification writers.</summary>
public class AutomationApiFactory : CrmApiFactory
{
    public StubEmailProvider Email { get; } = new();
    public StubZaloProvider Zalo { get; } = new();
    public StubSmsProvider Sms { get; } = new();
    public StubWebhookHandler Webhook { get; } = new();

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Messaging:PublicBaseUrl"] = "https://crm.test.local",
        ["Messaging:MarketingCapPerWeek"] = "3",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IEmailProvider>(); s.AddSingleton<IEmailProvider>(Email);
            s.RemoveAll<IZaloProvider>(); s.AddSingleton<IZaloProvider>(Zalo);
            s.RemoveAll<ISmsProvider>(); s.AddSingleton<ISmsProvider>(Sms);
            s.RemoveAll<ITaskWriter>(); s.AddScoped<ITaskWriter, TestTaskWriter>();
            s.RemoveAll<INotificationWriter>(); s.AddScoped<INotificationWriter, TestNotificationWriter>();
            s.RemoveAll<IAiTextGenerator>(); s.AddSingleton<IAiTextGenerator, StubAiTextGenerator>();
            s.AddScoped<IDomainEventHandler, FlakyHandler>();
            s.AddHttpClient(WorkflowEngine.WebhookHttpClient).ConfigurePrimaryHttpMessageHandler(() => Webhook);
        });
    }

    public AsyncServiceScope AutomationScope() => ActorScope.Create(Services, ActorScope.Automation);

    public async Task<int> DispatchAsync()
    {
        await using var scope = AutomationScope();
        return await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync();
    }
}

/// <summary>Plain SQL builders for CRM / sales rows (the CRM and Sales modules live in other branches).</summary>
public static class TestData
{
    public static Task<long> LeadAsync(IDbConnection c, string? email, long? ownerUserId, string sourceChannel = "WEBSITE", bool consent = false,
        string? phone = null, string productLine = "HRONLINE", string fullName = "Nguyễn Văn An") =>
        c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Leads (FullName, Email, Phone, ProductLine, RequestType, SourceChannel, MarketingConsent, OwnerUserId, Priority, Status)
OUTPUT INSERTED.Id VALUES (@fullName, @email, @phone, @productLine, 'DEMO', @sourceChannel, @consent, @ownerUserId, 'HIGH', 'NEW')",
            new { fullName, email, phone, productLine, sourceChannel, consent, ownerUserId });

    public static async Task<long> CustomerAsync(IDbConnection c, string name, string? contactEmail, long? ownerUserId, bool consent = false)
    {
        var id = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId, Status) OUTPUT INSERTED.Id
VALUES (@name, UPPER(@name), @ownerUserId, 'ACTIVE')", new { name, ownerUserId });
        if (contactEmail is not null)
            await c.ExecuteAsync(@"INSERT INTO crm.Contacts (CustomerId, FullName, Email, NormalizedEmail, IsPrimary, MarketingConsent)
VALUES (@id, N'Trần Thị Bình', @contactEmail, LOWER(@contactEmail), 1, @consent)", new { id, contactEmail, consent });
        return id;
    }

    public static Task<long> ContractAsync(IDbConnection c, long customerId, long? ownerUserId, DateTime? maintenanceEnd, string status = "SIGNED") =>
        c.ExecuteScalarAsync<long>(@"INSERT INTO sales.Contracts (CustomerId, Title, Status, StartDate, MaintenanceStartDate, MaintenanceEndDate, OwnerUserId, TotalAmount)
OUTPUT INSERTED.Id VALUES (@customerId, N'Triển khai HrOnline', @status, '2025-01-01', '2025-01-01', @maintenanceEnd, @ownerUserId, 100000000)",
            new { customerId, status, maintenanceEnd, ownerUserId });

    public static Task<long> ScheduleAsync(IDbConnection c, long contractId, decimal amount, DateTime dueDate, int no = 1) =>
        c.ExecuteScalarAsync<long>(@"INSERT INTO sales.PaymentSchedules (ContractId, InstallmentNo, Name, Amount, DueDate) OUTPUT INSERTED.Id
VALUES (@contractId, @no, N'Đợt ' + CAST(@no AS NVARCHAR(5)), @amount, @dueDate)", new { contractId, no, amount, dueDate });

    public static Task<long> EventAsync(IDbConnection c, string type, string entityType, long entityId, string? payload = null, int depth = 0) =>
        c.ExecuteScalarAsync<long>(@"INSERT INTO wf.DomainEvents (EventType, EntityType, EntityId, PayloadJson, CausationDepth) OUTPUT INSERTED.Id
VALUES (@type, @entityType, @entityId, @payload, @depth)", new { type, entityType, entityId, payload, depth });

    /// <summary>Pause every seeded workflow except the given codes so tests only observe the workflows they target.</summary>
    public static Task OnlyActiveAsync(IDbConnection c, params string[] codes) =>
        c.ExecuteAsync("UPDATE wf.Workflows SET Status = CASE WHEN Code IN @codes THEN 'ACTIVE' ELSE 'PAUSED' END WHERE IsSystem=1", new { codes });
}
