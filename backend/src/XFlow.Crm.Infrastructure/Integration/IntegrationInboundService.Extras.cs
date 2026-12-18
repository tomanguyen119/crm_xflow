using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Public API: licence activation / verification and the registration status read (customer.read).</summary>
public sealed partial class IntegrationInboundService
{
    /// <summary>Body with the activation key masked, for the request log.</summary>
    private static (JsonObject? Body, string Masked) ParseMasked(byte[] body)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { return (null, JsonSerializer.Serialize(new { raw = "<malformed JSON>" })); }
        if (root is null) return (null, "{}");
        var copy = JsonNode.Parse(root.ToJsonString())!.AsObject();
        if (copy.TryGetPropertyValue("activationKey", out var k) && k is JsonValue v && v.TryGetValue<string>(out var key))
            copy["activationKey"] = key.Length > 4 ? "***" + key[^4..] : "***";
        return (root, copy.ToJsonString());
    }

    private async Task<InboundResult> LicenseCallAsync(IntegrationCaller caller, string endpoint, byte[] body,
        Func<LicenseActivationService, JsonObject?, Task<JsonObject>> call, CancellationToken ct)
    {
        var (root, masked) = ParseMasked(body);
        try
        {
            var result = await call(_sp.GetRequiredService<LicenseActivationService>(), root);
            await _requests.LogProcessedAsync(caller, endpoint, masked, 200, result.ToJsonString(), "LICENSE_ACTIVATION", null, ct);
            return new InboundResult(200, result);
        }
        catch (AppException ex)
        {
            var status = ex switch { ValidationException => 400, NotFoundException => 404, BusinessRuleException => 422, ConflictException => 409, _ => 400 };
            await _requests.LogRejectedAsync(caller.ApplicationId, endpoint, null, Encoding.UTF8.GetBytes(masked), status, $"{ex.Code}: {ex.Message}",
                caller.IpAddress, caller.UserAgent, CancellationToken.None);
            _log.LogInformation("Integration {App} {Endpoint} rejected: {Code}", caller.Code, endpoint, ex.Code);
            throw;
        }
    }

    public Task<InboundResult> ActivateLicenseAsync(IntegrationCaller caller, byte[] body, CancellationToken ct = default) =>
        LicenseCallAsync(caller, "licenses/activate", body, (svc, root) => svc.ActivateFromWebsiteAsync(caller, root, ct), ct);

    public Task<InboundResult> VerifyLicenseAsync(IntegrationCaller caller, byte[] body, CancellationToken ct = default) =>
        LicenseCallAsync(caller, "licenses/verify", body, (svc, root) => svc.VerifyFromWebsiteAsync(caller, root, ct), ct);

    private sealed class StatusLead
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string RequestType { get; set; } = "";
        public string Status { get; set; } = "";
        public long? CustomerId { get; set; }
        public string? ExternalRef { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    private sealed class StatusTrial
    {
        public string Code { get; set; } = "";
        public string Status { get; set; } = "";
        public string? ProductCode { get; set; }
        public string? TrialPlan { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
    }

    private sealed class StatusLicense
    {
        public string Code { get; set; } = "";
        public string Status { get; set; } = "";
        public string ProductCode { get; set; } = "";
        public string? ActivatedDomain { get; set; }
        public DateTime? ExpiresAt { get; set; }
    }

    /// <summary>
    /// GET customers/status?externalRef=…|email=…: the sync-safe status of the registrations THIS application sent
    /// (lead status vocabulary, trials, licences issued for it). Never returns owners, scores, notes or amounts.
    /// </summary>
    public async Task<InboundResult> CustomerStatusAsync(IntegrationCaller caller, string? externalRef, string? email, CancellationToken ct = default)
    {
        const string endpoint = "customers/status";
        externalRef = string.IsNullOrWhiteSpace(externalRef) ? null : externalRef.Trim();
        var normEmail = ContactNormalizer.NormalizeEmail(email);
        var query = JsonSerializer.Serialize(new { externalRef, email = normEmail is null ? null : "***" });
        if ((externalRef is null && normEmail is null) || externalRef?.Length > 200)
        {
            await _requests.LogRejectedAsync(caller.ApplicationId, endpoint, null, Encoding.UTF8.GetBytes(query), 400, "externalRef or email is required",
                caller.IpAddress, caller.UserAgent, ct);
            throw new ValidationException("One or more fields are invalid.",
                new Dictionary<string, string[]> { ["externalRef"] = new[] { "Cần externalRef hoặc email hợp lệ / externalRef or a valid email is required." } });
        }

        await using var conn = await _db.OpenAsync(ct);
        var leads = (await conn.QueryAsync<StatusLead>(new CommandDefinition(@"
SELECT TOP 20 Id, Code, RequestType, Status, CustomerId, ExternalRef, CreatedAt FROM crm.Leads
WHERE SourceApplicationId = @app AND IsDeleted = 0 AND Status <> 'DUPLICATE'
  AND ((@ext IS NOT NULL AND ExternalRef = @ext) OR (@ext IS NULL AND NormalizedEmail = @email))
ORDER BY Id DESC", new { app = caller.ApplicationId, ext = externalRef, email = normEmail }, cancellationToken: ct))).ToList();
        // duplicates point at the original registration: fall back to them when nothing else matches
        if (leads.Count == 0)
            leads = (await conn.QueryAsync<StatusLead>(new CommandDefinition(@"
SELECT TOP 20 Id, Code, RequestType, Status, CustomerId, ExternalRef, CreatedAt FROM crm.Leads
WHERE SourceApplicationId = @app AND IsDeleted = 0 AND ((@ext IS NOT NULL AND ExternalRef = @ext) OR (@ext IS NULL AND NormalizedEmail = @email))
ORDER BY Id DESC", new { app = caller.ApplicationId, ext = externalRef, email = normEmail }, cancellationToken: ct))).ToList();
        if (leads.Count == 0)
        {
            await _requests.LogRejectedAsync(caller.ApplicationId, endpoint, null, Encoding.UTF8.GetBytes(query), 404, "not_found: no registration",
                caller.IpAddress, caller.UserAgent, ct);
            throw new NotFoundException("Registration", externalRef ?? "email");
        }
        var leadIds = leads.Select(l => l.Id).ToArray();
        var customerIds = leads.Where(l => l.CustomerId is not null).Select(l => l.CustomerId!.Value).Distinct().ToArray();
        var trials = await conn.QueryAsync<StatusTrial>(new CommandDefinition(@"
SELECT t.Code, t.Status, pr.Code AS ProductCode, t.TrialPlan, t.StartDate, t.EndDate FROM crm.ProductTrials t LEFT JOIN crm.Products pr ON pr.Id = t.ProductId
WHERE t.ApplicationId = @app AND (t.LeadId IN @leadIds OR (t.CustomerId IS NOT NULL AND t.CustomerId IN @customerIds) OR (@ext IS NOT NULL AND t.ExternalRef = @ext))
ORDER BY t.Id DESC", new { app = caller.ApplicationId, leadIds, customerIds = customerIds.Length == 0 ? new long[] { -1 } : customerIds, ext = externalRef },
            cancellationToken: ct));
        var licenses = customerIds.Length == 0 ? Enumerable.Empty<StatusLicense>() : await conn.QueryAsync<StatusLicense>(new CommandDefinition(@"
SELECT x.Code, x.Status, pr.Code AS ProductCode, x.ActivatedDomain, x.ExpiresAt FROM sales.LicenseActivations x JOIN crm.Products pr ON pr.Id = x.ProductId
WHERE x.ApplicationId = @app AND x.CustomerId IN @customerIds ORDER BY x.Id DESC", new { app = caller.ApplicationId, customerIds }, cancellationToken: ct));

        var result = new JsonObject
        {
            ["found"] = true,
            ["registrations"] = new JsonArray(leads.Select(l =>
            {
                var st = SyncStatusMapper.FromLeadStatus(l.Status == "DUPLICATE" ? "NEW" : l.Status);
                return (JsonNode)new JsonObject
                {
                    ["leadCode"] = l.Code, ["externalRef"] = l.ExternalRef, ["requestType"] = l.RequestType.ToLowerInvariant(),
                    ["status"] = st, ["statusLabel"] = st is null ? null : SyncStatusMapper.Labels[st],
                    ["registeredAt"] = DateTime.SpecifyKind(l.CreatedAt, DateTimeKind.Utc),
                };
            }).ToArray()),
            ["trials"] = new JsonArray(trials.Select(t =>
            {
                var st = TrialStatuses.SyncStatus(t.Status, false);
                return (JsonNode)new JsonObject
                {
                    ["trialCode"] = t.Code, ["status"] = st, ["statusLabel"] = TrialStatuses.SyncLabels[st], ["productCode"] = t.ProductCode,
                    ["plan"] = t.TrialPlan, ["startDate"] = t.StartDate?.ToString("yyyy-MM-dd"), ["endDate"] = t.EndDate?.ToString("yyyy-MM-dd"),
                };
            }).ToArray()),
            ["licenses"] = new JsonArray(licenses.Select(x =>
            {
                var st = LicenseStatuses.SyncStatus(x.Status);
                return (JsonNode)new JsonObject
                {
                    ["licenseCode"] = x.Code, ["status"] = st, ["statusLabel"] = LicenseStatuses.SyncLabels[st], ["productCode"] = x.ProductCode,
                    ["domain"] = x.ActivatedDomain, ["expiresAt"] = x.ExpiresAt?.ToString("yyyy-MM-dd"),
                };
            }).ToArray()),
        };
        await _requests.LogProcessedAsync(caller, endpoint, query, 200, result.ToJsonString(), "LEAD", leads[0].Id, ct);
        return new InboundResult(200, result);
    }
}
