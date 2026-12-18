using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Workspace;

namespace XFlow.Crm.Infrastructure.Messaging.ZaloSms;

/// <summary>
/// Monthly SMS budget (core.Settings key <c>messaging.smsBudget</c>; months are Vietnamese calendar months).
/// MonthlyBudget (VND) / MonthlyMessageLimit: null = unlimited. CostPerSegment: VND per SMS part, used to estimate the cost of a message
/// until the provider's delivery report gives the real price. AlertPercent: managers are notified once per month at this level and at 100 %.
/// </summary>
public sealed record SmsBudgetSettings
{
    public const string Key = "messaging.smsBudget";
    public decimal? MonthlyBudget { get; init; }
    public int? MonthlyMessageLimit { get; init; }
    public decimal? CostPerSegment { get; init; }
    public int AlertPercent { get; init; } = 80;

    public Dictionary<string, string[]> Validate()
    {
        var e = new Dictionary<string, string[]>();
        if (MonthlyBudget is < 0 or > 100_000_000_000m) e["monthlyBudget"] = new[] { "Must be between 0 and 100,000,000,000 VND (empty = unlimited)." };
        if (MonthlyMessageLimit is < 0 or > 10_000_000) e["monthlyMessageLimit"] = new[] { "Must be between 0 and 10,000,000 (empty = unlimited)." };
        if (CostPerSegment is < 0 or > 100_000m) e["costPerSegment"] = new[] { "Must be between 0 and 100,000 VND." };
        if (AlertPercent is < 1 or > 100) e["alertPercent"] = new[] { "Must be between 1 and 100." };
        return e;
    }
}

/// <summary>Monthly budget check called by MessageService for every SMS (inside its transaction).</summary>
public interface ISmsBudgetGuard
{
    /// <summary>Returns BlockReasons.SmsBudget for a MARKETING message over budget, null otherwise (TRANSACTIONAL overruns are audited).</summary>
    Task<string?> CheckAsync(SqlConnection conn, SqlTransaction tx, string purpose, string recipient, string? body, string? templateCode, CancellationToken ct);
}

public sealed record SmsSpendRow(string Key, int Messages, int Segments, decimal Cost);

public sealed record SmsDashboard(string Month, SmsBudgetSettings Settings, decimal Spent, int Messages, decimal? BudgetUsedPercent, decimal? Remaining,
    int Delivered, int Failed, int Blocked, int BlockedByBudget, IReadOnlyList<SmsSpendRow> ByPurpose, IReadOnlyList<SmsSpendRow> ByDay,
    IReadOnlyList<SmsSpendRow> ByTemplate, IReadOnlyList<SmsSpendRow> LastMonths, string? Brandname, string? MarketingBrandname);

public sealed class SmsBudgetService : ISmsBudgetGuard
{
    /// <summary>Statuses whose messages are paid for (handed to the provider).</summary>
    private static readonly string[] Paid = { "QUEUED", "SENT", "DELIVERED" };
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly INotificationWriter _notifier;
    private readonly IClock _clock;
    private readonly IProviderSettingsStore _providers;
    private readonly ILogger<SmsBudgetService> _log;

    public SmsBudgetService(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, INotificationWriter notifier, IClock clock,
        IProviderSettingsStore providers, ILogger<SmsBudgetService> log)
    { _db = db; _audit = audit; _user = user; _notifier = notifier; _clock = clock; _providers = providers; _log = log; }

