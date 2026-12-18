using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed class ContractDto : VersionedDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string? ContractNumber { get; set; }
    public string ContractType { get; set; } = "";
    public long? ParentContractId { get; set; }
    public long CustomerId { get; set; }
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    public long? OpportunityId { get; set; }
    public string? OpportunityName { get; set; }
    public long? QuotationId { get; set; }
    public string? QuotationCode { get; set; }
    public string Title { get; set; } = "";
    public string? Scope { get; set; }
    public string? Terms { get; set; }
    public string Currency { get; set; } = "VND";
    public decimal SubTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? WarrantyMonths { get; set; }
    public DateTime? WarrantyEndDate { get; set; }
    public int? MaintenanceMonths { get; set; }
    public DateTime? MaintenanceStartDate { get; set; }
    public DateTime? MaintenanceEndDate { get; set; }
    public string Status { get; set; } = "";
    public DateTime? SubmittedAt { get; set; }
    public long? SubmittedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public long? ApprovedBy { get; set; }
    public DateTime? SignedAt { get; set; }
    public string? SignedByCustomer { get; set; }
    public string? SignedByCompany { get; set; }
    public string? ESignProvider { get; set; }
    public string? ESignDocumentId { get; set; }
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public string? CancelReason { get; set; }
    public DateTime? DeploymentReadyAt { get; set; }
    /// <summary>Set when a refund left a deployment-trigger installment unpaid after the contract was ready for deployment; cleared when paid in full again.</summary>
    public DateTime? DeploymentConditionLostAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public long? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<SalesItemDto>? Items { get; set; }
    public List<PaymentScheduleDto>? PaymentSchedules { get; set; }
    public List<PaymentDto>? Payments { get; set; }
}

