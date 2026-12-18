using System.Data;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

public sealed class TrialDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public long? ApplicationId { get; set; }
    public string? ApplicationCode { get; set; }
    public long? LeadId { get; set; }
    public string? LeadCode { get; set; }
    public string? LeadName { get; set; }
    public long? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public long? ProductId { get; set; }
    public string? ProductCode { get; set; }
    public string? ProductName { get; set; }
    public string ProductLine { get; set; } = "";
    public string? TrialPlan { get; set; }
    public string? ExternalRef { get; set; }
    public int DurationDays { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? DaysRemaining { get; set; }
    public string? InstanceRef { get; set; }
    public string Status { get; set; } = "";
    public long? ConvertedContractId { get; set; }
    public string? ConvertedContractCode { get; set; }
    public string? StatusReason { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed record TrialListQuery(long? CustomerId = null, long? LeadId = null, string? Status = null, int Page = 1, int PageSize = 50);
public sealed record CreateTrialRequest(long? CustomerId, long? LeadId, long? ProductId, int? DurationDays, string? TrialPlan, long? ApplicationId,
    string? ExternalRef, string? Notes);
public sealed record ActivateTrialRequest(DateTime? StartDate, DateTime? EndDate, string? InstanceRef);
public sealed record ExtendTrialRequest(DateTime? EndDate, string? Reason);
public sealed record ConvertTrialRequest(long? ContractId, string? Reason);
public sealed record CancelTrialRequest(string? Reason);

/// <summary>
/// Product trials (crm.ProductTrials): created by website trial requests (trial-requests endpoint) or by staff, activated by staff or
/// by the website's trial.activated event, extended, converted to a contract, cancelled, or expired by the daily job.
/// Every status change publishes trial.status_changed (outbound webhook subscriptions). Visibility: customers.view on the trial's
/// customer, or leads.view on its lead, within the user's data scope; changes need trials.manage.
/// </summary>
public sealed class TrialService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly INotificationWriter _notify;
    private readonly IClock _clock;
    private readonly ILogger<TrialService> _log;

    public TrialService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, INotificationWriter notify,
        IClock clock, ILogger<TrialService> log)
    {
        _db = db; _user = user; _audit = audit; _events = events; _notify = notify; _clock = clock; _log = log;
    }

    private const string Columns = @"t.Id, t.Code, t.ApplicationId, a.Code AS ApplicationCode, t.LeadId, l.Code AS LeadCode, l.FullName AS LeadName,
    t.CustomerId, cu.Name AS CustomerName, t.ProductId, pr.Code AS ProductCode, pr.Name AS ProductName, t.ProductLine, t.TrialPlan, t.ExternalRef,
    t.DurationDays, t.StartDate, t.EndDate, CASE WHEN t.Status = 'ACTIVE' AND t.EndDate IS NOT NULL THEN DATEDIFF(DAY, @today, t.EndDate) END AS DaysRemaining,
    t.InstanceRef, t.Status, t.ConvertedContractId, ct.Code AS ConvertedContractCode, t.StatusReason, t.Notes, t.CreatedAt, t.UpdatedAt";
    private const string From = @"crm.ProductTrials t
LEFT JOIN intg.IntegrationApplications a ON a.Id = t.ApplicationId
LEFT JOIN crm.Leads l ON l.Id = t.LeadId
LEFT JOIN crm.Customers cu ON cu.Id = t.CustomerId
LEFT JOIN crm.Products pr ON pr.Id = t.ProductId
LEFT JOIN sales.Contracts ct ON ct.Id = t.ConvertedContractId";

    /// <summary>Visibility predicate on alias t (customer in scope with customers.view, or lead in scope with leads.view).</summary>
    private (string Sql, DynamicParameters P) Visibility()
    {
        var (cs, p) = DataScopeFilter.For(_user, "vc.OwnerUserId");
        var ls = cs.Replace("vc.OwnerUserId", "vl.OwnerUserId"); // same scope parameters for both owner columns
        p.Add("canCust", _user.Has(Permissions.CustomersView));
        p.Add("canLead", _user.Has(Permissions.LeadsView));
        p.Add("today", VietnamTime.Today(_clock));
        return ($@"((@canCust = 1 AND t.CustomerId IS NOT NULL AND EXISTS (SELECT 1 FROM crm.Customers vc WHERE vc.Id = t.CustomerId AND vc.IsDeleted = 0 AND {cs}))
  OR (@canLead = 1 AND t.LeadId IS NOT NULL AND EXISTS (SELECT 1 FROM crm.Leads vl WHERE vl.Id = t.LeadId AND vl.IsDeleted = 0 AND {ls})))", p);
    }

    public async Task<PagedResult<TrialDto>> ListAsync(TrialListQuery q, CancellationToken ct = default)
    {
        if (!_user.Has(Permissions.CustomersView) && !_user.Has(Permissions.LeadsView)) throw new ForbiddenException();
        var (vis, p) = Visibility();
        var pr = new PageRequest(q.Page, q.PageSize);
        p.Add("customerId", q.CustomerId);
        p.Add("leadId", q.LeadId);
        p.Add("status", string.IsNullOrWhiteSpace(q.Status) ? null : q.Status.Trim().ToUpperInvariant());
        p.Add("offset", pr.Offset);
        p.Add("size", pr.SafePageSize);
        var where = $@"WHERE {vis} AND (@customerId IS NULL OR t.CustomerId = @customerId)
  AND (@leadId IS NULL OR t.LeadId = @leadId OR (t.CustomerId IS NOT NULL AND t.CustomerId = (SELECT CustomerId FROM crm.Leads WHERE Id = @leadId)))
  AND (@status IS NULL OR t.Status = @status)";
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.ProductTrials t {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<TrialDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} {where} ORDER BY t.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<TrialDto>(items.ToList(), total, pr.SafePage, pr.SafePageSize);
    }

    public async Task<TrialDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, id, ct);
    }

    private async Task<TrialDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (vis, p) = Visibility();
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<TrialDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE t.Id = @id AND {vis}", p, tx, cancellationToken: ct)) ?? throw new NotFoundException("Trial", id);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ------------------------------------------------------------------ staff actions
    public async Task<TrialDto> CreateAsync(CreateTrialRequest r, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (r.CustomerId is null && r.LeadId is null) errors["customerId"] = new[] { "Cần khách hàng hoặc lead / customerId or leadId is required." };
        if (r.ProductId is null) errors["productId"] = new[] { "Sản phẩm là bắt buộc / productId is required." };
        if (r.DurationDays is { } d && (d < 1 || d > TrialStatuses.MaxDays)) errors["durationDays"] = new[] { $"1..{TrialStatuses.MaxDays}" };
        if (Clean(r.TrialPlan) is { Length: > 50 }) errors["trialPlan"] = new[] { "≤ 50" };
        if (Clean(r.ExternalRef) is { Length: > 200 }) errors["externalRef"] = new[] { "≤ 200" };
        if (Clean(r.Notes) is { Length: > 2000 }) errors["notes"] = new[] { "≤ 2000" };
        if (errors.Count > 0) throw new ValidationException("One or more fields are invalid.", errors);

        await using var conn = await _db.OpenAsync(ct);
        // the party must be visible to the caller
        long? customerId = r.CustomerId, leadId = r.LeadId;
        if (leadId is { } lid)
        {
            var (ls, lp) = DataScopeFilter.For(_user, "l.OwnerUserId");
            lp.Add("lid", lid);
            var leadCustomer = await conn.QuerySingleOrDefaultAsync<LeadRow>(new CommandDefinition(
                $"SELECT l.CustomerId, l.ProductLine FROM crm.Leads l WHERE l.Id = @lid AND l.IsDeleted = 0 AND {ls}", lp, cancellationToken: ct));
            if (leadCustomer is null || !_user.Has(Permissions.LeadsView)) throw new NotFoundException("Lead", lid);
            customerId ??= leadCustomer.CustomerId;
        }
        if (r.CustomerId is { } cid)
        {
            var (cs, cp) = DataScopeFilter.For(_user, "c.OwnerUserId");
            cp.Add("cid", cid);
            if (!_user.Has(Permissions.CustomersView) || await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                    $"SELECT COUNT(*) FROM crm.Customers c WHERE c.Id = @cid AND c.IsDeleted = 0 AND {cs}", cp, cancellationToken: ct)) == 0)
                throw new NotFoundException("Customer", cid);
        }
        var product = await conn.QuerySingleOrDefaultAsync<ProductRow>(new CommandDefinition(
            "SELECT Id, ProductLine FROM crm.Products WHERE Id = @id AND IsDeleted = 0 AND IsActive = 1", new { id = r.ProductId }, cancellationToken: ct))
            ?? throw ValidationException.For("productId", "Sản phẩm không tồn tại hoặc ngừng kinh doanh / product not found or inactive.");
        if (r.ApplicationId is { } appId && await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM intg.IntegrationApplications WHERE Id = @appId", new { appId }, cancellationToken: ct)) == 0)
            throw ValidationException.For("applicationId", "Ứng dụng không tồn tại / application not found.");

        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.ProductTrials (ApplicationId, LeadId, CustomerId, ProductId, ProductLine, TrialPlan, ExternalRef, DurationDays, Notes, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@ApplicationId, @leadId, @customerId, @pid, @line, @plan, @ext, @days, @notes, @now, @userId)",
            new
            {
                r.ApplicationId, leadId, customerId, pid = product.Id, line = product.ProductLine, plan = Clean(r.TrialPlan), ext = Clean(r.ExternalRef),
                days = r.DurationDays ?? TrialStatuses.DefaultDays, notes = Clean(r.Notes), now = _clock.UtcNow, userId = _user.UserId
            }, tx, cancellationToken: ct));
        await PublishAsync(conn, tx, id, null, TrialStatuses.Requested, null, null, ct);
        await _audit.WriteAsync(conn, tx, "CREATE", "TRIAL", id, null, new { leadId, customerId, productId = product.Id, r.DurationDays, r.ApplicationId }, ct);
        await tx.CommitAsync(ct);
        return await LoadAsync(conn, null, id, ct);
    }

    private sealed class ProductRow { public long Id { get; set; } public string ProductLine { get; set; } = ""; }
    private sealed class LeadRow { public long? CustomerId { get; set; } public string? ProductLine { get; set; } }

    private sealed class TrialState
    {
        public long Id { get; set; }
        public string Status { get; set; } = "";
        public long? CustomerId { get; set; }
        public long? LeadId { get; set; }
        public int DurationDays { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
    }

    private async Task<(SqlConnection, SqlTransaction, TrialState)> BeginChangeAsync(long id, CancellationToken ct)
    {
        var conn = await _db.OpenAsync(ct);
        try
        {
            await LoadAsync(conn, null, id, ct); // visibility → 404
            var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            var state = await conn.QuerySingleAsync<TrialState>(new CommandDefinition(
                "SELECT Id, Status, CustomerId, LeadId, DurationDays, StartDate, EndDate FROM crm.ProductTrials WITH (UPDLOCK, ROWLOCK) WHERE Id = @id",
                new { id }, tx, cancellationToken: ct));
            return (conn, tx, state);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    private static BusinessRuleException InvalidTransition(string from, string to) =>
        new("trial_invalid_transition", $"A {from} trial cannot be changed to {to}.");

    public async Task<TrialDto> ActivateAsync(long id, ActivateTrialRequest r, CancellationToken ct = default)
    {
        if (Clean(r.InstanceRef) is { Length: > 300 }) throw ValidationException.For("instanceRef", "≤ 300");
        var (conn, tx, s) = await BeginChangeAsync(id, ct);
        await using (conn)
        await using (tx)
        {
            if (s.Status != TrialStatuses.Requested) throw InvalidTransition(s.Status, TrialStatuses.Active);
            var start = (r.StartDate ?? VietnamTime.Today(_clock)).Date;
            var end = (r.EndDate ?? start.AddDays(s.DurationDays - 1)).Date;
            ValidatePeriod(start, end);
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.ProductTrials SET Status = 'ACTIVE', StartDate = @start, EndDate = @end, InstanceRef = COALESCE(@inst, InstanceRef), StatusReason = NULL,
    UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @id",
                new { id, start, end, inst = Clean(r.InstanceRef), now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
            await PublishAsync(conn, tx, id, s.Status, TrialStatuses.Active, null, null, ct);
            await _audit.WriteAsync(conn, tx, "ACTIVATE", "TRIAL", id, new { s.Status }, new { Status = TrialStatuses.Active, start, end }, ct);
            await tx.CommitAsync(ct);
            return await LoadAsync(conn, null, id, ct);
        }
    }

    private static void ValidatePeriod(DateTime start, DateTime end)
    {
        if (end < start) throw ValidationException.For("endDate", "Ngày kết thúc phải sau ngày bắt đầu / endDate must not be before startDate.");
        if ((end - start).TotalDays + 1 > TrialStatuses.MaxDays)
            throw ValidationException.For("endDate", $"Tối đa {TrialStatuses.MaxDays} ngày / at most {TrialStatuses.MaxDays} days.");
    }

    public async Task<TrialDto> ExtendAsync(long id, ExtendTrialRequest r, CancellationToken ct = default)
    {
        if (r.EndDate is null) throw ValidationException.For("endDate", "Ngày kết thúc là bắt buộc / endDate is required.");
        if (Clean(r.Reason) is { Length: > 1000 }) throw ValidationException.For("reason", "≤ 1000");
        var (conn, tx, s) = await BeginChangeAsync(id, ct);
        await using (conn)
        await using (tx)
        {
            if (s.Status is not (TrialStatuses.Active or TrialStatuses.Expired)) throw InvalidTransition(s.Status, TrialStatuses.Active);
            var end = r.EndDate.Value.Date;
            if (end <= s.EndDate || end < VietnamTime.Today(_clock))
                throw ValidationException.For("endDate", "Ngày kết thúc mới phải sau ngày cũ và không ở quá khứ / new endDate must be later than the current one and not in the past.");
            ValidatePeriod(s.StartDate!.Value, end);
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.ProductTrials SET Status = 'ACTIVE', EndDate = @end, StatusReason = @reason, UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @id",
                new { id, end, reason = Clean(r.Reason), now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
            await PublishAsync(conn, tx, id, s.Status, TrialStatuses.Active, "extended", null, ct);
            await _audit.WriteAsync(conn, tx, "EXTEND", "TRIAL", id, new { s.Status, s.EndDate }, new { Status = TrialStatuses.Active, EndDate = end, reason = Clean(r.Reason) }, ct);
            await tx.CommitAsync(ct);
            return await LoadAsync(conn, null, id, ct);
        }
    }

    public async Task<TrialDto> ConvertAsync(long id, ConvertTrialRequest r, CancellationToken ct = default)
    {
        if (Clean(r.Reason) is { Length: > 1000 }) throw ValidationException.For("reason", "≤ 1000");
        var (conn, tx, s) = await BeginChangeAsync(id, ct);
        await using (conn)
        await using (tx)
        {
            if (s.Status is not (TrialStatuses.Requested or TrialStatuses.Active or TrialStatuses.Expired)) throw InvalidTransition(s.Status, TrialStatuses.Converted);
            if (r.ContractId is { } contractId)
            {
                var contractCustomer = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT CustomerId FROM sales.Contracts WHERE Id = @contractId AND IsDeleted = 0 AND Status <> 'CANCELLED'", new { contractId }, tx, cancellationToken: ct));
                var trialCustomer = s.CustomerId ?? await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT CustomerId FROM crm.Leads WHERE Id = @lead", new { lead = s.LeadId }, tx, cancellationToken: ct));
                if (contractCustomer is null || trialCustomer is null || contractCustomer != trialCustomer)
                    throw new BusinessRuleException("trial_contract_mismatch", "The contract does not belong to the trial's customer.");
                if (s.CustomerId is null)
                    await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.ProductTrials SET CustomerId = @c WHERE Id = @id", new { c = trialCustomer, id }, tx, cancellationToken: ct));
            }
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.ProductTrials SET Status = 'CONVERTED', ConvertedContractId = @contractId, StatusReason = @reason, UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @id",
                new { id, r.ContractId, reason = Clean(r.Reason), now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
            await PublishAsync(conn, tx, id, s.Status, TrialStatuses.Converted, null, null, ct);
            await _audit.WriteAsync(conn, tx, "CONVERT", "TRIAL", id, new { s.Status }, new { Status = TrialStatuses.Converted, r.ContractId }, ct);
            await tx.CommitAsync(ct);
            return await LoadAsync(conn, null, id, ct);
        }
    }

    public async Task<TrialDto> CancelAsync(long id, CancelTrialRequest r, CancellationToken ct = default)
    {
        var reason = Clean(r.Reason);
        if (reason is null || reason.Length > 1000) throw ValidationException.For("reason", "Lý do là bắt buộc (≤ 1000) / reason is required.");
        var (conn, tx, s) = await BeginChangeAsync(id, ct);
        await using (conn)
        await using (tx)
        {
            if (s.Status is not (TrialStatuses.Requested or TrialStatuses.Active)) throw InvalidTransition(s.Status, TrialStatuses.Cancelled);
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.ProductTrials SET Status = 'CANCELLED', StatusReason = @reason, UpdatedAt = @now, UpdatedBy = @userId WHERE Id = @id",
                new { id, reason, now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
            await PublishAsync(conn, tx, id, s.Status, TrialStatuses.Cancelled, null, null, ct);
            await _audit.WriteAsync(conn, tx, "CANCEL", "TRIAL", id, new { s.Status }, new { Status = TrialStatuses.Cancelled, reason }, ct);
            await tx.CommitAsync(ct);
            return await LoadAsync(conn, null, id, ct);
        }
    }

    private Task PublishAsync(IDbConnection conn, IDbTransaction tx, long id, string? from, string to, string? change, long? originApp, CancellationToken ct) =>
        _events.PublishAsync(conn, tx, new DomainEventMessage(OutboundEvents.TrialStatusChanged, "TRIAL", id,
            new { trialId = id, from, to, change }, ActorUserId: _user.UserId, OriginApplicationId: originApp), ct);

    // ------------------------------------------------------------------ website (public API)
    /// <summary>Creates the trial of a website trial request (idempotent per request). Returns the trial code.</summary>
    public async Task<string> CreateFromWebsiteAsync(IntegrationCaller caller, long requestId, InboundLeadPayload payload, long leadId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var existing = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Code FROM crm.ProductTrials WHERE RequestId = @requestId",
            new { requestId }, cancellationToken: ct));
        if (existing is not null) return existing;
        var lead = await conn.QuerySingleAsync<LeadRow>(new CommandDefinition(
            "SELECT CustomerId, ProductLine FROM crm.Leads WHERE Id = @leadId", new { leadId }, cancellationToken: ct));
        var line = Clean(payload.ProductLine)?.ToUpperInvariant() ?? lead.ProductLine ?? caller.ProductLine;
        var product = Clean(payload.ProductCode) is { } code
            ? await conn.QueryFirstOrDefaultAsync<ProductRow>(new CommandDefinition(
                "SELECT Id, ProductLine FROM crm.Products WHERE Code = @code AND IsDeleted = 0 AND IsActive = 1", new { code }, cancellationToken: ct))
            : null;
        product ??= line is null ? null : await conn.QueryFirstOrDefaultAsync<ProductRow>(new CommandDefinition(
            "SELECT TOP 1 Id, ProductLine FROM crm.Products WHERE ProductLine = @line AND Category = 'SOFTWARE' AND IsDeleted = 0 AND IsActive = 1 ORDER BY Id",
            new { line }, cancellationToken: ct));
        line = product?.ProductLine ?? line ?? "CUSTOM";

        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.ProductTrials (ApplicationId, RequestId, LeadId, CustomerId, ProductId, ProductLine, TrialPlan, ExternalRef, DurationDays)
OUTPUT INSERTED.Id VALUES (@app, @requestId, @leadId, @customerId, @productId, @line, @plan, @ext, @days)",
            new
            {
                app = caller.ApplicationId, requestId, leadId, customerId = lead.CustomerId, productId = product?.Id, line,
                plan = Clean(payload.TrialPlan), ext = Clean(payload.ExternalRef), days = payload.TrialDays ?? TrialStatuses.DefaultDays
            }, tx, cancellationToken: ct));
        await PublishAsync(conn, tx, id, null, TrialStatuses.Requested, null, caller.ApplicationId, ct);
        await _audit.WriteAsync(conn, tx, "CREATE_FROM_WEBSITE", "TRIAL", id, null, new { caller.Code, requestId, leadId, productId = product?.Id }, ct);
        await tx.CommitAsync(ct);
        var trialCode = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM crm.ProductTrials WHERE Id = @id", new { id }, cancellationToken: ct));
        _log.LogInformation("Website {App} trial request {RequestId} → trial {TrialCode} (lead {LeadId})", caller.Code, requestId, trialCode, leadId);
        return trialCode!;
    }

    /// <summary>
    /// trial.activated website event: activates the REQUESTED trial of this application matching data.externalRef (or the lead).
    /// Start = event day (Vietnam calendar), end = data.trialEndsAt or start + duration - 1. Returns the trial id or null.
    /// </summary>
    public async Task<long?> ActivateFromWebsiteAsync(IDbConnection conn, IDbTransaction tx, IntegrationCaller caller, long? leadId, string? externalRef,
        JsonObject? data, DateTime occurredAtUtc, CancellationToken ct = default)
    {
        if (leadId is null && externalRef is null) return null;
        var s = await conn.QueryFirstOrDefaultAsync<TrialState>(new CommandDefinition(@"
SELECT TOP 1 Id, Status, CustomerId, LeadId, DurationDays, StartDate, EndDate FROM crm.ProductTrials WITH (UPDLOCK, ROWLOCK)
WHERE ApplicationId = @app AND Status = 'REQUESTED' AND ((@ext IS NOT NULL AND ExternalRef = @ext) OR (@leadId IS NOT NULL AND LeadId = @leadId))
ORDER BY CASE WHEN @ext IS NOT NULL AND ExternalRef = @ext THEN 0 ELSE 1 END, Id DESC",
            new { app = caller.ApplicationId, ext = externalRef, leadId }, tx, cancellationToken: ct));
        if (s is null) return null;
        var start = VietnamTime.Today(occurredAtUtc);
        var end = start.AddDays(s.DurationDays - 1);
        if (data is not null && data.TryGetPropertyValue("trialEndsAt", out var n) && n is JsonValue v && v.TryGetValue<string>(out var str)
            && DateTime.TryParse(str, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed)
            && parsed.Date >= start && (parsed.Date - start).TotalDays < TrialStatuses.MaxDays)
            end = parsed.Date;
        var inst = data is not null && data.TryGetPropertyValue("instanceUrl", out var i) && i is JsonValue iv && iv.TryGetValue<string>(out var istr) && istr.Length <= 300 ? istr : null;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.ProductTrials SET Status = 'ACTIVE', StartDate = @start, EndDate = @end, InstanceRef = COALESCE(@inst, InstanceRef), UpdatedAt = @now WHERE Id = @id",
            new { id = s.Id, start, end, inst, now = _clock.UtcNow }, tx, cancellationToken: ct));
        await PublishAsync(conn, tx, s.Id, s.Status, TrialStatuses.Active, null, caller.ApplicationId, ct);
        await _audit.WriteAsync(conn, tx, "ACTIVATE_FROM_WEBSITE", "TRIAL", s.Id, new { s.Status }, new { Status = TrialStatuses.Active, start, end, caller.Code }, ct);
        return s.Id;
    }

    // ------------------------------------------------------------------ daily expiry
    private sealed class DueTrial
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public long? OwnerUserId { get; set; }
        public long? CustomerId { get; set; }
        public long? LeadId { get; set; }
    }

    /// <summary>Marks ACTIVE trials whose end date has passed (Vietnam calendar) as EXPIRED and notifies the owner.</summary>
    public async Task<int> ExpireDueAsync(CancellationToken ct = default)
    {
        var today = VietnamTime.Today(_clock);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var due = (await conn.QueryAsync<DueTrial>(new CommandDefinition(@"
SELECT t.Id, t.Code, COALESCE(cu.OwnerUserId, l.OwnerUserId) AS OwnerUserId, t.CustomerId, t.LeadId
FROM crm.ProductTrials t WITH (UPDLOCK, READPAST) LEFT JOIN crm.Customers cu ON cu.Id = t.CustomerId LEFT JOIN crm.Leads l ON l.Id = t.LeadId
WHERE t.Status = 'ACTIVE' AND t.EndDate < @today", new { today }, tx, cancellationToken: ct))).ToList();
        foreach (var d in due)
        {
            await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.ProductTrials SET Status = 'EXPIRED', UpdatedAt = @now WHERE Id = @id",
                new { id = d.Id, now = _clock.UtcNow }, tx, cancellationToken: ct));
            await _events.PublishAsync(conn, tx, new DomainEventMessage(OutboundEvents.TrialStatusChanged, "TRIAL", d.Id,
                new { trialId = d.Id, from = TrialStatuses.Active, to = TrialStatuses.Expired }), ct);
            await _audit.WriteAsync(conn, tx, "EXPIRE", "TRIAL", d.Id, new { Status = TrialStatuses.Active }, new { Status = TrialStatuses.Expired }, ct);
            if (d.OwnerUserId is { } owner)
                await _notify.NotifyAsync(conn, tx, owner, "TRIAL_EXPIRED", $"Dùng thử {d.Code} đã hết hạn",
                    "Liên hệ khách hàng để chuyển đổi sang hợp đồng hoặc gia hạn dùng thử.",
                    d.CustomerId is { } c ? $"/customers/{c}" : $"/leads/{d.LeadId}", "TRIAL", d.Id, ct);
        }
        await tx.CommitAsync(ct);
        if (due.Count > 0) _log.LogInformation("Expired {Count} product trials", due.Count);
        return due.Count;
    }
}
