using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace XFlow.Crm.Api.Security;

/// <summary>State of upload virus scanning decided at startup (Storage:ClamAv:Host / Storage:AllowUnscannedUploads).</summary>
public sealed record FileScanningState(bool ScanningEnabled, bool UnscannedAllowedInProduction, bool IsProduction);

/// <summary>
/// ClamAV must not be silently off in production: without Storage:ClamAv:Host the API refuses to start in the Production
/// environment unless Storage:AllowUnscannedUploads=true is set explicitly — then every startup logs a warning and /health
/// reports Degraded.
/// </summary>
public static class FileScanningGuard
{
    public const string HealthCheckName = "file-scanning";

    public static FileScanningState Evaluate(IConfiguration cfg, IHostEnvironment env)
    {
        var enabled = !string.IsNullOrWhiteSpace(cfg["Storage:ClamAv:Host"]);
        var allowUnscanned = cfg.GetValue("Storage:AllowUnscannedUploads", false);
        var production = env.IsProduction();
        if (production && !enabled && !allowUnscanned)
            throw new InvalidOperationException(
                "Upload virus scanning is not configured: set Storage:ClamAv:Host (clamd address) for the Production environment. " +
                "To run without scanning anyway, set Storage:AllowUnscannedUploads=true explicitly (the API then reports Degraded on /health).");
        return new FileScanningState(enabled, production && !enabled && allowUnscanned, production);
    }

    public static IServiceCollection AddFileScanningGuard(this IServiceCollection services, FileScanningState state)
    {
        services.AddSingleton(state);
        services.AddHealthChecks().AddCheck<FileScanningHealthCheck>(HealthCheckName);
        return services;
    }

    public static void LogStartupWarning(FileScanningState state, ILogger log)
    {
        if (state.UnscannedAllowedInProduction)
            log.LogWarning("SECURITY: uploads are NOT virus-scanned (Storage:ClamAv:Host is empty and Storage:AllowUnscannedUploads=true). " +
                           "Configure ClamAV and remove Storage:AllowUnscannedUploads as soon as possible; /health reports Degraded meanwhile.");
        else if (!state.ScanningEnabled)
            log.LogInformation("Upload virus scanning is disabled (no Storage:ClamAv:Host) — allowed outside Production only.");
    }
}

public sealed class FileScanningHealthCheck : IHealthCheck
{
    private readonly FileScanningState _state;
    public FileScanningHealthCheck(FileScanningState state) => _state = state;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(_state.UnscannedAllowedInProduction
            ? HealthCheckResult.Degraded("Uploads are not virus-scanned (Storage:AllowUnscannedUploads=true, no ClamAV host).")
            : HealthCheckResult.Healthy(_state.ScanningEnabled ? "ClamAV scanning enabled." : "Scanning disabled (non-production)."));
}

/// <summary>/health body: overall status plus each check's status and description (no secrets).</summary>
public static class HealthResponse
{
    public static Task WriteAsync(HttpContext ctx, HealthReport report)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        return ctx.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString(), description = e.Value.Description })
        });
    }
}
