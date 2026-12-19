using System.Diagnostics;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Discovery;

/// <summary>Context of a connector call (written to discovery.SourceRequestLogs).</summary>
public sealed record SourceCallContext(string SourceCode, string Operation, string? RequestText, long? CampaignId = null, long? RunId = null);

public sealed record SourceRequestLogDto(
    long Id, string SourceCode, string Operation, long? CampaignId, string? CampaignCode, long? RunId, string? RequestText, bool Success, int? HttpStatus,
    int RequestCount, int ResultCount, int DurationMs, string? ErrorMessage, DateTime UsageDate, DateTime CreatedAt, long? CreatedBy, string? CreatedByName);

public sealed class SourceUsageDay
{
    public DateTime Date { get; set; } public int Calls { get; set; } public int Requests { get; set; } public int Results { get; set; } public int Errors { get; set; }
}

public sealed class SourceUsageStats
{
    public string SourceCode { get; set; } = "";
    public int? DailyQuota { get; set; }
    public int? RateLimitPerMinute { get; set; }
    /// <summary>Billable requests made today (Vietnam calendar day).</summary>
    public int UsedToday { get; set; }
    public int? RemainingToday => DailyQuota is null ? null : Math.Max(0, DailyQuota.Value - UsedToday);
    public int Days { get; set; }
    public int Calls { get; set; } public int Requests { get; set; } public int Results { get; set; } public int Errors { get; set; }
    public DateTime? LastSuccessAt { get; set; } public DateTime? LastErrorAt { get; set; } public string? LastError { get; set; }
    public IReadOnlyList<SourceUsageDay> ByDay { get; set; } = Array.Empty<SourceUsageDay>();
}

/// <summary>
/// Request accounting of discovery connectors: enforces each source's daily quota (Vietnam day) and per-minute rate limit
/// (discovery.Sources.DailyQuota / RateLimitPerMinute) before a request and logs every call with its outcome.
/// Secrets are never logged: error messages are scrubbed of the source's secret values.
/// </summary>
public interface IDiscoverySourceUsage
{
    /// <summary>Throws <see cref="DiscoveryQuotaException"/> when the quota is used up; waits up to a few seconds to honour the rate limit.</summary>
    Task EnsureCanRequestAsync(string sourceCode, int requests, CancellationToken ct);

    /// <summary>Checks limits, runs the call, records the outcome (also on failure) and returns the result.</summary>
    Task<T> TrackAsync<T>(SourceCallContext ctx, DiscoverySourceSettings settings, int plannedRequests, Func<Task<T>> call,
        Func<T, (int Requests, int Results, bool Success, int? HttpStatus, string? Error)> measure, CancellationToken ct);

    Task RecordAsync(SourceCallContext ctx, bool success, int requests, int results, int durationMs, int? httpStatus, string? error,
        IEnumerable<string>? secrets, CancellationToken ct);

    Task<SourceUsageStats> GetStatsAsync(string sourceCode, int days, CancellationToken ct);
    Task<PagedResult<SourceRequestLogDto>> ListLogsAsync(string sourceCode, PageRequest page, bool errorsOnly, CancellationToken ct);
    Task<IReadOnlyDictionary<string, int>> UsedTodayAsync(CancellationToken ct);
}

public sealed class DiscoverySourceUsage : IDiscoverySourceUsage
{
    /// <summary>Longest wait accepted to honour a rate limit; beyond that the call fails with a rate-limit error.</summary>
    public static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromSeconds(5);

    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly ILogger<DiscoverySourceUsage> _log;
    private readonly IRateLimitCounterStore _counters;

    public DiscoverySourceUsage(IDbConnectionFactory db, IClock clock, ICurrentUser user, ILogger<DiscoverySourceUsage> log, IRateLimitCounterStore counters)
    {
        _db = db; _clock = clock; _user = user; _log = log; _counters = counters;
    }

    private DateTime Today => VietnamTime.Today(_clock);

