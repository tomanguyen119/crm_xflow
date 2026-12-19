using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Identity;

public sealed class HolidayDto
{
    public long Id { get; set; }
    public DateTime Date { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? RowVersion { get; set; }
    /// <summary>
    /// Only in POST/PUT/DELETE responses: open tickets whose not-yet-reached SLA deadlines were moved by this change (0 on reads,
    /// on a name-only edit, or when the work was queued).
    /// </summary>
    public int TicketsRecalculated { get; set; }
    /// <summary>True when too many tickets were affected (or an earlier change is still applying): deadlines are moved shortly by the background worker.</summary>
    public bool SlaRecalculationDeferred { get; set; }
    /// <summary>Active projects with open tasks spanning the new holiday whose manager was notified (dates are not moved).</summary>
    public int ProjectsNotified { get; set; }
}

public sealed record HolidayRequest(DateTime? Date, string? Name, string? RowVersion);

/// <summary>
/// Cached view of core.PublicHolidays used by the SLA clock and the project calendar. Loaded on first use and reloaded after every
/// change made through <see cref="HolidayService"/> on this instance. Other API instances see any change — including rows edited
/// directly in the database — within <see cref="CheckIntervalMs"/>: the version is (row count, highest rowversion) of
/// core.PublicHolidays, which changes on every insert, update and delete, so a cheap check tells whether the list must be reloaded.
/// </summary>
public sealed class HolidayCalendar : IHolidayCalendar
{
    private readonly IDbConnectionFactory _db;
    private readonly ILogger<HolidayCalendar> _log;
    private volatile Snapshot? _snapshot;
    private int _refreshing;

    /// <summary>How often the change log is checked (default 15 s).</summary>
    public long CheckIntervalMs { get; set; } = (long)TimeSpan.FromSeconds(15).TotalMilliseconds;

    private sealed record Snapshot(HashSet<DateOnly> Dates, string Version, long CheckedAtMs);

    public HolidayCalendar(IDbConnectionFactory db, ILogger<HolidayCalendar> log) { _db = db; _log = log; }

    public bool IsHoliday(DateOnly date)
    {
        var s = _snapshot;
        // first use: load synchronously (callers are synchronous calculators); later: serve the snapshot, refresh in the background.
        // The load runs on the thread pool, not on the caller's SynchronizationContext: blocking a context that has a fixed
        // number of workers (e.g. xUnit's, one per CPU) while the load's continuation waits for that same context deadlocks.
        if (s is null) s = Task.Run(() => LoadAsync(CancellationToken.None)).GetAwaiter().GetResult();
        else if (Environment.TickCount64 - s.CheckedAtMs >= CheckIntervalMs && Interlocked.CompareExchange(ref _refreshing, 1, 0) == 0)
            _ = Task.Run(async () =>
            {
                try { await RefreshAsync(CancellationToken.None); }
                catch (Exception ex) { _log.LogWarning(ex, "Public holiday calendar refresh failed; keeping the previous list"); }
                finally { Volatile.Write(ref _refreshing, 0); }
            });
        return s.Dates.Contains(date);
    }

    public async Task ReloadAsync(CancellationToken ct) => await LoadAsync(ct);

    /// <summary>Reloads when the holiday table changed since the last load; otherwise only records the check.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        var s = _snapshot;
        var now = Environment.TickCount64;
        if (s is null) { await LoadAsync(ct); return; }
        await using var conn = await _db.OpenAsync(ct);
        var version = await conn.ExecuteScalarAsync<string>(new CommandDefinition(VersionSql, cancellationToken: ct));
        if (version != s.Version)
        {
            _log.LogInformation("Public holiday calendar changed (version {Old} -> {New}); reloading", s.Version, version);
            await LoadAsync(ct);
        }
        else _snapshot = s with { CheckedAtMs = now };
    }

    private const string VersionSql =
        "SELECT CONCAT(COUNT_BIG(*), ':', CONVERT(VARCHAR(20), ISNULL(MAX(CAST(RowVersion AS BIGINT)), 0))) FROM core.PublicHolidays";

    private async Task<Snapshot> LoadAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        // version first: a change committed between the two reads makes the next check reload again, never miss it
        var version = await conn.ExecuteScalarAsync<string>(new CommandDefinition(VersionSql, cancellationToken: ct)) ?? "";
        var dates = await conn.QueryAsync<DateTime>(new CommandDefinition("SELECT HolidayDate FROM core.PublicHolidays", cancellationToken: ct));
        var snapshot = new Snapshot(dates.Select(DateOnly.FromDateTime).ToHashSet(), version, Environment.TickCount64);
        _snapshot = snapshot;
        return snapshot;
    }
}

