using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Discovery.Connectors;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Discovery;

/// <summary>
/// API host for discovery tests: external HTTP (Google Places, company websites) is served by <see cref="StubWeb"/>,
/// ILeadIntakeService (owned by the CRM module) is replaced by a minimal test implementation.
/// </summary>
public sealed class DiscoveryApiFactory : CrmApiFactory
{
    public StubWeb Web { get; } = new();
    public TestLeadIntake Intake { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            s.AddHttpClient(GooglePlacesConnector.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new StubHandler(Web));
            s.AddHttpClient(WebsiteAnalyzerConnector.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new StubHandler(Web));
            s.RemoveAll<IDiscoveryNetworkGuard>();
            s.AddSingleton<IDiscoveryNetworkGuard, AllowAllGuard>();
            s.RemoveAll<ILeadIntakeService>();
            s.AddSingleton(Intake);
            s.AddScoped<ILeadIntakeService>(sp => new TestLeadIntakeScoped(Intake, sp.GetRequiredService<IDbConnectionFactory>()));
        });
    }

    private sealed class AllowAllGuard : IDiscoveryNetworkGuard
    {
        public Task EnsurePublicHostAsync(string host, CancellationToken ct) => Task.CompletedTask;
    }
}

/// <summary>Records every intake command; creates a crm.Leads row so lead ids / dedupe behave like production.</summary>
public sealed class TestLeadIntake
{
    public ConcurrentQueue<LeadIntakeCommand> Commands { get; } = new();
    public bool Fail { get; set; }
}

internal sealed class TestLeadIntakeScoped : ILeadIntakeService
{
    private readonly TestLeadIntake _state;
    private readonly IDbConnectionFactory _db;
    public TestLeadIntakeScoped(TestLeadIntake state, IDbConnectionFactory db) { _state = state; _db = db; }

    public async Task<LeadIntakeResult> IntakeAsync(LeadIntakeCommand cmd, CancellationToken ct = default)
    {
        if (_state.Fail) throw new InvalidOperationException("intake unavailable");
        _state.Commands.Enqueue(cmd);
        var score = LeadScorer.Score(new LeadScoringInput
        {
            ProductLine = cmd.ProductLine, Industry = cmd.Industry, RequestType = cmd.RequestType, CompanyName = cmd.CompanyName, TaxCode = cmd.TaxCode,
            Email = cmd.Email, Phone = cmd.Phone, Website = cmd.Website, Needs = cmd.Needs
        });
        await using var c = await _db.OpenAsync(ct);
        var row = await c.QuerySingleAsync<(long Id, string Code)>(@"
INSERT INTO crm.Leads (CompanyName, NormalizedCompanyName, Phone, NormalizedPhone, Email, NormalizedEmail, TaxCode, Industry, Address, Province, Website,
    ProductLine, Needs, RequestType, SourceChannel, UtmSource, UtmMedium, UtmCampaign, ExternalRef, OwnerUserId, Score, Grade)
OUTPUT INSERTED.Id, INSERTED.Code
VALUES (@CompanyName, @norm, @Phone, @normPhone, @Email, @normEmail, @TaxCode, @Industry, @Address, @Province, @Website, @ProductLine, @Needs, @RequestType,
    @SourceChannel, @UtmSource, @UtmMedium, @UtmCampaign, @ExternalRef, @owner, @score, @grade)", new
        {
            cmd.CompanyName, norm = ContactNormalizer.NormalizeCompanyName(cmd.CompanyName), cmd.Phone, normPhone = ContactNormalizer.NormalizePhone(cmd.Phone),
            cmd.Email, normEmail = ContactNormalizer.NormalizeEmail(cmd.Email), cmd.TaxCode, cmd.Industry, cmd.Address, cmd.Province, cmd.Website,
            cmd.ProductLine, cmd.Needs, cmd.RequestType, cmd.SourceChannel, cmd.UtmSource, cmd.UtmMedium, cmd.UtmCampaign, cmd.ExternalRef,
            owner = cmd.OwnerUserId ?? cmd.DefaultOwnerUserId, score = score.Score, grade = score.Grade
        });
        return new LeadIntakeResult(row.Id, row.Code, false, null, null, score.Score, score.Grade, cmd.OwnerUserId ?? cmd.DefaultOwnerUserId, null);
    }
}

/// <summary>
/// Simulated internet: Google Places searchText (recorded response shape) and company websites.
/// Every distinct search keyword gets its own dataset number n so campaigns in the same database do not collide:
///   page 1: "Công ty CP Xây dựng Acme n" (phone, website acme-n.vn) + "Công ty TNHH Beta n" (phone, no website), nextPageToken
///   page 2: "Gamma Building n" (phone of an existing customer -> duplicate, website gamma-n.vn whose robots.txt disallows us)
/// </summary>
public sealed class StubWeb
{
    public const string ExistingCustomerPhone = "028 3999 8888";
    private readonly ConcurrentDictionary<string, int> _datasets = new();
    public ConcurrentQueue<(HttpRequestMessage Request, string? Body)> Requests { get; } = new();
    public HttpStatusCode? PlacesError { get; set; }

    public int DatasetFor(string keyword) => _datasets.GetOrAdd(keyword, _ => _datasets.Count + 1);