    public async Task EnsureCanRequestAsync(string sourceCode, int requests, CancellationToken ct)
    {
        requests = Math.Max(1, requests);
        (int? DailyQuota, int? RateLimit, int UsedToday) s;
        await using (var conn = await _db.OpenAsync(ct))
        {
            s = await conn.QuerySingleOrDefaultAsync<(int? DailyQuota, int? RateLimit, int UsedToday)>(new CommandDefinition(@"
SELECT s.DailyQuota, s.RateLimitPerMinute,
       ISNULL((SELECT SUM(RequestCount) FROM discovery.SourceRequestLogs WHERE SourceCode = s.Code AND UsageDate = @today), 0)
FROM discovery.Sources s WHERE s.Code = @sourceCode", new { sourceCode, today = Today }, cancellationToken: ct));
        }

        if (s.DailyQuota is { } quota && s.UsedToday + requests > quota)
        {
            _log.LogWarning("Discovery source {Code} daily quota {Quota} reached ({Used} used)", sourceCode, quota, s.UsedToday);
            throw new DiscoveryQuotaException(sourceCode, true,
                $"Nguồn '{sourceCode}' đã dùng hết hạn mức {quota} yêu cầu/ngày ({s.UsedToday} đã dùng hôm nay). Chiến dịch sẽ tiếp tục vào ngày mai hoặc khi tăng hạn mức.");
        }
        if (s.RateLimit is not { } limit) return;

        // Per-minute limit: requests are reserved atomically in the shared counter store (holds across API instances).
        for (var attempt = 0; ; attempt++)
        {
            var d = await _counters.TryAcquireAsync($"discovery:source:{sourceCode}", requests, Math.Max(1, limit), TimeSpan.FromMinutes(1), ct);
            if (d.Acquired) return;
            var wait = d.RetryAfter + TimeSpan.FromMilliseconds(50);
            if (wait > MaxRateLimitWait || attempt >= 3 || requests > limit)
                throw new DiscoveryQuotaException(sourceCode, false,
                    $"Nguồn '{sourceCode}' đã đạt giới hạn {limit} yêu cầu/phút. Thử lại sau {Math.Ceiling(wait.TotalSeconds)} giây.");
            _log.LogDebug("Discovery source {Code} rate limit: waiting {Wait} ms", sourceCode, wait.TotalMilliseconds);
            await Task.Delay(wait, ct);
        }
    }

    public async Task<T> TrackAsync<T>(SourceCallContext ctx, DiscoverySourceSettings settings, int plannedRequests, Func<Task<T>> call,
        Func<T, (int Requests, int Results, bool Success, int? HttpStatus, string? Error)> measure, CancellationToken ct)
    {
        await EnsureCanRequestAsync(ctx.SourceCode, plannedRequests, ct);
        var sw = Stopwatch.StartNew();
        T result;
        try
        {
            result = await call();
        }
        catch (DiscoverySourceException ex)
        {
            await RecordAsync(ctx, false, plannedRequests, 0, (int)sw.ElapsedMilliseconds, ex.HttpStatus, ex.Message, settings.Secrets.Values, CancellationToken.None);
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            await RecordAsync(ctx, false, plannedRequests, 0, (int)sw.ElapsedMilliseconds, null, ex.Message, settings.Secrets.Values, CancellationToken.None);
            throw;
        }
        var m = measure(result);
        await RecordAsync(ctx, m.Success, m.Requests, m.Results, (int)sw.ElapsedMilliseconds, m.HttpStatus, m.Error, settings.Secrets.Values, CancellationToken.None);
        return result;
    }

    public async Task RecordAsync(SourceCallContext ctx, bool success, int requests, int results, int durationMs, int? httpStatus, string? error,
        IEnumerable<string>? secrets, CancellationToken ct)
    {
        if (error is not null && secrets is not null)
            foreach (var secret in secrets.Where(x => x.Length >= 4))
                error = error.Replace(secret, "********", StringComparison.Ordinal);
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO discovery.SourceRequestLogs (SourceCode, Operation, CampaignId, RunId, RequestText, Success, HttpStatus, RequestCount, ResultCount,
    DurationMs, ErrorMessage, UsageDate, CreatedBy)
VALUES (@SourceCode, @Operation, @CampaignId, @RunId, @RequestText, @success, @httpStatus, @requests, @results, @durationMs, @error, @today, @userId)", new
        {
            ctx.SourceCode, ctx.Operation, ctx.CampaignId, ctx.RunId, RequestText = Cut(ctx.RequestText, 500), success, httpStatus,
            requests = Math.Max(0, requests), results = Math.Max(0, results), durationMs = Math.Max(0, durationMs), error = Cut(error, 1000),
            today = Today, userId = _user.UserId
        }, cancellationToken: ct));
        if (!success)
            _log.LogInformation("Discovery source {Code} {Operation} failed (HTTP {Status}): {Error}", ctx.SourceCode, ctx.Operation, httpStatus, error);
    }

