using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using XFlow.Crm.Api.Infrastructure;
using XFlow.Crm.Api.Modules;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Modules;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

var connectionString = cfg.GetConnectionString("Crm") ?? throw new InvalidOperationException("ConnectionStrings:Crm is required");
var jwt = cfg.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (jwt.SigningKey.Length < 32) throw new InvalidOperationException("Jwt:SigningKey must be configured (>= 32 chars)");

// ---- Foundation services -------------------------------------------------------------
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IDbConnectionFactory>(new SqlConnectionFactory(connectionString));
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<IEventPublisher, OutboxEventPublisher>();
builder.Services.AddScoped<IAuditWriter, AuditWriter>();
builder.Services.AddSingleton<ISecretProtector>(new AesGcmSecretProtector(cfg["Security:DataEncryptionKey"] ?? ""));
builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddPrivateNetworkAllowlist(cfg); // Network:PrivateAllowlist (validated at startup)
builder.Services.AddExceptionHandler<AppExceptionHandler>();
builder.Services.AddProblemDetails();

// ---- Modules (each module owns its registration file) --------------------------------
builder.Services.AddIdentityModule(cfg);
builder.Services.AddCrmModule(cfg);
builder.Services.AddSalesModule(cfg);
builder.Services.AddRenewalsModule(cfg);
builder.Services.AddIntegrationModule(cfg);
builder.Services.AddAutomationModule(cfg);
builder.Services.AddReportingModule(cfg);
builder.Services.AddDeliveryModule(cfg);
builder.Services.AddMarketingModule(cfg);
builder.Services.AddLeadNurtureModule(cfg);
builder.Services.AddAiModule(cfg);
builder.Services.AddCustomerSuccessModule(cfg);
builder.Services.AddWorkspaceModule(cfg);
builder.Services.AddZaloSmsModule(cfg);

// ---- AuthN / AuthZ -------------------------------------------------------------------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Issuer, ValidAudience = jwt.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
        ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = System.Security.Claims.ClaimTypes.Name, RoleClaimType = System.Security.Claims.ClaimTypes.Role
    };
});
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
builder.Services.AddAuthorization();

builder.Services.AddCors(o => o.AddPolicy("web", p => p
    .WithOrigins(cfg.GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>())
    .AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddControllers(o => o.Conventions.Add(new XFlow.Crm.Api.Infrastructure.PageRequestBindingConvention())).AddJsonOptions(o =>
{
    o.JsonSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never;
    // Dapper rows (IDictionary) must follow the same camelCase contract as typed DTOs
    o.JsonSerializerOptions.DictionaryKeyPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    // Vietnamese text stays readable in responses (JSON API, never embedded in HTML)
    o.JsonSerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "xFlow AI CRM API", Version = "v1" });
    // modules may reuse short type names (e.g. TemplateInput) — schema ids must be unique across the whole API
    c.CustomSchemaIds(t => t.FullName!.Replace("XFlow.Crm.", "").Replace('+', '.').Replace("`1[[", "Of").Split(',')[0]);
    c.DocumentFilter<XFlow.Crm.Api.Modules.IntegrationOpenApi>(); // Integration Hub tag descriptions + x-tagGroups
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = Array.Empty<string>()
    });
});
builder.Services.AddHealthChecks();
var telemetry = builder.Services.AddCrmTelemetry(cfg); // OpenTelemetry metrics/traces; no-op unless Telemetry:* is configured

var app = builder.Build();

if (cfg.GetValue("Database:MigrateOnStartup", true))
    DatabaseMigrator.Migrate(connectionString, app.Logger, cfg.GetValue("Database:CreateIfMissing", false));

app.UseExceptionHandler();
app.UseCrmTelemetry(telemetry); // Prometheus scrape endpoint (port- and/or token-protected)
if (app.Environment.IsDevelopment() || cfg.GetValue("Swagger:Enabled", false))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
app.UseCors("web");
app.UseAuthentication();
app.UseAuthorization();
app.UseIdentityModule();   // module middleware hooks (rate limiting etc.)
app.UseIntegrationModule();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();

public partial class Program { }
