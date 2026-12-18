using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Discovery;

namespace XFlow.Crm.Api.Controllers.Discovery;

/// <summary>Connection test, usage statistics and request log of discovery sources (migration 1010).</summary>
[ApiController]
[Route("api/v1/discovery/sources/{code}")]
public sealed class DiscoverySourceOpsController : ControllerBase
{
    private readonly IDiscoverySourceService _sources;
    private readonly IDiscoverySourceUsage _usage;
    public DiscoverySourceOpsController(IDiscoverySourceService sources, IDiscoverySourceUsage usage) { _sources = sources; _usage = usage; }

    private static string Norm(string code) => code.Trim().ToUpperInvariant();

    /// <summary>Real request to the provider with the stored settings plus unsaved edits; reports the provider's error. Counts against the quota.</summary>
    [HttpPost("test")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<SourceTestResponse> Test(string code, [FromBody] TestDiscoverySourceRequest? req, CancellationToken ct) =>
        _sources.TestAsync(Norm(code), req ?? new TestDiscoverySourceRequest(null, null, null), ct);

    /// <summary>Requests, results, errors per Vietnam day for the last <paramref name="days"/> days, quota used today, last error.</summary>
    [HttpGet("stats")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<SourceUsageStats> Stats(string code, [FromQuery] int days = 30, CancellationToken ct = default) =>
        _usage.GetStatsAsync(Norm(code), days, ct);

    /// <summary>Request log (newest first).</summary>
    [HttpGet("logs")]
    [HasPermission(DiscoveryPermissions.Manage)]
    public Task<PagedResult<SourceRequestLogDto>> Logs(string code, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] bool errorsOnly = false, CancellationToken ct = default) =>
        _usage.ListLogsAsync(Norm(code), new PageRequest(page, pageSize), errorsOnly, ct);
}

/// <summary>FILE_IMPORT source: CSV / XLSX company lists imported into a discovery campaign.</summary>
[ApiController]
[Route("api/v1/discovery/imports")]
public sealed class DiscoveryImportsController : ControllerBase
{
    private readonly IDiscoveryFileImportService _svc;
    public DiscoveryImportsController(IDiscoveryFileImportService svc) => _svc = svc;

    private static void CheckFile(IFormFile? file)
    {
        if (file is null || file.Length == 0) throw ValidationException.For("file", "Please upload a .xlsx or .csv file.");
        if (file.Length > DiscoveryFileImportService.MaxFileBytes) throw ValidationException.For("file", "The file is larger than 10 MB.");
    }

    /// <summary>Headers, suggested / applied column mapping (<c>mapping</c> = JSON { field: columnIndex }), row validation and duplicates of the first rows.</summary>
    [HttpPost("preview")]
    [HasPermission(DiscoveryPermissions.Manage)]
    [RequestSizeLimit(DiscoveryFileImportService.MaxFileBytes + 1024 * 1024)]
    public async Task<ImportPreviewDto> Preview(IFormFile? file, [FromForm] string? mapping, CancellationToken ct)
    {
        CheckFile(file);
        await using var s = file!.OpenReadStream();
        return await _svc.PreviewAsync(s, file.FileName, mapping, ct);
    }

    /// <summary>Imports the valid rows into the campaign (results with source FILE_IMPORT); invalid rows are reported.</summary>
    [HttpPost]
    [HasPermission(DiscoveryPermissions.Manage)]
    [RequestSizeLimit(DiscoveryFileImportService.MaxFileBytes + 1024 * 1024)]
    public async Task<ImportBatchDto> Import(IFormFile? file, [FromForm] long? campaignId, [FromForm] string? mapping, [FromForm] bool enrichWebsite,
        CancellationToken ct)
    {
        CheckFile(file);
        if (campaignId is null or <= 0) throw ValidationException.For("campaignId", "Choose the campaign to import into.");
        await using var s = file!.OpenReadStream();
        return await _svc.ImportAsync(s, file.FileName, campaignId.Value, mapping, enrichWebsite, ct);
    }

    [HttpGet]
    [HasPermission(DiscoveryPermissions.View)]
    public Task<PagedResult<ImportBatchDto>> List([FromQuery] long? campaignId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        _svc.ListAsync(campaignId, new PageRequest(page, pageSize), ct);
}