    public async Task<SourceUsageStats> GetStatsAsync(string sourceCode, int days, CancellationToken ct)
    {
        days = Math.Clamp(days, 1, 90);
        var today = Today;
        var from = today.AddDays(1 - days);
        await using var conn = await _db.OpenAsync(ct);
        var src = await conn.QuerySingleOrDefaultAsync<(int? DailyQuota, int? RateLimit)?>(new CommandDefinition(
            "SELECT DailyQuota, RateLimitPerMinute FROM discovery.Sources WHERE Code = @sourceCode", new { sourceCode }, cancellationToken: ct))
            ?? throw new NotFoundException("Discovery source", sourceCode);
        var byDay = (await conn.QueryAsync<SourceUsageDay>(new CommandDefinition(@"
SELECT UsageDate AS Date, COUNT(*) AS Calls, SUM(RequestCount) AS Requests, SUM(ResultCount) AS Results, SUM(CASE WHEN Success = 0 THEN 1 ELSE 0 END) AS Errors
FROM discovery.SourceRequestLogs WHERE SourceCode = @sourceCode AND UsageDate BETWEEN @from AND @today
GROUP BY UsageDate ORDER BY UsageDate", new { sourceCode, from, today }, cancellationToken: ct))).ToList();
        var last = await conn.QuerySingleAsync<(DateTime? LastSuccessAt, DateTime? LastErrorAt)>(new CommandDefinition(@"
SELECT (SELECT MAX(CreatedAt) FROM discovery.SourceRequestLogs WHERE SourceCode = @sourceCode AND Success = 1),
       (SELECT MAX(CreatedAt) FROM discovery.SourceRequestLogs WHERE SourceCode = @sourceCode AND Success = 0)", new { sourceCode }, cancellationToken: ct));
        var lastError = last.LastErrorAt is null ? null : await conn.ExecuteScalarAsync<string?>(new CommandDefinition(@"
SELECT TOP 1 ErrorMessage FROM discovery.SourceRequestLogs WHERE SourceCode = @sourceCode AND Success = 0 ORDER BY CreatedAt DESC, Id DESC",
            new { sourceCode }, cancellationToken: ct));
        return new SourceUsageStats
        {
            SourceCode = sourceCode, DailyQuota = src.DailyQuota, RateLimitPerMinute = src.RateLimit, Days = days,
            UsedToday = byDay.Where(d => d.Date == today).Sum(d => d.Requests),
            Calls = byDay.Sum(d => d.Calls), Requests = byDay.Sum(d => d.Requests), Results = byDay.Sum(d => d.Results), Errors = byDay.Sum(d => d.Errors),
            LastSuccessAt = last.LastSuccessAt, LastErrorAt = last.LastErrorAt, LastError = lastError, ByDay = byDay,
        };
    }

    public async Task<PagedResult<SourceRequestLogDto>> ListLogsAsync(string sourceCode, PageRequest page, bool errorsOnly, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM discovery.Sources WHERE Code = @sourceCode", new { sourceCode }, cancellationToken: ct)) == 0)
            throw new NotFoundException("Discovery source", sourceCode);
        const string where = "l.SourceCode = @sourceCode AND (@errorsOnly = 0 OR l.Success = 0)";
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) FROM discovery.SourceRequestLogs l WHERE {where};
SELECT l.Id, l.SourceCode, l.Operation, l.CampaignId, dc.Code AS CampaignCode, l.RunId, l.RequestText, l.Success, l.HttpStatus, l.RequestCount, l.ResultCount,
       l.DurationMs, l.ErrorMessage, CAST(l.UsageDate AS DATETIME2) AS UsageDate, l.CreatedAt, l.CreatedBy, u.FullName AS CreatedByName
FROM discovery.SourceRequestLogs l
LEFT JOIN discovery.Campaigns dc ON dc.Id = l.CampaignId
LEFT JOIN sec.Users u ON u.Id = l.CreatedBy
WHERE {where}
ORDER BY l.CreatedAt DESC, l.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;",
            new { sourceCode, errorsOnly, offset = page.Offset, size = page.SafePageSize }, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var items = (await grid.ReadAsync<SourceRequestLogDto>()).ToList();
        return new PagedResult<SourceRequestLogDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<IReadOnlyDictionary<string, int>> UsedTodayAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<(string Code, int Used)>(new CommandDefinition(
            "SELECT SourceCode, SUM(RequestCount) FROM discovery.SourceRequestLogs WHERE UsageDate = @today GROUP BY SourceCode", new { today = Today }, cancellationToken: ct));
        return rows.ToDictionary(r => r.Code, r => r.Used, StringComparer.OrdinalIgnoreCase);
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
