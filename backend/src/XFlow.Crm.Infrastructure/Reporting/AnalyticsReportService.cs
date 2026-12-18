using System.Globalization;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Reporting;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Reporting;

public interface IAnalyticsReportService
{
    /// <summary>Marketing / projects / tickets / renewals report with KPI tiles and sections (drill references on the figures).</summary>
    Task<ReportBook> GetAsync(string name, ReportFilter filter, CancellationToken ct = default);

    /// <summary>The records behind a figure of a report: same filters and data scope as the report, narrowed by the drill parameters.</summary>
    Task<ReportTable> DrillAsync(string name, string kind, IReadOnlyDictionary<string, string?> parameters, ReportFilter filter, CancellationToken ct = default);

    /// <summary>Cost per lead / per won deal and e-mail open / click rates for the marketing dashboard (same definitions as the marketing report).</summary>
    Task<MarketingEfficiency> GetMarketingEfficiencyAsync(ReportFilter filter, CancellationToken ct = default);
}

/// <summary>Marketing dashboard tiles. Message rates are null for callers without the organisation-wide data scope (logs have no owner).</summary>
public sealed record MarketingEfficiency(decimal CampaignCost, int CampaignLeads, int CampaignWonLeads, decimal? CostPerLead, decimal? CostPerWon,
    decimal? EmailOpenRate, decimal? EmailClickRate);

/// <summary>
/// Analytics reports built from live data. Every report loads the rows it aggregates once, with the caller's data scope and the
/// common filters (period, owner, product line, customer); KPI tiles and sections are computed from those rows and a drill-down
/// re-runs the same query and keeps the rows matching the clicked figure, so a figure and its list always agree.
/// Scope per report: marketing = lead / campaign owner (<see cref="DataScopeFilter"/>), message logs ALL scope only;
/// projects = <see cref="Projects.ProjectService.StaffAccessFilter"/>; tickets = ALL scope or own assignments; renewals = contract owner.
/// </summary>
public sealed partial class AnalyticsReportService : IAnalyticsReportService
{
    private const int MaxDrillRows = 5000;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly ILogger<AnalyticsReportService> _log;

    public AnalyticsReportService(IDbConnectionFactory db, ICurrentUser user, IClock clock, ILogger<AnalyticsReportService> log)
    { _db = db; _user = user; _clock = clock; _log = log; }

    // ------------------------------------------------------------------ context
    private sealed class Ctx
    {
        public required ReportFilter F { get; init; }
        public required DateTime From { get; init; }
        public required DateTime To { get; init; }
        public required DateTime Today { get; init; }
        public required DynamicParameters P { get; init; }
    }

    private Ctx Prepare(string name, ReportFilter f)
    {
        f.Validate();
        if (_user.CustomerId is not null || _user.DataScope == DataScope.Customer) throw new ForbiddenException("Customer accounts cannot access internal reports.");
        var required = name switch
        {
            AnalyticsReportNames.Marketing => Permissions.DashboardView,
            AnalyticsReportNames.Projects => ProjectPermissions.View,
            AnalyticsReportNames.Tickets => SupportPermissions.TicketsView,
            AnalyticsReportNames.Renewals => Permissions.ContractsView,
            _ => throw new NotFoundException("Report", name)
        };
        if (!_user.Has(required)) throw new ForbiddenException();
        if (f.CustomerId is <= 0) throw ValidationException.For("customerId", "customerId must be positive.");
        if (f.OwnerUserId is <= 0) throw ValidationException.For("ownerUserId", "ownerUserId must be positive.");
        var now = _clock.UtcNow;
        var today = VietnamTime.Today(now);
        DateTime from, to;
        if (name == AnalyticsReportNames.Renewals && f.From is null && f.To is null)
        {
            // renewals look ahead: by default the current month and the next 11 months
            from = new DateTime(today.Year, today.Month, 1);
            to = from.AddMonths(12);
        }
        else (from, to) = f.Period(now);
        var p = new DynamicParameters(new { from, to, today, owner = f.OwnerUserId, pl = f.ProductLine, cust = f.CustomerId });
        p.AddDynamicParams(DataScopeFilter.For(_user, "x").Params);             // owner scope (marketing, renewals)
        p.AddDynamicParams(Projects.ProjectService.StaffAccessFilter(_user, "p").Params);   // project visibility
        p.AddDynamicParams(new { allTickets = _user.DataScope == DataScope.All ? 1 : 0, scopeUid = _user.UserId ?? -1 });
        return new Ctx { F = f, From = from, To = to, Today = today, P = p };
    }

