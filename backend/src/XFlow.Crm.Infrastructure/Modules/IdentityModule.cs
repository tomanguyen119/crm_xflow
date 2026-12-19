using XFlow.Crm.Core.Common;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Identity;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Identity module. Owned by the Identity module team; other modules must not edit this file.</summary>
public static class IdentityModule
{
    /// <summary>Name of the per-IP rate-limiting policy applied to POST auth/login.</summary>
    public const string LoginRateLimitPolicy = "login";

    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        // ---- options
        var identity = configuration.GetSection("Identity").Get<IdentitySecurityOptions>() ?? new IdentitySecurityOptions();
        identity.RefreshTokenDays = configuration.GetValue("Jwt:RefreshTokenDays", identity.RefreshTokenDays);
        services.AddSingleton(identity);
        var storage = configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
        services.AddSingleton(storage);
        services.AddSingleton(storage.ClamAv);
        var loginLimit = configuration.GetSection("RateLimiting:Login").Get<LoginRateLimitOptions>() ?? new LoginRateLimitOptions();

        // ---- core services
        services.AddMemoryCache();
        services.AddSingleton<IPasswordHasher<object>, PasswordHasher<object>>();
        services.AddSingleton<UserSecurityStampCache>();
        services.AddSingleton<JwtSecurityStampValidator>();
        services.AddScoped<AuthService>();
        services.AddScoped<UserService>();
        services.AddScoped<SkillMatrixService>();
        services.AddScoped<RoleService>();
        services.AddScoped<DepartmentService>();
        services.AddSingleton<HolidayCalendar>();
        services.AddSingleton<IHolidayCalendar>(sp => sp.GetRequiredService<HolidayCalendar>());
        services.AddScoped<HolidayService>();
        services.AddScoped<INotificationWriter, NotificationWriter>();
        services.AddScoped<NotificationService>();
        services.AddScoped<AuditLogQueryService>();

        // ---- files
        services.AddSingleton<IFileStorage, LocalFileStorage>();
        if (!string.IsNullOrWhiteSpace(storage.ClamAv.Host)) services.AddSingleton<IFileScanner, ClamAvScanner>();
        else services.AddSingleton<IFileScanner, NoOpFileScanner>();
        services.AddScoped<FileService>();

        // ---- first administrator (only when configured and no admin exists)
        services.AddHostedService<BootstrapAdminService>();

        // ---- reject access tokens whose security stamp changed or whose user was deactivated
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, JwtSecurityStampValidator.Attach);

        // ---- per-IP rate limit for login (app.UseRateLimiter() is called by IdentityPipeline)
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(LoginRateLimitPolicy, ctx =>
                RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, loginLimit.PermitLimit),
                    Window = TimeSpan.FromSeconds(Math.Max(1, loginLimit.WindowSeconds)),
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));
            var previous = o.OnRejected;
            o.OnRejected = async (ctx, ct) =>
            {
                if (ctx.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == LoginRateLimitPolicy)
                {
                    ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("XFlow.Crm.Identity.RateLimit")
                        .LogWarning("Login rate limit exceeded for {Ip}", ctx.HttpContext.Connection.RemoteIpAddress);
                    ctx.HttpContext.Response.Headers.RetryAfter = Math.Max(1, loginLimit.WindowSeconds).ToString();
                }
                if (previous is not null) await previous(ctx, ct);
            };
        });

        return services;
    }
}
