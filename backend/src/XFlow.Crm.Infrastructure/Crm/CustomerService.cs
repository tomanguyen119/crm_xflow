using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

public class CustomerDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? TaxCode { get; set; }
    public string? Industry { get; set; }
    public string? CompanySize { get; set; }
    public int? EmployeeCount { get; set; }
    public string? Website { get; set; }
    public string? WebsiteDomain { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? Province { get; set; }
    public string Country { get; set; } = "VN";
    public string? LegalRepresentative { get; set; }
    public string Status { get; set; } = "";
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public byte[]? RowVersion { get; set; }
}

public sealed class CustomerContractSummary
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string? ContractNumber { get; set; }
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "VND";
    public DateTime? SignedAt { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
}

public sealed class CustomerLeadSummary
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string? FullName { get; set; }
    public string? ProductLine { get; set; }
    public string? SourceWebsite { get; set; }
    public string RequestType { get; set; } = "";
    public string Status { get; set; } = "";
    public int? Score { get; set; }
    public string? Grade { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class CustomerDetailDto : CustomerDto
{
    public List<ContactDto> Contacts { get; set; } = new();
    public List<OpportunityDto> Opportunities { get; set; } = new();
    public List<CustomerContractSummary> Contracts { get; set; } = new();
    public List<CustomerLeadSummary> Leads { get; set; } = new();
    public List<ActivityDto> RecentActivities { get; set; } = new();
    public decimal OpenPipelineValue { get; set; }
    public decimal WonValue { get; set; }
    public decimal ContractValue { get; set; }
}

public sealed record CustomerQuery(string? Status, long? OwnerUserId, string? Industry, string? Province);

public sealed record CustomerInput(string Name, string? TaxCode, string? Industry, string? CompanySize, int? EmployeeCount, string? Website,
    string? Phone, string? Email, string? Address, string? Province, string? Country, string? LegalRepresentative, string? Status,
    long? OwnerUserId, string? Notes, string? RowVersion);

/// <summary>Outcome of a create that may be rejected because the customer already exists.</summary>
public sealed record CustomerCreateResult(CustomerDto? Customer, long? ExistingCustomerId, string? DuplicateReason);

public sealed class CustomerService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IClock _clock;
    private readonly ILogger<CustomerService> _log;

    public CustomerService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IClock clock, ILogger<CustomerService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _clock = clock; _log = log; }

    internal const string Select = @"
SELECT c.Id, c.Code, c.Name, c.TaxCode, c.Industry, c.CompanySize, c.EmployeeCount, c.Website, c.WebsiteDomain, c.Phone, c.Email, c.Address,
       c.Province, c.Country, c.LegalRepresentative, c.Status, c.OwnerUserId, u.FullName AS OwnerName, c.Notes, c.CreatedAt, c.UpdatedAt, c.RowVersion
