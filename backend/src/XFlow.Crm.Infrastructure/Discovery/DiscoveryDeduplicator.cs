using System.Data;
using Dapper;

namespace XFlow.Crm.Infrastructure.Discovery;

public sealed record DedupeKeys(string SourceCode, string ExternalId, string? TaxCode, string? NormalizedPhone, string? Domain,
    string? NormalizedName, string? Province, string? ProvinceCore);

public sealed record DedupeMatch(string EntityType, long EntityId, string Reason);

/// <summary>
/// Finds an existing customer / lead / earlier discovery result for a found company, strongest key first:
/// tax code → phone (customers, contacts, leads) → website domain → normalised company name + province → same
/// provider record or same phone/domain already found by discovery. Returns null when the company is new.
/// </summary>
public static class DiscoveryDeduplicator
{
    private const string Sql = @"
SELECT TOP 1 EntityType, EntityId, Reason FROM (
    SELECT 1 AS P, 'CUSTOMER' AS EntityType, c.Id AS EntityId, N'Trùng mã số thuế với khách hàng ' + c.Code AS Reason
      FROM crm.Customers c WHERE @tax IS NOT NULL AND c.TaxCode = @tax AND c.IsDeleted = 0
    UNION ALL
    SELECT 2, 'LEAD', l.Id, N'Trùng mã số thuế với lead ' + l.Code
      FROM crm.Leads l WHERE @tax IS NOT NULL AND l.TaxCode = @tax AND l.IsDeleted = 0
    UNION ALL
    SELECT 3, 'CUSTOMER', c.Id, N'Trùng số điện thoại với khách hàng ' + c.Code
      FROM crm.Customers c WHERE @phone IS NOT NULL AND c.NormalizedPhone = @phone AND c.IsDeleted = 0
    UNION ALL
    SELECT 3, 'CUSTOMER', ct.CustomerId, N'Trùng số điện thoại với liên hệ của khách hàng ' + cu.Code
      FROM crm.Contacts ct JOIN crm.Customers cu ON cu.Id = ct.CustomerId AND cu.IsDeleted = 0
     WHERE @phone IS NOT NULL AND ct.NormalizedPhone = @phone AND ct.IsDeleted = 0
    UNION ALL
    SELECT 4, 'LEAD', l.Id, N'Trùng số điện thoại với lead ' + l.Code
      FROM crm.Leads l WHERE @phone IS NOT NULL AND l.NormalizedPhone = @phone AND l.IsDeleted = 0
    UNION ALL
    SELECT 5, 'CUSTOMER', c.Id, N'Trùng tên miền website với khách hàng ' + c.Code
      FROM crm.Customers c WHERE @domain IS NOT NULL AND c.WebsiteDomain = @domain AND c.IsDeleted = 0
    UNION ALL
    SELECT 6, 'LEAD', l.Id, N'Trùng tên miền website/email với lead ' + l.Code
      FROM crm.Leads l
     WHERE @domain IS NOT NULL AND l.IsDeleted = 0
       AND (l.Website LIKE '%://' + @domain + '%' OR l.Website LIKE '%://www.' + @domain + '%' OR l.Website LIKE @domain + '%'
            OR l.Website LIKE 'www.' + @domain + '%' OR l.NormalizedEmail LIKE '%@' + @domain)
    UNION ALL
    SELECT 7, 'CUSTOMER', c.Id, N'Trùng tên công ty và tỉnh/thành với khách hàng ' + c.Code
      FROM crm.Customers c
     WHERE @name IS NOT NULL AND @provCore IS NOT NULL AND c.NormalizedName = @name AND c.IsDeleted = 0
       AND (c.Province = @prov OR c.Province COLLATE Latin1_General_CI_AI LIKE N'%' + @provCore + N'%')
    UNION ALL
    SELECT 8, 'LEAD', l.Id, N'Trùng tên công ty và tỉnh/thành với lead ' + l.Code
      FROM crm.Leads l
     WHERE @name IS NOT NULL AND @provCore IS NOT NULL AND l.NormalizedCompanyName = @name AND l.IsDeleted = 0
       AND (l.Province = @prov OR l.Province COLLATE Latin1_General_CI_AI LIKE N'%' + @provCore + N'%')
    UNION ALL
    SELECT 9, 'RESULT', r.Id, N'Doanh nghiệp đã được tìm thấy trong chiến dịch ' + dc.Code
      FROM discovery.Results r JOIN discovery.Campaigns dc ON dc.Id = r.CampaignId
     WHERE r.Status <> 'DUPLICATE'
       AND ((r.SourceCode = @src AND r.ExternalId = @ext)
            OR (@phone IS NOT NULL AND r.NormalizedPhone = @phone)
            OR (@domain IS NOT NULL AND r.WebsiteDomain = @domain))
) x
ORDER BY P, EntityId;";

    public static Task<DedupeMatch?> FindAsync(IDbConnection conn, IDbTransaction? tx, DedupeKeys k, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<DedupeMatch?>(new CommandDefinition(Sql, new
        {
            tax = Ansi(k.TaxCode, 20), phone = Ansi(k.NormalizedPhone, 20), domain = Ansi(k.Domain, 200), name = k.NormalizedName,
            prov = k.Province, provCore = k.ProvinceCore, src = Ansi(k.SourceCode, 50), ext = k.ExternalId
        }, tx, cancellationToken: ct));

    /// <summary>VARCHAR parameter so index seeks on VARCHAR columns are not defeated by implicit NVARCHAR conversion.</summary>
    private static DbString Ansi(string? v, int len) => new() { Value = v, IsAnsi = true, Length = len };
}