/// <summary>
/// Administration of public holidays (settings.manage). Changes apply to project dates computed afterwards; open SLA deadlines that
/// are still ahead are moved in the same transaction (or queued when many tickets are affected) by the Support module's
/// <see cref="ISlaHolidayRecalculator"/>. Every date change is recorded as a calendar version in core.HolidayChanges.
/// </summary>
public sealed class HolidayService
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly HolidayCalendar _calendar;
    private readonly IServiceProvider _services;

    public HolidayService(IDbConnectionFactory db, IClock clock, ICurrentUser user, IAuditWriter audit, HolidayCalendar calendar, IServiceProvider services)
    { _db = db; _clock = clock; _user = user; _audit = audit; _calendar = calendar; _services = services; }

    /// <summary>Holiday changes are serialized so that each calendar version sees the complete list left by the previous one.</summary>
    private static Task LockCalendarAsync(IDbConnection conn, IDbTransaction tx, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(
            "EXEC sp_getapplock @Resource='core.PublicHolidays', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=30000",
            transaction: tx, cancellationToken: ct));

    /// <summary>Records the calendar version and moves open SLA deadlines (no-op when the date did not change).</summary>
    private async Task<(SlaRecalculationOutcome Sla, int ProjectsNotified)> OnDatesChangedAsync(IDbConnection conn, IDbTransaction tx, long holidayId,
        string changeType, DateTime? added, DateTime? removed, string name, CancellationToken ct)
    {
        if (added == removed) return (new SlaRecalculationOutcome(0, false), 0);
        var after = (await conn.QueryAsync<DateTime>(new CommandDefinition("SELECT HolidayDate FROM core.PublicHolidays ORDER BY HolidayDate",
            transaction: tx, cancellationToken: ct))).Select(d => DateOnly.FromDateTime(d)).ToList();
        var changeId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO core.HolidayChanges (HolidayId, ChangeType, AddedDate, RemovedDate, HolidaysAfterJson, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@holidayId, @changeType, @added, @removed, @json, @now, @me)",
            new { holidayId, changeType, added, removed, json = JsonSerializer.Serialize(after.Select(d => d.ToString("yyyy-MM-dd"))), now = _clock.UtcNow, me = _user.UserId },
            tx, cancellationToken: ct));
        var projects = 0;
        if (added is not null && DateOnly.FromDateTime(added.Value) >= DateOnly.FromDateTime(VietnamTime.Today(_clock.UtcNow))
            && _services.GetService<IProjectHolidayNotifier>() is { } notifier)
            projects = await notifier.OnHolidayAddedAsync(conn, tx, DateOnly.FromDateTime(added.Value), name, ct);
        var recalculator = _services.GetService<ISlaHolidayRecalculator>();
        if (recalculator is null) return (new SlaRecalculationOutcome(0, false), projects);
        return (await recalculator.OnHolidayChangedAsync(conn, tx, new HolidayCalendarChange(changeId,
            added is null ? null : DateOnly.FromDateTime(added.Value), removed is null ? null : DateOnly.FromDateTime(removed.Value), after), ct), projects);
    }

    private static HolidayDto With(HolidayDto dto, (SlaRecalculationOutcome Sla, int ProjectsNotified) o)
    {
        dto.TicketsRecalculated = o.Sla.TicketsRecalculated;
        dto.SlaRecalculationDeferred = o.Sla.Deferred;
        dto.ProjectsNotified = o.ProjectsNotified;
        return dto;
    }

    private const string Select = "SELECT Id, CAST(HolidayDate AS DATETIME2) AS Date, Name, CreatedAt, UpdatedAt, RowVersion AS RowVersionRaw FROM core.PublicHolidays";

    private sealed class Row
    {
        public long Id { get; set; }
        public DateTime Date { get; set; }
        public string Name { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public byte[]? RowVersionRaw { get; set; }
        public HolidayDto ToDto() => new()
        {
            Id = Id, Date = DateTime.SpecifyKind(Date.Date, DateTimeKind.Unspecified), Name = Name, CreatedAt = CreatedAt, UpdatedAt = UpdatedAt,
            RowVersion = RowVersionRaw is null ? null : Convert.ToBase64String(RowVersionRaw)
        };
    }

    public async Task<IReadOnlyList<HolidayDto>> ListAsync(int? year, CancellationToken ct = default)
    {
        if (year is < 2000 or > 2100) throw ValidationException.For("year", "year must be between 2000 and 2100.");
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<Row>(new CommandDefinition($"{Select} WHERE @year IS NULL OR YEAR(HolidayDate)=@year ORDER BY HolidayDate",
            new { year }, cancellationToken: ct));
        return rows.Select(r => r.ToDto()).ToList();
    }

    public async Task<HolidayDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetAsync(conn, null, id, ct);
    }

    private static async Task<HolidayDto> GetAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct) =>
        (await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition($"{Select} WHERE Id=@id", new { id }, tx, cancellationToken: ct)))?.ToDto()
        ?? throw new NotFoundException("Holiday", id);

    private static (DateTime Date, string Name) Validate(HolidayRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        if (r.Date is null) errors["date"] = new[] { "Ngày nghỉ là bắt buộc / date is required." };
        else if (r.Date.Value.Year is < 2000 or > 2100) errors["date"] = new[] { "Ngày nghỉ không hợp lệ / date must be between 2000 and 2100." };
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 200) errors["name"] = new[] { "Tên ngày nghỉ là bắt buộc (≤ 200 ký tự) / name is required." };
        if (errors.Count > 0) throw new ValidationException("Dữ liệu không hợp lệ / Invalid data.", errors);
        return (r.Date!.Value.Date, r.Name!.Trim());
    }

    private static async Task EnsureDateFreeAsync(IDbConnection conn, IDbTransaction tx, DateTime date, long? id, CancellationToken ct)
    {
        var other = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT Name FROM core.PublicHolidays WITH (UPDLOCK, HOLDLOCK) WHERE HolidayDate=@date AND (@id IS NULL OR Id<>@id)", new { date, id }, tx, cancellationToken: ct));
        if (other is not null) throw new ConflictException($"Ngày {date:dd/MM/yyyy} đã là ngày nghỉ \"{other}\" / {date:yyyy-MM-dd} is already a holiday.");
    }

    public async Task<HolidayDto> CreateAsync(HolidayRequest r, CancellationToken ct = default)
    {
        var (date, name) = Validate(r);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockCalendarAsync(conn, tx, ct);
        await EnsureDateFreeAsync(conn, tx, date, null, ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "INSERT INTO core.PublicHolidays (HolidayDate, Name, CreatedAt, CreatedBy) OUTPUT INSERTED.Id VALUES (@date, @name, @now, @me)",
            new { date, name, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "holiday.created", "HOLIDAY", id, null, new { date = date.ToString("yyyy-MM-dd"), name }, ct);
        var outcome = await OnDatesChangedAsync(conn, tx, id, "CREATED", date, null, name, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        await _calendar.ReloadAsync(ct);
        return With(dto, outcome);
    }

    public async Task<HolidayDto> UpdateAsync(long id, HolidayRequest r, CancellationToken ct = default)
    {
        var (date, name) = Validate(r);
        var rv = IdentityRules.ParseRowVersion(r.RowVersion) ?? throw ValidationException.For("rowVersion", "rowVersion là bắt buộc / rowVersion is required.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockCalendarAsync(conn, tx, ct);
        var old = await GetAsync(conn, tx, id, ct);
        await EnsureDateFreeAsync(conn, tx, date, id, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE core.PublicHolidays SET HolidayDate=@date, Name=@name, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id AND RowVersion=@rv",
            new { id, date, name, rv, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("Dữ liệu đã bị thay đổi bởi người khác / The record was modified by someone else.");
        await _audit.WriteAsync(conn, tx, "holiday.updated", "HOLIDAY", id, new { date = old.Date.ToString("yyyy-MM-dd"), old.Name },
            new { date = date.ToString("yyyy-MM-dd"), name }, ct);
        var outcome = await OnDatesChangedAsync(conn, tx, id, "UPDATED", date, old.Date.Date, name, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        await _calendar.ReloadAsync(ct);
        return With(dto, outcome);
    }

    /// <summary>Deletes the holiday and returns it as it was, with the SLA recalculation result.</summary>
    public async Task<HolidayDto> DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockCalendarAsync(conn, tx, ct);
        var old = await GetAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM core.PublicHolidays WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "holiday.deleted", "HOLIDAY", id, new { date = old.Date.ToString("yyyy-MM-dd"), old.Name }, null, ct);
        var outcome = await OnDatesChangedAsync(conn, tx, id, "DELETED", null, old.Date.Date, old.Name, ct);
        await tx.CommitAsync(ct);
        await _calendar.ReloadAsync(ct);
        return With(old, outcome);
    }
}
