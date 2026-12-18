using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Discovery;
using XFlow.Crm.Infrastructure.Discovery.Connectors;

namespace XFlow.Crm.Tests.Discovery;

public class DiscoveryFileImportTests : IClassFixture<ConnectorsApiFactory>
{
    private readonly ConnectorsApiFactory _f;
    public DiscoveryFileImportTests(ConnectorsApiFactory f) => _f = f;

    private static MultipartFormDataContent Form(byte[] file, string fileName, params (string K, string V)[] fields)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(fileName.EndsWith(".csv") ? "text/csv" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(content, "file", fileName);
        foreach (var (k, v) in fields) form.Add(new StringContent(v), k);
        return form;
    }

    private static byte[] Csv(int n) => Encoding.UTF8.GetBytes(string.Join("\n", new[]
    {
        "Tên công ty;Mã số thuế;Điện thoại;Email;Website;Tỉnh/Thành phố;Ngành nghề;Số nhân sự;Ghi chú",
        $"Công ty TNHH Nhập Một {n};0401{n:000}001;0905 111 {n:000};info@nhapmot{n}.vn;nhapmot{n}.vn;Đà Nẵng;Xây dựng;85;x",
        $"Công ty CP Trùng Khách {n};0401{n:000}002;;;;Đà Nẵng;;;",
        $"Công ty Sai MST {n};12345;;;;Đà Nẵng;;;",
        $";0401{n:000}004;;;;;;;",
        $"Công ty Điện Thoại Sai {n};;12;;;;;abc;",
        $"Công ty TNHH Nhập Một {n} (dòng lặp);0401{n:000}001;;;;Đà Nẵng;;;",
        "",
    }));

