using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.CustomerSuccess;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Public API: product usage data (scope usage.write).</summary>
public sealed partial class IntegrationInboundService
{
    /// <summary>POST usage: active users per installed product of a customer (see <see cref="ProductUsageService"/>).</summary>
    public async Task<InboundResult> ReportUsageAsync(IntegrationCaller caller, byte[] body, CancellationToken ct = default)
    {
        const string endpoint = "usage";
        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { root = null; }
        try
        {
            var (customerId, result) = await _sp.GetRequiredService<ProductUsageService>().ReportAsync(caller, root, ct);
            await _requests.LogProcessedAsync(caller, endpoint, ProductUsageService.Serialize(root), 200, result.ToJsonString(), "CUSTOMER", customerId, ct);
            return new InboundResult(200, result);
        }
        catch (AppException ex)
        {
            var status = ex switch { ValidationException => 400, NotFoundException => 404, BusinessRuleException => 422, ConflictException => 409, _ => 400 };
            await _requests.LogRejectedAsync(caller.ApplicationId, endpoint, null, Encoding.UTF8.GetBytes(ProductUsageService.Serialize(root)), status,
                $"{ex.Code}: {ex.Message}", caller.IpAddress, caller.UserAgent, CancellationToken.None);
            _log.LogInformation("Integration {App} {Endpoint} rejected: {Code}", caller.Code, endpoint, ex.Code);
            throw;
        }
    }
}
