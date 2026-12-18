using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Infrastructure.Integration;

namespace XFlow.Crm.Api.Modules;

/// <summary>HTTP pipeline hooks for the Integration module (middleware, rate limiting). Owned by the Integration module team.</summary>
public static class IntegrationPipeline
{
    public const string PublicBasePath = "/api/integration/v1";
    public const string CallerItem = "xflow.integration.caller";
    public const string BodyItem = "xflow.integration.body";

    private static readonly HashSet<string> ProtectedPaths = new(
        InboundRequestTypes.ByEndpoint.Keys.Select(k => $"{PublicBasePath}/{k}")
            .Concat(new[] { $"{PublicBasePath}/webhook/events", $"{PublicBasePath}/ping" })
            .Concat(IntegrationScopes.Endpoints.Select(e => $"{PublicBasePath}/{e.Path}")),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>True for the website-facing endpoints owned by this module (other /api/integration/v1 routes, e.g. bank webhooks, are not touched).</summary>
    public static bool IsProtectedPath(PathString path) => path.HasValue && ProtectedPaths.Contains(path.Value!.TrimEnd('/'));

    public static WebApplication UseIntegrationModule(this WebApplication app)
    {
        app.UseWhen(ctx => IsProtectedPath(ctx.Request.Path), branch => branch.UseMiddleware<IntegrationAuthMiddleware>());
        return app;
    }
}

/// <summary>
/// Authenticates website calls (API key, HMAC signature over the raw body, IP allowlist, per-app rate limit, HTTPS),
/// logs rejections of identified applications and exposes the caller + raw body to the controllers.
/// </summary>
public sealed class IntegrationAuthMiddleware
{
    private readonly RequestDelegate _next;
    public IntegrationAuthMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext ctx, IntegrationAuthenticator auth, IntegrationRequestLog requestLog,
        IOptions<IntegrationOptions> options, ILogger<IntegrationAuthMiddleware> log)
    {
        var max = options.Value.MaxBodyBytes;
        if (ctx.Request.ContentLength > max)
        {
            await WriteProblemAsync(ctx, 413, "payload_too_large", $"Request body exceeds {max} bytes.");
            return;
        }

        ctx.Request.EnableBuffering();
        byte[] body;
        using (var ms = new MemoryStream())
        {
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                ms.Write(buffer, 0, read);
                if (ms.Length > max)
                {
                    await WriteProblemAsync(ctx, 413, "payload_too_large", $"Request body exceeds {max} bytes.");
                    return;
                }
            }
            body = ms.ToArray();
        }
        ctx.Request.Body.Position = 0;

        var outcome = await auth.AuthenticateAsync(ctx, body, ctx.RequestAborted);
        var userAgent = ctx.Request.Headers.UserAgent.ToString();
        if (!outcome.Success)
        {
            var endpoint = ctx.Request.Path.Value![(IntegrationPipeline.PublicBasePath.Length + 1)..].TrimEnd('/').ToLowerInvariant();
            if (outcome.App is not null)
            {
                await requestLog.LogRejectedAsync(outcome.App.Id, endpoint, ctx.Request.Headers["Idempotency-Key"].ToString() is { Length: > 0 } k ? k : null,
                    body, outcome.StatusCode, $"{outcome.Code}: {outcome.Message}", outcome.ClientIp?.ToString(), userAgent, CancellationToken.None);
            }
            log.LogWarning("Integration request {Path} rejected: {Code} (app {App}, ip {Ip})",
                ctx.Request.Path.Value, outcome.Code, outcome.App?.Code ?? "-", outcome.ClientIp);
            if (outcome.RetryAfter is { } retry)
                ctx.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds)).ToString();
            await WriteProblemAsync(ctx, outcome.StatusCode, outcome.Code, outcome.Message);
            return;
        }

        var app = outcome.App!;
        ctx.Items[HttpCurrentUser.IntegrationAppItem] = app.Code;
        ctx.Items[IntegrationPipeline.CallerItem] = new IntegrationCaller(app.Id, app.Code, app.ProductLine, app.DefaultOwnerUserId,
            outcome.ClientIp?.ToString(), string.IsNullOrEmpty(userAgent) ? null : userAgent);
        ctx.Items[IntegrationPipeline.BodyItem] = body;
        await _next(ctx);
    }

    private static Task WriteProblemAsync(HttpContext ctx, int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Instance = ctx.Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = ctx.TraceIdentifier;
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
    }
}