    private async Task SeedCustomerAsync(string taxCode)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("INSERT INTO crm.Customers (Name, NormalizedName, TaxCode) VALUES (N'Khách cũ', N'khach cu', @taxCode)", new { taxCode });
    }

    [Fact]
    public async Task Preview_suggests_mapping_validates_rows_and_flags_duplicates()
    {
        var n = ConnectorApi.NextN();
        await SeedCustomerAsync($"0401{n:000}002");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var p = await ConnectorApi.Ok(await admin.PostAsync("/api/v1/discovery/imports/preview", Form(Csv(n), "danh-sach.csv")));

        var mapping = p.GetProperty("mapping");
        mapping.GetProperty("companyName").GetInt32().Should().Be(0);
        mapping.GetProperty("taxCode").GetInt32().Should().Be(1);
        mapping.GetProperty("phone").GetInt32().Should().Be(2);
        mapping.GetProperty("website").GetInt32().Should().Be(4);
        mapping.GetProperty("employeeCount").GetInt32().Should().Be(7);
        mapping.TryGetProperty("sourceUrl", out _).Should().BeFalse("'Ghi chú' is not a known header");
        p.GetProperty("totalRows").GetInt32().Should().Be(6);
        p.GetProperty("validRows").GetInt32().Should().Be(3);
        p.GetProperty("invalidRows").GetInt32().Should().Be(3);
        p.GetProperty("duplicatesInFile").GetInt32().Should().Be(1);

        var rows = p.GetProperty("rows").EnumerateArray().ToList();
        rows[0].GetProperty("valid").GetBoolean().Should().BeTrue();
        rows[0].GetProperty("duplicate").ValueKind.Should().Be(JsonValueKind.Null);
        rows[1].GetProperty("duplicate").GetProperty("entityType").GetString().Should().Be("CUSTOMER");
        rows[2].GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("invalid_tax_code");
        rows[3].GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("required");
        rows[4].GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("code").GetString()).Should().BeEquivalentTo("invalid_phone", "invalid_number");
        rows[5].GetProperty("duplicateInFile").GetBoolean().Should().BeTrue();

        // explicit mapping without the name column is rejected
        var bad = await ConnectorApi.Ok(await admin.PostAsync("/api/v1/discovery/imports/preview", Form(Csv(n), "danh-sach.csv", ("mapping", "{\"taxCode\":1}"))));
        bad.GetProperty("mappingErrors").EnumerateArray().Should().NotBeEmpty();
        (await admin.PostAsync("/api/v1/discovery/imports/preview", Form(Encoding.UTF8.GetBytes("x"), "a.pdf"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Import_creates_results_deduplicates_and_is_idempotent()
    {
        var n = ConnectorApi.NextN();
        await SeedCustomerAsync($"0401{n:000}002");
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await ConnectorApi.ConfigureAsync(admin, "FILE_IMPORT", true);
        var campaignId = await ConnectorApi.CampaignAsync(admin, new[] { "GOOGLE_PLACES" }, $"imp-{n}");

        var batch = await ConnectorApi.Ok(await admin.PostAsync("/api/v1/discovery/imports",
            Form(Csv(n), "danh-sach.csv", ("campaignId", campaignId.ToString()), ("enrichWebsite", "false"))));
        batch.GetProperty("totalRows").GetInt32().Should().Be(6);
        batch.GetProperty("validRows").GetInt32().Should().Be(3);
        batch.GetProperty("invalidRows").GetInt32().Should().Be(3);
        batch.GetProperty("newCount").GetInt32().Should().Be(1);
        batch.GetProperty("duplicateCount").GetInt32().Should().Be(1);
        batch.GetProperty("skippedCount").GetInt32().Should().Be(1, "the repeated row has the same tax code");
        batch.GetProperty("runStatus").GetString().Should().Be("COMPLETED");
        batch.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("row").GetInt32()).Should().BeEquivalentTo(new[] { 4, 5, 6, 6 });

        var results = await ConnectorApi.ResultsAsync(admin, campaignId);
        results.Should().HaveCount(2);
        var created = results.Single(r => r.GetProperty("status").GetString() == "NEW");
        created.GetProperty("sourceCode").GetString().Should().Be("FILE_IMPORT");
        created.GetProperty("taxCode").GetString().Should().Be($"0401{n:000}001");
        created.GetProperty("phone").GetString().Should().Be($"0905 111 {n:000}");
        created.GetProperty("industryGuess").GetString().Should().Be("Xây dựng");
        created.GetProperty("province").GetString().Should().Be("Đà Nẵng");
        results.Single(r => r.GetProperty("status").GetString() == "DUPLICATE").GetProperty("duplicateEntityType").GetString().Should().Be("CUSTOMER");

        var detail = await ConnectorApi.Ok(await admin.GetAsync($"/api/v1/discovery/campaigns/{campaignId}"));
        var run = detail.GetProperty("recentRuns")[0];
        run.GetProperty("triggerType").GetString().Should().Be("FILE_IMPORT");
        run.GetProperty("stopReason").GetString().Should().Be("FILE_IMPORTED");
        detail.GetProperty("campaign").GetProperty("status").GetString().Should().Be("DRAFT", "an import does not start the campaign");

        // same file again: nothing new
        var again = await ConnectorApi.Ok(await admin.PostAsync("/api/v1/discovery/imports", Form(Csv(n), "danh-sach.csv", ("campaignId", campaignId.ToString()))));
        again.GetProperty("newCount").GetInt32().Should().Be(0);
        again.GetProperty("skippedCount").GetInt32().Should().Be(3);
        (await ConnectorApi.ResultsAsync(admin, campaignId)).Should().HaveCount(2);

        // history and usage log
        var list = await ConnectorApi.Ok(await admin.GetAsync($"/api/v1/discovery/imports?campaignId={campaignId}"));
        list.GetProperty("total").GetInt32().Should().Be(2);
        var logs = await ConnectorApi.Ok(await admin.GetAsync("/api/v1/discovery/sources/FILE_IMPORT/logs"));
        logs.GetProperty("items").EnumerateArray().Should().Contain(l => l.GetProperty("operation").GetString() == "IMPORT" && l.GetProperty("campaignId").GetInt64() == campaignId);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action = 'discovery.campaign.file_imported' AND EntityId = @campaignId", new { campaignId }))
            .Should().Be(2);
    }

    [Fact]
    public async Task Xlsx_import_with_explicit_mapping()
    {
        var n = ConnectorApi.NextN();
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        await ConnectorApi.ConfigureAsync(admin, "FILE_IMPORT", true);
        var campaignId = await ConnectorApi.CampaignAsync(admin, new[] { "GOOGLE_PLACES" }, $"xlsx-{n}");
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Hội viên");
        ws.Cell(1, 1).Value = "Đơn vị"; ws.Cell(1, 2).Value = "MST"; ws.Cell(1, 3).Value = "Trang hội viên";
        ws.Cell(2, 1).Value = $"Hợp tác xã Xây dựng {n}"; ws.Cell(2, 2).Value = 4402000000L + n; ws.Cell(2, 3).Value = "https://hiephoi.example/hoi-vien/1";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var mapping = JsonSerializer.Serialize(new Dictionary<string, int> { ["companyName"] = 0, ["taxCode"] = 1, ["sourceUrl"] = 2 });

        var batch = await ConnectorApi.Ok(await admin.PostAsync("/api/v1/discovery/imports",
            Form(ms.ToArray(), "hoi-vien.xlsx", ("campaignId", campaignId.ToString()), ("mapping", mapping))));
        batch.GetProperty("newCount").GetInt32().Should().Be(1);
        var r = (await ConnectorApi.ResultsAsync(admin, campaignId)).Single();
        r.GetProperty("taxCode").GetString().Should().Be((4402000000L + n).ToString());
        r.GetProperty("sourceUrl").GetString().Should().Be("https://hiephoi.example/hoi-vien/1");
    }

    [Fact]
    public async Task Import_rules_disabled_source_permissions_and_missing_campaign()
    {
        var n = ConnectorApi.NextN();
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var campaignId = await ConnectorApi.CampaignAsync(admin, new[] { "GOOGLE_PLACES" }, $"rules-{n}");

        var (_, viewer) = await _f.LoginAsAsync("MARKETING_STAFF");
        (await viewer.PostAsync("/api/v1/discovery/imports/preview", Form(Csv(n), "a.csv"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.PostAsync("/api/v1/discovery/imports", Form(Csv(n), "a.csv", ("campaignId", campaignId.ToString())))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.GetAsync("/api/v1/discovery/imports")).StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync("/api/v1/discovery/imports")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.PostAsync("/api/v1/discovery/imports", Form(Csv(n), "a.csv", ("campaignId", "99999999")))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.PostAsync("/api/v1/discovery/imports", Form(Csv(n), "a.csv"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await ConnectorApi.ConfigureAsync(admin, "FILE_IMPORT", false);
        try
        {
            var res = await admin.PostAsync("/api/v1/discovery/imports", Form(Csv(n), "a.csv", ("campaignId", campaignId.ToString())));
            res.StatusCode.Should().Be((HttpStatusCode)422);
            (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("source_not_configured");
        }
        finally { await ConnectorApi.ConfigureAsync(admin, "FILE_IMPORT", true); }

        await ConnectorApi.ConfigureAsync(admin, "FILE_IMPORT", true, ConnectorApi.D(("maxRows", "2")));
        try
        {
            (await admin.PostAsync("/api/v1/discovery/imports", Form(Csv(n), "a.csv", ("campaignId", campaignId.ToString())))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally { await ConnectorApi.ConfigureAsync(admin, "FILE_IMPORT", true, ConnectorApi.D(("maxRows", "2000"))); }
    }
}

public class DiscoveryConnectorUnitTests
{
    private static DiscoverySourceSettings Settings(Dictionary<string, string?> config, Dictionary<string, string>? secrets = null) =>
        new("X", true, config, secrets ?? new Dictionary<string, string>());

    [Fact]
    public void File_rows_are_validated_and_identified()
    {
        var headers = new[] { "Tên doanh nghiệp", "MST", "Hotline", "Tỉnh", "Link nguồn" };
        var map = CompanyFileImport.SuggestMapping(headers);
        map.Should().BeEquivalentTo(new Dictionary<string, int> { ["companyName"] = 0, ["taxCode"] = 1, ["phone"] = 2, ["province"] = 3, ["sourceUrl"] = 4 });
        var ok = CompanyFileImport.ParseRow(2, new[] { "Công ty TNHH ABC", "0101234567-001", "+84 912 345 678", "Hà Nội", "https://dir.example/abc" }, map, "f.csv");
        ok.Company!.ExternalId.Should().Be("tax:0101234567-001");
        ok.Company.SourceUrl.Should().Be("https://dir.example/abc");
        ok.Company.RawJson.Should().Contain("f.csv");
        var noTax = CompanyFileImport.ParseRow(3, new[] { "Công ty CP Xây dựng Hòa Bình", "", "", "Hà Nội", "" }, map, "f.csv");
        noTax.Company!.ExternalId.Should().StartWith("name:").And.Contain("xay dung hoa binh").And.EndWith("|ha noi");
        var bad = CompanyFileImport.ParseRow(4, new[] { "X", "", "", "", "ftp://x" }, map, "f.csv");
        bad.Company.Should().BeNull();
        bad.Errors.Single().Should().Be(new ImportCellIssue("sourceUrl", "invalid_url"));
        CompanyFileImport.ValidateMapping(new Dictionary<string, int> { ["companyName"] = 0, ["taxCode"] = 0 }, 2).Should().ContainSingle();
        CompanyFileImport.ValidateMapping(new Dictionary<string, int> { ["companyName"] = 5 }, 2).Should().ContainSingle();
    }

    [Fact]
    public void Search_providers_are_parsed_into_company_candidates()
    {
        const string bing = @"{ ""_type"": ""SearchResponse"", ""webPages"": { ""totalEstimatedMatches"": 120, ""value"": [
            { ""name"": ""Trang chủ - CÔNG TY CỔ PHẦN THÉP VIỆT"", ""url"": ""https://www.thepviet.com.vn/"", ""snippet"": ""Thép xây dựng"" },
            { ""name"": ""Thép Việt | Zalo"", ""url"": ""https://zalo.me/thepviet"", ""snippet"": """" } ] } }";
        var (results, more) = SearchEngineConnector.Parse(SearchEngineConnector.Bing, bing);
        more.Should().BeTrue();
        var companies = SearchEngineConnector.ToCompanies(results, new HashSet<string>());
        companies.Should().ContainSingle();
        companies[0].ExternalId.Should().Be("thepviet.com.vn");
        companies[0].Name.Should().Be("CÔNG TY CỔ PHẦN THÉP VIỆT");

        const string brave = @"{ ""type"": ""search"", ""query"": { ""original"": ""x"", ""more_results_available"": false }, ""web"": { ""type"": ""search"", ""results"": [
            { ""title"": ""Nội thất An Phát"", ""url"": ""https://noithatanphat.vn/san-pham"", ""description"": ""..."" },
            { ""title"": ""An Phát - Danh bạ"", ""url"": ""https://trangvangvietnam.com/listings/1"", ""description"": """" } ] } }";
        var (bres, bmore) = SearchEngineConnector.Parse(SearchEngineConnector.Brave, brave);
        bmore.Should().BeFalse();
        var bc = SearchEngineConnector.ToCompanies(bres, new HashSet<string> { "trangvangvietnam.com" });
        bc.Should().ContainSingle().Which.Website.Should().Be("https://noithatanphat.vn/");
        SearchEngineConnector.CompanyNameFromTitle("", "a.vn").Should().Be("a.vn");
    }

    [Fact]
    public void Registry_configuration_and_generic_mapping()
    {
        var c = new BusinessRegistryConnector(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<BusinessRegistryConnector>.Instance);
        c.CheckConfiguration(Settings(new())).Should().BeNull("VietQR lookup works with the default base URL");
        c.CheckSearchConfiguration(Settings(new())).Should().Contain("searchPath");
        c.CheckConfiguration(Settings(new() { ["provider"] = "GENERIC", ["baseUrl"] = "https://x.example" })).Should().Contain("apiKey");
        c.CheckConfiguration(Settings(new() { ["provider"] = "VIETQR", ["baseUrl"] = "http://x.example" })).Should().Contain("https");
        c.CheckConfiguration(Settings(new() { ["provider"] = "OTHER" })).Should().Contain("Unknown");

        using var doc = JsonDocument.Parse(@"{ ""mst"": ""0101234567"", ""ten"": ""Công ty A"", ""so_lao_dong"": ""250"", ""trang_thai"": ""NNT đang hoạt động"" }");
        var m = BusinessRegistryConnector.MapGeneric(doc.RootElement, Settings(new()
        {
            ["fieldTaxCode"] = "mst", ["fieldName"] = "ten", ["fieldEmployees"] = "so_lao_dong", ["fieldStatus"] = "trang_thai",
        }))!;
        m.ExternalId.Should().Be("tax:0101234567");
        m.EmployeeCount.Should().Be(250);
        m.BusinessStatus.Should().Be("NNT đang hoạt động");
        m.Phone.Should().BeNull("only fields the provider returns are kept");
    }

    [Fact]
    public void Search_engine_configuration()
    {
        var c = new SearchEngineConnector(null!);
        c.CheckConfiguration(Settings(new())).Should().Contain("apiKey");
        c.CheckConfiguration(Settings(new(), new() { ["apiKey"] = "k" })).Should().Contain("searchEngineId");
        c.CheckConfiguration(Settings(new() { ["provider"] = "BRAVE" }, new() { ["apiKey"] = "k" })).Should().BeNull();
        c.CheckConfiguration(Settings(new() { ["provider"] = "YAHOO" }, new() { ["apiKey"] = "k" })).Should().Contain("Unknown");
    }
}
