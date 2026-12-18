// xFlow AI CRM – website integration client for .NET 6+ (server-side only). See docs/INTEGRATION_GUIDE.md.
// Register as a typed client:  services.AddHttpClient<XFlowCrmClient>(c => c.BaseAddress = new Uri("https://crm.xflow.vn"));
// and supply XFlowCrmOptions (ApiKey / HmacSecret from configuration or a secret store, never from client-side code).
//
// Signing test vector (must produce ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6):
//   secret "xfs_test_secret_do_not_use", timestamp "1767225600", POST /api/integration/v1/leads,
//   body {"fullName":"Nguyễn Văn An","phone":"0912345678","email":"an@example.vn"}
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XFlow.Crm.Client;

public sealed class XFlowCrmOptions
{
    public string ApiKey { get; set; } = "";
    public string HmacSecret { get; set; } = "";
    public int MaxRetries { get; set; } = 3;
}

public sealed class XFlowCrmException : Exception
{
    public XFlowCrmException(HttpStatusCode status, string? body) : base($"xFlow CRM request failed with HTTP {(int)status}: {body}")
    {
        Status = status;
        ProblemJson = body;
    }
    public HttpStatusCode Status { get; }
    public string? ProblemJson { get; }
}

public sealed record SubmitResult(long RequestId, string LeadCode, string Status, bool Duplicate, bool IdempotentReplay);
public sealed record EventResult(long RequestId, string EventId, string Status, bool Duplicate, bool IdempotentReplay);

public sealed class XFlowCrmClient
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly XFlowCrmOptions _options;

    public XFlowCrmClient(HttpClient http, XFlowCrmOptions options)
    {
        _http = http;
        _options = options;
    }

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string Sign(string secret, string timestamp, string method, string path, byte[] body)
    {
        var stringToSign = $"{timestamp}\n{method.ToUpperInvariant()}\n{path}\n{Sha256Hex(body)}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign))).ToLowerInvariant();
    }

    /// <summary>Verifies a CRM → website callback (raw body bytes, path of your callback URL, X-Timestamp, X-Signature).</summary>
    public static bool VerifyCallback(string callbackSecret, string path, byte[] rawBody, string? timestamp, string? signature,
        DateTimeOffset? now = null, int allowedSkewSeconds = 300)
    {
        if (string.IsNullOrWhiteSpace(signature) || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var ts)) return false;
        if (Math.Abs((now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() - ts) > allowedSkewSeconds) return false;
        var expected = Encoding.UTF8.GetBytes(Sign(callbackSecret, timestamp!, "POST", path, rawBody));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(signature.Trim().ToLowerInvariant()));
    }

    /// <param name="kind">leads | demo-requests | contact-requests | pricing-requests | trial-requests | support-requests</param>
    /// <param name="payload">camelCase payload (anonymous object or DTO) – see the guide.</param>
    /// <param name="idempotencyKey">Reuse the same key when retrying the same form submission.</param>
    public Task<SubmitResult> SubmitAsync(string kind, object payload, string? idempotencyKey = null, CancellationToken ct = default) =>
        SendAsync<SubmitResult>(HttpMethod.Post, $"/api/integration/v1/{kind}", payload, idempotencyKey ?? Guid.NewGuid().ToString("N"), ct);

    public Task<EventResult> SendEventAsync(string eventId, string eventType, object? data, DateTimeOffset? occurredAt = null, CancellationToken ct = default) =>
        SendAsync<EventResult>(HttpMethod.Post, "/api/integration/v1/webhook/events", new { eventId, eventType, occurredAt, data }, eventId, ct);

    public Task<JsonElement> PingAsync(CancellationToken ct = default) =>
        SendAsync<JsonElement>(HttpMethod.Get, "/api/integration/v1/ping", null, null, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? payload, string? idempotencyKey, CancellationToken ct)
    {
        var body = payload is null ? Array.Empty<byte>() : JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, path);
            var signPath = (req.RequestUri!.IsAbsoluteUri ? req.RequestUri : new Uri(_http.BaseAddress!, req.RequestUri)).AbsolutePath;
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            req.Headers.Add("X-Api-Key", _options.ApiKey);
            req.Headers.Add("X-Timestamp", ts);
            req.Headers.Add("X-Signature", Sign(_options.HmacSecret, ts, method.Method, signPath, body));
            if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
            if (payload is not null)
            {
                req.Content = new ByteArrayContent(body);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            }

            HttpResponseMessage? res = null;
            try
            {
                res = await _http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode) return (await res.Content.ReadFromJsonAsync<T>(Json, ct))!;
                var retryable = res.StatusCode == HttpStatusCode.TooManyRequests || (int)res.StatusCode >= 500;
                if (!retryable || attempt >= _options.MaxRetries)
                    throw new XFlowCrmException(res.StatusCode, await res.Content.ReadAsStringAsync(ct));
                var delay = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                await Task.Delay(delay, ct);
            }
            catch (HttpRequestException) when (attempt < _options.MaxRetries)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested && attempt < _options.MaxRetries)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct); // HttpClient timeout
            }
            finally { res?.Dispose(); }
        }
    }
}