    public IEnumerable<HttpRequestMessage> RequestsTo(string host) => Requests.Select(r => r.Request).Where(r => r.RequestUri!.Host == host);

    internal async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage req)
    {
        var body = req.Content is null ? null : await req.Content.ReadAsStringAsync();
        Requests.Enqueue((req, body));
        var uri = req.RequestUri!;
        if (uri.Host == "places.googleapis.com") return Places(body!);

        if (uri.Host.StartsWith("acme-"))
        {
            if (uri.AbsolutePath == "/robots.txt") return Text("User-agent: *\nDisallow: /admin\n", "text/plain");
            var n = uri.Host["acme-".Length..].Split('.')[0];
            return Text($@"<!DOCTYPE html><html><head><title>Acme {n} - Nhà thầu xây dựng</title>
<meta charset=""utf-8""><meta content=""Nhà thầu thi công xây dựng dân dụng và công nghiệp tại Hà Nội"" name=""description"">
<script>var x = 'fake@script.vn 0999999999';</script></head>
<body><h1>Acme {n}</h1><p>Chúng tôi đang quản lý hơn 20 dự án, có 3 chi nhánh.</p>
<a href=""mailto:info@acme-{n}.vn"">Email</a> <img src=""logo@2x.png"">
<p>Hotline: 0988 777 {int.Parse(n):000}</p><p>MST: 01012345{int.Parse(n):00}</p><a href=""/tuyen-dung"">Tuyển dụng</a></body></html>", "text/html; charset=utf-8");
        }
        if (uri.Host.StartsWith("gamma-"))
        {
            if (uri.AbsolutePath == "/robots.txt") return Text("User-agent: xFlowCRM-Discovery\nDisallow: /\n\nUser-agent: *\nAllow: /\n", "text/plain");
            return Text("<html><head><title>Gamma</title></head><body>should not be fetched</body></html>", "text/html");
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage Places(string body)
    {
        if (PlacesError is { } err)
            return new HttpResponseMessage(err)
            {
                Content = new StringContent("{\"error\":{\"code\":403,\"message\":\"API key not valid. Please pass a valid API key.\",\"status\":\"PERMISSION_DENIED\"}}", Encoding.UTF8, "application/json")
            };
        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement.GetProperty("textQuery").GetString()!;
        var keyword = text.Split(" Hà Nội")[0];
        var n = DatasetFor(keyword);
        var page2 = doc.RootElement.TryGetProperty("pageToken", out var tok) && tok.GetString() == $"page2-{n}";
        string Place(string id, string name, string? phone, string? website) => $@"{{
      ""id"": ""{id}"",
      ""types"": [""general_contractor"", ""point_of_interest"", ""establishment""],
      ""nationalPhoneNumber"": {(phone is null ? "null" : $"\"{phone}\"")},
      ""internationalPhoneNumber"": {(phone is null ? "null" : $"\"+84 {phone[1..]}\"")},
      ""formattedAddress"": ""12 Láng Hạ, Đống Đa, Hà Nội, Việt Nam"",
      ""addressComponents"": [
        {{ ""longText"": ""Đống Đa"", ""shortText"": ""Đống Đa"", ""types"": [""administrative_area_level_2"", ""political""], ""languageCode"": ""vi"" }},
        {{ ""longText"": ""Hà Nội"", ""shortText"": ""Hà Nội"", ""types"": [""administrative_area_level_1"", ""political""], ""languageCode"": ""vi"" }},
        {{ ""longText"": ""Việt Nam"", ""shortText"": ""VN"", ""types"": [""country"", ""political""], ""languageCode"": ""vi"" }}
      ],
      ""googleMapsUri"": ""https://maps.google.com/?cid={id}"",
      {(website is null ? "" : $"\"websiteUri\": \"{website}\",")}
      ""businessStatus"": ""OPERATIONAL"",
      ""displayName"": {{ ""text"": ""{name}"", ""languageCode"": ""vi"" }},
      ""primaryTypeDisplayName"": {{ ""text"": ""Nhà thầu"", ""languageCode"": ""vi"" }},
      ""primaryType"": ""general_contractor""
    }}";
        var json = page2
            ? $@"{{ ""places"": [ {Place($"ChIJ-gamma-{n}", $"Gamma Building {n}", ExistingCustomerPhone, $"https://gamma-{n}.vn/")} ] }}"
            : $@"{{ ""places"": [ {Place($"ChIJ-acme-{n}", $"Công ty CP Xây dựng Acme {n}", $"024 3123 4{n:000}", $"https://acme-{n}.vn/")},
                                   {Place($"ChIJ-beta-{n}", $"Công ty TNHH Beta {n}", $"0912 345 {n:000}", null)} ],
                   ""nextPageToken"": ""page2-{n}"" }}";
        return Text(json, "application/json");
    }

    private static HttpResponseMessage Text(string s, string contentType)
    {
        var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8) };
        res.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);
        return res;
    }
}

internal sealed class StubHandler : HttpMessageHandler
{
    private readonly StubWeb _web;
    public StubHandler(StubWeb web) => _web = web;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var res = await _web.HandleAsync(request);
        res.RequestMessage = request;
        return res;
    }
}
