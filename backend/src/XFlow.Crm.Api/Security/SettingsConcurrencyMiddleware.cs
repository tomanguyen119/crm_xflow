using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Api.Security;

/// <summary>
/// Opens the per-request settings concurrency scope for /api/v1 calls: reads If-Match, and writes the ETag (base64 RowVersion of
/// the core.Settings row the endpoint read or saved) on successful responses. See <see cref="SettingsConcurrency"/>.
/// </summary>
public static class SettingsConcurrencyMiddleware
{
    public static WebApplication UseSettingsConcurrency(this WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            if (!(ctx.Request.Path.Value ?? "").StartsWith("/api/v1/", StringComparison.OrdinalIgnoreCase)) { await next(); return; }
            var scope = SettingsConcurrency.Begin(ctx.Request.Headers.IfMatch.ToString());
            ctx.Response.OnStarting(() =>
            {
                if (scope.ETag is { } etag && ctx.Response.StatusCode is >= 200 and < 300 && !ctx.Response.Headers.ContainsKey("ETag"))
                    ctx.Response.Headers.ETag = $"\"{etag}\"";
                return Task.CompletedTask;
            });
            try { await next(); }
            finally { SettingsConcurrency.End(); }
        });
        return app;
    }
}
