using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Crm;

public static class CustomerAddressTypes
{
    public const string Headquarters = "HEADQUARTERS", Billing = "BILLING", Shipping = "SHIPPING", Branch = "BRANCH", Other = "OTHER";
    public static readonly string[] All = { Headquarters, Billing, Shipping, Branch, Other };
}

public sealed class CustomerAddressDto
{
    public long Id { get; init; }
    public long CustomerId { get; init; }
    public string AddressType { get; init; } = "";
    public string? Label { get; init; }
    public string Line1 { get; init; } = "";
    public string? Line2 { get; init; }
    public string? Ward { get; init; }
    public string? District { get; init; }
    public string? Province { get; init; }
    public string? Country { get; init; }
    public string? PostalCode { get; init; }
    public string? ContactName { get; init; }
    public string? Phone { get; init; }
    public bool IsDefault { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    /// <summary>One-line address as printed on documents.</summary>
    public string FullAddress => CustomerAddressService.Format(Line1, Line2, Ward, District, Province, Country);
}

public sealed record CustomerAddressInput(string? AddressType, string? Label, string? Line1, string? Line2, string? Ward, string? District, string? Province,
    string? Country, string? PostalCode, string? ContactName, string? Phone, bool IsDefault);

/// <summary>
/// Addresses of a customer by type (head office, billing, shipping, branch, other), one default per type. Staff follow the customer data
/// scope (owner); listing needs customers.view, changes customers.update. The default head-office address is mirrored into
/// crm.Customers.Address / Province; documents (quotation PDF, contract payloads) print the default billing address, else the head office.
/// </summary>
public sealed class CustomerAddressService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<CustomerAddressService> _log;

    public CustomerAddressService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<CustomerAddressService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    private const string Select = @"SELECT Id, CustomerId, AddressType, Label, Line1, Line2, Ward, District, Province, Country, PostalCode, ContactName, Phone,
       IsDefault, CreatedAt, UpdatedAt FROM crm.CustomerAddresses";

