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

/// <summary>
/// One text query against a search source (generated from campaign keywords × provinces). <paramref name="Needs"/> (campaign software
/// needs) and <paramref name="BusinessTypes"/> (legal forms) are hints a connector may add to its provider query (web search, feed URL).
/// </summary>
public sealed record DiscoverySearchQuery(string TextQuery, string? Keyword, string? Province, string ProductLine, string? PageToken,
    IReadOnlyList<string>? Needs = null, IReadOnlyList<string>? BusinessTypes = null);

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
    /// <summary>Industry as published by the source (business register, uploaded file); null when the source has none.</summary>
    public string? Industry { get; init; }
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
    /// <summary>Visible text of the analysed page (scripts / tags removed, max <see cref="WebsiteContentAnalyzer.MaxTextLength"/>): input of AI web research.</summary>
    public string? Text { get; init; }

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
    /// <summary>
    /// Returns null when the source can be used as a campaign search source with these settings. Defaults to
    /// <see cref="IDiscoveryConnector.CheckConfiguration"/>; connectors whose provider may only support lookups override it.
    /// </summary>
    string? CheckSearchConfiguration(DiscoverySourceSettings settings) => CheckConfiguration(settings);

    /// <param name="pageSize">Upper bound of companies wanted from this page.</param>
    Task<DiscoverySearchPage> SearchAsync(DiscoverySearchQuery query, int pageSize, DiscoverySourceSettings settings, CancellationToken ct);
}

/// <summary>Adds publicly published facts to a company another source found.</summary>
public interface IDiscoveryEnrichmentConnector : IDiscoveryConnector
{
    Task<CompanyEnrichment> EnrichAsync(DiscoveredCompany company, DiscoverySourceSettings settings, CancellationToken ct);
}

/// <summary>Result of a "test connection" call: a real request to the provider with the given settings.</summary>
public sealed record ConnectorTestResult(bool Success, string Message, int? HttpStatus, int BillableRequests, IReadOnlyList<DiscoveredCompany> Sample);

/// <summary>Connectors that can make a cheap real request to check credentials and reachability.</summary>
public interface ITestableDiscoveryConnector : IDiscoveryConnector
{
    /// <param name="input">Optional user input (search text, tax code or URL depending on the connector).</param>
    Task<ConnectorTestResult> TestAsync(DiscoverySourceSettings settings, string? input, CancellationToken ct);
}

/// <summary>Looks up an enterprise in a business register by tax code (mã số thuế).</summary>
public interface IBusinessRegistryConnector : IDiscoveryConnector
{
    /// <summary>Returns the registered company, or null when the register has no enterprise with this tax code.</summary>
    Task<DiscoveredCompany?> LookupByTaxCodeAsync(string taxCode, DiscoverySourceSettings settings, CancellationToken ct);
}

/// <summary>Raised by connectors for provider errors (invalid key, quota exceeded...). The run is recorded as FAILED with this message.</summary>
public sealed class DiscoverySourceException : Exception
{
    public DiscoverySourceException(string sourceCode, string message, Exception? inner = null, int? httpStatus = null) : base(message, inner)
    {
        SourceCode = sourceCode; HttpStatus = httpStatus;
    }
    public string SourceCode { get; }
    public int? HttpStatus { get; }
}

/// <summary>Raised before a request when the source's daily quota is used up or its rate limit cannot be honoured by a short wait.</summary>
public sealed class DiscoveryQuotaException : Exception
{
    public DiscoveryQuotaException(string sourceCode, bool dailyQuota, string message) : base(message) { SourceCode = sourceCode; DailyQuota = dailyQuota; }
    public string SourceCode { get; }
    /// <summary>True = daily quota exhausted; false = rate limit per minute.</summary>
    public bool DailyQuota { get; }
}
