using XFlow.Crm.Core.Discovery;

namespace XFlow.Crm.Infrastructure.Discovery.Connectors;

/// <summary>
/// Company lists uploaded as CSV / XLSX (business directories bought or exported under licence, association member lists,
/// partner files). Needs no credentials; the source can be disabled on the data-sources screen. Config: <c>maxRows</c>
/// (rows per file, default 2000) and <c>maxRowsWithWebsiteCheck</c> (rows when the homepage check is requested, default 200).
/// The upload itself is handled by <see cref="DiscoveryFileImportService"/>.
/// </summary>
public sealed class FileImportConnector : IDiscoveryConnector
{
    public const int DefaultMaxRows = 2000, DefaultMaxRowsWithWebsiteCheck = 200, HardMaxRows = 5000;

    public string SourceCode => DiscoverySourceCodes.FileImport;
    public string Role => DiscoverySourceRoles.Import;

    public string? CheckConfiguration(DiscoverySourceSettings settings)
    {
        var max = settings.GetInt("maxRows", DefaultMaxRows);
        return max is < 1 or > HardMaxRows ? $"Config 'maxRows' must be between 1 and {HardMaxRows}." : null;
    }
}
