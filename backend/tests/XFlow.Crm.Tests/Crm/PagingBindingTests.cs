using FluentAssertions;

namespace XFlow.Crm.Tests.Crm;

/// <summary>List endpoints must honour ?page and ?pageSize together (regression: the "page" parameter name became a binding prefix).</summary>
public class PagingBindingTests : IClassFixture<CrmFactory>
{
    private readonly CrmFactory _f;
    public PagingBindingTests(CrmFactory f) => _f = f;

    [Fact]
    public async Task Page_and_page_size_are_both_applied_on_list_endpoints()
    {
        var (_, rep) = await _f.LoginAsAsync("SALES_STAFF");
        var tag = Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < 7; i++)
            await rep.PostJson("/api/v1/leads", new { fullName = $"Paging {tag} {i}", phone = "09" + Random.Shared.Next(10000000, 99999999), companyName = $"Paging Co {tag} {i}" }, 201);

        var p1 = await rep.GetJson($"/api/v1/leads?page=1&pageSize=3&search={tag}");
        var p3 = await rep.GetJson($"/api/v1/leads?page=3&pageSize=3&search={tag}");
        p1.GetProperty("page").GetInt32().Should().Be(1);
        p1.GetProperty("pageSize").GetInt32().Should().Be(3);
        p1.GetProperty("total").GetInt32().Should().Be(7);
        p1.GetProperty("items").GetArrayLength().Should().Be(3);
        p3.GetProperty("page").GetInt32().Should().Be(3);
        p3.GetProperty("items").GetArrayLength().Should().Be(1);
        var first = p1.GetProperty("items").EnumerateArray().Select(e => e.Id("id")).ToHashSet();
        first.Should().NotContain(p3.GetProperty("items")[0].Id("id"));

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var tpl = await admin.GetJson("/api/v1/message-templates?page=2&pageSize=5");
        tpl.GetProperty("page").GetInt32().Should().Be(2);
        tpl.GetProperty("pageSize").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task Leads_and_customers_sort_by_code_in_both_directions()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var tag = Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < 3; i++)
            await admin.PostJson("/api/v1/leads", new { fullName = $"Sort {tag} {i}", phone = "09" + Random.Shared.Next(10000000, 99999999), companyName = $"Sort Co {tag} {i}" }, 201);
        foreach (var path in new[] { "/api/v1/leads", "/api/v1/customers" })
            foreach (var desc in new[] { false, true })
            {
                var res = await admin.GetAsync($"{path}?sortBy=code&sortDesc={desc}&pageSize=50");
                res.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, $"{path} sortDesc={desc}: {await res.Content.ReadAsStringAsync()}");
            }
        var asc = (await admin.GetJson($"/api/v1/leads?sortBy=code&sortDesc=false&search={tag}")).GetProperty("items").EnumerateArray().Select(e => e.Str("code")).ToList();
        asc.Should().HaveCount(3).And.BeInAscendingOrder(StringComparer.Ordinal);
    }
}
