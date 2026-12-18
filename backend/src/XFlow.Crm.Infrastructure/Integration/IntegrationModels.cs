namespace XFlow.Crm.Infrastructure.Integration;

public sealed class IntegrationOptions
{
    /// <summary>Honour X-Forwarded-For / X-Forwarded-Proto (only behind a trusted reverse proxy that overwrites them).</summary>
    public bool TrustForwardedHeaders { get; set; }
    /// <summary>Reject inbound bodies larger than this (bytes).</summary>
    public int MaxBodyBytes { get; set; } = 256 * 1024;
    /// <summary>Require HTTPS for the public API. Always relaxed in Development/Testing.</summary>
    public bool RequireHttps { get; set; } = true;
    /// <summary>Outbound callback HTTP timeout.</summary>
    public int CallbackTimeoutSeconds { get; set; } = 10;
    /// <summary>How often the delivery worker looks for due callbacks.</summary>
    public int DeliveryIntervalSeconds { get; set; } = 15;
}

/// <summary>Row of intg.IntegrationApplications (secrets stay encrypted / hashed).</summary>
public sealed class IntegrationApplication
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Website { get; set; }
    public string? ProductLine { get; set; }
    public string? ApiKeyPrefix { get; set; }
    public string? ApiKeyHash { get; set; }
    public string? HmacSecretEnc { get; set; }
    public bool RequireSignature { get; set; }
    public string? IpAllowlist { get; set; }
    public int RateLimitPerMinute { get; set; }
    public string? CallbackUrl { get; set; }
    public string? CallbackSecretEnc { get; set; }
    public bool SyncEnabled { get; set; }
    public string? SyncEventsCsv { get; set; }
    public long? DefaultOwnerUserId { get; set; }
    public string? ScopesCsv { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public DateTime? KeyRotatedAt { get; set; }
    public DateTime? LastRequestAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}

/// <summary>The authenticated website application of the current public API request.</summary>
public sealed record IntegrationCaller(long ApplicationId, string Code, string? ProductLine, long? DefaultOwnerUserId,
    string? IpAddress, string? UserAgent);

/// <summary>Result of a public API call: HTTP status + JSON body.</summary>
public sealed record InboundResult(int StatusCode, object Body);

public static class IntegrationRequestStatuses
{
    public const string Accepted = "ACCEPTED", Processed = "PROCESSED", Rejected = "REJECTED", Failed = "FAILED";
}

public static class SyncStatuses
{
    public const string Pending = "PENDING", Sent = "SENT", Failed = "FAILED", Skipped = "SKIPPED", Dead = "DEAD";
}

public static class WebhookEventStatuses
{
    public const string Received = "RECEIVED", Processed = "PROCESSED", Ignored = "IGNORED", Failed = "FAILED";
}
