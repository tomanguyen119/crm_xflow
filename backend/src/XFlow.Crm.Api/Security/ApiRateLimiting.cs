using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace XFlow.Crm.Api.Security;

/// <summary>One fixed-window limit (requests per window).</summary>
public sealed class RateLimitRule
{
    public int PermitLimit { get; set; }
    public int WindowSeconds { get; set; } = 60;

    public RateLimitRule() { }
    public RateLimitRule(int permitLimit, int windowSeconds) { PermitLimit = permitLimit; WindowSeconds = windowSeconds; }
}

/// <summary>
/// Global API rate limits (configuration section <c>RateLimiting:Api</c>). Authenticated /api/v1 calls are partitioned per user,
/// anonymous calls and the public tracking endpoints (/api/public) per client IP. Stricter categories (AI chat, exports, uploads)
/// apply on top of the general limit. The website integration API (/api/integration/v1) has its own per-application limiter.
/// Limits are per API instance (in-memory windows): with N instances behind a load balancer the effective limit is N × the value.
/// </summary>
public sealed class ApiRateLimitOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>Any authenticated /api/v1 request, per user.</summary>
    public RateLimitRule Authenticated { get; set; } = new(600, 60);
    /// <summary>Anonymous /api/v1 requests (login, refresh…), per IP.</summary>
    public RateLimitRule Anonymous { get; set; } = new(120, 60);
    /// <summary>AI chat turns (POST /api/v1/ai/conversations/{id}/messages[/stream]), per user.</summary>
    public RateLimitRule AiChat { get; set; } = new(20, 60);
    /// <summary>Exports: GET with format=xlsx|pdf|csv or an /export path segment, per user.</summary>
    public RateLimitRule Export { get; set; } = new(10, 60);
    /// <summary>multipart/form-data uploads, per user.</summary>
    public RateLimitRule Upload { get; set; } = new(30, 60);
    /// <summary>Public tracking / unsubscribe / quotation view / provider callbacks under /api/public, per IP.</summary>
    public RateLimitRule PublicTracking { get; set; } = new(60, 60);
    /// <summary>Use the last X-Forwarded-For entry as the client IP (only behind a trusted reverse proxy).</summary>
    public bool TrustForwardedHeaders { get; set; }
}

public static partial class ApiRateLimiting
{
    public const string AiChat = "ai_chat", Export = "export", Upload = "upload", Public = "public", Authenticated = "user", Anonymous = "anonymous";
    private const string LimitItem = "xflow.ratelimit.category";

    [GeneratedRegex(@"^/api/v1/ai/conversations/\d+/messages(/stream)?/?$", RegexOptions.IgnoreCase)] private static partial Regex AiChatPath();
    [GeneratedRegex(@"(^|/)export(s)?(/|$)", RegexOptions.IgnoreCase)] private static partial Regex ExportSegment();

    /// <summary>Category of the strict limit applying to a request (null = only the general limit).</summary>
    public static string? StrictCategory(HttpRequest req)
    {
        var path = req.Path.Value ?? "";
        if (path.StartsWith("/api/public/", StringComparison.OrdinalIgnoreCase)) return Public;
        if (!path.StartsWith("/api/v1/", StringComparison.OrdinalIgnoreCase)) return null;
        if (HttpMethods.IsPost(req.Method) && AiChatPath().IsMatch(path)) return AiChat;
        if ((HttpMethods.IsPost(req.Method) || HttpMethods.IsPut(req.Method)) && req.HasFormContentType
            && (req.ContentType ?? "").StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase)) return Upload;
        if (HttpMethods.IsGet(req.Method))
        {
            var format = req.Query["format"].ToString();
            if (format.Equals("xlsx", StringComparison.OrdinalIgnoreCase) || format.Equals("pdf", StringComparison.OrdinalIgnoreCase)
                || format.Equals("csv", StringComparison.OrdinalIgnoreCase) || ExportSegment().IsMatch(path)) return Export;
        }
        return null;
    }

    private static string ClientIp(HttpContext ctx, ApiRateLimitOptions o)
    {
        if (o.TrustForwardedHeaders)
        {
            var last = ctx.Request.Headers["X-Forwarded-For"].ToString()
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (!string.IsNullOrEmpty(last)) return last;
        }
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private static string? UserKey(HttpContext ctx) =>
        ctx.User.Identity?.IsAuthenticated == true ? ctx.User.FindFirstValue("sub") ?? ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) : null;

    private static RateLimitPartition<string> Fixed(string key, RateLimitRule rule) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, rule.PermitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, rule.WindowSeconds)),
            QueueLimit = 0,
            AutoReplenishment = true
        });

    /// <summary>Registers the global limiter and the problem+json 429 response (UseRateLimiter is called by IdentityPipeline).</summary>
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration cfg)
    {
        var o = cfg.GetSection("RateLimiting:Api").Get<ApiRateLimitOptions>() ?? new ApiRateLimitOptions();
        services.AddSingleton(o);
        services.Configure<RateLimiterOptions>(opt =>
        {
            opt.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            if (o.Enabled)
            {
                var general = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                {
                    var path = ctx.Request.Path.Value ?? "";
                    if (path.StartsWith("/api/public/", StringComparison.OrdinalIgnoreCase)) return Fixed("public:" + ClientIp(ctx, o), o.PublicTracking);
                    if (!path.StartsWith("/api/v1/", StringComparison.OrdinalIgnoreCase)) return RateLimitPartition.GetNoLimiter("none");
                    var user = UserKey(ctx);
                    return user is not null ? Fixed("user:" + user, o.Authenticated) : Fixed("anon:" + ClientIp(ctx, o), o.Anonymous);
                });
                var strict = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                {
                    var category = StrictCategory(ctx.Request);
                    if (category is null or Public) return RateLimitPartition.GetNoLimiter("none");
                    ctx.Items[LimitItem] = category;
                    var subject = UserKey(ctx) ?? "ip:" + ClientIp(ctx, o);
                    return Fixed($"{category}:{subject}", category switch { AiChat => o.AiChat, Export => o.Export, _ => o.Upload });
                });
                opt.GlobalLimiter = PartitionedRateLimiter.CreateChained(general, strict);
            }

            var previous = opt.OnRejected;
            opt.OnRejected = async (ctx, ct) =>
            {
                if (previous is not null) await previous(ctx, ct);
                var http = ctx.HttpContext;
                var category = http.Items[LimitItem] as string
                    ?? (http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName is { } policy ? policy : null)
                    ?? ((http.Request.Path.Value ?? "").StartsWith("/api/public/", StringComparison.OrdinalIgnoreCase) ? Public
                        : UserKey(http) is null ? Anonymous : Authenticated);
                var seconds = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds))
                    : int.TryParse(http.Response.Headers.RetryAfter.ToString(), out var s) ? s : 60;
                http.Response.Headers.RetryAfter = seconds.ToString();
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("XFlow.Crm.Security.RateLimit")
                    .LogWarning("Rate limit {Category} exceeded on {Method} {Path} (user {User}, ip {Ip}); retry after {Seconds}s",
                        category, http.Request.Method, http.Request.Path.Value, UserKey(http) ?? "-", ClientIp(http, o), seconds);
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "Quá nhiều yêu cầu, vui lòng thử lại sau / Too many requests, please retry later.",
                    Instance = http.Request.Path
                };
                problem.Extensions["code"] = "rate_limited";
                problem.Extensions["category"] = category;
                problem.Extensions["retryAfterSeconds"] = seconds;
                problem.Extensions["traceId"] = http.TraceIdentifier;
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await http.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", ct);
            };
        });
        return services;
    }
}
