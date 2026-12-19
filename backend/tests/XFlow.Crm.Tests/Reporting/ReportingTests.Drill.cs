using System.Net;
using System.Text.Json;
using ClosedXML.Excel;
using Dapper;
using FluentAssertions;
using Xunit;

namespace XFlow.Crm.Tests.Reporting;

/// <summary>Dashboard filters (executive), drill-down from KPI tiles / chart bars and Excel / PDF export of the dashboards.</summary>
public partial class ReportingTests
{
    private static async Task<JsonElement> Drill(HttpClient c, string query)
    {
        var d = await Json(await c.GetAsync($"/api/v1/dashboard/drill?{query}"));
        d.GetProperty("rows").GetArrayLength().Should().Be(d.GetProperty("totals").GetProperty("count").GetInt32());
        return d;
    }

    private static int Count(JsonElement table) => table.GetProperty("totals").GetProperty("count").GetInt32();

    [Fact]
    public async Task Executive_dashboard_honours_owner_and_product_line_filters()
    {
        var s = await SeedAsync();
        var hr = await Json(await s.ManagerClient.GetAsync($"/api/v1/dashboard/executive?{March}&productLine=HRONLINE"));
        hr.GetProperty("leads").GetProperty("total").GetInt32().Should().Be(2);
        hr.GetProperty("customers").GetProperty("total").GetInt32().Should().Be(1);
        hr.GetProperty("opportunities").GetProperty("openCount").GetInt32().Should().Be(1);
        hr.GetProperty("opportunities").GetProperty("pipelineValue").GetDecimal().Should().Be(50_000_000m);
        hr.GetProperty("revenue").GetProperty("signedRevenue").GetDecimal().Should().Be(110_000_000m);
        hr.GetProperty("receivables").GetProperty("outstanding").GetDecimal().Should().Be(55_000_000m);
        hr.GetProperty("contractsUpForRenewal").GetInt32().Should().Be(1);   // K1 maintenance (contract has an HRONLINE item)

        var b = await Json(await s.ManagerClient.GetAsync($"/api/v1/dashboard/executive?{March}&ownerUserId={s.StaffB}"));
        b.GetProperty("leads").GetProperty("total").GetInt32().Should().Be(2);
        b.GetProperty("revenue").GetProperty("signedRevenue").GetDecimal().Should().Be(40_000_000m);
        b.GetProperty("contractsUpForRenewal").GetInt32().Should().Be(1);    // K2 hosting
        b.GetProperty("tasks").GetProperty("open").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Drill_down_lists_the_records_behind_each_figure()
    {
        var s = await SeedAsync();
        var m = s.ManagerClient;
        Count(await Drill(m, $"kind=leads&{March}")).Should().Be(4);
        Count(await Drill(m, $"kind=leads&inPeriod=1&{March}")).Should().Be(3);
        Count(await Drill(m, $"kind=leads&segment=hot&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=leads&inPeriod=1&sourceChannel=WEBSITE&sourceWebsite=hronline&{March}")).Should().Be(2);
        var manual = await Drill(m, $"kind=leads&inPeriod=1&sourceChannel=MANUAL&sourceWebsite=_NONE&{March}");
        Count(manual).Should().Be(1);
        manual.GetProperty("rows")[0].GetProperty("fullName").GetString().Should().Be("L3");
        manual.GetProperty("rows")[0].GetProperty("_link").GetString().Should().StartWith("/leads/");
        Count(await Drill(m, $"kind=leads&inPeriod=1&segment=converted&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=leads&inPeriod=1&lineKey=CONBASE&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=leads&inPeriod=1&utmCampaign=spring&{March}")).Should().Be(1);

        Count(await Drill(m, $"kind=customers&segment=active&{March}")).Should().Be(1);

        var signed = await Drill(m, $"kind=contracts&{March}");
        Count(signed).Should().Be(2);
        signed.GetProperty("totals").GetProperty("totalAmount").GetDecimal().Should().Be(150_000_000m);
        signed.GetProperty("rows")[0].GetProperty("_link").GetString().Should().StartWith("/contracts/");
        Count(await Drill(m, $"kind=contracts&rowOwner={s.StaffA}&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=contracts&month=2026-03&{March}")).Should().Be(2);
        Count(await Drill(m, $"kind=contracts&segment=pendingSignature&{March}")).Should().Be(1);
        await using (var c = await _f.OpenAsync())
        {
            var hr = await c.ExecuteScalarAsync<long>("SELECT Id FROM crm.Products WHERE Code = 'HRONLINE'");
            Count(await Drill(m, $"kind=contracts&productId={hr}&{March}")).Should().Be(1);
        }

        var paid = await Drill(m, $"kind=payments&{March}");
        Count(paid).Should().Be(2);
        paid.GetProperty("totals").GetProperty("amount").GetDecimal().Should().Be(65_000_000m);
        Count(await Drill(m, $"kind=payments&month=2026-03&rowOwner={s.StaffB}&{March}")).Should().Be(1);

        Count(await Drill(m, $"kind=opportunities&{March}")).Should().Be(2);
        Count(await Drill(m, $"kind=opportunities&stage=DEMO&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=opportunities&segment=won&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=opportunities&segment=created&stage=WON&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=quotations&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=quotations&segment=issued&status=DRAFT&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=receivables&segment=overdue&{March}")).Should().Be(1);
        Count(await Drill(m, $"kind=tasks&segment=overdue&{March}")).Should().Be(1);
        var terms = await Drill(m, $"kind=renewal-terms&{March}");
        Count(terms).Should().Be(2);
        terms.GetProperty("rows")[0].GetProperty("termType").GetString().Should().Be("LICENSE_MAINTENANCE");
        Count(await Drill(m, $"kind=messages&channel=ZALO&status=FAILED&{March}")).Should().Be(1);

        // the same figure for a sales rep only contains their own records
        Count(await Drill(s.StaffAClient, $"kind=leads&{March}")).Should().Be(2);
        Count(await Drill(s.StaffAClient, $"kind=contracts&{March}")).Should().Be(1);
    }

    [Fact]
    public async Task Drill_down_validates_arguments_and_permissions()
    {
        var s = await SeedAsync();
        var m = s.ManagerClient;
        (await m.GetAsync($"/api/v1/dashboard/drill?kind=nope&{March}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await m.GetAsync($"/api/v1/dashboard/drill?{March}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await m.GetAsync($"/api/v1/dashboard/drill?kind=leads&segment=evil&{March}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await m.GetAsync($"/api/v1/dashboard/drill?kind=contracts&rowOwner=x;DROP&{March}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await m.GetAsync($"/api/v1/dashboard/drill?kind=contracts&month=2026-13&{March}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await m.GetAsync($"/api/v1/dashboard/drill?kind=leads&sourceChannel=EVIL&{March}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await m.GetAsync($"/api/v1/dashboard/drill?kind=leads&format=csv&{March}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (_, marketing) = await _f.LoginAsAsync("MARKETING_STAFF");   // dashboard.view, no receivables.view
        (await marketing.GetAsync("/api/v1/dashboard/drill?kind=receivables")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.StaffAClient.GetAsync("/api/v1/dashboard/drill?kind=messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden);   // own scope: no message logs
        var (_, dev) = await _f.LoginAsAsync("DEVELOPER");
        (await dev.GetAsync("/api/v1/dashboard/drill?kind=leads")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await dev.GetAsync("/api/v1/dashboard/executive/export?format=xlsx")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Dashboards_and_drill_lists_export_to_excel_and_pdf()
    {
        var s = await SeedAsync();
        var m = s.ManagerClient;
        var res = await m.GetAsync($"/api/v1/dashboard/executive/export?format=xlsx&{March}");
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        await using (var stream = await res.Content.ReadAsStreamAsync())
        {
            using var wb = new XLWorkbook(stream);
            var ws = wb.Worksheet(1);
            ws.Cell(1, 1).GetString().Should().Be("Executive Dashboard");
            var rows = ws.RangeUsed()!.RowsUsed().ToDictionary(r => r.Cell(1).GetString(), r => r.Cell(2));
            rows["Tổng lead"].GetValue<decimal>().Should().Be(4);
            rows["Doanh thu đã ký"].GetValue<decimal>().Should().Be(150_000_000m);
            rows["Hợp đồng sắp gia hạn (90 ngày)"].GetValue<decimal>().Should().Be(2);
        }

        var sales = await m.GetAsync($"/api/v1/dashboard/sales/export?format=xlsx&{March}");
        sales.StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var stream = await sales.Content.ReadAsStreamAsync())
        {
            using var wb = new XLWorkbook(stream);
            wb.Worksheets.Count.Should().BeGreaterThan(5);   // summary + one sheet per chart
        }

        foreach (var name in new[] { "executive", "sales", "marketing" })
        {
            var pdf = await m.GetAsync($"/api/v1/dashboard/{name}/export?format=pdf&{March}");
            pdf.StatusCode.Should().Be(HttpStatusCode.OK);
            pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
            (await pdf.Content.ReadAsByteArrayAsync()).Take(4).Should().Equal((byte)'%', (byte)'P', (byte)'D', (byte)'F');
        }

        var drillXlsx = await m.GetAsync($"/api/v1/dashboard/drill?kind=contracts&format=xlsx&{March}");
        drillXlsx.StatusCode.Should().Be(HttpStatusCode.OK);
        drillXlsx.Content.Headers.ContentDisposition!.FileName.Should().Contain("dashboard-contracts");
        (await m.GetAsync($"/api/v1/dashboard/drill?kind=contracts&format=pdf&{March}")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await m.GetAsync("/api/v1/dashboard/unknown/export?format=xlsx")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await m.GetAsync("/api/v1/dashboard/sales/export?format=json")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await m.GetAsync("/api/v1/dashboard/sales/export")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
