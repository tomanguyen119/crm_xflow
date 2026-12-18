using System.Data;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

public sealed class ContactDto
{
    public long Id { get; set; }
    public long? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string FullName { get; set; } = "";
    public string? Title { get; set; }
    public string ContactRole { get; set; } = "";
    public string? Phone { get; set; }
    public string? NormalizedPhone { get; set; }
    public string? Email { get; set; }
    public bool IsPrimary { get; set; }
    public bool MarketingConsent { get; set; }
    public DateTime? ConsentAt { get; set; }
    public string? ConsentSource { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public byte[]? RowVersion { get; set; }
}

public sealed record ContactInput(long? CustomerId, string FullName, string? Title, string? ContactRole, string? Phone, string? Email,
    bool IsPrimary, bool MarketingConsent, string? ConsentSource, string? Notes, string? RowVersion);

/// <summary>Contacts of customers. Visibility follows the owning customer's data scope.</summary>
public sealed class ContactService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly CustomerService _customers;

    public ContactService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, CustomerService customers)
    { _db = db; _user = user; _audit = audit; _clock = clock; _customers = customers; }

    internal const string Select = @"
SELECT ct.Id, ct.CustomerId, cu.Name AS CustomerName, ct.FullName, ct.Title, ct.ContactRole, ct.Phone, ct.NormalizedPhone, ct.Email, ct.IsPrimary,
       ct.MarketingConsent, ct.ConsentAt, ct.ConsentSource, ct.Notes, ct.CreatedAt, ct.RowVersion
