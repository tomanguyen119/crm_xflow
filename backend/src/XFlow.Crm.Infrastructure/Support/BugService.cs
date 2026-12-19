using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Support;

public sealed record BugListQuery(int Page = 1, int PageSize = 20, string? Search = null, string? Status = null, string? Severity = null, long? ProductId = null,
    long? AssigneeUserId = null, bool? OpenOnly = null);

public sealed record BugRequest(string? Title, string? Description, string? StepsToReproduce, long? ProductId, long? ModuleId, string? AffectedVersion,
    string? Severity, string? FixVersion, long? AssigneeUserId, string? RowVersion = null);

public sealed record BugStatusRequest(string? Status, string? Note, string? FixVersion, long? DuplicateOfBugId);
public sealed record BugAssignRequest(long? AssigneeUserId);
public sealed record BugLinkTicketRequest(long? TicketId);

/// <summary>Ticket → bug conversion. Empty fields are taken from the ticket (title, description, product, version, severity = ticket impact).</summary>
public sealed record ConvertTicketToBugRequest(string? Title, string? StepsToReproduce, string? Severity, long? AssigneeUserId, long? ModuleId, string? Note);

public sealed class BugListItemDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public long? ProductId { get; set; }
    public string? ProductName { get; set; }
    public long? ModuleId { get; set; }
    public string? ModuleName { get; set; }
    public string? AffectedVersion { get; set; }
    public string Severity { get; set; } = "";
    public string Status { get; set; } = "";
    public long? AssigneeUserId { get; set; }
    public string? AssigneeName { get; set; }
    public string? FixVersion { get; set; }
    public int TicketCount { get; set; }
    public int OpenTicketCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed class BugDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string? StepsToReproduce { get; set; }
    public long? ProductId { get; set; }
    public string? ProductName { get; set; }
    public string? ProductLine { get; set; }
    public long? ModuleId { get; set; }
    public string? ModuleName { get; set; }
    public string? AffectedVersion { get; set; }
    public string Severity { get; set; } = "";
    public string Status { get; set; } = "";
    public long? AssigneeUserId { get; set; }
    public string? AssigneeName { get; set; }
    public string? FixVersion { get; set; }
    public long? DuplicateOfBugId { get; set; }
    public string? DuplicateOfCode { get; set; }
    public string? ResolutionNote { get; set; }
    public DateTime? FixedAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string RowVersion { get; set; } = "";
    public IReadOnlyList<string> NextStatuses { get; set; } = Array.Empty<string>();
    public List<BugTicketDto> Tickets { get; set; } = new();
    public List<BugHistoryDto> History { get; set; } = new();
}

public sealed class BugTicketDto
{
    public long BugId { get; set; }
    public string BugCode { get; set; } = "";
    public string BugTitle { get; set; } = "";
    public string BugStatus { get; set; } = "";
    public string BugSeverity { get; set; } = "";
    public string? FixVersion { get; set; }
    public long TicketId { get; set; }
    public string TicketCode { get; set; } = "";
    public string TicketTitle { get; set; } = "";
    public string TicketStatus { get; set; } = "";
    public string TicketPriority { get; set; } = "";
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public string? TicketAssigneeName { get; set; }
    public DateTime LinkedAt { get; set; }
    public string? LinkedByName { get; set; }
}

public sealed class BugHistoryDto
{
    public long Id { get; set; }
    public string Field { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? Note { get; set; }
    public string? ChangedByName { get; set; }
    public DateTime ChangedAt { get; set; }
}

/// <summary>
/// Development bugs (migration 1130): tracked separately from customer tickets so that a real defect is distinguished from a new
/// development request (change requests). A ticket can be converted into a bug (only defect-type tickets) or linked to an existing bug;
/// the ticket shows the linked bug's status, and when a bug becomes FIXED or VERIFIED every linked open ticket gets an internal comment
/// and its assignee a notification. Internal only: portal users never reach this service.
/// </summary>
public sealed class BugService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IServiceProvider _sp;
    private readonly IClock _clock;
    private readonly ILogger<BugService> _log;

