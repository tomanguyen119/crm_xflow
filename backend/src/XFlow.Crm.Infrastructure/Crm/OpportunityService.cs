using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

public class OpportunityDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public long CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public long? ContactId { get; set; }
    public string? ContactName { get; set; }
    public long? LeadId { get; set; }
    public long? ProductId { get; set; }
    public string? ProductName { get; set; }
    public string? ProductLine { get; set; }
    public string Stage { get; set; } = "";
    public decimal EstimatedValue { get; set; }
    public string Currency { get; set; } = "VND";
    public int Probability { get; set; }
    public decimal WeightedValue { get; set; }
    public DateTime? ExpectedCloseDate { get; set; }
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public string? Needs { get; set; }
    public string? Competitors { get; set; }
    public string? WinLossReason { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime? LastActivityAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public byte[]? RowVersion { get; set; }
}

public sealed class StageHistoryDto
{
    public long Id { get; set; }
    public string? FromStage { get; set; }
    public string ToStage { get; set; } = "";
    public string? Note { get; set; }
    public long? ChangedBy { get; set; }
    public string? ChangedByName { get; set; }
    public DateTime ChangedAt { get; set; }
}

public sealed class OpportunityDetailDto : OpportunityDto
{
    public List<StageHistoryDto> StageHistory { get; set; } = new();
}

public sealed record PipelineStageDto(string Stage, int Probability, int Count, decimal TotalValue, decimal WeightedValue, IReadOnlyList<OpportunityDto> Items);

public sealed record OpportunityQuery(string? Stage, long? OwnerUserId, long? CustomerId, long? ProductId);

public sealed record OpportunityInput(string Name, long CustomerId, long? ContactId, long? ProductId, string? Stage, decimal? EstimatedValue,
    string? Currency, int? Probability, DateTime? ExpectedCloseDate, long? OwnerUserId, string? Needs, string? Competitors, string? RowVersion);

public sealed record StageChangeInput(string Stage, string? Note, string? WinLossReason);

public sealed class OpportunityService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IClock _clock;
    private readonly CustomerService _customers;
    private readonly ILogger<OpportunityService> _log;

    public OpportunityService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IClock clock,
        CustomerService customers, ILogger<OpportunityService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _clock = clock; _customers = customers; _log = log; }

    internal const string Select = @"
SELECT o.Id, o.Code, o.Name, o.CustomerId, cu.Name AS CustomerName, o.ContactId, ct.FullName AS ContactName, o.LeadId, o.ProductId,
       p.Name AS ProductName, p.ProductLine, o.Stage, o.EstimatedValue, o.Currency, CAST(o.Probability AS INT) AS Probability,
       CAST(o.EstimatedValue * o.Probability / 100.0 AS DECIMAL(18,2)) AS WeightedValue, o.ExpectedCloseDate, o.OwnerUserId,
       u.FullName AS OwnerName, o.Needs, o.Competitors, o.WinLossReason, o.ClosedAt, o.LastActivityAt, o.CreatedAt, o.RowVersion