FROM crm.Contacts ct LEFT JOIN crm.Customers cu ON cu.Id = ct.CustomerId";

    public async Task<PagedResult<ContactDto>> ListAsync(long? customerId, PageRequest page, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        var where = new List<string> { "ct.IsDeleted = 0", "cu.IsDeleted = 0", scope };
        if (customerId is not null) { where.Add("ct.CustomerId = @customerId"); p.Add("customerId", customerId); }
        if (CrmSql.LikePattern(page.Search) is { } like)
        {
            where.Add(@"(ct.FullName LIKE @like ESCAPE '\' OR ct.Email LIKE @like ESCAPE '\' OR ct.Phone LIKE @like ESCAPE '\' OR ct.NormalizedPhone = @phone)");
            p.Add("like", like); p.Add("phone", ContactNormalizer.NormalizePhone(page.Search));
        }
        var order = CrmSql.OrderBy(page.SortBy, page.SortDesc, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        { ["fullName"] = "ct.FullName", ["createdAt"] = "ct.CreatedAt", ["customerName"] = "cu.Name" }, "ct.CreatedAt");
        var w = string.Join(" AND ", where);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Contacts ct JOIN crm.Customers cu ON cu.Id = ct.CustomerId WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<ContactDto>(new CommandDefinition($"{Select} WHERE {w} ORDER BY {order}, ct.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<ContactDto>(items, total, page.SafePage, page.SafePageSize);
    }

    private async Task<ContactDto> GetScopedAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<ContactDto>(new CommandDefinition(
                   $"{Select} WHERE ct.Id = @id AND ct.IsDeleted = 0 AND cu.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct))
               ?? throw new NotFoundException("Contact", id);
    }

    public async Task<ContactDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetScopedAsync(conn, null, id, ct);
    }

    public async Task<ContactDto> CreateAsync(ContactInput input, CancellationToken ct)
    {
        if (input.CustomerId is null) throw ValidationException.For("customerId", "customerId is required.");
        var v = Validate(input);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await _customers.GetScopedAsync(conn, tx, input.CustomerId.Value, ct);
        var id = await InsertAsync(conn, tx, input.CustomerId.Value, v, ct);
        await tx.CommitAsync(ct);
        return await GetScopedAsync(conn, null, id, ct);
    }

    internal async Task<long> InsertAsync(IDbConnection conn, IDbTransaction tx, long customerId, ValidContact v, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // The first contact of a customer becomes primary; a new primary demotes the previous one.
        var hasPrimary = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM crm.Contacts WITH (UPDLOCK) WHERE CustomerId=@customerId AND IsDeleted=0 AND IsPrimary=1", new { customerId }, tx, cancellationToken: ct)) > 0;
        var primary = v.IsPrimary || !hasPrimary;
        if (primary && hasPrimary)
            await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Contacts SET IsPrimary=0, UpdatedAt=@now, UpdatedBy=@me WHERE CustomerId=@customerId AND IsPrimary=1 AND IsDeleted=0",
                new { customerId, now, me = _user.UserId }, tx, cancellationToken: ct));
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.Contacts (CustomerId, FullName, Title, ContactRole, Phone, NormalizedPhone, Email, NormalizedEmail, IsPrimary, MarketingConsent,
  ConsentAt, ConsentSource, Notes, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@customerId, @FullName, @Title, @ContactRole, @Phone, @NormalizedPhone, @Email, @NormalizedEmail, @primary, @MarketingConsent,
  @ConsentAt, @ConsentSource, @Notes, @now, @me)",
            new
            {
                customerId, v.FullName, v.Title, v.ContactRole, v.Phone, v.NormalizedPhone, v.Email, v.NormalizedEmail, primary, v.MarketingConsent,
                ConsentAt = v.MarketingConsent ? now : (DateTime?)null, v.ConsentSource, v.Notes, now, me = _user.UserId
            }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "contact.created", "CONTACT", id, null, v with { IsPrimary = primary }, ct);
        return id;
    }

    public async Task<ContactDto> UpdateAsync(long id, ContactInput input, CancellationToken ct)
    {
        var v = Validate(input);
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        var now = _clock.UtcNow;
        if (v.IsPrimary && !old.IsPrimary)
            await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Contacts SET IsPrimary=0, UpdatedAt=@now, UpdatedBy=@me WHERE CustomerId=@cid AND IsPrimary=1 AND IsDeleted=0 AND Id<>@id",
                new { cid = old.CustomerId, id, now, me = _user.UserId }, tx, cancellationToken: ct));
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Contacts SET FullName=@FullName, Title=@Title, ContactRole=@ContactRole, Phone=@Phone, NormalizedPhone=@NormalizedPhone, Email=@Email,
  NormalizedEmail=@NormalizedEmail, IsPrimary=@primary, MarketingConsent=@MarketingConsent,
  ConsentAt = CASE WHEN @MarketingConsent = 1 AND MarketingConsent = 0 THEN @now WHEN @MarketingConsent = 0 THEN NULL ELSE ConsentAt END,
  ConsentSource=@ConsentSource, Notes=@Notes, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new
            {
                id, rv, v.FullName, v.Title, v.ContactRole, v.Phone, v.NormalizedPhone, v.Email, v.NormalizedEmail,
                primary = v.IsPrimary, v.MarketingConsent, v.ConsentSource, v.Notes, now, me = _user.UserId
            }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The contact was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "contact.updated", "CONTACT", id, old, v, ct);
        await tx.CommitAsync(ct);
        return await GetScopedAsync(conn, null, id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Contacts SET IsDeleted=1, IsPrimary=0, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        if (old.IsPrimary)
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Contacts SET IsPrimary=1 WHERE Id = (SELECT TOP 1 Id FROM crm.Contacts WHERE CustomerId=@cid AND IsDeleted=0 ORDER BY Id)",
                new { cid = old.CustomerId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "contact.deleted", "CONTACT", id, old, null, ct);
        await tx.CommitAsync(ct);
    }

    internal sealed record ValidContact(string FullName, string? Title, string ContactRole, string? Phone, string? NormalizedPhone, string? Email,
        string? NormalizedEmail, bool IsPrimary, bool MarketingConsent, string? ConsentSource, string? Notes);

    internal static ValidContact Validate(ContactInput i)
    {
        var errors = new Dictionary<string, string[]>();
        var name = CrmSql.Trim(i.FullName, 200);
        if (name is null) errors["fullName"] = new[] { "Full name is required." };
        var role = CrmSql.Upper(i.ContactRole) ?? "OTHER";
        if (!CrmCodes.In(role, CrmCodes.ContactRoles)) errors["contactRole"] = new[] { "Invalid contact role." };
        var phone = CrmSql.Trim(i.Phone, 30);
        var normPhone = ContactNormalizer.NormalizePhone(phone);
        if (phone is not null && normPhone is null) errors["phone"] = new[] { "Invalid phone number." };
        var email = CrmSql.Trim(i.Email, 256);
        var normEmail = ContactNormalizer.NormalizeEmail(email);
        if (email is not null && normEmail is null) errors["email"] = new[] { "Invalid email." };
        if (errors.Count > 0) throw new ValidationException("The contact data is invalid.", errors);
        return new ValidContact(name!, CrmSql.Trim(i.Title, 150), role, phone, normPhone, normEmail, normEmail, i.IsPrimary, i.MarketingConsent,
            CrmSql.Trim(i.ConsentSource, 200), CrmSql.Trim(i.Notes, 2000));
    }
}