public sealed class PaymentScheduleDto
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public int InstallmentNo { get; set; }
    public string Name { get; set; } = "";
    public decimal? SharePercent { get; set; }
    public decimal Amount { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Condition { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public string Status { get; set; } = "";
    public bool IsDeploymentTrigger { get; set; }
}

public sealed record InstallmentRequest(string? Name, decimal Percent, DateTime? DueDate, string? Condition, bool IsDeploymentTrigger);

public sealed record CreateContractRequest(long QuotationId, string? Title, string? ContractNumber, DateTime? StartDate, DateTime? EndDate,
    int? WarrantyMonths, int? MaintenanceMonths, string? Scope, string? Terms, List<InstallmentRequest>? Installments);

public sealed record UpdateContractRequest(string? Title, string? ContractNumber, string? Scope, string? Terms, DateTime? StartDate, DateTime? EndDate,
    int? WarrantyMonths, int? MaintenanceMonths, string? RowVersion);

public sealed record SignContractRequest(DateTime? SignedAt, string? SignedByCustomer, string? SignedByCompany);
public sealed record ContractStatusRequest(string? Status, string? Reason);
public sealed record RenewalQuotationRequest(int Months, DateTime? ValidUntil);
public sealed record ContractQuery(string? Status, long? CustomerId, long? OwnerUserId);
public sealed record ESignStatusDto(bool Configured, string? Provider);

// ------------------------------ Service ------------------------------
public interface IContractService
{
    Task<PagedResult<ContractDto>> ListAsync(ContractQuery q, PageRequest page, CancellationToken ct = default);
    Task<ContractDto> GetAsync(long id, CancellationToken ct = default);
    Task<ContractDto> CreateFromQuotationAsync(CreateContractRequest r, CancellationToken ct = default);
    Task<ContractDto> UpdateAsync(long id, UpdateContractRequest r, CancellationToken ct = default);
    Task<ContractDto> ReplaceScheduleAsync(long id, IReadOnlyList<InstallmentRequest> installments, CancellationToken ct = default);
    Task<ContractDto> SubmitAsync(long id, CancellationToken ct = default);
    Task<ContractDto> ApproveAsync(long id, CancellationToken ct = default);
    Task<ContractDto> SignAsync(long id, SignContractRequest r, CancellationToken ct = default);
    Task<ContractDto> ChangeStatusAsync(long id, ContractStatusRequest r, CancellationToken ct = default);
    Task<QuotationDto> CreateRenewalQuotationAsync(long id, RenewalQuotationRequest r, CancellationToken ct = default);
    ESignStatusDto GetESignStatus();
    Task<ContractDto> RequestESignatureAsync(long id, byte[] document, string fileName, IReadOnlyList<ESignSigner> signers, CancellationToken ct = default);
}

public sealed class ContractService : IContractService
{
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IQuotationService _quotations;
    private readonly IESignProvider _esign;
    private readonly ILogger<ContractService> _log;

    public ContractService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user, IClock clock,
        IQuotationService quotations, IESignProvider esign, ILogger<ContractService> log)
    {
        _db = db; _audit = audit; _events = events; _user = user; _clock = clock; _quotations = quotations; _esign = esign; _log = log;
    }

    internal const string HeaderColumns = @"c.Id, c.Code, c.ContractNumber, c.ContractType, c.ParentContractId, c.CustomerId, cu.Code AS CustomerCode,
cu.Name AS CustomerName, c.OpportunityId, op.Name AS OpportunityName, c.QuotationId, q.Code AS QuotationCode, c.Title, c.Scope, c.Terms, c.Currency,
c.SubTotal, c.DiscountAmount, c.VatAmount, c.TotalAmount,
(SELECT COALESCE(SUM(ps.PaidAmount),0) FROM sales.PaymentSchedules ps WHERE ps.ContractId = c.Id) AS PaidAmount,
c.StartDate, c.EndDate, c.WarrantyMonths, c.WarrantyEndDate, c.MaintenanceMonths, c.MaintenanceStartDate, c.MaintenanceEndDate, c.Status,
c.SubmittedAt, c.SubmittedBy, c.ApprovedAt, c.ApprovedBy, c.SignedAt, c.SignedByCustomer, c.SignedByCompany, c.ESignProvider, c.ESignDocumentId,
c.OwnerUserId, u.FullName AS OwnerName, c.CancelReason, c.DeploymentReadyAt, c.DeploymentConditionLostAt, c.CreatedAt, c.CreatedBy, c.UpdatedAt, c.RowVersion AS RowVersionRaw";

    internal const string HeaderFrom = @"sales.Contracts c
JOIN crm.Customers cu ON cu.Id = c.CustomerId
LEFT JOIN crm.Opportunities op ON op.Id = c.OpportunityId
LEFT JOIN sales.Quotations q ON q.Id = c.QuotationId
LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId";

    private static readonly Dictionary<string, string> Sort = new()
    {
        ["code"] = "c.Id", ["title"] = "c.Title", ["status"] = "c.Status", ["totalamount"] = "c.TotalAmount", ["customername"] = "cu.Name",
        ["startdate"] = "c.StartDate", ["signedat"] = "c.SignedAt", ["createdat"] = "c.CreatedAt", ["maintenanceenddate"] = "c.MaintenanceEndDate"
    };

    public async Task<PagedResult<ContractDto>> ListAsync(ContractQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        var where = $"c.IsDeleted = 0 AND {scope}";
        if (!string.IsNullOrWhiteSpace(q.Status)) { where += " AND c.Status = @status"; p.Add("status", q.Status); }
        if (q.CustomerId is not null) { where += " AND c.CustomerId = @customerId"; p.Add("customerId", q.CustomerId); }
        if (q.OwnerUserId is not null) { where += " AND c.OwnerUserId = @owner"; p.Add("owner", q.OwnerUserId); }
        if (!string.IsNullOrWhiteSpace(page.Search))
        { where += " AND (c.Code LIKE @s OR c.ContractNumber LIKE @s OR c.Title LIKE @s OR cu.Name LIKE @s)"; p.Add("s", SqlSort.Like(page.Search)); }
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {HeaderFrom} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<ContractDto>(new CommandDefinition(
            $"SELECT {HeaderColumns} FROM {HeaderFrom} WHERE {where} {SqlSort.OrderBy(page, Sort, "c.Id")} OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
            p, cancellationToken: ct))).ToList();
        return new PagedResult<ContractDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<ContractDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var c = await LoadAsync(conn, null, id, false, ct);
        c.Payments = (await conn.QueryAsync<PaymentDto>(new CommandDefinition(
            $"SELECT {PaymentService.Columns} FROM {PaymentService.From} WHERE p.ContractId=@id AND p.IsDeleted=0 ORDER BY p.PaidAt, p.Id",
            new { id }, cancellationToken: ct))).ToList();
        return c;
    }

    private async Task<ContractDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, bool forUpdate, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", id);
        if (forUpdate)
            await conn.ExecuteAsync(new CommandDefinition("SELECT Id FROM sales.Contracts WITH (UPDLOCK, ROWLOCK) WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        var c = await conn.QuerySingleOrDefaultAsync<ContractDto>(new CommandDefinition(
            $"SELECT {HeaderColumns} FROM {HeaderFrom} WHERE c.Id=@id AND c.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("Contract", id);
        c.Items = (await conn.QueryAsync<SalesItemDto>(new CommandDefinition(@"
SELECT i.Id, i.LineNumber, i.ProductId, pr.Code AS ProductCode, pr.Name AS ProductName, i.ModuleId, m.Name AS ModuleName, i.ItemType, i.Description,
       i.Phase, i.Quantity, i.Unit, i.UnitPrice, i.DiscountPercent, i.VatPercent, i.LineSubTotal, i.LineDiscount, i.LineVat, i.LineTotal
FROM sales.ContractItems i LEFT JOIN crm.Products pr ON pr.Id = i.ProductId LEFT JOIN crm.ProductModules m ON m.Id = i.ModuleId
WHERE i.ContractId=@id ORDER BY i.LineNumber", new { id }, tx, cancellationToken: ct))).ToList();
        c.PaymentSchedules = (await LoadSchedulesAsync(conn, tx, id, ct)).ToList();
        return c;
    }

    internal static Task<IEnumerable<PaymentScheduleDto>> LoadSchedulesAsync(IDbConnection conn, IDbTransaction? tx, long contractId, CancellationToken ct) =>
        conn.QueryAsync<PaymentScheduleDto>(new CommandDefinition(@"
SELECT Id, ContractId, InstallmentNo, Name, SharePercent, Amount, DueDate, Condition, PaidAmount, Amount - PaidAmount AS RemainingAmount, Status, IsDeploymentTrigger
FROM sales.PaymentSchedules WHERE ContractId=@contractId ORDER BY InstallmentNo", new { contractId }, tx, cancellationToken: ct));

    internal static async Task<object> EventPayloadAsync(IDbConnection conn, IDbTransaction tx, ContractDto c, CancellationToken ct, object? extra = null)
    {
        var customer = await SalesCrmSync.LoadCustomerAsync(conn, tx, c.CustomerId, ct);
        return new
        {
            contract = new
            {
                id = c.Id, code = c.Code, contractNumber = c.ContractNumber, title = c.Title, status = c.Status, contractType = c.ContractType,
                currency = c.Currency, totalAmount = c.TotalAmount, customerId = c.CustomerId, ownerUserId = c.OwnerUserId, opportunityId = c.OpportunityId,
                quotationId = c.QuotationId, startDate = c.StartDate, endDate = c.EndDate, signedAt = c.SignedAt, warrantyEndDate = c.WarrantyEndDate,
                maintenanceStartDate = c.MaintenanceStartDate, maintenanceEndDate = c.MaintenanceEndDate
            },
            customer = new { id = customer.CustomerId, code = customer.CustomerCode, name = customer.CustomerName, email = customer.CustomerEmail, phone = customer.CustomerPhone },
            extra
        };
    }

    // ------------------------------ installments ------------------------------
    private static void ValidateInstallments(IReadOnlyList<InstallmentRequest>? installments)
    {
        var v = new Validator();
        if (installments is null || installments.Count == 0) { v.Add("installments", "At least one installment is required."); v.ThrowIfInvalid(); }
        if (installments!.Count > 60) v.Add("installments", "At most 60 installments are allowed.");
        for (var i = 0; i < installments.Count; i++)
        {
            var it = installments[i];
            v.Required($"installments[{i}].name", it.Name, 200)
             .When(it.Percent is <= 0 or > 100, $"installments[{i}].percent", "percent must be within (0, 100].")
             .When(decimal.Round(it.Percent, 2) != it.Percent, $"installments[{i}].percent", "percent supports at most 2 decimals.")
             .Max($"installments[{i}].condition", it.Condition, 1000);
        }
        if (Math.Abs(installments.Sum(x => x.Percent) - 100m) > 0.001m) v.Add("installments", "Installment percents must add up to 100.");
        v.ThrowIfInvalid();
    }

    private static async Task WriteScheduleAsync(IDbConnection conn, IDbTransaction tx, long contractId, decimal total, string currency,
        IReadOnlyList<InstallmentRequest> installments, CancellationToken ct)
    {
        var amounts = QuotationCalculator.SplitByPercent(total, installments.Select(x => x.Percent).ToList(), currency);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM sales.PaymentSchedules WHERE ContractId=@contractId", new { contractId }, tx, cancellationToken: ct));
        for (var i = 0; i < installments.Count; i++)
        {
            var it = installments[i];
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.PaymentSchedules (ContractId, InstallmentNo, Name, SharePercent, Amount, DueDate, Condition, IsDeploymentTrigger)
VALUES (@contractId, @no, @name, @Percent, @amount, @due, @Condition, @IsDeploymentTrigger)",
                new { contractId, no = i + 1, name = it.Name!.Trim(), it.Percent, amount = amounts[i], due = it.DueDate?.Date, it.Condition, it.IsDeploymentTrigger },
                tx, cancellationToken: ct));
        }
    }

    // ------------------------------ create / update ------------------------------
    public async Task<ContractDto> CreateFromQuotationAsync(CreateContractRequest r, CancellationToken ct = default)
    {
        var v = new Validator()
            .When(r.QuotationId <= 0, "quotationId", "quotationId is required.")
            .When(r.StartDate is null, "startDate", "startDate is required.")
            .When(r.StartDate is not null && r.EndDate is not null && r.EndDate < r.StartDate, "endDate", "endDate must be on or after startDate.")
            .Max("title", r.Title, 300).Max("contractNumber", r.ContractNumber, 100);
        v.ThrowIfInvalid();
        ValidateInstallments(r.Installments);
        var term = ContractDates.Compute(r.StartDate!.Value, r.WarrantyMonths, r.MaintenanceMonths);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var q = await _quotations.LoadAsync(conn, tx, r.QuotationId, true, ct);
        if (!QuotationWorkflow.CanCreateContract(q.Status))
            throw new BusinessRuleException("quotation_not_approved", $"A contract can only be created from an APPROVED or ACCEPTED quotation (current: {q.Status}).");
        var existing = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT TOP 1 Code FROM sales.Contracts WHERE QuotationId=@QuotationId AND IsDeleted=0 AND Status<>'CANCELLED'", new { r.QuotationId }, tx, cancellationToken: ct));
        if (existing is not null) throw new ConflictException($"Contract {existing} already exists for this quotation.");
        var groupContract = await QuotationService.ActiveContractForGroupAsync(conn, tx, q.QuotationGroupId ?? q.Id, ct);
        if (groupContract is not null)
            throw new BusinessRuleException("quotation_already_contracted",
                $"Contract {groupContract} already exists for another version of this quotation; one deal has one active contract.");

        var isRenewal = q.QuotationType == QuotationTypes.Renewal && q.SourceContractId is not null;
        var contractType = isRenewal ? ContractTypes.Renewal : q.QuotationType == QuotationTypes.Upgrade ? ContractTypes.Upgrade : ContractTypes.New;
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.Contracts (ContractNumber, ContractType, ParentContractId, CustomerId, OpportunityId, QuotationId, Title, Scope, Terms, Currency,
  SubTotal, DiscountAmount, VatAmount, TotalAmount, StartDate, EndDate, WarrantyMonths, WarrantyEndDate, MaintenanceMonths, MaintenanceStartDate,
  MaintenanceEndDate, Status, OwnerUserId, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@ContractNumber, @contractType, @parent, @CustomerId, @OpportunityId, @quotationId, @title, @Scope, @terms, @Currency,
  @SubTotal, @DiscountAmount, @VatAmount, @TotalAmount, @start, @end, @WarrantyMonths, @wEnd, @MaintenanceMonths, @mStart, @mEnd, 'DRAFT', @owner, @userId)",
            new
            {
                ContractNumber = string.IsNullOrWhiteSpace(r.ContractNumber) ? null : r.ContractNumber.Trim(), contractType,
                parent = isRenewal ? q.SourceContractId : null, q.CustomerId, q.OpportunityId, quotationId = q.Id,
                title = string.IsNullOrWhiteSpace(r.Title) ? q.Title : r.Title.Trim(), r.Scope, terms = r.Terms ?? q.PaymentTerms, q.Currency,
                q.SubTotal, q.DiscountAmount, q.VatAmount, q.TotalAmount, start = r.StartDate.Value.Date, end = r.EndDate?.Date,
                r.WarrantyMonths, wEnd = term.WarrantyEndDate, r.MaintenanceMonths, mStart = term.MaintenanceStartDate, mEnd = term.MaintenanceEndDate,
                owner = q.OwnerUserId ?? _user.UserId, userId = _user.UserId
            }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sales.ContractItems (ContractId, LineNumber, ProductId, ModuleId, ItemType, Description, Phase, Quantity, Unit, UnitPrice,
  DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal)
SELECT @id, LineNumber, ProductId, ModuleId, ItemType, Description, Phase, Quantity, Unit, UnitPrice,
  DiscountPercent, VatPercent, LineSubTotal, LineDiscount, LineVat, LineTotal
FROM sales.QuotationItems WHERE QuotationId=@qid", new { id, qid = q.Id }, tx, cancellationToken: ct));
        await WriteScheduleAsync(conn, tx, id, q.TotalAmount, q.Currency, r.Installments!, ct);
        await _audit.WriteAsync(conn, tx, "CONTRACT_CREATED", SalesEntityTypes.Contract, id, null, r, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.ContractCreated, SalesEntityTypes.Contract, id,
            await EventPayloadAsync(conn, tx, dto, ct, new { quotationCode = q.Code })), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Contract {ContractId} created from quotation {QuotationId} by {UserId}", id, q.Id, _user.UserId);
        return dto;
    }

    public async Task<ContractDto> UpdateAsync(long id, UpdateContractRequest r, CancellationToken ct = default)
    {
        new Validator().Required("title", r.Title, 300).Max("contractNumber", r.ContractNumber, 100)
            .When(r.StartDate is null, "startDate", "startDate is required.")
            .When(r.StartDate is not null && r.EndDate is not null && r.EndDate < r.StartDate, "endDate", "endDate must be on or after startDate.")
            .ThrowIfInvalid();
        var rv = RowVersions.Decode(r.RowVersion);
        var term = ContractDates.Compute(r.StartDate!.Value, r.WarrantyMonths, r.MaintenanceMonths);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        if (!ContractWorkflow.IsEditable(before.Status))
            throw new BusinessRuleException("contract_not_editable", $"A contract in status {before.Status} cannot be edited.");
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Contracts SET Title=@title, ContractNumber=@number, Scope=@Scope, Terms=@Terms, StartDate=@start, EndDate=@end,
  WarrantyMonths=@WarrantyMonths, WarrantyEndDate=@wEnd, MaintenanceMonths=@MaintenanceMonths, MaintenanceStartDate=@mStart, MaintenanceEndDate=@mEnd,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE Id=@id AND RowVersion=@rv",
            new { id, rv, title = r.Title!.Trim(), number = string.IsNullOrWhiteSpace(r.ContractNumber) ? null : r.ContractNumber.Trim(), r.Scope, r.Terms,
                start = r.StartDate.Value.Date, end = r.EndDate?.Date, r.WarrantyMonths, wEnd = term.WarrantyEndDate, r.MaintenanceMonths,
                mStart = term.MaintenanceStartDate, mEnd = term.MaintenanceEndDate, userId = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The contract was changed by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "CONTRACT_UPDATED", SalesEntityTypes.Contract, id,
            new { before.Title, before.ContractNumber, before.StartDate, before.EndDate, before.WarrantyMonths, before.MaintenanceMonths }, r with { RowVersion = null }, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<ContractDto> ReplaceScheduleAsync(long id, IReadOnlyList<InstallmentRequest> installments, CancellationToken ct = default)
    {
        ValidateInstallments(installments);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        if (ContractWorkflow.IsTerminal(before.Status) || before.Status == ContractStatuses.Completed)
            throw new BusinessRuleException("contract_closed", $"The payment schedule of a {before.Status} contract cannot be changed.");
        var payments = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sales.Payments WHERE ContractId=@id AND IsDeleted=0 AND Status<>'REJECTED'", new { id }, tx, cancellationToken: ct));
        if (payments > 0)
            throw new BusinessRuleException("schedule_has_payments", "The payment schedule cannot be replaced after payments have been recorded.");
        await WriteScheduleAsync(conn, tx, id, before.TotalAmount, before.Currency, installments, ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.Contracts SET UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id",
            new { id, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "CONTRACT_SCHEDULE_REPLACED", SalesEntityTypes.Contract, id, before.PaymentSchedules, installments, ct);
        var dto = await LoadAsync(conn, tx, id, false, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    // ------------------------------ workflow ------------------------------
    private async Task<ContractDto> TransitionAsync(long id, string targetStatus, string action,
        Func<IDbConnection, IDbTransaction, ContractDto, Task<string>> apply, CancellationToken ct, string? reason = null)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LoadAsync(conn, tx, id, true, ct);
        ContractWorkflow.EnsureTransition(before.Status, targetStatus);
        var extraEvent = await apply(conn, tx, before);
        var after = await LoadAsync(conn, tx, id, false, ct);
        await _audit.WriteAsync(conn, tx, action, SalesEntityTypes.Contract, id, new { before.Status }, new { after.Status, reason }, ct);
        var payload = await EventPayloadAsync(conn, tx, after, ct, new { fromStatus = before.Status, toStatus = after.Status, reason });
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.ContractStatusChanged, SalesEntityTypes.Contract, id, payload), ct);
        if (extraEvent.Length > 0)
            await _events.PublishAsync(conn, tx, new DomainEventMessage(extraEvent, SalesEntityTypes.Contract, id, payload), ct);
        await ContractDeployment.TryPublishAsync(conn, tx, _events, _audit, id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Contract {ContractId} {Action}: {From} -> {To} by {UserId}", id, action, before.Status, after.Status, _user.UserId);
        return await GetAsync(id, ct);
    }

    private Task SetStatusAsync(IDbConnection conn, IDbTransaction tx, long id, string status, string extraSet, object? extra, CancellationToken ct)
    {
        var p = new DynamicParameters(extra);
        p.Add("id", id); p.Add("status", status); p.Add("userId", _user.UserId);
        return conn.ExecuteAsync(new CommandDefinition(
            $"UPDATE sales.Contracts SET Status=@status{extraSet}, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id", p, tx, cancellationToken: ct));
    }

    public Task<ContractDto> SubmitAsync(long id, CancellationToken ct = default) =>
        TransitionAsync(id, ContractStatuses.PendingApproval, "CONTRACT_SUBMITTED", async (conn, tx, c) =>
        {
            if (c.PaymentSchedules is null || c.PaymentSchedules.Count == 0 || c.PaymentSchedules.Sum(s => s.Amount) != c.TotalAmount)
                throw new BusinessRuleException("schedule_incomplete", "The payment schedule must cover the full contract amount before submission.");
            await SetStatusAsync(conn, tx, id, ContractStatuses.PendingApproval, ", SubmittedAt=SYSUTCDATETIME(), SubmittedBy=@userId", null, ct);
            return "";
        }, ct);

    public Task<ContractDto> ApproveAsync(long id, CancellationToken ct = default) =>
        TransitionAsync(id, ContractStatuses.PendingSignature, "CONTRACT_APPROVED", async (conn, tx, c) =>
        {
            if (_user.UserId is null || c.CreatedBy == _user.UserId || c.SubmittedBy == _user.UserId)
                throw new ForbiddenException("separation_of_duties", "Separation of duties: a contract must be approved by someone other than its creator or submitter.");
            await SetStatusAsync(conn, tx, id, ContractStatuses.PendingSignature, ", ApprovedAt=SYSUTCDATETIME(), ApprovedBy=@userId", null, ct);
            if (c.OpportunityId is not null)
                await SalesCrmSync.AdvanceOpportunityAsync(conn, tx, _events, _audit, c.OpportunityId.Value, OpportunityStages.AwaitingSignature,
                    $"Hợp đồng {c.Code} đã duyệt, chờ ký", _user.UserId, null, ct);
            return "";
        }, ct);

    public Task<ContractDto> SignAsync(long id, SignContractRequest r, CancellationToken ct = default)
    {
        new Validator().When(r.SignedAt is null, "signedAt", "signedAt is required.")
            .When(r.SignedAt is not null && r.SignedAt.Value.ToUniversalTime() > _clock.UtcNow.AddDays(1), "signedAt", "signedAt cannot be in the future.")
            .Required("signedByCustomer", r.SignedByCustomer, 200).Required("signedByCompany", r.SignedByCompany, 200).ThrowIfInvalid();
        return TransitionAsync(id, ContractStatuses.Signed, "CONTRACT_SIGNED", async (conn, tx, c) =>
        {
            if (c.OpportunityId is not null)
            {
                // A deal marked LOST is not silently resurrected by signing: reopen it (manager decision) first.
                var stage = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                    "SELECT Stage FROM crm.Opportunities WITH (UPDLOCK, ROWLOCK) WHERE Id=@oid AND IsDeleted=0", new { oid = c.OpportunityId }, tx, cancellationToken: ct));
                if (stage == OpportunityStages.Lost)
                    throw new BusinessRuleException("opportunity_lost",
                        "The contract's opportunity is marked LOST; reopen the opportunity before signing the contract.");
            }
            await SetStatusAsync(conn, tx, id, ContractStatuses.Signed, ", SignedAt=@signedAt, SignedByCustomer=@cust, SignedByCompany=@comp",
                new { signedAt = r.SignedAt!.Value.ToUniversalTime(), cust = r.SignedByCustomer!.Trim(), comp = r.SignedByCompany!.Trim() }, ct);
            if (c.OpportunityId is not null)
                await SalesCrmSync.AdvanceOpportunityAsync(conn, tx, _events, _audit, c.OpportunityId.Value, OpportunityStages.Won,
                    $"Đã ký hợp đồng {c.Code}", _user.UserId, $"Ký hợp đồng {c.Code}", ct);
            await SalesCrmSync.ActivateCustomerAsync(conn, tx, _audit, c.CustomerId, _user.UserId, ct);
            return EventTypes.ContractSigned;
        }, ct);
    }

    public Task<ContractDto> ChangeStatusAsync(long id, ContractStatusRequest r, CancellationToken ct = default)
    {
        new Validator().OneOf("status", r.Status, ContractWorkflow.ManualTargets)
            .When(r.Status is ContractStatuses.Cancelled or ContractStatuses.Liquidated && string.IsNullOrWhiteSpace(r.Reason), "reason", "reason is required.")
            .Max("reason", r.Reason, 1000).ThrowIfInvalid();
        var target = r.Status!;
        return TransitionAsync(id, target, $"CONTRACT_{target}", async (conn, tx, c) =>
        {
            if (target == ContractStatuses.Cancelled)
            {
                var confirmed = await conn.ExecuteScalarAsync<decimal>(new CommandDefinition(
                    "SELECT COALESCE(SUM(PaidAmount),0) FROM sales.PaymentSchedules WHERE ContractId=@id", new { id }, tx, cancellationToken: ct));
                if (confirmed > 0)
                    throw new BusinessRuleException("contract_has_payments", "A contract with confirmed payments cannot be cancelled; liquidate it instead.");
                await SetStatusAsync(conn, tx, id, target, ", CancelReason=@reason", new { reason = r.Reason!.Trim() }, ct);
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE sales.PaymentSchedules SET Status='CANCELLED', UpdatedAt=SYSUTCDATETIME() WHERE ContractId=@id AND Status IN ('PENDING','PARTIAL')",
                    new { id }, tx, cancellationToken: ct));
                await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.Payments SET Status='REJECTED', RejectReason=@reason, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE ContractId=@id AND Status='PENDING_CONFIRMATION'", new { id, reason = "Hợp đồng đã hủy: " + r.Reason!.Trim(), userId = _user.UserId }, tx, cancellationToken: ct));
            }
            else
            {
                await SetStatusAsync(conn, tx, id, target, target == ContractStatuses.Liquidated ? ", CancelReason=COALESCE(CancelReason, @reason)" : "",
                    new { reason = r.Reason }, ct);
            }
            return "";
        }, ct, r.Reason);
    }

    // ------------------------------ renewal ------------------------------
    public async Task<QuotationDto> CreateRenewalQuotationAsync(long id, RenewalQuotationRequest r, CancellationToken ct = default)
    {
        new Validator().When(r.Months is < 1 or > 120, "months", "months must be within 1..120.").ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var c = await LoadAsync(conn, tx, id, false, ct);
        if (c.Status is not (ContractStatuses.Signed or ContractStatuses.InProgress or ContractStatuses.Completed))
            throw new BusinessRuleException("contract_not_active", "A renewal quotation can only be created for a signed, in-progress or completed contract.");
        var licenses = c.Items!.Where(i => i.ItemType == SalesItemTypes.License && i.ProductId is not null).ToList();
        if (licenses.Count == 0) throw new BusinessRuleException("no_license_lines", "The contract has no licence lines to renew maintenance for.");

        var productIds = licenses.Select(l => l.ProductId!.Value).Distinct().ToArray();
        var rates = (await conn.QueryAsync<(long Id, string Name, decimal? Rate)>(new CommandDefinition(
            "SELECT Id, Name, DefaultMaintenanceRatePercent FROM crm.Products WHERE Id IN @productIds", new { productIds }, tx, cancellationToken: ct)))
            .ToDictionary(x => x.Id);
        var missing = rates.Values.Where(x => x.Rate is null or <= 0).Select(x => x.Name).ToList();
        if (missing.Count > 0)
            throw new BusinessRuleException("maintenance_rate_missing",
                $"Set the default maintenance rate of: {string.Join(", ", missing)} before creating a renewal quotation.");

        var items = licenses.Select(l =>
        {
            var net = l.LineSubTotal - l.LineDiscount;
            var fee = RenewalPricing.MaintenanceFee(net, rates[l.ProductId!.Value].Rate!.Value, r.Months, c.Currency);
            var name = l.ModuleName is null ? l.ProductName : $"{l.ProductName} - {l.ModuleName}";
            return new QuotationItemRequest(l.ProductId, l.ModuleId, SalesItemTypes.Maintenance,
                $"Bảo trì {name} - {r.Months} tháng (theo hợp đồng {c.Code}, {rates[l.ProductId!.Value].Rate:0.##}%/năm)", null, 1, "gói", fee, 0, l.VatPercent);
        }).ToList();

        var owner = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sec.Users WHERE Id=@OwnerUserId AND IsDeleted=0 AND IsActive=1", new { c.OwnerUserId }, tx, cancellationToken: ct)) > 0
            ? c.OwnerUserId : _user.UserId;
        var start = c.MaintenanceEndDate?.AddDays(1);
        var request = new QuotationRequest(c.CustomerId, null, null, QuotationTypes.Renewal,
            $"Gia hạn bảo trì {r.Months} tháng - {c.Code}", c.Currency, null, r.ValidUntil, 0,
            start is null ? null : $"Thời gian bảo trì từ {start:dd/MM/yyyy} đến {start.Value.AddMonths(r.Months).AddDays(-1):dd/MM/yyyy}.",
            null, owner, items, null);
        // authorised through the contract (LoadAsync applies the contract data scope)
        var qid = await _quotations.CreateInTransactionAsync(conn, tx, request, c.Id, ct, enforceScope: false);
        await _audit.WriteAsync(conn, tx, "CONTRACT_RENEWAL_QUOTATION_CREATED", SalesEntityTypes.Contract, id, null, new { quotationId = qid, r.Months }, ct);
        var dto = await _quotations.LoadAsync(conn, tx, qid, false, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Renewal quotation {QuotationId} created from contract {ContractId} by {UserId}", qid, id, _user.UserId);
        return dto;
    }

    // ------------------------------ e-signature ------------------------------
    public ESignStatusDto GetESignStatus() => new(_esign.IsConfigured, _esign.Code);

    public async Task<ContractDto> RequestESignatureAsync(long id, byte[] document, string fileName, IReadOnlyList<ESignSigner> signers, CancellationToken ct = default)
    {
        if (!_esign.IsConfigured)
            throw new BusinessRuleException("esign_not_configured", "No electronic signature (eContract) provider is configured.");
        new Validator().When(document.Length == 0, "file", "The contract document is required.")
            .When(signers.Count == 0, "signers", "At least one signer is required.").ThrowIfInvalid();
        await using var conn = await _db.OpenAsync(ct);
        var c = await LoadAsync(conn, null, id, false, ct);
        if (c.Status != ContractStatuses.PendingSignature)
            throw new BusinessRuleException("invalid_status_transition", "Only contracts pending signature can be sent for e-signature.");
        var envelope = await _esign.SendForSignatureAsync(new ESignRequest(c.Id, c.Code, c.Title, document, fileName, signers, null), ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.Contracts SET ESignProvider=@Provider, ESignDocumentId=@DocumentId, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@id",
            new { id, envelope.Provider, envelope.DocumentId, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "CONTRACT_ESIGN_REQUESTED", SalesEntityTypes.Contract, id, null, new { envelope.Provider, envelope.DocumentId }, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }
}

/// <summary>Publishes contract.deployment_ready exactly once, and only when <see cref="DeploymentReadiness"/> holds.</summary>
internal static class ContractDeployment
{
    /// <summary>
    /// True when the contract may be deployed: SIGNED/IN_PROGRESS and either contract.deployment_ready was already raised
    /// (DeploymentReadyAt) or every deployment-trigger installment is PAID. The same rule guards the event handler, the manual
    /// "create from contract" endpoint and manual project creation linked to a contract.
    /// </summary>
    public static async Task<(bool Ready, string? Reason)> CheckReadinessAsync(IDbConnection conn, IDbTransaction tx, long contractId, CancellationToken ct)
    {
        var c = await conn.QuerySingleOrDefaultAsync<(string Code, string Status, DateTime? DeploymentReadyAt, DateTime? DeploymentConditionLostAt)>(new CommandDefinition(
            "SELECT Code, Status, DeploymentReadyAt, DeploymentConditionLostAt FROM sales.Contracts WITH (UPDLOCK, ROWLOCK) WHERE Id=@contractId AND IsDeleted=0",
            new { contractId }, tx, cancellationToken: ct));
        if (c.Code is null) return (false, $"Contract {contractId} was not found.");
        if (c.Status is not (ContractStatuses.Signed or ContractStatuses.InProgress))
            return (false, $"Contract {c.Code} is {c.Status}: deployment starts only after the contract is signed and the deployment installment is paid.");
        if (c.DeploymentConditionLostAt is not null)
            return (false, $"Contract {c.Code}: the deployment condition was lost after a refund; the deployment-trigger installment must be paid in full again.");
        if (c.DeploymentReadyAt is not null) return (true, null);
        var schedules = await ContractService.LoadSchedulesAsync(conn, tx, contractId, ct);
        return DeploymentReadiness.IsReady(c.Status, schedules.Select(s => (s.IsDeploymentTrigger, s.Status)))
            ? (true, null)
            : (false, $"Contract {c.Code}: the deployment-trigger installment has not been paid and confirmed yet.");
    }

    /// <summary>
    /// SIGNED → IN_PROGRESS when deployment starts (project created). Writes the audit row and publishes contract.status_changed
    /// exactly like a manual status change. Returns false when the contract is not SIGNED (nothing to do).
    /// </summary>
    public static async Task<bool> MarkInProgressAsync(IDbConnection conn, IDbTransaction tx, IEventPublisher events, IAuditWriter audit,
        long contractId, long? userId, string reason, CancellationToken ct)
    {
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.Contracts SET Status='IN_PROGRESS', UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@contractId AND Status='SIGNED' AND IsDeleted=0",
            new { contractId, userId }, tx, cancellationToken: ct));
        if (n != 1) return false;
        var after = await conn.QuerySingleAsync<ContractDto>(new CommandDefinition(
            $"SELECT {ContractService.HeaderColumns} FROM {ContractService.HeaderFrom} WHERE c.Id=@contractId", new { contractId }, tx, cancellationToken: ct));
        await audit.WriteAsync(conn, tx, "CONTRACT_IN_PROGRESS", SalesEntityTypes.Contract, contractId,
            new { Status = ContractStatuses.Signed }, new { after.Status, reason }, ct);
        var payload = await ContractService.EventPayloadAsync(conn, tx, after, ct,
            new { fromStatus = ContractStatuses.Signed, toStatus = ContractStatuses.InProgress, reason });
        await events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.ContractStatusChanged, SalesEntityTypes.Contract, contractId, payload), ct);
        return true;
    }

    /// <summary>
    /// Publishes contract.deployment_ready once (guard DeploymentReadyAt). When the condition had been lost after a refund
    /// (DeploymentConditionLostAt) and is met again, the flag is cleared and contract.deployment_condition_restored is published
    /// instead: deployment_ready is never raised twice, so no second project is created.
    /// </summary>
    public static async Task<bool> TryPublishAsync(IDbConnection conn, IDbTransaction tx, IEventPublisher events, IAuditWriter audit, long contractId, CancellationToken ct)
    {
        var c = await conn.QuerySingleOrDefaultAsync<(string Status, DateTime? DeploymentReadyAt, DateTime? DeploymentConditionLostAt)>(new CommandDefinition(
            "SELECT Status, DeploymentReadyAt, DeploymentConditionLostAt FROM sales.Contracts WITH (UPDLOCK, ROWLOCK) WHERE Id=@contractId",
            new { contractId }, tx, cancellationToken: ct));
        if (c.Status is null) return false;
        if (c.DeploymentReadyAt is not null)
        {
            if (c.DeploymentConditionLostAt is not null) await TryRestoreAsync(conn, tx, events, audit, contractId, c.Status, ct);
            return false;
        }
        var schedules = (await ContractService.LoadSchedulesAsync(conn, tx, contractId, ct)).ToList();
        if (!DeploymentReadiness.IsReady(c.Status, schedules.Select(s => (s.IsDeploymentTrigger, s.Status)))) return false;

        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.Contracts SET DeploymentReadyAt=SYSUTCDATETIME() WHERE Id=@contractId AND DeploymentReadyAt IS NULL", new { contractId }, tx, cancellationToken: ct));
        if (n != 1) return false;
        var dto = await conn.QuerySingleAsync<ContractDto>(new CommandDefinition(
            $"SELECT {ContractService.HeaderColumns} FROM {ContractService.HeaderFrom} WHERE c.Id=@contractId", new { contractId }, tx, cancellationToken: ct));
        var payload = await ContractService.EventPayloadAsync(conn, tx, dto, ct, new
        {
            paidAmount = dto.PaidAmount,
            triggerInstallments = schedules.Where(s => s.IsDeploymentTrigger).Select(s => new { s.Id, s.InstallmentNo, s.Name, s.Amount, s.PaidAmount, s.Status })
        });
        await audit.WriteAsync(conn, tx, "CONTRACT_DEPLOYMENT_READY", SalesEntityTypes.Contract, contractId, null, new { dto.Status, dto.PaidAmount }, ct);
        await events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.ContractDeploymentReady, SalesEntityTypes.Contract, contractId, payload), ct);
        return true;
    }

    private static async Task<(ContractDto Contract, List<PaymentScheduleDto> Schedules, object Payload)> ConditionPayloadAsync(IDbConnection conn,
        IDbTransaction tx, long contractId, object? cause, CancellationToken ct)
    {
        var dto = await conn.QuerySingleAsync<ContractDto>(new CommandDefinition(
            $"SELECT {ContractService.HeaderColumns} FROM {ContractService.HeaderFrom} WHERE c.Id=@contractId", new { contractId }, tx, cancellationToken: ct));
        var schedules = (await ContractService.LoadSchedulesAsync(conn, tx, contractId, ct)).ToList();
        var payload = await ContractService.EventPayloadAsync(conn, tx, dto, ct, new
        {
            paidAmount = dto.PaidAmount,
            deploymentReadyAt = dto.DeploymentReadyAt,
            deploymentConditionLostAt = dto.DeploymentConditionLostAt,
            triggerInstallments = schedules.Where(s => s.IsDeploymentTrigger).Select(s => new { s.Id, s.InstallmentNo, s.Name, s.Amount, s.PaidAmount, s.Status }),
            cause
        });
        return (dto, schedules, payload);
    }

    private static async Task TryRestoreAsync(IDbConnection conn, IDbTransaction tx, IEventPublisher events, IAuditWriter audit, long contractId,
        string status, CancellationToken ct)
    {
        var schedules = await ContractService.LoadSchedulesAsync(conn, tx, contractId, ct);
        if (!DeploymentReadiness.IsReady(status, schedules.Select(s => (s.IsDeploymentTrigger, s.Status)))) return;
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.Contracts SET DeploymentConditionLostAt=NULL WHERE Id=@contractId AND DeploymentConditionLostAt IS NOT NULL", new { contractId }, tx, cancellationToken: ct));
        if (n != 1) return;
        var (dto, _, payload) = await ConditionPayloadAsync(conn, tx, contractId, null, ct);
        await audit.WriteAsync(conn, tx, "CONTRACT_DEPLOYMENT_CONDITION_RESTORED", SalesEntityTypes.Contract, contractId, null, new { dto.Status, dto.PaidAmount }, ct);
        await events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.ContractDeploymentConditionRestored, SalesEntityTypes.Contract, contractId, payload), ct);
    }

    /// <summary>
    /// Called after a refund reduced installment paid amounts. When the contract had become ready for deployment (DeploymentReadyAt)
    /// and is still SIGNED/IN_PROGRESS but a deployment-trigger installment is no longer fully paid, sets DeploymentConditionLostAt
    /// (once), audits, publishes contract.deployment_condition_lost and notifies the contract owner. Running projects are not
    /// stopped: Delivery notifies their project managers and a human decides. Returns true when the condition was lost now.
    /// </summary>
    public static async Task<bool> CheckConditionLostAsync(IDbConnection conn, IDbTransaction tx, IEventPublisher events, IAuditWriter audit,
        INotificationWriter? notifier, long contractId, object cause, CancellationToken ct)
    {
        var c = await conn.QuerySingleOrDefaultAsync<(string Status, DateTime? DeploymentReadyAt, DateTime? DeploymentConditionLostAt)>(new CommandDefinition(
            "SELECT Status, DeploymentReadyAt, DeploymentConditionLostAt FROM sales.Contracts WITH (UPDLOCK, ROWLOCK) WHERE Id=@contractId",
            new { contractId }, tx, cancellationToken: ct));
        if (c.Status is null || c.DeploymentReadyAt is null || c.DeploymentConditionLostAt is not null) return false;
        var schedules = await ContractService.LoadSchedulesAsync(conn, tx, contractId, ct);
        if (!DeploymentReadiness.IsConditionLost(c.Status, schedules.Select(s => (s.IsDeploymentTrigger, s.Status)))) return false;
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.Contracts SET DeploymentConditionLostAt=SYSUTCDATETIME() WHERE Id=@contractId AND DeploymentConditionLostAt IS NULL",
            new { contractId }, tx, cancellationToken: ct));
        if (n != 1) return false;
        var (dto, _, payload) = await ConditionPayloadAsync(conn, tx, contractId, cause, ct);
        await audit.WriteAsync(conn, tx, "CONTRACT_DEPLOYMENT_CONDITION_LOST", SalesEntityTypes.Contract, contractId,
            new { dto.DeploymentReadyAt }, new { dto.DeploymentConditionLostAt, dto.PaidAmount, cause }, ct);
        await events.PublishAsync(conn, tx, new DomainEventMessage(SalesEvents.ContractDeploymentConditionLost, SalesEntityTypes.Contract, contractId, payload), ct);
        if (dto.OwnerUserId is not null && notifier is not null)
            await notifier.NotifyAsync(conn, tx, dto.OwnerUserId.Value, "CONTRACT_DEPLOYMENT_CONDITION_LOST",
                $"Hợp đồng {dto.Code} không còn đủ điều kiện triển khai sau khi hoàn tiền",
                "Đợt thanh toán điều kiện triển khai không còn được thanh toán đủ. Dự án (nếu có) không tự dừng: cần quyết định tiếp tục hay tạm dừng.",
                $"/contracts/{contractId}", SalesEntityTypes.Contract, contractId, ct);
        return true;
    }
}
