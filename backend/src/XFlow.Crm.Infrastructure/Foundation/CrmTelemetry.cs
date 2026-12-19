using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace XFlow.Crm.Infrastructure.Foundation;

/// <summary>
/// Custom OpenTelemetry instruments of the CRM (meter and activity source "XFlow.Crm"). Instruments are plain
/// System.Diagnostics objects: recording is a no-op unless the API registers an OpenTelemetry MeterProvider /
/// TracerProvider (Telemetry:* configuration, see docs/DEPLOYMENT_GUIDE.md section 8).
/// Prometheus names: crm_outbox_events_total, crm_outbox_backlog, crm_worker_runs_total, crm_worker_run_duration_seconds,
/// crm_messages_total, crm_integration_requests_total, crm_ai_tokens_total, crm_ai_requests_total.
/// </summary>
public static class CrmTelemetry
{
    public const string Name = "XFlow.Crm";

    public static readonly Meter Meter = new(Name, "1.0");
    public static readonly ActivitySource ActivitySource = new(Name, "1.0");

    private static long _outboxBacklog = -1;

    /// <summary>Outbox events handled by the dispatcher; tag <c>result</c> = processed | retry | failed, <c>event_type</c>.</summary>
    public static readonly Counter<long> OutboxEvents = Meter.CreateCounter<long>("crm.outbox.events", "{event}",
        "Domain events dispatched from the outbox (wf.DomainEvents)");

    /// <summary>PENDING + PROCESSING outbox events, refreshed by the dispatch worker on every loop while a listener is attached.</summary>
    public static readonly ObservableGauge<long> OutboxBacklog = Meter.CreateObservableGauge("crm.outbox.backlog",
        () => Interlocked.Read(ref _outboxBacklog) is var v && v >= 0 ? new[] { new Measurement<long>(v) } : Array.Empty<Measurement<long>>(),
        "{event}", "Outbox events waiting to be dispatched");

    /// <summary>Background worker iterations; tags <c>worker</c>, <c>result</c> = ok | error.</summary>
    public static readonly Counter<long> WorkerRuns = Meter.CreateCounter<long>("crm.worker.runs", "{run}", "Background worker loop iterations");

    /// <summary>Duration of one background worker iteration; tag <c>worker</c>.</summary>
    public static readonly Histogram<double> WorkerRunDuration = Meter.CreateHistogram<double>("crm.worker.run.duration", "s",
        "Duration of one background worker iteration");

    /// <summary>Outbound messages (email / Zalo / SMS) by final status; tags <c>channel</c>, <c>status</c> = SENT | FAILED | BLOCKED, <c>purpose</c>.</summary>
    public static readonly Counter<long> Messages = Meter.CreateCounter<long>("crm.messages", "{message}", "Outbound messages by channel and status");

    /// <summary>Website integration requests; tags <c>endpoint</c>, <c>status</c> = PROCESSED | DUPLICATE | REJECTED | FAILED | ..., <c>http_status</c>.</summary>
    public static readonly Counter<long> IntegrationRequests = Meter.CreateCounter<long>("crm.integration.requests", "{request}",
        "Inbound website integration API requests by outcome");

    /// <summary>AI tokens; tags <c>model</c>, <c>kind</c> = input | output | cache_read | cache_write, <c>source</c> = chat | text.</summary>
    public static readonly Counter<long> AiTokens = Meter.CreateCounter<long>("crm.ai.tokens", "{token}", "AI model tokens consumed");

    /// <summary>AI model calls; tags <c>source</c>, <c>result</c> = ok | error.</summary>
    public static readonly Counter<long> AiRequests = Meter.CreateCounter<long>("crm.ai.requests", "{request}", "AI model calls");

    public static void SetOutboxBacklog(long value) => Interlocked.Exchange(ref _outboxBacklog, value);

    public static void RecordWorkerRun(string worker, long startTimestamp, bool ok)
    {
        WorkerRuns.Add(1, new KeyValuePair<string, object?>("worker", worker), new KeyValuePair<string, object?>("result", ok ? "ok" : "error"));
        WorkerRunDuration.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds, new KeyValuePair<string, object?>("worker", worker));
    }

    public static void RecordMessage(string channel, string status, string? purpose) =>
        Messages.Add(1, new KeyValuePair<string, object?>("channel", channel), new KeyValuePair<string, object?>("status", status),
            new KeyValuePair<string, object?>("purpose", purpose ?? ""));

    public static void RecordIntegrationRequest(string endpoint, string status, int? httpStatus) =>
        IntegrationRequests.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint), new KeyValuePair<string, object?>("status", status),
            new KeyValuePair<string, object?>("http_status", httpStatus ?? 0));

    public static void RecordAiUsage(string source, string? model, long input, long output, long cacheRead = 0, long cacheWrite = 0)
    {
        var m = new KeyValuePair<string, object?>("model", model ?? "");
        var s = new KeyValuePair<string, object?>("source", source);
        AiRequests.Add(1, s, new KeyValuePair<string, object?>("result", "ok"));
        if (input > 0) AiTokens.Add(input, m, s, new KeyValuePair<string, object?>("kind", "input"));
        if (output > 0) AiTokens.Add(output, m, s, new KeyValuePair<string, object?>("kind", "output"));
        if (cacheRead > 0) AiTokens.Add(cacheRead, m, s, new KeyValuePair<string, object?>("kind", "cache_read"));
        if (cacheWrite > 0) AiTokens.Add(cacheWrite, m, s, new KeyValuePair<string, object?>("kind", "cache_write"));
    }

    public static void RecordAiError(string source) =>
        AiRequests.Add(1, new KeyValuePair<string, object?>("source", source), new KeyValuePair<string, object?>("result", "error"));
}
