using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

/// <summary>
/// File attachments. Authorization is entity-dependent (e.g. LEAD → leads.view / leads.update) and is enforced by FileService,
/// including data scope for staff and customer ownership + IsCustomerVisible for portal users.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/files")]
public sealed class FilesController : ControllerBase
{
    private readonly FileService _files;
    public FilesController(FileService files) => _files = files;

    [HttpPost]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
    [DisableRequestSizeLimit]
    public async Task<ActionResult<FileDto>> Upload(CancellationToken ct)
    {
        var limit = _files.MaxUploadBytes + 1024 * 1024; // allow for multipart overhead
        var sizeFeature = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = limit;
        if (Request.ContentLength > limit)
            throw ValidationException.For("file", $"Tệp vượt quá giới hạn / File exceeds the maximum upload size.");
        if (!Request.HasFormContentType) throw ValidationException.For("file", "Yêu cầu phải là multipart/form-data / multipart/form-data expected.");

        var form = await Request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = limit }, ct);
        var file = form.Files.GetFile("file") ?? throw ValidationException.For("file", "Thiếu tệp / The 'file' field is required.");
        if (!long.TryParse(form["entityId"], out var entityId)) throw ValidationException.For("entityId", "entityId là bắt buộc / entityId is required.");
        long? previousFileId = null;
        if (!string.IsNullOrWhiteSpace(form["previousFileId"]))
        {
            if (!long.TryParse(form["previousFileId"], out var prev)) throw ValidationException.For("previousFileId", "previousFileId không hợp lệ.");
            previousFileId = prev;
        }
        var visible = bool.TryParse(form["isCustomerVisible"], out var v) && v;

        var dto = await _files.UploadAsync(new FileUploadCommand(form["entityType"].ToString(), entityId, form["category"].ToString(), file.FileName,
            file.ContentType, file.Length, file.OpenReadStream, previousFileId, visible), ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpGet]
    public Task<IReadOnlyList<FileDto>> List([FromQuery] string? entityType, [FromQuery] long entityId, [FromQuery] bool includeAllVersions = false,
        CancellationToken ct = default) => _files.ListAsync(entityType, entityId, includeAllVersions, ct);

    [HttpGet("{id:long}")]
    public Task<FileDto> Get(long id, CancellationToken ct) => _files.GetAsync(id, ct);

    [HttpGet("{id:long}/download")]
    public async Task<IActionResult> Download(long id, CancellationToken ct)
    {
        var d = await _files.DownloadAsync(id, ct);
        return File(d.Content, d.ContentType, d.FileName);
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await _files.DeleteAsync(id, ct);
        return NoContent();
    }
}