FROM crm.Opportunities o
JOIN crm.Customers cu ON cu.Id = o.CustomerId
LEFT JOIN crm.Contacts ct ON ct.Id = o.ContactId
LEFT JOIN crm.Products p ON p.Id = o.ProductId
LEFT JOIN sec.Users u ON u.Id = o.OwnerUserId";

    private (string Where, DynamicParameters P) BuildWhere(OpportunityQuery q, string? search)
    {
        var (scope, p) = DataScopeFilter.For(_user, "o.OwnerUserId");
        var where = new List<string> { "o.IsDeleted = 0", scope };
        if (CrmSql.Upper(q.Stage) is { } st) { where.Add("o.Stage = @stage"); p.Add("stage", st); }
        if (q.OwnerUserId is not null) { where.Add("o.OwnerUserId = @owner"); p.Add("owner", q.OwnerUserId); }
        if (q.CustomerId is not null) { where.Add("o.CustomerId = @customerId"); p.Add("customerId", q.CustomerId); }
        if (q.ProductId is not null) { where.Add("o.ProductId = @productId"); p.Add("productId", q.ProductId); }
        if (CrmSql.LikePattern(search) is { } like) { where.Add(@"(o.Name LIKE @like ESCAPE '\' OR o.Code LIKE @like ESCAPE '\' OR cu.Name LIKE @like ESCAPE '\')"); p.Add("like", like); }
        return (string.Join(" AND ", where), p);
    }

    public async Task<PagedResult<OpportunityDto>> ListAsync(OpportunityQuery q, PageRequest page, CancellationToken ct)
    {
        var (w, p) = BuildWhere(q, page.Search);
        var order = CrmSql.OrderBy(page.SortBy, page.SortDesc, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = "o.Name", ["createdAt"] = "o.CreatedAt", ["estimatedValue"] = "o.EstimatedValue", ["expectedCloseDate"] = "o.ExpectedCloseDate",
            ["stage"] = "o.Stage", ["probability"] = "o.Probability", ["lastActivityAt"] = "o.LastActivityAt"
        }, "o.CreatedAt");
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM crm.Opportunities o JOIN crm.Customers cu ON cu.Id = o.CustomerId WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<OpportunityDto>(new CommandDefinition($"{Select} WHERE {w} ORDER BY {order}, o.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<OpportunityDto>(items, total, page.SafePage, page.SafePageSize);
    }

    /// <summary>Pipeline (kanban) grouped by the 12 stages with count, total and probability-weighted value. Items are capped per stage.</summary>
    public async Task<IReadOnlyList<PipelineStageDto>> PipelineAsync(OpportunityQuery q, string? search, int itemsPerStage, CancellationToken ct)
    {
        var (w, p) = BuildWhere(q with { Stage = null }, search);
        p.Add("take", Math.Clamp(itemsPerStage, 0, 500));
        await using var conn = await _db.OpenAsync(ct);
        var totals = (await conn.QueryAsync<StageTotal>(new CommandDefinition($@"
SELECT o.Stage, COUNT(*) AS Count, SUM(o.EstimatedValue) AS TotalValue, CAST(SUM(o.EstimatedValue * o.Probability / 100.0) AS DECIMAL(18,2)) AS WeightedValue
FROM crm.Opportunities o JOIN crm.Customers cu ON cu.Id = o.CustomerId WHERE {w} GROUP BY o.Stage", p, cancellationToken: ct)))
            .ToDictionary(t => t.Stage);
        var items = (await conn.QueryAsync<OpportunityDto>(new CommandDefinition($@"
SELECT * FROM (
  SELECT x.*, ROW_NUMBER() OVER (PARTITION BY x.Stage ORDER BY x.EstimatedValue DESC, x.Id DESC) AS Rn FROM ({Select} WHERE {w}) x
) y WHERE y.Rn <= @take ORDER BY y.Stage, y.Rn", p, cancellationToken: ct))).ToLookup(o => o.Stage);
        return OpportunityStages.Pipeline.Select(s =>
        {
            totals.TryGetValue(s.Code, out var t);
            return new PipelineStageDto(s.Code, s.Probability, t?.Count ?? 0, t?.TotalValue ?? 0, t?.WeightedValue ?? 0, items[s.Code].ToList());
        }).ToList();
    }

    private sealed class StageTotal { public string Stage { get; set; } = ""; public int Count { get; set; } public decimal TotalValue { get; set; } public decimal WeightedValue { get; set; } }

    internal async Task<OpportunityDto> GetScopedAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "o.OwnerUserId");
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<OpportunityDto>(new CommandDefinition($"{Select} WHERE o.Id=@id AND o.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
               ?? throw new NotFoundException("Opportunity", id);
    }

    private static Task LockAsync(IDbConnection conn, IDbTransaction tx, long id, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM crm.Opportunities WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));

    public async Task<OpportunityDetailDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (scope, p) = DataScopeFilter.For(_user, "o.OwnerUserId");
        p.Add("id", id);
        var d = await conn.QuerySingleOrDefaultAsync<OpportunityDetailDto>(new CommandDefinition($"{Select} WHERE o.Id=@id AND o.IsDeleted=0 AND {scope}", p, cancellationToken: ct))
                ?? throw new NotFoundException("Opportunity", id);
        d.StageHistory = (await conn.QueryAsync<StageHistoryDto>(new CommandDefinition(@"
SELECT h.Id, h.FromStage, h.ToStage, h.Note, h.ChangedBy, u.FullName AS ChangedByName, h.ChangedAt
FROM crm.OpportunityStageHistory h LEFT JOIN sec.Users u ON u.Id = h.ChangedBy
WHERE h.OpportunityId=@id ORDER BY h.ChangedAt, h.Id", new { id }, cancellationToken: ct))).ToList();
        return d;
    }

    public async Task<OpportunityDto> CreateAsync(OpportunityInput input, CancellationToken ct)
    {
        Validate(input, isCreate: true);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await _customers.GetScopedAsync(conn, tx, input.CustomerId, ct);
        await ValidateRefsAsync(conn, tx, input.CustomerId, input.ContactId, input.ProductId, ct);
        var owner = input.OwnerUserId ?? _user.UserId;
        if (owner is not null) await TaskService.EnsureActiveUserAsync(conn, tx, owner.Value, ct);
        var stage = CrmSql.Upper(input.Stage) ?? OpportunityStages.New;
        if (OpportunityStages.IsClosed(stage)) throw ValidationException.For("stage", "A new opportunity cannot start as WON or LOST.");
        var id = await InsertAsync(conn, tx, new NewOpportunity(input.Name.Trim(), input.CustomerId, input.ContactId, null, input.ProductId, stage,
            input.EstimatedValue ?? 0, CrmSql.Upper(input.Currency) ?? "VND", input.Probability, input.ExpectedCloseDate, owner, input.Needs, input.Competitors), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Opportunity {OpportunityId} created for customer {CustomerId}", id, input.CustomerId);
        return await GetUnscopedAsync(conn, id, ct);
    }

    private static async Task<OpportunityDto> GetUnscopedAsync(IDbConnection conn, long id, CancellationToken ct) =>
        await conn.QuerySingleAsync<OpportunityDto>(new CommandDefinition($"{Select} WHERE o.Id=@id", new { id }, cancellationToken: ct));

    internal sealed record NewOpportunity(string Name, long CustomerId, long? ContactId, long? LeadId, long? ProductId, string Stage, decimal EstimatedValue,
        string Currency, int? Probability, DateTime? ExpectedCloseDate, long? OwnerUserId, string? Needs, string? Competitors);

    /// <summary>Inserts the opportunity with its first stage history row and publishes opportunity.created (caller's transaction).</summary>
    internal async Task<long> InsertAsync(IDbConnection conn, IDbTransaction tx, NewOpportunity o, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var probability = o.Probability ?? OpportunityStages.DefaultProbability(o.Stage);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Opportunities (Name, CustomerId, ContactId, LeadId, ProductId, Stage, EstimatedValue, Currency, Probability, ExpectedCloseDate,
  OwnerUserId, Needs, Competitors, LastActivityAt, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@Name, @CustomerId, @ContactId, @LeadId, @ProductId, @Stage, @EstimatedValue, @Currency, @probability, @ExpectedCloseDate,
  @OwnerUserId, @Needs, @Competitors, @now, @now, @me);",
            new
            {
                Name = CrmSql.Trim(o.Name, 300), o.CustomerId, o.ContactId, o.LeadId, o.ProductId, o.Stage, o.EstimatedValue, o.Currency, probability,
                o.ExpectedCloseDate, o.OwnerUserId, Needs = CrmSql.Trim(o.Needs, 4000), Competitors = CrmSql.Trim(o.Competitors, 1000), now, me = _user.UserId
            }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO crm.OpportunityStageHistory (OpportunityId, FromStage, ToStage, Note, ChangedBy, ChangedAt) VALUES (@id, NULL, @Stage, NULL, @me, @now)",
            new { id, o.Stage, me = _user.UserId, now }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "opportunity.created", "OPPORTUNITY", id, null, o with { Probability = probability }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.OpportunityCreated, "OPPORTUNITY", id, new
        {
            id, name = o.Name, customerId = o.CustomerId, leadId = o.LeadId, productId = o.ProductId, stage = o.Stage, estimatedValue = o.EstimatedValue,
            probability, ownerUserId = o.OwnerUserId
        }), ct);
        return id;
    }

    public async Task<OpportunityDto> UpdateAsync(long id, OpportunityInput input, CancellationToken ct)
    {
        Validate(input, isCreate: false);
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        if (OpportunityStages.IsClosed(old.Stage) && input.Probability is not null && input.Probability != old.Probability)
            throw new BusinessRuleException("probability_locked",
                $"The probability of a {old.Stage} opportunity is fixed at {OpportunityStages.DefaultProbability(old.Stage)}%; reopen the deal to change it.");
        if (input.CustomerId != old.CustomerId) await _customers.GetScopedAsync(conn, tx, input.CustomerId, ct);
        await ValidateRefsAsync(conn, tx, input.CustomerId, input.ContactId, input.ProductId, ct);
        if (input.Stage is not null && CrmSql.Upper(input.Stage) != old.Stage)
            throw ValidationException.For("stage", "Use POST opportunities/{id}/stage to change the stage.");
        var owner = input.OwnerUserId ?? old.OwnerUserId;
        if (owner is not null && owner != old.OwnerUserId) await TaskService.EnsureActiveUserAsync(conn, tx, owner.Value, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Opportunities SET Name=@Name, CustomerId=@CustomerId, ContactId=@ContactId, ProductId=@ProductId, EstimatedValue=@EstimatedValue,
  Currency=@Currency, Probability=@Probability, ExpectedCloseDate=@ExpectedCloseDate, OwnerUserId=@owner, Needs=@Needs, Competitors=@Competitors,
  UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new
            {
                id, rv, Name = CrmSql.Trim(input.Name, 300), input.CustomerId, input.ContactId, input.ProductId, EstimatedValue = input.EstimatedValue ?? old.EstimatedValue,
                Currency = CrmSql.Upper(input.Currency) ?? old.Currency, Probability = input.Probability ?? old.Probability, input.ExpectedCloseDate, owner,
                Needs = CrmSql.Trim(input.Needs, 4000), Competitors = CrmSql.Trim(input.Competitors, 1000), now = _clock.UtcNow, me = _user.UserId
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The opportunity was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "opportunity.updated", "OPPORTUNITY", id, old, input with { RowVersion = null }, ct);
        await tx.CommitAsync(ct);
        return await GetUnscopedAsync(conn, id, ct);
    }

    public async Task<OpportunityDetailDto> ChangeStageAsync(long id, StageChangeInput input, CancellationToken ct)
    {
        var stage = CrmSql.Upper(input.Stage) ?? "";
        if (!OpportunityStages.IsValid(stage)) throw ValidationException.For("stage", $"Unknown stage '{input.Stage}'.");
        var reason = CrmSql.Trim(input.WinLossReason, 1000);
        if (OpportunityStages.IsClosed(stage) && reason is null)
            throw ValidationException.For("winLossReason", "A win/loss reason is required when closing an opportunity.");

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Serialise stage changes of one opportunity: concurrent "mark WON" requests queue here and the losers see the new stage
        // (stage_unchanged) instead of closing the deal twice and publishing opportunity.won twice.
        await LockAsync(conn, tx, id, ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        if (old.Stage == stage) throw new BusinessRuleException("stage_unchanged", $"The opportunity is already in stage {stage}.");
        if (OpportunityStages.IsClosed(old.Stage))
        {
            // Reopening (WON/LOST -> open stage, or WON <-> LOST) rewrites the pipeline history: manager decision with a reason.
            if (!_user.Has(Permissions.OpportunitiesReopen))
                throw new ForbiddenException("Reopening a closed opportunity requires the opportunities.reopen permission.");
            if (CrmSql.Trim(input.Note, 1000) is null)
                throw ValidationException.For("note", "A reason (note) is required to reopen a closed opportunity.");
            if (old.Stage == OpportunityStages.Won)
            {
                var contract = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                    "SELECT TOP 1 Code FROM sales.Contracts WHERE OpportunityId=@id AND IsDeleted=0 AND Status<>'CANCELLED' ORDER BY Id",
                    new { id }, tx, cancellationToken: ct));
                if (contract is not null)
                    throw new BusinessRuleException("opportunity_has_contract",
                        $"The opportunity is won with contract {contract}; cancel the contract before reopening the deal.");
            }
        }
        var now = _clock.UtcNow;
        var probability = OpportunityStages.DefaultProbability(stage);
        var closed = OpportunityStages.IsClosed(stage);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Opportunities SET Stage=@stage, Probability=@probability, WinLossReason=@reason, ClosedAt=@closedAt, LastActivityAt=@now, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id;
INSERT INTO crm.OpportunityStageHistory (OpportunityId, FromStage, ToStage, Note, ChangedBy, ChangedAt) VALUES (@id, @from, @stage, @note, @me, @now);",
            new
            {
                id, stage, probability, reason = closed ? reason : null, closedAt = closed ? now : (DateTime?)null, now, me = _user.UserId,
                from = old.Stage, note = CrmSql.Trim(input.Note, 1000)
            }, tx, cancellationToken: ct));
        if (stage == OpportunityStages.Won)
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE crm.Customers SET Status='ACTIVE', UpdatedAt=@now, UpdatedBy=@me WHERE Id=@cid AND Status='PROSPECT'",
                new { cid = old.CustomerId, now, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "opportunity.stage_changed", "OPPORTUNITY", id, new { old.Stage, old.Probability },
            new { Stage = stage, Probability = probability, WinLossReason = reason, input.Note }, ct);
        var payload = new
        {
            id, code = old.Code, name = old.Name, customerId = old.CustomerId, fromStage = old.Stage, toStage = stage, probability,
            estimatedValue = old.EstimatedValue, ownerUserId = old.OwnerUserId, winLossReason = closed ? reason : null, note = input.Note
        };
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.OpportunityStageChanged, "OPPORTUNITY", id, payload), ct);
        if (stage == OpportunityStages.Won) await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.OpportunityWon, "OPPORTUNITY", id, payload), ct);
        if (stage == OpportunityStages.Lost) await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.OpportunityLost, "OPPORTUNITY", id, payload), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Opportunity {OpportunityId} moved {From} -> {To}", id, old.Stage, stage);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        var docs = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT (SELECT COUNT(*) FROM sales.Contracts WHERE OpportunityId=@id AND IsDeleted=0 AND Status <> 'CANCELLED')
     + (SELECT COUNT(*) FROM sales.Quotations WHERE OpportunityId=@id AND IsDeleted=0)", new { id }, tx, cancellationToken: ct));
        if (docs > 0) throw new BusinessRuleException("opportunity_has_documents", "The opportunity has quotations or contracts and cannot be deleted.");
        await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Opportunities SET IsDeleted=1, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "opportunity.deleted", "OPPORTUNITY", id, old, null, ct);
        await tx.CommitAsync(ct);
    }

    private static void Validate(OpportunityInput i, bool isCreate)
    {
        var errors = new Dictionary<string, string[]>();
        if (CrmSql.Trim(i.Name, 300) is null) errors["name"] = new[] { "Name is required." };
        if (i.CustomerId <= 0) errors["customerId"] = new[] { "customerId is required." };
        if (i.EstimatedValue is < 0) errors["estimatedValue"] = new[] { "Estimated value cannot be negative." };
        if (i.Probability is < 0 or > 100) errors["probability"] = new[] { "Probability must be between 0 and 100." };
        if (i.Currency is not null && i.Currency.Trim().Length != 3) errors["currency"] = new[] { "Currency must be a 3-letter code." };
        if (isCreate && i.Stage is not null && !OpportunityStages.IsValid(i.Stage.Trim().ToUpperInvariant())) errors["stage"] = new[] { "Unknown stage." };
        if (errors.Count > 0) throw new ValidationException("The opportunity data is invalid.", errors);
    }

    private static async Task ValidateRefsAsync(IDbConnection conn, IDbTransaction tx, long customerId, long? contactId, long? productId, CancellationToken ct)
    {
        if (contactId is not null)
        {
            var ok = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM crm.Contacts WHERE Id=@contactId AND CustomerId=@customerId AND IsDeleted=0", new { contactId, customerId }, tx, cancellationToken: ct));
            if (ok == 0) throw ValidationException.For("contactId", "The contact does not belong to the customer.");
        }
        if (productId is not null)
        {
            var ok = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM crm.Products WHERE Id=@productId AND IsDeleted=0", new { productId }, tx, cancellationToken: ct));
            if (ok == 0) throw ValidationException.For("productId", "Unknown product.");
        }
    }
}