    public BugService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IServiceProvider sp, IClock clock, ILogger<BugService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _sp = sp; _clock = clock; _log = log; }

    private INotificationWriter? Notifier => _sp.GetService<INotificationWriter>();

    private void Require(params string[] permissions)
    {
        if (_user.CustomerId is not null || permissions.Any(p => !_user.Has(p))) throw new ForbiddenException();
    }

    private sealed class BugRow
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public string Status { get; set; } = "";
        public string Severity { get; set; } = "";
        public long? AssigneeUserId { get; set; }
        public string? FixVersion { get; set; }
        public long? ProductId { get; set; }
    }

    private static async Task<BugRow> LoadRowAsync(SqlConnection c, IDbTransaction? tx, long id, bool forUpdate)
    {
        var row = await c.QuerySingleOrDefaultAsync<BugRow>($@"SELECT Id, Code, Title, Status, Severity, AssigneeUserId, FixVersion, ProductId
FROM sup.Bugs {(forUpdate ? "WITH (UPDLOCK, ROWLOCK)" : "")} WHERE Id=@id AND IsDeleted=0", new { id }, tx);
        return row ?? throw new NotFoundException("Bug", id);
    }

    // ================================================================ queries
    private const string ListSelect = @"
SELECT b.Id, b.Code, b.Title, b.ProductId, p.Name AS ProductName, b.ModuleId, m.Name AS ModuleName, b.AffectedVersion, b.Severity, b.Status,
       b.AssigneeUserId, a.FullName AS AssigneeName, b.FixVersion, b.CreatedAt, b.UpdatedAt,
       (SELECT COUNT(*) FROM sup.BugTickets bt JOIN sup.Tickets t ON t.Id = bt.TicketId AND t.IsDeleted = 0 WHERE bt.BugId = b.Id) AS TicketCount,
       (SELECT COUNT(*) FROM sup.BugTickets bt JOIN sup.Tickets t ON t.Id = bt.TicketId AND t.IsDeleted = 0 WHERE bt.BugId = b.Id AND t.Status <> 'CLOSED') AS OpenTicketCount
FROM sup.Bugs b LEFT JOIN crm.Products p ON p.Id = b.ProductId LEFT JOIN crm.ProductModules m ON m.Id = b.ModuleId LEFT JOIN sec.Users a ON a.Id = b.AssigneeUserId";

    public async Task<PagedResult<BugListItemDto>> ListAsync(BugListQuery q, CancellationToken ct = default)
    {
        Require(BugPermissions.View);
        new Validator().OneOf("status", q.Status, BugStatuses.All, required: false).OneOf("severity", q.Severity, TicketLevels.All, required: false).ThrowIfInvalid();
        var page = new PageRequest(q.Page, q.PageSize, q.Search);
        var p = new DynamicParameters();
        var where = new List<string> { "b.IsDeleted = 0" };
        if (!string.IsNullOrWhiteSpace(q.Search)) { where.Add("(b.Code LIKE @s OR b.Title LIKE @s OR b.FixVersion LIKE @s OR b.AffectedVersion LIKE @s)"); p.Add("s", SqlSort.Like(q.Search)); }
        if (q.Status is not null) { where.Add("b.Status = @status"); p.Add("status", q.Status); }
        if (q.OpenOnly == true) where.Add("b.Status NOT IN ('CLOSED','REJECTED','DUPLICATE')");
        if (q.Severity is not null) { where.Add("b.Severity = @severity"); p.Add("severity", q.Severity); }
        if (q.ProductId is not null) { where.Add("b.ProductId = @productId"); p.Add("productId", q.ProductId); }
        if (q.AssigneeUserId is not null) { where.Add("b.AssigneeUserId = @assignee"); p.Add("assignee", q.AssigneeUserId); }
        p.Add("offset", page.Offset); p.Add("take", page.SafePageSize);
        var w = string.Join(" AND ", where);
        await using var c = await _db.OpenAsync(ct);
        var total = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM sup.Bugs b WHERE {w}", p, cancellationToken: ct));
        var items = (await c.QueryAsync<BugListItemDto>(new CommandDefinition($@"{ListSelect} WHERE {w}
ORDER BY CASE WHEN b.Status IN ('CLOSED','REJECTED','DUPLICATE') THEN 1 ELSE 0 END,
  CASE b.Severity WHEN 'CRITICAL' THEN 0 WHEN 'HIGH' THEN 1 WHEN 'MEDIUM' THEN 2 ELSE 3 END, b.Id DESC
OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<BugListItemDto>(items, total, page.SafePage, page.SafePageSize);
    }

    private const string TicketLinkSelect = @"
SELECT b.Id AS BugId, b.Code AS BugCode, b.Title AS BugTitle, b.Status AS BugStatus, b.Severity AS BugSeverity, b.FixVersion,
       t.Id AS TicketId, t.Code AS TicketCode, t.Title AS TicketTitle, t.Status AS TicketStatus, t.Priority AS TicketPriority, t.CustomerId, cu.Name AS CustomerName,
       ta.FullName AS TicketAssigneeName, bt.LinkedAt, lu.FullName AS LinkedByName
FROM sup.BugTickets bt JOIN sup.Bugs b ON b.Id = bt.BugId AND b.IsDeleted = 0 JOIN sup.Tickets t ON t.Id = bt.TicketId AND t.IsDeleted = 0
JOIN crm.Customers cu ON cu.Id = t.CustomerId LEFT JOIN sec.Users ta ON ta.Id = t.AssigneeUserId LEFT JOIN sec.Users lu ON lu.Id = bt.LinkedBy";

    public async Task<BugDto> GetAsync(long id, CancellationToken ct = default)
    {
        Require(BugPermissions.View);
        await using var c = await _db.OpenAsync(ct);
        return await ReadAsync(c, null, id, ct);
    }

    private async Task<BugDto> ReadAsync(SqlConnection c, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var dto = await c.QuerySingleOrDefaultAsync<BugDto>(new CommandDefinition(@"
SELECT b.Id, b.Code, b.Title, b.Description, b.StepsToReproduce, b.ProductId, p.Name AS ProductName, p.ProductLine, b.ModuleId, m.Name AS ModuleName,
       b.AffectedVersion, b.Severity, b.Status, b.AssigneeUserId, a.FullName AS AssigneeName, b.FixVersion, b.DuplicateOfBugId, d.Code AS DuplicateOfCode,
       b.ResolutionNote, b.FixedAt, b.VerifiedAt, b.ClosedAt, b.CreatedAt, cu.FullName AS CreatedByName, b.UpdatedAt,
       CONVERT(VARCHAR(50), CAST(b.RowVersion AS VARBINARY(8)), 2) AS RowVersion
FROM sup.Bugs b LEFT JOIN crm.Products p ON p.Id = b.ProductId LEFT JOIN crm.ProductModules m ON m.Id = b.ModuleId LEFT JOIN sec.Users a ON a.Id = b.AssigneeUserId
LEFT JOIN sup.Bugs d ON d.Id = b.DuplicateOfBugId LEFT JOIN sec.Users cu ON cu.Id = b.CreatedBy
WHERE b.Id = @id AND b.IsDeleted = 0", new { id }, tx, cancellationToken: ct)) ?? throw new NotFoundException("Bug", id);
        dto.RowVersion = Convert.ToBase64String(Convert.FromHexString(dto.RowVersion));
        dto.NextStatuses = BugWorkflow.Next(dto.Status);
        dto.Tickets = (await c.QueryAsync<BugTicketDto>(new CommandDefinition($"{TicketLinkSelect} WHERE bt.BugId = @id ORDER BY bt.LinkedAt", new { id }, tx, cancellationToken: ct))).ToList();
        dto.History = (await c.QueryAsync<BugHistoryDto>(new CommandDefinition(@"
SELECT h.Id, h.Field, h.OldValue, h.NewValue, h.Note, u.FullName AS ChangedByName, h.ChangedAt
FROM sup.BugHistory h LEFT JOIN sec.Users u ON u.Id = h.ChangedBy WHERE h.BugId = @id ORDER BY h.ChangedAt DESC, h.Id DESC", new { id }, tx, cancellationToken: ct))).ToList();
        return dto;
    }

    /// <summary>Bugs linked to a ticket (shown on the ticket). Staff with tickets.view see the bug status even without bugs.view.</summary>
    public async Task<IReadOnlyList<BugTicketDto>> ListForTicketAsync(long ticketId, CancellationToken ct = default)
    {
        Require(SupportPermissions.TicketsView);
        await using var c = await _db.OpenAsync(ct);
        await EnsureTicketAsync(c, null, ticketId);
        return (await c.QueryAsync<BugTicketDto>(new CommandDefinition($"{TicketLinkSelect} WHERE bt.TicketId = @ticketId ORDER BY bt.LinkedAt DESC",
            new { ticketId }, cancellationToken: ct))).ToList();
    }

    // ================================================================ commands
    private sealed record Normalized(string Title, string Description, string? Steps, long? ProductId, long? ModuleId, string? AffectedVersion, string Severity,
        string? FixVersion, long? AssigneeUserId);

    private static Normalized Normalize(BugRequest r)
    {
        static string? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        new Validator()
            .Required("title", r.Title).Max("title", r.Title, 300)
            .Required("description", r.Description).Max("description", r.Description, 20_000)
            .Max("stepsToReproduce", r.StepsToReproduce, 20_000)
            .Max("affectedVersion", r.AffectedVersion, 50).Max("fixVersion", r.FixVersion, 50)
            .OneOf("severity", r.Severity, TicketLevels.All)
            .When(r.ModuleId is not null && r.ProductId is null, "moduleId", "Choose the product of the module.")
            .ThrowIfInvalid();
        return new Normalized(r.Title!.Trim(), r.Description!.Trim(), T(r.StepsToReproduce), r.ProductId, r.ModuleId, T(r.AffectedVersion), r.Severity!,
            T(r.FixVersion), r.AssigneeUserId);
    }

    private static async Task ValidateRefsAsync(SqlConnection c, IDbTransaction tx, long? productId, long? moduleId, long? assigneeUserId)
    {
        if (productId is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Products WHERE Id=@productId AND IsDeleted=0", new { productId }, tx) == 0)
            throw ValidationException.For("productId", "Product not found.");
        if (moduleId is not null && await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.ProductModules WHERE Id=@moduleId AND ProductId=@productId AND IsDeleted=0",
                new { moduleId, productId }, tx) == 0)
            throw ValidationException.For("moduleId", "The module does not belong to the product.");
        if (assigneeUserId is not null)
            await EnsureAssigneeAsync(c, tx, assigneeUserId.Value);
    }

    private static async Task EnsureAssigneeAsync(SqlConnection c, IDbTransaction tx, long assigneeUserId)
    {
        if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sec.Users WHERE Id=@assigneeUserId AND UserType='STAFF' AND IsActive=1 AND IsDeleted=0",
                new { assigneeUserId }, tx) == 0)
            throw ValidationException.For("assigneeUserId", "Assignee must be an active staff user.");
    }

    public async Task<long> CreateAsync(BugRequest r, CancellationToken ct = default)
    {
        Require(BugPermissions.Manage);
        var n = Normalize(r);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await ValidateRefsAsync(c, tx, n.ProductId, n.ModuleId, n.AssigneeUserId);
        var id = await InsertAsync(c, tx, n, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Bug {BugId} created by {UserId}", id, _user.UserId);
        return id;
    }

    private async Task<long> InsertAsync(SqlConnection c, IDbTransaction tx, Normalized n, CancellationToken ct, long? ticketId = null)
    {
        var id = await c.ExecuteScalarAsync<long>(@"
INSERT INTO sup.Bugs (Title, Description, StepsToReproduce, ProductId, ModuleId, AffectedVersion, Severity, Status, AssigneeUserId, FixVersion, CreatedBy)
OUTPUT INSERTED.Id VALUES (@Title, @Description, @Steps, @ProductId, @ModuleId, @AffectedVersion, @Severity, 'NEW', @AssigneeUserId, @FixVersion, @uid)",
            new { n.Title, n.Description, n.Steps, n.ProductId, n.ModuleId, n.AffectedVersion, n.Severity, n.AssigneeUserId, n.FixVersion, uid = _user.UserId }, tx);
        var code = await c.ExecuteScalarAsync<string>("SELECT Code FROM sup.Bugs WHERE Id=@id", new { id }, tx);
        await History(c, tx, id, "Status", null, BugStatuses.New, ticketId is null ? null : $"Từ ticket #{ticketId}");
        await _audit.WriteAsync(c, tx, "CREATE", "BUG", id, null, new { n.Title, n.Severity, n.ProductId, n.ModuleId, n.AffectedVersion, n.AssigneeUserId, ticketId }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(BugEvents.Created, "BUG", id,
            new { bugId = id, code, n.Title, n.Severity, n.ProductId, assigneeUserId = n.AssigneeUserId, ticketId }), ct);
        if (n.AssigneeUserId is { } a && a != _user.UserId && Notifier is { } notifier)
            await notifier.NotifyAsync(c, tx, a, "BUG_ASSIGNED", $"Bạn được giao bug {code} [{n.Severity}]", n.Title, $"/bugs/{id}", "BUG", id, ct);
        return id;
    }

    public async Task UpdateAsync(long id, BugRequest r, CancellationToken ct = default)
    {
        Require(BugPermissions.Manage);
        if (string.IsNullOrWhiteSpace(r.RowVersion)) throw ValidationException.For("rowVersion", "rowVersion is required.");
        var n = Normalize(r);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var before = await LoadRowAsync(c, tx, id, true);
        await ValidateRefsAsync(c, tx, n.ProductId, n.ModuleId, null);
        byte[] rv;
        try { rv = Convert.FromBase64String(r.RowVersion); }
        catch (FormatException) { throw ValidationException.For("rowVersion", "Invalid rowVersion."); }
        var updated = await c.ExecuteAsync(@"
UPDATE sup.Bugs SET Title=@Title, Description=@Description, StepsToReproduce=@Steps, ProductId=@ProductId, ModuleId=@ModuleId, AffectedVersion=@AffectedVersion,
  Severity=@Severity, FixVersion=@FixVersion, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id AND RowVersion=@rv", new { id, n.Title, n.Description, n.Steps, n.ProductId, n.ModuleId, n.AffectedVersion, n.Severity, n.FixVersion, uid = _user.UserId, rv }, tx);
        if (updated == 0) throw new ConflictException("The bug was modified by someone else. Reload and try again.");
        if (before.Severity != n.Severity) await History(c, tx, id, "Severity", before.Severity, n.Severity, null);
        if (before.FixVersion != n.FixVersion) await History(c, tx, id, "FixVersion", before.FixVersion, n.FixVersion, null);
        await _audit.WriteAsync(c, tx, "UPDATE", "BUG", id, new { before.Title, before.Severity, before.FixVersion, before.ProductId },
            new { n.Title, n.Severity, n.FixVersion, n.ProductId, n.ModuleId, n.AffectedVersion }, ct);
        await tx.CommitAsync(ct);
    }

    public async Task AssignAsync(long id, BugAssignRequest r, CancellationToken ct = default)
    {
        Require(BugPermissions.Manage);
        if (r.AssigneeUserId is null) throw ValidationException.For("assigneeUserId", "assigneeUserId is required.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var b = await LoadRowAsync(c, tx, id, true);
        await EnsureAssigneeAsync(c, tx, r.AssigneeUserId.Value);
        if (b.AssigneeUserId == r.AssigneeUserId) { await tx.CommitAsync(ct); return; }
        await c.ExecuteAsync("UPDATE sup.Bugs SET AssigneeUserId=@a, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id", new { id, a = r.AssigneeUserId, uid = _user.UserId }, tx);
        var names = (await c.QueryAsync<(long Id, string FullName)>("SELECT Id, FullName FROM sec.Users WHERE Id IN @ids",
            new { ids = new[] { b.AssigneeUserId ?? -1, r.AssigneeUserId.Value } }, tx)).ToDictionary(x => x.Id, x => x.FullName);
        await History(c, tx, id, "Assignee", b.AssigneeUserId is { } o && names.TryGetValue(o, out var on) ? on : null, names.GetValueOrDefault(r.AssigneeUserId.Value), null);
        await _audit.WriteAsync(c, tx, "ASSIGN", "BUG", id, new { b.AssigneeUserId }, new { r.AssigneeUserId }, ct);
        if (r.AssigneeUserId != _user.UserId && Notifier is { } n)
            await n.NotifyAsync(c, tx, r.AssigneeUserId.Value, "BUG_ASSIGNED", $"Bạn được giao bug {b.Code} [{b.Severity}]", b.Title, $"/bugs/{id}", "BUG", id, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Moves the bug through <see cref="BugWorkflow"/>. FIXED needs the fix version (given or already on the bug); DUPLICATE needs the original
    /// bug (not itself, not a duplicate); REJECTED / failed verification / reopen need a note. FIXED and VERIFIED tell every linked ticket that is
    /// not closed: internal comment + ticket history + notification to the ticket's assignee.
    /// </summary>
    public async Task ChangeStatusAsync(long id, BugStatusRequest r, CancellationToken ct = default)
    {
        Require(BugPermissions.Manage);
        new Validator().OneOf("status", r.Status, BugStatuses.All).Max("note", r.Note, 2000).Max("fixVersion", r.FixVersion, 50).ThrowIfInvalid();
        var to = r.Status!;
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var b = await LoadRowAsync(c, tx, id, true);
        if (b.Status == to) { await tx.CommitAsync(ct); return; }
        BugWorkflow.EnsureTransition(b.Status, to);
        if (BugWorkflow.RequiresNote(b.Status, to) && note is null)
            throw ValidationException.For("note", $"A note is required to move the bug from {b.Status} to {to}.");
        var fixVersion = string.IsNullOrWhiteSpace(r.FixVersion) ? b.FixVersion : r.FixVersion.Trim();
        if (to == BugStatuses.Fixed && fixVersion is null)
            throw ValidationException.For("fixVersion", "The fix version is required to mark the bug FIXED.");
        long? duplicateOf = null;
        if (to == BugStatuses.Duplicate)
        {
            duplicateOf = r.DuplicateOfBugId ?? throw ValidationException.For("duplicateOfBugId", "Choose the original bug.");
            if (duplicateOf == id) throw ValidationException.For("duplicateOfBugId", "A bug cannot duplicate itself.");
            var original = await c.QuerySingleOrDefaultAsync<(long Id, string Status)>(
                "SELECT Id, Status FROM sup.Bugs WHERE Id=@duplicateOf AND IsDeleted=0", new { duplicateOf }, tx);
            if (original.Id == 0) throw ValidationException.For("duplicateOfBugId", "Original bug not found.");
            if (original.Status == BugStatuses.Duplicate) throw ValidationException.For("duplicateOfBugId", "The original bug is itself a duplicate; choose its original.");
        }
        var now = _clock.UtcNow;
        await c.ExecuteAsync(@"
UPDATE sup.Bugs SET Status=@to, FixVersion=@fixVersion,
  DuplicateOfBugId = CASE WHEN @to='DUPLICATE' THEN @duplicateOf WHEN @to='NEW' THEN NULL ELSE DuplicateOfBugId END,
  ResolutionNote = CASE WHEN @note IS NOT NULL THEN @note ELSE ResolutionNote END,
  FixedAt = CASE WHEN @to='FIXED' THEN @now WHEN @to IN ('IN_PROGRESS','CONFIRMED','NEW') THEN NULL ELSE FixedAt END,
  VerifiedAt = CASE WHEN @to='VERIFIED' THEN @now WHEN @to IN ('IN_PROGRESS','CONFIRMED','NEW') THEN NULL ELSE VerifiedAt END,
  ClosedAt = CASE WHEN @to IN ('CLOSED','REJECTED','DUPLICATE') THEN @now ELSE NULL END,
  UpdatedAt=@now, UpdatedBy=@uid
WHERE Id=@id", new { id, to, fixVersion, duplicateOf, note, now, uid = _user.UserId }, tx);
        await History(c, tx, id, "Status", b.Status, to, note);
        if (fixVersion != b.FixVersion) await History(c, tx, id, "FixVersion", b.FixVersion, fixVersion, null);
        if (duplicateOf is not null)
        {
            // the tickets of the duplicate follow the original bug
            await c.ExecuteAsync(@"INSERT INTO sup.BugTickets (BugId, TicketId, LinkedBy)
SELECT @duplicateOf, bt.TicketId, @uid FROM sup.BugTickets bt WHERE bt.BugId=@id
  AND NOT EXISTS (SELECT 1 FROM sup.BugTickets x WHERE x.BugId=@duplicateOf AND x.TicketId=bt.TicketId)", new { id, duplicateOf, uid = _user.UserId }, tx);
        }
        var informed = BugStatuses.FixDelivered.Contains(to) ? await InformTicketsAsync(c, tx, b, to, fixVersion, ct) : 0;
        await _audit.WriteAsync(c, tx, "STATUS", "BUG", id, new { b.Status, b.FixVersion }, new { Status = to, fixVersion, duplicateOf, note, ticketsInformed = informed }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(BugEvents.StatusChanged, "BUG", id,
            new { bugId = id, code = b.Code, from = b.Status, to, fixVersion, duplicateOfBugId = duplicateOf, ticketsInformed = informed }), ct);
        if (b.AssigneeUserId is { } assignee && assignee != _user.UserId && to is BugStatuses.Rejected or BugStatuses.Duplicate or BugStatuses.Verified or BugStatuses.Closed
            && Notifier is { } n)
            await n.NotifyAsync(c, tx, assignee, "BUG_STATUS", $"Bug {b.Code} chuyển sang {to}", note, $"/bugs/{id}", "BUG", id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Bug {BugId} {From} -> {To} by {UserId}; {Tickets} linked ticket(s) informed", id, b.Status, to, _user.UserId, informed);
    }

    /// <summary>Internal comment + history on every linked ticket that is not closed, and a notification to its assignee. Returns the number of tickets.</summary>
    private async Task<int> InformTicketsAsync(SqlConnection c, IDbTransaction tx, BugRow b, string to, string? fixVersion, CancellationToken ct)
    {
        var tickets = (await c.QueryAsync<(long Id, string Code, long? AssigneeUserId)>(@"
SELECT t.Id, t.Code, t.AssigneeUserId FROM sup.BugTickets bt JOIN sup.Tickets t ON t.Id = bt.TicketId
WHERE bt.BugId=@Id AND t.IsDeleted=0 AND t.Status <> 'CLOSED'", new { b.Id }, tx)).ToList();
        if (tickets.Count == 0) return 0;
        var what = to == BugStatuses.Fixed ? "đã được sửa" : "đã được kiểm thử xác nhận";
        var body = $"Bug {b.Code} \"{b.Title}\" {what}{(fixVersion is null ? "" : $" (phiên bản {fixVersion})")}. Kiểm tra lại với khách hàng và cập nhật ticket.";
        var author = _user.UserId ?? throw new ForbiddenException();
        foreach (var t in tickets)
        {
            await c.ExecuteAsync("INSERT INTO sup.TicketComments (TicketId, AuthorUserId, Body, IsInternal) VALUES (@Id, @author, @body, 1)", new { t.Id, author, body }, tx);
            await c.ExecuteAsync("INSERT INTO sup.TicketHistory (TicketId, Field, OldValue, NewValue, Note, ChangedBy) VALUES (@Id, 'Bug', NULL, @value, @fixVersion, @author)",
                new { t.Id, value = $"{b.Code}:{to}", fixVersion, author }, tx);
            if (t.AssigneeUserId is { } a && Notifier is { } n)
                await n.NotifyAsync(c, tx, a, "TICKET_BUG_FIXED", $"Ticket {t.Code}: bug {b.Code} {what}", body, $"/tickets/{t.Id}", "TICKET", t.Id, ct);
        }
        return tickets.Count;
    }

    // ================================================================ tickets ↔ bugs
    private sealed record TicketInfo(long Id, string Code, string Title, string Description, string TicketType, string Impact, string Status, long? ProductId,
        string? SoftwareVersion, long CustomerId);

    private static async Task<TicketInfo> EnsureTicketAsync(SqlConnection c, IDbTransaction? tx, long ticketId)
    {
        var t = await c.QuerySingleOrDefaultAsync<TicketInfo>(@"SELECT Id, Code, Title, Description, TicketType, Impact, Status, ProductId, SoftwareVersion, CustomerId
FROM sup.Tickets WHERE Id=@ticketId AND IsDeleted=0", new { ticketId }, tx);
        return t ?? throw new NotFoundException("Ticket", ticketId);
    }

    /// <summary>
    /// Creates a bug from a defect ticket and links both (sup.BugTickets + sup.TicketConversions BUG). Development requests (change / feature /
    /// upgrade tickets) are refused: they go through a change request and the contract scope check instead. A ticket already linked to a bug that
    /// is still being handled cannot be converted again (link it instead).
    /// </summary>
    public async Task<long> ConvertTicketAsync(long ticketId, ConvertTicketToBugRequest r, CancellationToken ct = default)
    {
        Require(BugPermissions.Manage, SupportPermissions.TicketsManage);
        new Validator().Max("title", r.Title, 300).Max("stepsToReproduce", r.StepsToReproduce, 20_000).OneOf("severity", r.Severity, TicketLevels.All, required: false)
            .Max("note", r.Note, 1000).ThrowIfInvalid();
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync("SELECT Id FROM sup.Tickets WITH (UPDLOCK, ROWLOCK) WHERE Id=@ticketId", new { ticketId }, tx);
        var t = await EnsureTicketAsync(c, tx, ticketId);
        if (BugWorkflow.NonDefectTicketTypes.Contains(t.TicketType))
            throw new BusinessRuleException("ticket_not_a_defect",
                $"Ticket {t.Code} is a {t.TicketType} request, not a defect: create a change request (scope check) instead of a bug.");
        var live = await c.ExecuteScalarAsync<string?>(@"SELECT TOP 1 b.Code FROM sup.BugTickets bt JOIN sup.Bugs b ON b.Id = bt.BugId
WHERE bt.TicketId=@ticketId AND b.IsDeleted=0 AND b.Status NOT IN ('CLOSED','REJECTED','DUPLICATE')", new { ticketId }, tx);
        if (live is not null) throw new BusinessRuleException("ticket_already_linked", $"Ticket {t.Code} is already linked to bug {live}.");
        var n = new Normalized(string.IsNullOrWhiteSpace(r.Title) ? t.Title : r.Title.Trim(), $"Từ ticket {t.Code}:\n{t.Description}",
            string.IsNullOrWhiteSpace(r.StepsToReproduce) ? null : r.StepsToReproduce.Trim(), t.ProductId, r.ModuleId, t.SoftwareVersion,
            r.Severity ?? t.Impact, null, r.AssigneeUserId);
        await ValidateRefsAsync(c, tx, n.ProductId, n.ModuleId, n.AssigneeUserId);
        var bugId = await InsertAsync(c, tx, n, ct, ticketId);
        await c.ExecuteAsync("INSERT INTO sup.BugTickets (BugId, TicketId, LinkedBy) VALUES (@bugId, @ticketId, @uid)", new { bugId, ticketId, uid = _user.UserId }, tx);
        await c.ExecuteAsync("INSERT INTO sup.TicketConversions (TicketId, TargetType, TargetId, Note, CreatedBy) VALUES (@ticketId, 'BUG', @bugId, @note, @uid)",
            new { ticketId, bugId, note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(), uid = _user.UserId }, tx);
        var code = await c.ExecuteScalarAsync<string>("SELECT Code FROM sup.Bugs WHERE Id=@bugId", new { bugId }, tx);
        await c.ExecuteAsync("INSERT INTO sup.TicketHistory (TicketId, Field, OldValue, NewValue, Note, ChangedBy) VALUES (@ticketId, 'Bug', NULL, @value, @note, @uid)",
            new { ticketId, value = $"{code}:{BugStatuses.New}", note = "Chuyển thành bug phát triển", uid = _user.UserId }, tx);
        await _audit.WriteAsync(c, tx, "CONVERT_BUG", "TICKET", ticketId, null, new { bugId, code }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Ticket {TicketId} converted to bug {BugId} by {UserId}", ticketId, bugId, _user.UserId);
        return bugId;
    }

    /// <summary>Links a ticket to an existing bug that is still being handled (a closed / rejected / duplicate bug cannot receive tickets).</summary>
    public async Task LinkTicketAsync(long bugId, BugLinkTicketRequest r, CancellationToken ct = default)
    {
        Require(BugPermissions.Manage, SupportPermissions.TicketsView);
        var ticketId = r.TicketId ?? throw ValidationException.For("ticketId", "ticketId is required.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var b = await LoadRowAsync(c, tx, bugId, true);
        var t = await EnsureTicketAsync(c, tx, ticketId);
        if (BugWorkflow.IsTerminal(b.Status))
            throw new BusinessRuleException("bug_closed", $"Bug {b.Code} is {b.Status}; link the ticket to an open bug.");
        if (BugWorkflow.NonDefectTicketTypes.Contains(t.TicketType))
            throw new BusinessRuleException("ticket_not_a_defect", $"Ticket {t.Code} is a {t.TicketType} request, not a defect.");
        var inserted = await c.ExecuteAsync(@"INSERT INTO sup.BugTickets (BugId, TicketId, LinkedBy)
SELECT @bugId, @ticketId, @uid WHERE NOT EXISTS (SELECT 1 FROM sup.BugTickets WHERE BugId=@bugId AND TicketId=@ticketId)", new { bugId, ticketId, uid = _user.UserId }, tx);
        if (inserted > 0)
        {
            await History(c, tx, bugId, "Ticket", null, t.Code, null);
            await c.ExecuteAsync("INSERT INTO sup.TicketHistory (TicketId, Field, OldValue, NewValue, Note, ChangedBy) VALUES (@ticketId, 'Bug', NULL, @value, @note, @uid)",
                new { ticketId, value = $"{b.Code}:{b.Status}", note = "Liên kết với bug", uid = _user.UserId }, tx);
            await _audit.WriteAsync(c, tx, "LINK_TICKET", "BUG", bugId, null, new { ticketId, ticketCode = t.Code }, ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task UnlinkTicketAsync(long bugId, long ticketId, CancellationToken ct = default)
    {
        Require(BugPermissions.Manage, SupportPermissions.TicketsView);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await LoadRowAsync(c, tx, bugId, true);
        var t = await EnsureTicketAsync(c, tx, ticketId);
        if (await c.ExecuteAsync("DELETE FROM sup.BugTickets WHERE BugId=@bugId AND TicketId=@ticketId", new { bugId, ticketId }, tx) == 0)
            throw new NotFoundException("BugTicket", ticketId);
        await History(c, tx, bugId, "Ticket", t.Code, null, "Bỏ liên kết");
        await _audit.WriteAsync(c, tx, "UNLINK_TICKET", "BUG", bugId, new { ticketId, ticketCode = t.Code }, null, ct);
        await tx.CommitAsync(ct);
    }

    private Task History(SqlConnection c, IDbTransaction tx, long bugId, string field, string? oldValue, string? newValue, string? note) =>
        c.ExecuteAsync("INSERT INTO sup.BugHistory (BugId, Field, OldValue, NewValue, Note, ChangedBy) VALUES (@bugId, @field, @oldValue, @newValue, @note, @uid)",
            new { bugId, field, oldValue, newValue, note, uid = _user.UserId }, tx);
}
