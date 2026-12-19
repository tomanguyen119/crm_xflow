using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Infrastructure.Discovery.Connectors;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Discovery;

/// <summary>API host whose discovery HTTP clients (search API, registry API, Places, websites) are served by <see cref="ConnectorWeb"/>.</summary>
public sealed class ConnectorsApiFactory : CrmApiFactory
{
    public ConnectorWeb Web { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            foreach (var name in new[] { GooglePlacesConnector.HttpClientName, WebsiteAnalyzerConnector.HttpClientName, BusinessRegistryConnector.HttpClientName,
                         SearchEngineConnector.HttpClientName, JsonFeedConnector.HttpClientName })
                s.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new ConnectorStubHandler(Web));
            s.RemoveAll<IDiscoveryNetworkGuard>();
            s.AddSingleton<IDiscoveryNetworkGuard, AllowAll>();
        });
    }

    private sealed class AllowAll : IDiscoveryNetworkGuard
    {
        public Task EnsurePublicHostAsync(string host, CancellationToken ct) => Task.CompletedTask;
    }
}

/// <summary>
/// Simulated providers, using their documented response shapes:
/// <list type="bullet">
/// <item>Google Custom Search JSON API (www.googleapis.com/customsearch/v1): for a query containing "kw-N" returns the company site
/// kt-N.vn (two URLs), a Facebook page and a masothue.com page; key "bad-key" gets HTTP 400 "API key not valid".</item>
/// <item>kt-N.vn: homepage publishing "MST: 0312345NNN" and a tel: link.</item>
/// <item>VietQR business lookup (api.vietqr.io/v2/business/{taxCode}): tax codes 0312345xxx exist, others answer code "51".</item>
/// <item>Generic business-data API (registry.test): X-Api-Key "reg-key"; /api/companies?q=..&amp;page=.. and /api/companies/{taxCode}.</item>
/// </list>
/// </summary>
public sealed partial class ConnectorWeb
{
    public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();
    public int Count(string host) => Requests.Count(r => r.RequestUri!.Host == host);
    /// <summary>Additional simulated hosts of a test class (returns null for hosts it does not serve).</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Extra { get; set; }

    internal HttpResponseMessage Handle(HttpRequestMessage req)
    {
        Requests.Enqueue(req);
        if (Extra?.Invoke(req) is { } extra) return extra;
        var uri = req.RequestUri!;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        switch (uri.Host)
        {
            case "www.googleapis.com":
                if (query["key"] == "bad-key")
                    return Json("{\"error\":{\"code\":400,\"message\":\"API key not valid. Please pass a valid API key.\",\"status\":\"INVALID_ARGUMENT\"}}", HttpStatusCode.BadRequest);
                var n = Kw().Match(query["q"] ?? "") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
                return Json($@"{{
  ""kind"": ""customsearch#search"",
  ""queries"": {{ ""request"": [{{ ""count"": 10, ""startIndex"": 1 }}] }},
  ""items"": [
    {{ ""kind"": ""customsearch#result"", ""title"": ""Công ty TNHH Kim Thành {n} | Thi công nhà xưởng"", ""link"": ""https://kt-{n}.vn/gioi-thieu"", ""displayLink"": ""kt-{n}.vn"", ""snippet"": ""Nhà thầu xây dựng"" }},
    {{ ""kind"": ""customsearch#result"", ""title"": ""Kim Thành {n} - Facebook"", ""link"": ""https://www.facebook.com/kimthanh{n}"", ""displayLink"": ""www.facebook.com"", ""snippet"": """" }},
    {{ ""kind"": ""customsearch#result"", ""title"": ""Kim Thành {n} - Mã số thuế"", ""link"": ""https://masothue.com/0312345{n:000}"", ""displayLink"": ""masothue.com"", ""snippet"": """" }},
    {{ ""kind"": ""customsearch#result"", ""title"": ""Liên hệ - Kim Thành {n}"", ""link"": ""https://www.kt-{n}.vn/lien-he"", ""displayLink"": ""www.kt-{n}.vn"", ""snippet"": """" }}
  ]
}}");
            case "api.vietqr.io":
            {
                var tax = uri.AbsolutePath.Split('/').Last();
                return tax.StartsWith("0312345")
                    ? Json($"{{\"code\":\"00\",\"desc\":\"Success - Thành công\",\"data\":{{\"id\":\"{tax}\",\"name\":\"CÔNG TY TNHH KIM THÀNH {tax[7..]}\",\"internationalName\":\"KIM THANH CO., LTD\",\"shortName\":\"KIM THANH\",\"address\":\"12 Nguyễn Huệ, Quận 1, TP Hồ Chí Minh\"}}}}")
                    : Json("{\"code\":\"51\",\"desc\":\"Không tìm thấy thông tin doanh nghiệp\",\"data\":null}");
            }
            case "registry.test":
            {
                if (!req.Headers.TryGetValues("X-Api-Key", out var keys) || keys.Single() != "reg-key")
                    return Json("{\"message\":\"Invalid API key\"}", HttpStatusCode.Unauthorized);
                if (uri.AbsolutePath.StartsWith("/api/companies/"))
                {
                    var tax = uri.AbsolutePath.Split('/').Last();
                    return Json($"{{\"data\":{RegistryCompany(tax, 0)}}}");
                }
                var rn = Kw().Match(query["q"] ?? "") is { Success: true } rm ? int.Parse(rm.Groups[1].Value) : 0;
                var page = int.Parse(query["page"] ?? "1");
                var items = page == 1 ? $"{RegistryCompany($"0109876{rn:000}", rn)}, {RegistryCompany($"0109877{rn:000}", rn)}" : "";
                return Json($"{{\"data\":{{\"total\":2,\"items\":[{items}]}}}}");
            }
        }
        if (uri.Host.StartsWith("kt-") || uri.Host.StartsWith("www.kt-"))
        {
            if (uri.AbsolutePath == "/robots.txt") return new HttpResponseMessage(HttpStatusCode.NotFound);
            var kn = int.Parse(Regex.Match(uri.Host, @"kt-(\d+)").Groups[1].Value);
            return Html($@"<html><head><title>Kim Thành {kn} - Nhà thầu xây dựng</title><meta name=""description"" content=""Thi công nhà xưởng, xây dựng công nghiệp""></head>
<body><h1>Công ty TNHH Kim Thành {kn}</h1><p>MST: 0312345{kn:000}</p><a href=""tel:0283 822 {kn:0000}"">Gọi</a><a href=""mailto:lienhe@kt-{kn}.vn"">Email</a></body></html>");
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static string RegistryCompany(string tax, int n) =>
        $"{{\"taxCode\":\"{tax}\",\"name\":\"Công ty CP Xây lắp Đăng ký {tax}\",\"address\":\"5 Trần Phú, Ba Đình, Hà Nội\",\"province\":\"Hà Nội\",\"industry\":\"Xây dựng\",\"employees\":120,\"status\":\"Đang hoạt động\",\"url\":\"https://registry.test/c/{tax}\",\"phone\":\"024 3888 {n:0000}\"}}";

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Html(string html)
    {
        var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8) };
        res.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("text/html; charset=utf-8");
        return res;
    }

    [GeneratedRegex(@"kw-(\d+)")] private static partial Regex Kw();
}

internal sealed class ConnectorStubHandler : HttpMessageHandler
{
    private readonly ConnectorWeb _web;
    public ConnectorStubHandler(ConnectorWeb web) => _web = web;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var res = _web.Handle(request);
        res.RequestMessage = request;
        return Task.FromResult(res);
    }
}