    /// <summary>"Line1, Line2, Ward, District, Province[, Country]" (country omitted for Vietnam).</summary>
    public static string Format(string? line1, string? line2, string? ward, string? district, string? province, string? country) =>
        string.Join(", ", new[] { line1, line2, ward, district, province,
                country is null || country.Trim().Equals("Việt Nam", StringComparison.OrdinalIgnoreCase) || country.Trim().Equals("Vietnam", StringComparison.OrdinalIgnoreCase)
                    || country.Trim().Equals("VN", StringComparison.OrdinalIgnoreCase) ? null : country }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));

    /// <summary>SQL expression (alias <paramref name="a"/>) of the one-line address, matching <see cref="Format"/>.</summary>
    /// <remarks>Each non-empty part is prefixed with ", " and the leading separator removed (no CONCAT_WS: SQL Server 2014 has none); empty when all parts are, as CONCAT_WS.</remarks>
    public static string FormatSql(string a)
    {
        string Part(string col) => $"ISNULL(N', ' + NULLIF(LTRIM(RTRIM({a}.{col})), N''), N'')";
        var country = $"ISNULL(N', ' + CASE WHEN {a}.Country IS NULL OR LTRIM(RTRIM({a}.Country)) IN (N'Việt Nam', N'Vietnam', N'VN') THEN NULL ELSE NULLIF(LTRIM(RTRIM({a}.Country)), N'') END, N'')";
        return $"ISNULL(STUFF({Part("Line1")} + {Part("Line2")} + {Part("Ward")} + {Part("District")} + {Part("Province")} + {country}, 1, 2, N''), N'')";
    }

    private async Task EnsureCustomerAsync(IDbConnection c, IDbTransaction? tx, long customerId, CancellationToken ct)
    {
        if (_user.CustomerId is not null || _user.DataScope == DataScope.Customer) throw new ForbiddenException();
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("customerId", customerId);
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Customers c WHERE c.Id=@customerId AND c.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct)) == 0)
            throw new NotFoundException("Customer", customerId);
    }

    public async Task<IReadOnlyList<CustomerAddressDto>> ListAsync(long customerId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await EnsureCustomerAsync(c, null, customerId, ct);
        return (await c.QueryAsync<CustomerAddressDto>(new CommandDefinition($@"{Select} WHERE CustomerId=@customerId AND IsDeleted=0
ORDER BY CASE AddressType WHEN 'HEADQUARTERS' THEN 0 WHEN 'BILLING' THEN 1 WHEN 'SHIPPING' THEN 2 WHEN 'BRANCH' THEN 3 ELSE 4 END, IsDefault DESC, Id",
            new { customerId }, cancellationToken: ct))).ToList();
    }

    private static CustomerAddressInput Validate(CustomerAddressInput r)
    {
        static string? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var type = r.AddressType?.Trim().ToUpperInvariant();
        var v = new Validator()
            .When(type is null || !CustomerAddressTypes.All.Contains(type), "addressType", $"Loại địa chỉ không hợp lệ / Invalid address type ({string.Join(", ", CustomerAddressTypes.All)}).")
            .Required("line1", r.Line1, 300)
            .Max("line2", r.Line2, 300).Max("label", r.Label, 200).Max("ward", r.Ward, 100).Max("district", r.District, 100)
            .Max("province", r.Province, 100).Max("country", r.Country, 100).Max("postalCode", r.PostalCode, 20)
            .Max("contactName", r.ContactName, 200).Max("phone", r.Phone, 30);
        v.ThrowIfInvalid();
        return new CustomerAddressInput(type, T(r.Label), T(r.Line1), T(r.Line2), T(r.Ward), T(r.District), T(r.Province), T(r.Country), T(r.PostalCode),
            T(r.ContactName), T(r.Phone), r.IsDefault);
    }

    /// <summary>Keeps one default per type (the given one, else the newest remaining) and mirrors the default head office into crm.Customers.</summary>
    private async Task NormalizeDefaultsAsync(IDbConnection c, IDbTransaction tx, long customerId, string type, long? preferredDefaultId, CancellationToken ct)
    {
        if (preferredDefaultId is not null)
            await c.ExecuteAsync(new CommandDefinition(@"UPDATE crm.CustomerAddresses SET IsDefault=0 WHERE CustomerId=@customerId AND AddressType=@type AND IsDeleted=0 AND Id<>@preferredDefaultId AND IsDefault=1;
UPDATE crm.CustomerAddresses SET IsDefault=1 WHERE Id=@preferredDefaultId;", new { customerId, type, preferredDefaultId }, tx, cancellationToken: ct));
        else
            await c.ExecuteAsync(new CommandDefinition(@"
IF NOT EXISTS (SELECT 1 FROM crm.CustomerAddresses WHERE CustomerId=@customerId AND AddressType=@type AND IsDeleted=0 AND IsDefault=1)
    UPDATE crm.CustomerAddresses SET IsDefault=1 WHERE Id=(SELECT TOP 1 Id FROM crm.CustomerAddresses WHERE CustomerId=@customerId AND AddressType=@type AND IsDeleted=0 ORDER BY Id DESC);",
                new { customerId, type }, tx, cancellationToken: ct));
        if (type == CustomerAddressTypes.Headquarters)
            await c.ExecuteAsync(new CommandDefinition($@"
UPDATE cu SET Address = LEFT(x.FullAddress, 500), Province = COALESCE(x.Province, cu.Province), UpdatedAt=@now, UpdatedBy=@uid
FROM crm.Customers cu
OUTER APPLY (SELECT TOP 1 {FormatSql("a")} AS FullAddress, a.Province FROM crm.CustomerAddresses a
             WHERE a.CustomerId = cu.Id AND a.AddressType='HEADQUARTERS' AND a.IsDeleted=0 AND a.IsDefault=1) x
WHERE cu.Id=@customerId AND ISNULL(cu.Address, N'') <> ISNULL(LEFT(x.FullAddress, 500), N'')",
                new { customerId, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
    }

    public async Task<CustomerAddressDto> CreateAsync(long customerId, CustomerAddressInput input, CancellationToken ct = default)
    {
        var r = Validate(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await EnsureCustomerAsync(c, tx, customerId, ct);
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM crm.CustomerAddresses WHERE CustomerId=@customerId AND IsDeleted=0",
                new { customerId }, tx, cancellationToken: ct)) >= 50)
            throw new BusinessRuleException("too_many_addresses", "Mỗi khách hàng tối đa 50 địa chỉ / At most 50 addresses per customer.");
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.CustomerAddresses (CustomerId, AddressType, Label, Line1, Line2, Ward, District, Province, Country, PostalCode, ContactName, Phone, IsDefault, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@customerId, @AddressType, @Label, @Line1, @Line2, @Ward, @District, @Province, @Country, @PostalCode, @ContactName, @Phone, 0, @now, @uid)",
            new { customerId, r.AddressType, r.Label, r.Line1, r.Line2, r.Ward, r.District, r.Province, r.Country, r.PostalCode, r.ContactName, r.Phone, now = _clock.UtcNow, uid = _user.UserId },
            tx, cancellationToken: ct));
        await NormalizeDefaultsAsync(c, tx, customerId, r.AddressType!, r.IsDefault ? id : null, ct);
        await _audit.WriteAsync(c, tx, "customer.address_created", "CUSTOMER", customerId, null, new { addressId = id, r.AddressType, r.Line1, r.Province, r.IsDefault }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Customer {CustomerId}: {Type} address {AddressId} added by user {UserId}", customerId, r.AddressType, id, _user.UserId);
        return await c.QuerySingleAsync<CustomerAddressDto>(new CommandDefinition($"{Select} WHERE Id=@id", new { id }, cancellationToken: ct));
    }

    public async Task<CustomerAddressDto> UpdateAsync(long customerId, long id, CustomerAddressInput input, CancellationToken ct = default)
    {
        var r = Validate(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await EnsureCustomerAsync(c, tx, customerId, ct);
        var old = await c.QuerySingleOrDefaultAsync<CustomerAddressDto>(new CommandDefinition($"{Select} WITH (UPDLOCK) WHERE Id=@id AND CustomerId=@customerId AND IsDeleted=0",
            new { id, customerId }, tx, cancellationToken: ct)) ?? throw new NotFoundException("Address", id);
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.CustomerAddresses SET AddressType=@AddressType, Label=@Label, Line1=@Line1, Line2=@Line2, Ward=@Ward, District=@District, Province=@Province,
    Country=@Country, PostalCode=@PostalCode, ContactName=@ContactName, Phone=@Phone, IsDefault=CASE WHEN @typeChanged=1 THEN 0 ELSE IsDefault END,
    UpdatedAt=@now, UpdatedBy=@uid WHERE Id=@id",
            new { id, r.AddressType, r.Label, r.Line1, r.Line2, r.Ward, r.District, r.Province, r.Country, r.PostalCode, r.ContactName, r.Phone,
                typeChanged = old.AddressType != r.AddressType, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
        if (!r.IsDefault && old.IsDefault && old.AddressType == r.AddressType)
            await c.ExecuteAsync(new CommandDefinition("UPDATE crm.CustomerAddresses SET IsDefault=0 WHERE Id=@id", new { id }, tx, cancellationToken: ct));
        await NormalizeDefaultsAsync(c, tx, customerId, r.AddressType!, r.IsDefault ? id : null, ct);
        if (old.AddressType != r.AddressType) await NormalizeDefaultsAsync(c, tx, customerId, old.AddressType, null, ct);
        await _audit.WriteAsync(c, tx, "customer.address_updated", "CUSTOMER", customerId,
            new { addressId = id, old.AddressType, old.Line1, old.Province, old.IsDefault }, new { addressId = id, r.AddressType, r.Line1, r.Province, r.IsDefault }, ct);
        await tx.CommitAsync(ct);
        return await c.QuerySingleAsync<CustomerAddressDto>(new CommandDefinition($"{Select} WHERE Id=@id", new { id }, cancellationToken: ct));
    }

    public async Task DeleteAsync(long customerId, long id, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await EnsureCustomerAsync(c, tx, customerId, ct);
        var old = await c.QuerySingleOrDefaultAsync<CustomerAddressDto>(new CommandDefinition($"{Select} WITH (UPDLOCK) WHERE Id=@id AND CustomerId=@customerId AND IsDeleted=0",
            new { id, customerId }, tx, cancellationToken: ct)) ?? throw new NotFoundException("Address", id);
        await c.ExecuteAsync(new CommandDefinition("UPDATE crm.CustomerAddresses SET IsDeleted=1, IsDefault=0, UpdatedAt=@now, UpdatedBy=@uid WHERE Id=@id",
            new { id, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
        await NormalizeDefaultsAsync(c, tx, customerId, old.AddressType, null, ct);
        await _audit.WriteAsync(c, tx, "customer.address_deleted", "CUSTOMER", customerId, new { addressId = id, old.AddressType, old.Line1, old.IsDefault }, null, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Head-office address of a newly created customer (from its Address / Province fields), inside the creation transaction.</summary>
    internal static Task InsertHeadquartersAsync(IDbConnection c, IDbTransaction tx, long customerId, string? address, string? province, string? country,
        DateTime now, long? userId, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(address) ? Task.CompletedTask : c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.CustomerAddresses (CustomerId, AddressType, Line1, Province, Country, IsDefault, CreatedAt, CreatedBy)
VALUES (@customerId, 'HEADQUARTERS', @line1, @province, @country, 1, @now, @userId)",
            new { customerId, line1 = address.Trim().Length > 300 ? address.Trim()[..300] : address.Trim(), province, country, now, userId }, tx, cancellationToken: ct));
}