    public async Task<SettingsEnvelope<SmsBudgetSettings>> GetSettingsAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (v, at, by) = await WorkspaceSettingsStore.GetAsync(conn, null, SmsBudgetSettings.Key, new SmsBudgetSettings(), ct);
        return new(v, at, by);
    }

    public async Task<SettingsEnvelope<SmsBudgetSettings>> SaveSettingsAsync(SmsBudgetSettings input, CancellationToken ct)
    {
        var errors = input.Validate();
        if (errors.Count > 0) throw new ValidationException("The SMS budget settings are invalid.", errors);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (old, _, _) = await WorkspaceSettingsStore.GetAsync(conn, tx, SmsBudgetSettings.Key, new SmsBudgetSettings(), ct);
        await WorkspaceSettingsStore.SaveAsync(conn, tx, SmsBudgetSettings.Key, input, _user.UserId, _clock.UtcNow, ct);
        await _audit.WriteAsync(conn, tx, "settings.sms_budget_updated", "SETTINGS", null, old, input, ct);
        await tx.CommitAsync(ct);
        return new(input, _clock.UtcNow, _user.UserId);
    }

    public async Task<decimal?> EstimateCostAsync(string text, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (s, _, _) = await WorkspaceSettingsStore.GetAsync(conn, null, SmsBudgetSettings.Key, new SmsBudgetSettings(), ct);
        return s.CostPerSegment is { } c ? c * SmsSegments.Count(text) : null;
    }

    /// <summary>[start, end) in UTC of the Vietnamese calendar month containing <paramref name="localDay"/>.</summary>
    public static (DateTime Start, DateTime End) MonthRange(DateTime localDay)
    {
        var first = new DateTime(localDay.Year, localDay.Month, 1);
        return (VietnamTime.StartOfDayUtc(first), VietnamTime.StartOfDayUtc(first.AddMonths(1)));
    }

    public async Task<string?> CheckAsync(SqlConnection conn, SqlTransaction tx, string purpose, string recipient, string? body, string? templateCode, CancellationToken ct)
    {
        var (s, _, _) = await WorkspaceSettingsStore.GetAsync(conn, tx, SmsBudgetSettings.Key, new SmsBudgetSettings(), ct);
        if (s.MonthlyBudget is null && s.MonthlyMessageLimit is null) return null;
        // one budget check at a time, so concurrent senders cannot both take the last unit of budget
        await conn.ExecuteAsync(new CommandDefinition("EXEC sp_getapplock @Resource='sms-budget', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000",
            transaction: tx, cancellationToken: ct));
        var now = _clock.UtcNow;
        var today = VietnamTime.Today(now);
        var (start, end) = MonthRange(today);
        var (spent, count) = await conn.QuerySingleAsync<(decimal Spent, int Count)>(new CommandDefinition(@"
SELECT COALESCE(SUM(Cost), 0), COUNT(*) FROM mkt.MessageDeliveryLogs WHERE Channel='SMS' AND CreatedAt >= @start AND CreatedAt < @end AND Status IN @paid",
            new { start, end, paid = Paid }, tx, cancellationToken: ct));
        var cost = s.CostPerSegment is { } c ? c * SmsSegments.Count(body) : 0m;
        var month = int.Parse(today.ToString("yyyyMM", CultureInfo.InvariantCulture));
        if (s.MonthlyBudget is { } b && b > 0 && spent + cost >= b * s.AlertPercent / 100m && spent + cost < b
            && await MessagingAlerts.MarkOnceAsync(conn, tx, "sms.budget_alert", "SMS_BUDGET", month, s.AlertPercent.ToString(CultureInfo.InvariantCulture), ct))
            await MessagingAlerts.NotifyManagersAsync(conn, tx, _notifier, $"Ngân sách SMS tháng {today:MM/yyyy} đã dùng {s.AlertPercent}%",
                $"Đã dùng {spent + cost:N0} / {b:N0} đ.", "/messaging/sms", ct);

        var d = SmsBudgetPolicy.Evaluate(purpose, spent, count, cost, s.MonthlyBudget, s.MonthlyMessageLimit);
        if (!d.OverBudget) return null;
        if (await MessagingAlerts.MarkOnceAsync(conn, tx, "sms.budget_alert", "SMS_BUDGET", month, "100", ct))
            await MessagingAlerts.NotifyManagersAsync(conn, tx, _notifier, $"Vượt ngân sách SMS tháng {today:MM/yyyy}",
                d.Reason == "COUNT" ? $"Đã gửi {count:N0} / {s.MonthlyMessageLimit:N0} tin. Tin marketing bị chặn; tin giao dịch vẫn gửi và được ghi nhận."
                                    : $"Đã dùng {spent:N0} / {s.MonthlyBudget:N0} đ. Tin marketing bị chặn; tin giao dịch vẫn gửi và được ghi nhận.",
                "/messaging/sms", ct);
        if (d.Block)
        {
            _log.LogInformation("Marketing SMS to {Recipient} blocked: monthly {Reason} exceeded", recipient, d.Reason);
            return BlockReasons.SmsBudget;
        }
        _log.LogWarning("Transactional SMS to {Recipient} ({Template}) sent over the monthly SMS {Reason}: spent {Spent}, count {Count}", recipient, templateCode, d.Reason, spent, count);
        await _audit.WriteAsync(conn, tx, "sms.over_budget_transactional", "MESSAGE", null, null,
            new { recipient, templateCode, reason = d.Reason, spent, count, estimatedCost = cost, s.MonthlyBudget, s.MonthlyMessageLimit }, ct);
        return null;
    }

    /// <summary>Spend dashboard of a month (yyyy-MM, Vietnam time; default = current month).</summary>
    public async Task<SmsDashboard> DashboardAsync(string? month, CancellationToken ct)
    {
        DateTime local;
        if (string.IsNullOrWhiteSpace(month)) local = VietnamTime.Today(_clock.UtcNow);
        else if (!DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out local))
            throw ValidationException.For("month", "month must be yyyy-MM");
        var (start, end) = MonthRange(local);
        await using var conn = await _db.OpenAsync(ct);
        var (settings, _, _) = await WorkspaceSettingsStore.GetAsync(conn, null, SmsBudgetSettings.Key, new SmsBudgetSettings(), ct);
        var rows = (await conn.QueryAsync<(DateTime CreatedAt, string Purpose, string Status, string? BlockReason, string? TemplateCode, string? Body, decimal? Cost)>(
            new CommandDefinition(@"SELECT CreatedAt, Purpose, Status, BlockReason, TemplateCode, Body, Cost FROM mkt.MessageDeliveryLogs
WHERE Channel='SMS' AND CreatedAt >= @start AND CreatedAt < @end", new { start, end }, cancellationToken: ct))).ToList();
        var paid = rows.Where(r => Paid.Contains(r.Status)).ToList();
        IReadOnlyList<SmsSpendRow> Group(IEnumerable<IGrouping<string, (DateTime CreatedAt, string Purpose, string Status, string? BlockReason, string? TemplateCode, string? Body, decimal? Cost)>> g) =>
            g.Select(x => new SmsSpendRow(x.Key, x.Count(), x.Sum(r => SmsSegments.Count(r.Body)), x.Sum(r => r.Cost ?? 0))).OrderBy(x => x.Key).ToList();
        var spent = paid.Sum(r => r.Cost ?? 0);
        var lastStart = MonthRange(local.AddMonths(-5)).Start;
        var months = (await conn.QueryAsync<(DateTime CreatedAt, decimal? Cost)>(new CommandDefinition(@"SELECT CreatedAt, Cost FROM mkt.MessageDeliveryLogs
WHERE Channel='SMS' AND CreatedAt >= @lastStart AND CreatedAt < @end AND Status IN @paid", new { lastStart, end, paid = Paid }, cancellationToken: ct)))
            .GroupBy(r => VietnamTime.ToLocal(r.CreatedAt).ToString("yyyy-MM", CultureInfo.InvariantCulture))
            .Select(g => new SmsSpendRow(g.Key, g.Count(), 0, g.Sum(r => r.Cost ?? 0))).OrderBy(r => r.Key).ToList();
        var sms = await _providers.GetAsync(ProviderSchemas.Sms, ct);
        return new SmsDashboard(local.ToString("yyyy-MM", CultureInfo.InvariantCulture), settings, spent, paid.Count,
            settings.MonthlyBudget is { } b && b > 0 ? Math.Round(spent * 100 / b, 1) : null, settings.MonthlyBudget is { } b2 ? b2 - spent : null,
            rows.Count(r => r.Status == "DELIVERED"), rows.Count(r => r.Status == "FAILED"), rows.Count(r => r.Status == "BLOCKED"),
            rows.Count(r => r.BlockReason == BlockReasons.SmsBudget),
            Group(paid.GroupBy(r => r.Purpose)),
            Group(paid.GroupBy(r => VietnamTime.ToLocal(r.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
            Group(paid.GroupBy(r => r.TemplateCode ?? "(test)")).OrderByDescending(r => r.Cost).ThenByDescending(r => r.Messages).Take(10).ToList(),
            months, sms["brandname"], sms["marketingBrandname"]);
    }
}