    public async Task<ReportBook> GetAsync(string name, ReportFilter filter, CancellationToken ct = default)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        var x = Prepare(name, filter);
        var book = name switch
        {
            AnalyticsReportNames.Marketing => await MarketingAsync(x, ct),
            AnalyticsReportNames.Projects => await ProjectsAsync(x, ct),
            AnalyticsReportNames.Tickets => await TicketsAsync(x, ct),
            _ => await RenewalsAsync(x, ct),
        };
        _log.LogDebug("Analytics report {Report} computed for user {UserId}", name, _user.UserId);
        return book;
    }

    public async Task<ReportTable> DrillAsync(string name, string kind, IReadOnlyDictionary<string, string?> parameters, ReportFilter filter, CancellationToken ct = default)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        kind = (kind ?? "").Trim().ToLowerInvariant();
        var x = Prepare(name, filter);
        var d = new DrillArgs(parameters);
        var table = name switch
        {
            AnalyticsReportNames.Marketing => await MarketingDrillAsync(x, kind, d, ct),
            AnalyticsReportNames.Projects => await ProjectsDrillAsync(x, kind, d, ct),
            AnalyticsReportNames.Tickets => await TicketsDrillAsync(x, kind, d, ct),
            _ => await RenewalsDrillAsync(x, kind, d, ct),
        };
        _log.LogDebug("Drill-down {Report}/{Kind} returned {Rows} rows for user {UserId}", name, kind, table.Rows.Count, _user.UserId);
        return table;
    }

    // ------------------------------------------------------------------ drill arguments
    /// <summary>Drill parameters from the query string; every value is checked against a whitelist or parsed, never put in SQL text.</summary>
    private sealed class DrillArgs
    {
        private readonly IReadOnlyDictionary<string, string?> _p;
        public DrillArgs(IReadOnlyDictionary<string, string?> p) => _p = p;

        public string? Raw(string key) => _p.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        public string? Code(string key, IEnumerable<string> allowed)
        {
            var v = Raw(key)?.ToUpperInvariant();
            if (v is null) return null;
            if (v == NoneKey) return NoneKey;
            if (!allowed.Contains(v)) throw ValidationException.For(key, $"Unknown {key} '{v}'.");
            return v;
        }

        public string? Text(string key, int max = 100)
        {
            var v = Raw(key);
            if (v is not null && v.Length > max) throw ValidationException.For(key, $"{key} is too long.");
            return v;
        }

        public long? Id(string key)
        {
            var v = Raw(key);
            if (v is null) return null;
            if (!long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) throw ValidationException.For(key, $"{key} must be a positive id.");
            return id;
        }

        public string? OneOf(string key, params string[] allowed)
        {
            var v = Raw(key)?.ToLowerInvariant();
            if (v is null) return null;
            if (!allowed.Contains(v)) throw ValidationException.For(key, $"{key} must be one of {string.Join(", ", allowed)}.");
            return v;
        }
    }

    /// <summary>Drill value standing for "not set" (a row whose grouping column is empty).</summary>
    private const string NoneKey = "_NONE";
    private static string KeyOf(string? v) => string.IsNullOrEmpty(v) ? NoneKey : v;
    private static bool Matches(string? filter, string? value) => filter is null || filter == KeyOf(value);

    private static NotFoundException UnknownDrill(string name, string kind) => new("ReportDrill", $"{name}/{kind}");

    // ------------------------------------------------------------------ building blocks
    private static ReportDrill Drill(string kind, params (string Key, string? Value)[] p) =>
        new(kind, p.Where(x => x.Value is not null).ToDictionary(x => x.Key, x => x.Value));

    private static IDictionary<string, object?> Row(params (string Key, object? Value)[] cells)
    {
        var d = new Dictionary<string, object?>(cells.Length + 2);
        foreach (var (k, v) in cells) d[k] = v;
        return d;
    }

    private static IDictionary<string, object?> WithDrills(IDictionary<string, object?> row, params (string Column, ReportDrill Drill)[] drills)
    {
        row[ReportRowKeys.Drill] = drills.ToDictionary(x => x.Column, x => x.Drill);
        return row;
    }

    private static IDictionary<string, object?> WithLink(IDictionary<string, object?> row, string link)
    {
        row[ReportRowKeys.Link] = link;
        return row;
    }

    private static ReportColumn Col(string key, string title, string type = "text") => new(key, title, type);

    private static decimal? Rate(int part, int total) => total == 0 ? null : Math.Round(100m * part / total, 1);
    private static decimal? Ratio(decimal amount, int count) => count == 0 ? null : Math.Round(amount / count, 0);
    private static decimal? Avg(IEnumerable<decimal> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? null : Math.Round(list.Average(), 1);
    }

    private static ReportTable DrillTable(string name, string kind, string title, Ctx x, IReadOnlyList<ReportColumn> columns, IReadOnlyList<IDictionary<string, object?>> rows,
        IDictionary<string, object?>? totals = null)
    {
        var capped = rows.Count > MaxDrillRows ? rows.Take(MaxDrillRows).ToList() : rows;
        var t = totals ?? new Dictionary<string, object?>();
        t["count"] = rows.Count;
        return new ReportTable($"{name}-{kind}", title, x.From, x.To, columns, capped, t);
    }
}
