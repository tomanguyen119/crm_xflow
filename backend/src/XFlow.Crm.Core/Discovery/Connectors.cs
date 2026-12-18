namespace XFlow.Crm.Core.Discovery;

/// <summary>
/// Settings of one discovery source as stored in discovery.Sources: non-secret config plus decrypted secrets.
/// Secrets are only ever held in memory while a connector runs.
/// </summary>
public sealed class DiscoverySourceSettings
{
    public DiscoverySourceSettings(string code, bool isActive, IReadOnlyDictionary<string, string?> config, IReadOnlyDictionary<string, string> secrets)
    {
        Code = code; IsActive = isActive; Config = config; Secrets = secrets;
    }

    public string Code { get; }
    public bool IsActive { get; }
    public IReadOnlyDictionary<string, string?> Config { get; }
    public IReadOnlyDictionary<string, string> Secrets { get; }

    public string? Get(string key) => Config.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    public string? Secret(string key) => Secrets.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    public int GetInt(string key, int fallback) => int.TryParse(Get(key), out var v) ? v : fallback;
    public decimal? GetDecimal(string key) =>
        decimal.TryParse(Get(key), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
}

/// <summary>One text query against a search source (generated from campaign keywords × provinces).</summary>
public sealed record DiscoverySearchQuery(string TextQuery, string? Keyword, string? Province, string ProductLine, string? PageToken);

/// <summary>
/// A company returned by a licensed source. Every field is copied from the source response — nothing is inferred.
/// Phone/Email are only set when the source itself publishes them.
/// </summary>
public sealed record DiscoveredCompany
{
    public required string ExternalId { get; init; }
    public required string Name { get; init; }
    public string? Address { get; init; }
    public string? Province { get; init; }
    public string? Phone { get; init; }
    public string? Website { get; init; }
    public string? Email { get; init; }
    public string? TaxCode { get; init; }
    public int? EmployeeCount { get; init; }
    public IReadOnlyList<string> Types { get; init; } = Array.Empty<string>();
    public string? PrimaryTypeLabel { get; init; }
    public string? BusinessStatus { get; init; }
    /// <summary>Public URL where the record can be checked (e.g. Google Maps URL, directory page).</summary>
    public string? SourceUrl { get; init; }
    public string? RawJson { get; init; }
}

/// <summary>One page of a search. BillableRequests is what the provider charges for (used for budget accounting).</summary>
public sealed record DiscoverySearchPage(IReadOnlyList<DiscoveredCompany> Companies, string? NextPageToken, int BillableRequests);

/// <summary>A fact found on a public page, with the URL where it is visibly published.</summary>
public sealed record SourcedValue(string Value, string SourceUrl);

/// <summary>Result of analysing a company's public website.</summary>
public sealed record CompanyEnrichment
{
    public bool Verified { get; init; }
    public string? Note { get; init; }
    public string? FinalUrl { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<SourcedValue> Emails { get; init; } = Array.Empty<SourcedValue>();
    public IReadOnlyList<SourcedValue> Phones { get; init; } = Array.Empty<SourcedValue>();
    public SourcedValue? TaxCode { get; init; }
    public IReadOnlyList<string> IndustrySignals { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> NeedSignals { get; init; } = Array.Empty<string>();

    public static CompanyEnrichment NotVerified(string note) => new() { Verified = false, Note = note };
}

/// <summary>
/// A discovery connector. Implementations MUST only use licensed APIs or public pages, honour robots.txt
/// and provider terms, never bypass logins/CAPTCHAs and never invent contact data.
/// Register implementations with services.AddSingleton&lt;IDiscoveryConnector, MyConnector&gt;() and add a row in
/// discovery.Sources with the same Code (see docs/modules/discovery.md).
/// </summary>
public interface IDiscoveryConnector
{
    /// <summary>Matches discovery.Sources.Code.</summary>
    string SourceCode { get; }
    /// <summary>SEARCH or ENRICHMENT (DiscoverySourceRoles).</summary>
    string Role { get; }
    /// <summary>Returns null when the settings are sufficient to run, otherwise a human readable reason.</summary>
    string? CheckConfiguration(DiscoverySourceSettings settings);
}

/// <summary>Finds companies (Places API, business directory, partner data feed...).</summary>
public interface IDiscoverySearchConnector : IDiscoveryConnector
{
    /// <param name="pageSize">Upper bound of companies wanted from this page.</param>
    Task<DiscoverySearchPage> SearchAsync(DiscoverySearchQuery query, int pageSize, DiscoverySourceSettings settings, CancellationToken ct);
}

/// <summary>Adds publicly published facts to a company another source found.</summary>
public interface IDiscoveryEnrichmentConnector : IDiscoveryConnector
{
    Task<CompanyEnrichment> EnrichAsync(DiscoveredCompany company, DiscoverySourceSettings settings, CancellationToken ct);
}

/// <summary>Raised by connectors for provider errors (invalid key, quota exceeded...). The run is recorded as FAILED with this message.</summary>
public sealed class DiscoverySourceException : Exception
{
    public DiscoverySourceException(string sourceCode, string message, Exception? inner = null) : base(message, inner) => SourceCode = sourceCode;
    public string SourceCode { get; }
}
