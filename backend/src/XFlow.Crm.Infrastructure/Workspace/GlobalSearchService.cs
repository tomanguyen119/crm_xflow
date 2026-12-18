using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Sales;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Workspace;

public sealed record SearchHit(long Id, string Title, string? Subtitle, string? Status, string Link);
public sealed record SearchGroup(string Key, int Total, IReadOnlyList<SearchHit> Items);
public sealed record GlobalSearchResult(string Query, IReadOnlyList<SearchGroup> Groups);

/// <summary>
/// Top-bar search across modules. Every group is answered by the module's own list query (same permission check, data scope and
/// project / ticket access rules as the list screens), so search can never show a record the user could not open from its list.
/// Groups the user has no permission for are omitted.
/// </summary>
public sealed class GlobalSearchService
{
    public static readonly string[] AllGroups =
        { "leads", "customers", "contacts", "opportunities", "quotations", "contracts", "projects", "tickets", "products" };

    private readonly ICurrentUser _user;
    private readonly LeadService _leads;
    private readonly CustomerService _customers;
    private readonly ContactService _contacts;
    private readonly OpportunityService _opportunities;
    private readonly IQuotationService _quotations;
    private readonly IContractService _contracts;
    private readonly ProjectService _projects;
    private readonly SupportService _support;
    private readonly IProductCatalogService _products;
    private readonly ILogger<GlobalSearchService> _log;

    public GlobalSearchService(ICurrentUser user, LeadService leads, CustomerService customers, ContactService contacts, OpportunityService opportunities,
        IQuotationService quotations, IContractService contracts, ProjectService projects, SupportService support, IProductCatalogService products,
        ILogger<GlobalSearchService> log)
    {
        _user = user; _leads = leads; _customers = customers; _contacts = contacts; _opportunities = opportunities; _quotations = quotations;
        _contracts = contracts; _projects = projects; _support = support; _products = products; _log = log;
    }

    public async Task<GlobalSearchResult> SearchAsync(string? q, int limit, string? groups, CancellationToken ct)
    {
        var text = q?.Trim() ?? "";
        if (text.Length < 2) throw ValidationException.For("q", "Type at least 2 characters.");
        if (text.Length > 100) throw ValidationException.For("q", "The search text is too long (max 100).");
        if (_user.CustomerId is not null || _user.DataScope == DataScope.Customer) throw new ForbiddenException("Global search is for staff users.");
        var take = Math.Clamp(limit, 1, 10);
        var wanted = string.IsNullOrWhiteSpace(groups)
            ? AllGroups
            : groups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(g => g.ToLowerInvariant()).ToArray();
        var unknown = wanted.Except(AllGroups).ToList();
        if (unknown.Count > 0) throw ValidationException.For("groups", $"Unknown group(s): {string.Join(", ", unknown)}.");
        var page = new PageRequest(1, take, text);
        var result = new List<SearchGroup>();

        async Task Add<T>(string key, string permission, Func<Task<PagedResult<T>>> query, Func<T, SearchHit> map)
        {
            if (!wanted.Contains(key) || !_user.Has(permission)) return;
            try
            {
                var r = await query();
                result.Add(new SearchGroup(key, r.Total, r.Items.Select(map).ToList()));
            }
            catch (ForbiddenException) { /* module-level rule (e.g. customer users) — the group is simply not shown */ }
        }

        await Add("leads", Permissions.LeadsView, () => _leads.ListAsync(new LeadQuery(null, null, null, null, null, null, null, null, null), page, ct),
            l => new SearchHit(l.Id, First(l.FullName, l.CompanyName, l.Code), Join(l.Code, l.CompanyName, l.Phone, l.Email), l.Status, $"/leads/{l.Id}"));
        await Add("customers", Permissions.CustomersView, () => _customers.ListAsync(new CustomerQuery(null, null, null, null), page, ct),
            c => new SearchHit(c.Id, c.Name, Join(c.Code, c.TaxCode, c.Phone, c.Email), c.Status, $"/customers/{c.Id}"));
        await Add("contacts", Permissions.CustomersView, () => _contacts.ListAsync(null, page, ct),
            c => new SearchHit(c.Id, c.FullName, Join(c.CustomerName, c.Title, c.Phone, c.Email), null, c.CustomerId is { } cid ? $"/customers/{cid}" : "/contacts"));
        await Add("opportunities", Permissions.OpportunitiesView, () => _opportunities.ListAsync(new OpportunityQuery(null, null, null, null), page, ct),
            o => new SearchHit(o.Id, o.Name, Join(o.Code, o.CustomerName), o.Stage, $"/opportunities/{o.Id}"));
        await Add("quotations", Permissions.QuotationsView, () => _quotations.ListAsync(new QuotationQuery(null, null, null, null, null), page, ct),
            x => new SearchHit(x.Id, First(x.Title, x.Code), Join(x.Code, x.CustomerName), x.Status, $"/quotations/{x.Id}"));
        await Add("contracts", Permissions.ContractsView, () => _contracts.ListAsync(new ContractQuery(null, null, null), page, ct),
            x => new SearchHit(x.Id, First(x.Title, x.Code), Join(x.Code, x.CustomerName), x.Status, $"/contracts/{x.Id}"));
        await Add("projects", ProjectPermissions.View, () => _projects.ListAsync(new ProjectListQuery(1, take, text), ct),
            x => new SearchHit(x.Id, x.Name, Join(x.Code, x.CustomerName), x.Status, $"/projects/{x.Id}"));
        await Add("tickets", SupportPermissions.TicketsView, () => _support.ListAsync(new TicketListQuery(1, take, text), ct),
            x => new SearchHit((long)x.Id, (string)x.Title, Join((string?)x.Code, (string?)x.CustomerName), (string?)x.Status, $"/tickets/{(long)x.Id}"));
        await Add("products", Permissions.ProductsView, () => _products.ListProductsAsync(new ProductQuery(null, null), page, ct),
            x => new SearchHit(x.Id, x.Name, Join(x.Code, x.ProductLine, x.Version), x.IsActive ? "ACTIVE" : "INACTIVE", $"/products/{x.Id}"));

        _log.LogDebug("Global search by {UserId}: {Groups} group(s)", _user.UserId, result.Count);
        return new GlobalSearchResult(text, result);
    }

    private static string First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
    private static string? Join(params string?[] values)
    {
        var s = string.Join(" · ", values.Where(v => !string.IsNullOrWhiteSpace(v)));
        return s.Length == 0 ? null : s;
    }
}
