using System.Data;
using Dapper;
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
}

public sealed record HolidayRequest(DateTime? Date, string? Name, string? RowVersion);

/// <summary>
/// Cached view of core.PublicHolidays used by the SLA clock and the project calendar. Loaded on first use, reloaded after every
/// change made through <see cref="HolidayService"/> and at most every 5 minutes otherwise (other API instances pick up changes).
/// </summary>
public sealed class HolidayCalendar : IHolidayCalendar
{
    private static readonly long TtlMs = (long)TimeSpan.FromMinutes(5).TotalMilliseconds;
    private readonly IDbConnectionFactory _db;
    private readonly ILogger<HolidayCalendar> _log;
    private volatile Snapshot? _snapshot;
    private int _refreshing;

    private sealed record Snapshot(HashSet<DateOnly> Dates, long LoadedAtMs);

    public HolidayCalendar(IDbConnectionFactory db, ILogger<HolidayCalendar> log) { _db = db; _log = log; }

    public bool IsHoliday(DateOnly date)
    {
        var s = _snapshot;
        // first use: load synchronously (callers are synchronous calculators); later: serve the snapshot, refresh in the background
        if (s is null) s = LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        else if (Environment.TickCount64 - s.LoadedAtMs > TtlMs && Interlocked.CompareExchange(ref _refreshing, 1, 0) == 0)
            _ = Task.Run(async () =>
            {
                try { await LoadAsync(CancellationToken.None); }
                catch (Exception ex) { _log.LogWarning(ex, "Public holiday calendar refresh failed; keeping the previous list"); }
                finally { Volatile.Write(ref _refreshing, 0); }
            });
        return s.Dates.Contains(date);
    }

    public async Task ReloadAsync(CancellationToken ct) => await LoadAsync(ct);

    private async Task<Snapshot> LoadAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var dates = await conn.QueryAsync<DateTime>(new CommandDefinition("SELECT HolidayDate FROM core.PublicHolidays", cancellationToken: ct));
        var snapshot = new Snapshot(dates.Select(DateOnly.FromDateTime).ToHashSet(), Environment.TickCount64);
        _snapshot = snapshot;
        return snapshot;
    }
}

/// <summary>Administration of public holidays (settings.manage). Changes apply to SLA deadlines and project dates computed afterwards.</summary>
public sealed class HolidayService
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly HolidayCalendar _calendar;

    public HolidayService(IDbConnectionFactory db, IClock clock, ICurrentUser user, IAuditWriter audit, HolidayCalendar calendar)
    { _db = db; _clock = clock; _user = user; _audit = audit; _calendar = calendar; }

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
        await EnsureDateFreeAsync(conn, tx, date, null, ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "INSERT INTO core.PublicHolidays (HolidayDate, Name, CreatedAt, CreatedBy) OUTPUT INSERTED.Id VALUES (@date, @name, @now, @me)",
            new { date, name, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "holiday.created", "HOLIDAY", id, null, new { date = date.ToString("yyyy-MM-dd"), name }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        await _calendar.ReloadAsync(ct);
        return dto;
    }

    public async Task<HolidayDto> UpdateAsync(long id, HolidayRequest r, CancellationToken ct = default)
    {
        var (date, name) = Validate(r);
        var rv = IdentityRules.ParseRowVersion(r.RowVersion) ?? throw ValidationException.For("rowVersion", "rowVersion là bắt buộc / rowVersion is required.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        await EnsureDateFreeAsync(conn, tx, date, id, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE core.PublicHolidays SET HolidayDate=@date, Name=@name, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id AND RowVersion=@rv",
            new { id, date, name, rv, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("Dữ liệu đã bị thay đổi bởi người khác / The record was modified by someone else.");
        await _audit.WriteAsync(conn, tx, "holiday.updated", "HOLIDAY", id, new { date = old.Date.ToString("yyyy-MM-dd"), old.Name },
            new { date = date.ToString("yyyy-MM-dd"), name }, ct);
        var dto = await GetAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        await _calendar.ReloadAsync(ct);
        return dto;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM core.PublicHolidays WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "holiday.deleted", "HOLIDAY", id, new { date = old.Date.ToString("yyyy-MM-dd"), old.Name }, null, ct);
        await tx.CommitAsync(ct);
        await _calendar.ReloadAsync(ct);
    }
}