FROM crm.Customers c LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId";

    public async Task<PagedResult<CustomerDto>> ListAsync(CustomerQuery q, PageRequest page, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        var where = new List<string> { "c.IsDeleted = 0", scope };
        if (CrmSql.Upper(q.Status) is { } st) { where.Add("c.Status = @status"); p.Add("status", st); }
        if (q.OwnerUserId is not null) { where.Add("c.OwnerUserId = @owner"); p.Add("owner", q.OwnerUserId); }
        if (!string.IsNullOrWhiteSpace(q.Industry)) { where.Add("c.Industry = @industry"); p.Add("industry", q.Industry.Trim()); }
        if (!string.IsNullOrWhiteSpace(q.Province)) { where.Add("c.Province = @province"); p.Add("province", q.Province.Trim()); }
        if (CrmSql.LikePattern(page.Search) is { } like)
        {
            where.Add(@"(c.Name LIKE @like ESCAPE '\' OR c.Code LIKE @like ESCAPE '\' OR c.TaxCode LIKE @like ESCAPE '\' OR c.Email LIKE @like ESCAPE '\'
 OR c.Phone LIKE @like ESCAPE '\' OR c.NormalizedName LIKE @likeNorm ESCAPE '\')");
            p.Add("like", like);
            p.Add("likeNorm", CrmSql.LikePattern(ContactNormalizer.NormalizeCompanyName(page.Search) ?? page.Search));
        }
        var order = CrmSql.OrderBy(page.SortBy, page.SortDesc, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        { ["name"] = "c.Name", ["createdAt"] = "c.CreatedAt", ["code"] = "c.Code", ["status"] = "c.Status", ["province"] = "c.Province" }, "c.CreatedAt");
        var w = string.Join(" AND ", where);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Customers c WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<CustomerDto>(new CommandDefinition($"{Select} WHERE {w} ORDER BY {order}, c.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<CustomerDto>(items, total, page.SafePage, page.SafePageSize);
    }

    /// <summary>Loads a customer the current user may see (data scope); 404 otherwise.</summary>
    internal async Task<CustomerDto> GetScopedAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<CustomerDto>(new CommandDefinition($"{Select} WHERE c.Id = @id AND c.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct))
               ?? throw new NotFoundException("Customer", id);
    }

    public async Task<CustomerDetailDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", id);
        var d = await conn.QuerySingleOrDefaultAsync<CustomerDetailDto>(new CommandDefinition($"{Select} WHERE c.Id = @id AND c.IsDeleted = 0 AND {scope}", p, cancellationToken: ct))
                ?? throw new NotFoundException("Customer", id);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition($@"
{ContactService.Select} WHERE ct.CustomerId = @id AND ct.IsDeleted = 0 ORDER BY ct.IsPrimary DESC, ct.FullName;
{OpportunityService.Select} WHERE o.CustomerId = @id AND o.IsDeleted = 0 ORDER BY o.CreatedAt DESC;
SELECT Id, Code, ContractNumber, Title, Status, TotalAmount, Currency, SignedAt, StartDate, EndDate
FROM sales.Contracts WHERE CustomerId = @id AND IsDeleted = 0 ORDER BY CreatedAt DESC;
SELECT Id, Code, FullName, ProductLine, SourceWebsite, RequestType, Status, Score, Grade, CreatedAt
FROM crm.Leads WHERE CustomerId = @id AND IsDeleted = 0 ORDER BY CreatedAt DESC;
{ActivityService.Select} WHERE a.IsDeleted = 0 AND (a.CustomerId = @id OR (a.EntityType = 'CUSTOMER' AND a.EntityId = @id)) ORDER BY a.ActivityAt DESC, a.Id DESC OFFSET 0 ROWS FETCH NEXT 30 ROWS ONLY;",
            new { id }, cancellationToken: ct));
        d.Contacts = (await multi.ReadAsync<ContactDto>()).ToList();
        d.Opportunities = (await multi.ReadAsync<OpportunityDto>()).ToList();
        d.Contracts = (await multi.ReadAsync<CustomerContractSummary>()).ToList();
        d.Leads = (await multi.ReadAsync<CustomerLeadSummary>()).ToList();
        d.RecentActivities = (await multi.ReadAsync<ActivityDto>()).ToList();
        d.OpenPipelineValue = d.Opportunities.Where(o => !OpportunityStages.IsClosed(o.Stage)).Sum(o => o.EstimatedValue);
        d.WonValue = d.Opportunities.Where(o => o.Stage == OpportunityStages.Won).Sum(o => o.EstimatedValue);
        d.ContractValue = d.Contracts.Where(c => c.Status is not "CANCELLED" and not "DRAFT").Sum(c => c.TotalAmount);
        return d;
    }

    public async Task<CustomerCreateResult> CreateAsync(CustomerInput input, CancellationToken ct)
    {
        var v = Validate(input);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await CrmSql.AcquireAppLockAsync(conn, tx, "crm:customer-create", ct: ct);
        var dup = await FindDuplicateAsync(conn, tx, v.TaxCode, v.NormalizedName, v.Province, v.WebsiteDomain, null, ct);
        if (dup is not null)
        {
            await tx.RollbackAsync(ct);
            return new CustomerCreateResult(null, dup.Value.Id, dup.Value.Reason);
        }
        var owner = input.OwnerUserId ?? _user.UserId;
        if (owner is not null) await TaskService.EnsureActiveUserAsync(conn, tx, owner.Value, ct);
        var id = await InsertAsync(conn, tx, v with { OwnerUserId = owner }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Customer {CustomerId} created by {UserId}", id, _user.UserId);
        await using var conn2 = await _db.OpenAsync(ct);
        return new CustomerCreateResult(await GetScopedOrUnscopedAsync(conn2, id, ct), null, null);
    }

    private async Task<CustomerDto> GetScopedOrUnscopedAsync(IDbConnection conn, long id, CancellationToken ct) =>
        await conn.QuerySingleAsync<CustomerDto>(new CommandDefinition($"{Select} WHERE c.Id = @id", new { id }, cancellationToken: ct));

    /// <summary>Inserts a customer and publishes customer.created (inside the caller's transaction).</summary>
    internal async Task<long> InsertAsync(IDbConnection conn, IDbTransaction tx, ValidCustomer v, CancellationToken ct)
    {
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Customers (Name, NormalizedName, TaxCode, Industry, CompanySize, EmployeeCount, Website, WebsiteDomain, Phone, NormalizedPhone, Email,
  Address, Province, Country, LegalRepresentative, Status, OwnerUserId, Notes, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@Name, @NormalizedName, @TaxCode, @Industry, @CompanySize, @EmployeeCount, @Website, @WebsiteDomain, @Phone, @NormalizedPhone, @Email,
  @Address, @Province, @Country, @LegalRepresentative, @Status, @OwnerUserId, @Notes, @now, @me)",
            new
            {
                v.Name, v.NormalizedName, v.TaxCode, v.Industry, v.CompanySize, v.EmployeeCount, v.Website, v.WebsiteDomain, v.Phone, v.NormalizedPhone, v.Email,
                v.Address, v.Province, v.Country, v.LegalRepresentative, v.Status, v.OwnerUserId, v.Notes, now = _clock.UtcNow, me = _user.UserId
            }, tx, cancellationToken: ct));
        await CustomerAddressService.InsertHeadquartersAsync(conn, tx, id, v.Address, v.Province, v.Country, _clock.UtcNow, _user.UserId, ct);
        await _audit.WriteAsync(conn, tx, "customer.created", "CUSTOMER", id, null, v, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.CustomerCreated, "CUSTOMER", id, new
        {
            id, name = v.Name, taxCode = v.TaxCode, email = v.Email, phone = v.NormalizedPhone ?? v.Phone, ownerUserId = v.OwnerUserId, status = v.Status
        }), ct);
        return id;
    }

    public async Task<CustomerDto> UpdateAsync(long id, CustomerInput input, CancellationToken ct)
    {
        var v = Validate(input);
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        var dup = await FindDuplicateAsync(conn, tx, v.TaxCode, v.NormalizedName, v.Province, v.WebsiteDomain, id, ct);
        if (dup is not null) throw new ConflictException($"Another customer ({dup.Value.Id}) already has the same {dup.Value.Reason}.");
        var owner = input.OwnerUserId ?? old.OwnerUserId;
        if (owner is not null && owner != old.OwnerUserId) await TaskService.EnsureActiveUserAsync(conn, tx, owner.Value, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Customers SET Name=@Name, NormalizedName=@NormalizedName, TaxCode=@TaxCode, Industry=@Industry, CompanySize=@CompanySize,
  EmployeeCount=@EmployeeCount, Website=@Website, WebsiteDomain=@WebsiteDomain, Phone=@Phone, NormalizedPhone=@NormalizedPhone, Email=@Email,
  Address=@Address, Province=@Province, Country=@Country, LegalRepresentative=@LegalRepresentative, Status=@Status, OwnerUserId=@OwnerUserId,
  Notes=@Notes, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new
            {
                id, rv, v.Name, v.NormalizedName, v.TaxCode, v.Industry, v.CompanySize, v.EmployeeCount, v.Website, v.WebsiteDomain, v.Phone, v.NormalizedPhone,
                v.Email, v.Address, v.Province, v.Country, v.LegalRepresentative, Status = input.Status is null ? old.Status : v.Status, OwnerUserId = owner,
                v.Notes, now = _clock.UtcNow, me = _user.UserId
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The customer was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "customer.updated", "CUSTOMER", id, old, v, ct);
        await tx.CommitAsync(ct);
        return await GetScopedOrUnscopedAsync(conn, id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        var activeContracts = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sales.Contracts WHERE CustomerId=@id AND IsDeleted=0 AND Status NOT IN ('CANCELLED','LIQUIDATED','COMPLETED')", new { id }, tx, cancellationToken: ct));
        if (activeContracts > 0) throw new BusinessRuleException("customer_has_contracts", "The customer has active contracts and cannot be deleted.");
        var openOpps = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM crm.Opportunities WHERE CustomerId=@id AND IsDeleted=0 AND Stage NOT IN ('WON','LOST')", new { id }, tx, cancellationToken: ct));
        if (openOpps > 0) throw new BusinessRuleException("customer_has_open_opportunities", "Close or delete the customer's open opportunities first.");
        await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Customers SET IsDeleted=1, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "customer.deleted", "CUSTOMER", id, old, null, ct);
        await tx.CommitAsync(ct);
    }

    internal sealed record ValidCustomer(string Name, string NormalizedName, string? TaxCode, string? Industry, string? CompanySize, int? EmployeeCount,
        string? Website, string? WebsiteDomain, string? Phone, string? NormalizedPhone, string? Email, string? Address, string? Province, string Country,
        string? LegalRepresentative, string Status, long? OwnerUserId, string? Notes);

    internal static ValidCustomer Validate(CustomerInput i)
    {
        var errors = new Dictionary<string, string[]>();
        var name = CrmSql.Trim(i.Name, 300);
        if (name is null) errors["name"] = new[] { "Customer name is required." };
        var taxRaw = CrmSql.Trim(i.TaxCode, 20);
        var tax = ContactNormalizer.NormalizeTaxCode(taxRaw);
        if (taxRaw is not null && tax is null) errors["taxCode"] = new[] { "Tax code must be 10 digits or 10 digits-3 digits." };
        var email = CrmSql.Trim(i.Email, 256);
        var normEmail = ContactNormalizer.NormalizeEmail(email);
        if (email is not null && normEmail is null) errors["email"] = new[] { "Invalid email." };
        var phone = CrmSql.Trim(i.Phone, 30);
        var normPhone = ContactNormalizer.NormalizePhone(phone);
        if (phone is not null && normPhone is null) errors["phone"] = new[] { "Invalid phone number." };
        var status = CrmSql.Upper(i.Status) ?? "PROSPECT";
        if (!CrmCodes.In(status, CrmCodes.CustomerStatuses)) errors["status"] = new[] { "Invalid status." };
        var size = CrmSql.Trim(i.CompanySize, 20);
        if (size is not null && !CrmCodes.CompanySizes.Contains(size)) errors["companySize"] = new[] { "Invalid company size." };
        if (i.EmployeeCount is < 0) errors["employeeCount"] = new[] { "Employee count cannot be negative." };
        var country = CrmSql.Upper(i.Country) ?? "VN";
        if (country.Length != 2) errors["country"] = new[] { "Country must be an ISO 3166 alpha-2 code." };
        if (errors.Count > 0) throw new ValidationException("The customer data is invalid.", errors);
        var website = CrmSql.Trim(i.Website, 300);
        return new ValidCustomer(name!, NormalizeName(name!), tax, CrmSql.Trim(i.Industry, 150), size, i.EmployeeCount, website,
            CrmCodes.IsSharedDomain(ContactNormalizer.ExtractDomain(website)) ? null : CrmSql.Trim(ContactNormalizer.ExtractDomain(website), 200), phone, normPhone, normEmail, CrmSql.Trim(i.Address, 500),
            CrmSql.Trim(i.Province, 100), country, CrmSql.Trim(i.LegalRepresentative, 200), status, i.OwnerUserId, i.Notes?.Trim());
    }

    internal static string NormalizeName(string name)
    {
        var n = ContactNormalizer.NormalizeCompanyName(name) ?? ContactNormalizer.RemoveDiacritics(name).ToLowerInvariant().Trim();
        return n.Length > 300 ? n[..300] : n;
    }

    /// <summary>Duplicate rule: same tax code, or same normalised name in the same province, or same website domain.</summary>
    internal static async Task<(long Id, string Reason)?> FindDuplicateAsync(IDbConnection conn, IDbTransaction? tx, string? taxCode, string normalizedName,
        string? province, string? websiteDomain, long? excludeId, CancellationToken ct)
    {
        var row = await conn.QueryFirstOrDefaultAsync<DupRow>(new CommandDefinition(@"
SELECT TOP 1 Id,
  CASE WHEN @taxCode IS NOT NULL AND TaxCode = @taxCode THEN 'taxCode'
       WHEN @websiteDomain IS NOT NULL AND WebsiteDomain = @websiteDomain THEN 'websiteDomain'
       ELSE 'name' END AS Reason
FROM crm.Customers
WHERE IsDeleted = 0 AND (@excludeId IS NULL OR Id <> @excludeId)
  AND ((@taxCode IS NOT NULL AND TaxCode = @taxCode)
    OR (NormalizedName = @normalizedName AND ISNULL(Province, N'') = ISNULL(@province, N''))
    OR (@websiteDomain IS NOT NULL AND WebsiteDomain = @websiteDomain))
ORDER BY CASE WHEN TaxCode = @taxCode THEN 0 ELSE 1 END, Id",
            new { taxCode, normalizedName, province, websiteDomain, excludeId }, tx, cancellationToken: ct));
        return row is null ? null : (row.Id, row.Reason);
    }

    private sealed class DupRow { public long Id { get; set; } public string Reason { get; set; } = ""; }
}
