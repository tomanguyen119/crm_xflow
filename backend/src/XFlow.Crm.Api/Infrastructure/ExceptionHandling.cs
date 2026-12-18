using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Api.Infrastructure;

/// <summary>Maps business exceptions to RFC 7807 problem details; unexpected errors are logged and hidden.</summary>
public sealed class AppExceptionHandler : IExceptionHandler
{
    private readonly ILogger<AppExceptionHandler> _log;
    public AppExceptionHandler(ILogger<AppExceptionHandler> log) => _log = log;

    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception ex, CancellationToken ct)
    {
        var (status, code, title) = ex switch
        {
            NotFoundException e => (404, e.Code, e.Message),
            ValidationException e => (400, e.Code, e.Message),
            ConflictException e => (409, e.Code, e.Message),
            ForbiddenException e => (403, e.Code, e.Message),
            BusinessRuleException e => (422, e.Code, e.Message),
            UnauthorizedAccessException => (401, "unauthorized", "Unauthorized"),
            SqlException { Number: 2601 or 2627 } => (409, "duplicate", "A record with the same unique value already exists."),
            SqlException { Number: 547 } => (409, "reference_violation", "The operation conflicts with related records."),
            _ => (500, "server_error", "An unexpected error occurred.")
        };
        if (status == 500) _log.LogError(ex, "Unhandled error {TraceId}", ctx.TraceIdentifier);
        else _log.LogInformation("Business error {Code}: {Message}", code, ex.Message);

        var problem = new ProblemDetails { Status = status, Title = title, Instance = ctx.Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = ctx.TraceIdentifier;
        if (ex is ValidationException v && v.Errors.Count > 0) problem.Extensions["errors"] = v.Errors;
        ctx.Response.StatusCode = status;
        await ctx.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", ct);
        return true;
    }
}
