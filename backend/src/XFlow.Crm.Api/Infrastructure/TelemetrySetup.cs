using System.Security.Cryptography;
using System.Text;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Api.Infrastructure;

/// <summary>Telemetry:* configuration (docs/DEPLOYMENT_GUIDE.md section 8).</summary>
public sealed class TelemetryOptions
{
    public string ServiceName { get; set; } = "xflow-crm-api";
    /// <summary>OTLP collector endpoint, e.g. http://otel-collector:4317 (grpc) or http://otel-collector:4318 (http/protobuf). Empty = no OTLP export.</summary>
    public string? OtlpEndpoint { get; set; }
    /// <summary>grpc (default) or http/protobuf.</summary>
    public string OtlpProtocol { get; set; } = "grpc";
    /// <summary>Extra OTLP headers "k1=v1,k2=v2" (e.g. an API key of a hosted backend).</summary>
    public string? OtlpHeaders { get; set; }
    public bool Tracing { get; set; } = true;
    /// <summary>Head sampling ratio for traces (0..1), parent-based.</summary>
    public double TraceSampleRatio { get; set; } = 1.0;
    public PrometheusOptions Prometheus { get; set; } = new();

    public sealed class PrometheusOptions
    {
        public bool Enabled { get; set; }
        public string Path { get; set; } = "/metrics";
        /// <summary>Only serve the scrape endpoint on this local port (add it to ASPNETCORE_HTTP_PORTS / Urls, keep it off the public network).</summary>
        public int? Port { get; set; }
        /// <summary>Bearer token the scraper must send (Authorization: Bearer ...). At least one of Port / ScrapeToken is required.</summary>
        public string? ScrapeToken { get; set; }
    }

    public bool OtlpEnabled => !string.IsNullOrWhiteSpace(OtlpEndpoint);
    public bool AnyExporter => OtlpEnabled || Prometheus.Enabled;
}

public static class TelemetrySetup
{
    /// <summary>
    /// Registers OpenTelemetry metrics + tracing (ASP.NET Core, HttpClient, SqlClient, the "XFlow.Crm" meter / activity source)
    /// when an OTLP endpoint or the Prometheus endpoint is configured. Without either nothing is registered (no listeners, no overhead).
    /// </summary>
    public static TelemetryOptions AddCrmTelemetry(this IServiceCollection services, IConfiguration cfg)
    {
        var opt = cfg.GetSection("Telemetry").Get<TelemetryOptions>() ?? new TelemetryOptions();
        if (!opt.AnyExporter) return opt;
        if (opt.Prometheus.Enabled)
        {
            if (opt.Prometheus.Port is null && string.IsNullOrWhiteSpace(opt.Prometheus.ScrapeToken))
                throw new InvalidOperationException("Telemetry:Prometheus:Enabled requires Telemetry:Prometheus:Port (internal port) or Telemetry:Prometheus:ScrapeToken");
            if (opt.Prometheus.ScrapeToken is { Length: > 0 and < 24 })
                throw new InvalidOperationException("Telemetry:Prometheus:ScrapeToken must be at least 24 characters");
            if (!opt.Prometheus.Path.StartsWith('/')) opt.Prometheus.Path = "/" + opt.Prometheus.Path;
        }
        if (opt.TraceSampleRatio is < 0 or > 1) throw new InvalidOperationException("Telemetry:TraceSampleRatio must be between 0 and 1");

        var builder = services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(opt.ServiceName, serviceVersion: typeof(TelemetrySetup).Assembly.GetName().Version?.ToString())
                .AddAttributes(new KeyValuePair<string, object>[] { new("deployment.environment", cfg["ASPNETCORE_ENVIRONMENT"] ?? "Production") }))
            .WithMetrics(m =>
            {
                m.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddMeter(CrmTelemetry.Name);
                if (opt.Prometheus.Enabled) m.AddPrometheusExporter();
                if (opt.OtlpEnabled) m.AddOtlpExporter(o => ConfigureOtlp(o, opt));
            });
        // traces are only exported over OTLP (Prometheus carries metrics only)
        if (opt.Tracing && opt.OtlpEnabled)
            builder.WithTracing(t => t
                .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(opt.TraceSampleRatio)))
                .AddAspNetCoreInstrumentation(o =>
                {
                    o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health") && !ctx.Request.Path.StartsWithSegments(opt.Prometheus.Path);
                    o.RecordException = true;
                })
                .AddHttpClientInstrumentation(o => o.RecordException = true)
                .AddSqlClientInstrumentation()
                .AddSource(CrmTelemetry.Name)
                .AddOtlpExporter(o => ConfigureOtlp(o, opt)));
        return opt;
    }

    private static void ConfigureOtlp(OtlpExporterOptions o, TelemetryOptions opt)
    {
        o.Endpoint = new Uri(opt.OtlpEndpoint!);
        o.Protocol = string.Equals(opt.OtlpProtocol, "http/protobuf", StringComparison.OrdinalIgnoreCase) ? OtlpExportProtocol.HttpProtobuf : OtlpExportProtocol.Grpc;
        if (!string.IsNullOrWhiteSpace(opt.OtlpHeaders)) o.Headers = opt.OtlpHeaders;
    }

    /// <summary>Maps the Prometheus scrape endpoint, reachable only on the configured port and/or with the scrape token.</summary>
    public static void UseCrmTelemetry(this WebApplication app, TelemetryOptions opt)
    {
        if (!opt.Prometheus.Enabled) return;
        var p = opt.Prometheus;
        var expected = string.IsNullOrWhiteSpace(p.ScrapeToken) ? null : Encoding.UTF8.GetBytes("Bearer " + p.ScrapeToken);
        app.UseOpenTelemetryPrometheusScrapingEndpoint(ctx =>
        {
            if (!ctx.Request.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase)) return false;
            if (p.Port is { } port && ctx.Connection.LocalPort != port) return false; // other ports: plain 404
            if (expected is null) return true;
            var given = Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString());
            return CryptographicOperations.FixedTimeEquals(given, expected);
        });
        if (expected is not null)
            app.Use(async (ctx, next) =>
            {
                // the scrape endpoint exists but the token is missing / wrong → 401 instead of falling through to the SPA/404
                if (ctx.Request.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase) && (p.Port is null || ctx.Connection.LocalPort == p.Port))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    ctx.Response.Headers.WWWAuthenticate = "Bearer";
                    return;
                }
                await next();
            });
    }
}
