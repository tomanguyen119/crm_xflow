using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Infrastructure.Email;
using XFlow.Crm.Tests.Automation;

namespace XFlow.Crm.Tests.EmailPlatform;

/// <summary>DNS answers set by the test.</summary>
public sealed class FakeDns : IDnsLookup
{
    public ConcurrentDictionary<string, string[]> Txt { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentDictionary<string, string[]> Cname { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Task<DnsAnswer> TxtAsync(string name, CancellationToken ct) => Task.FromResult(new DnsAnswer(Txt.TryGetValue(name, out var v) ? v : Array.Empty<string>()));
    public Task<DnsAnswer> CnameAsync(string name, CancellationToken ct) => Task.FromResult(new DnsAnswer(Cname.TryGetValue(name, out var v) ? v : Array.Empty<string>()));
}

/// <summary>Provider HTTP API stub: answers by "METHOD path" prefix and records every request with its body.</summary>
public sealed class ProviderApiStub : HttpMessageHandler
{
    public ConcurrentQueue<(HttpRequestMessage Request, string Body)> Requests { get; } = new();
    public ConcurrentDictionary<string, Func<HttpRequestMessage, string, HttpResponseMessage>> Routes { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Enqueue((request, body));
        var key = $"{request.Method} {request.RequestUri!.Host}{request.RequestUri.AbsolutePath}";
        foreach (var r in Routes.OrderByDescending(r => r.Key.Length))
            if (key.StartsWith(r.Key, StringComparison.Ordinal)) return r.Value(request, body);
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
    }

    public static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}

/// <summary>SNS signing certificate: a self-signed RSA certificate the test signs SNS messages with.</summary>
public sealed class TestSnsCertificates : ISnsCertificateSource
{
    public RSA Key { get; } = RSA.Create(2048);
    public X509Certificate2 Certificate { get; }
    public TestSnsCertificates()
    {
        var req = new CertificateRequest("CN=sns.amazonaws.com", Key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Certificate = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }
    public Task<X509Certificate2> GetAsync(Uri url, CancellationToken ct) => Task.FromResult(Certificate);
}

/// <summary>AI stub answering in the JSON shape the email composer asks for (echoes the content with an "AI:" prefix).</summary>
public sealed class JsonAiTextGenerator : IAiTextGenerator
{
    public ConcurrentQueue<AiTextRequest> Requests { get; } = new();
    public Task<AiTextResult> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
    {
        Requests.Enqueue(request);
        var m = Regex.Match(request.Prompt, @"Current content \(JSON\): (\{.*\})\s*$", RegexOptions.Singleline);
        string answer;
        if (m.Success)
        {
            using var doc = JsonDocument.Parse(m.Groups[1].Value);
            var texts = doc.RootElement.GetProperty("texts").EnumerateArray().Select(t => "AI: " + t.GetString()).ToArray();
            answer = JsonSerializer.Serialize(new { subject = "AI: " + doc.RootElement.GetProperty("subject").GetString(), texts });
        }
        else answer = JsonSerializer.Serialize(new { subject = "Mời {{fullName}} dùng thử", texts = new[] { "Kính chào {{fullName}},", "Nội dung do AI tạo." } });
        return Task.FromResult(new AiTextResult("```json\n" + answer + "\n```", "stub-model", 120, 80));
    }
}

/// <summary>
/// Automation API host (stub providers) + real email platform pieces: fake DNS, provider HTTP stub, test SNS certificate, JSON AI stub,
/// and the verified-domain rule for marketing email switched on.
/// </summary>
public class EmailPlatformApiFactory : AutomationApiFactory
{
    public FakeDns Dns { get; } = new();
    public ProviderApiStub Api { get; } = new();
    public TestSnsCertificates Sns { get; } = new();
    public JsonAiTextGenerator Ai { get; } = new();

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>(base.ExtraSettings)
    {
        ["Email:RequireVerifiedDomainForMarketing"] = "true",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IDnsLookup>(); s.AddSingleton<IDnsLookup>(Dns);
            s.RemoveAll<ISnsCertificateSource>(); s.AddSingleton<ISnsCertificateSource>(Sns);
            s.RemoveAll<IAiTextGenerator>(); s.AddSingleton<IAiTextGenerator>(Ai);
            s.AddHttpClient(EmailProviders.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Api);
        });
    }
}
