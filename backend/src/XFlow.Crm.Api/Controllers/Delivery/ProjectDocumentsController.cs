using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Delivery;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Api.Controllers.Delivery;

/// <summary>
/// Project documents (staff): files of a project classified by fixed document type and project phase, version history and
/// sharing with the customer portal. Project access rules apply (ALL scope, PM or member); classifying, uploading and sharing
/// need projects.manage or being the project's PM. Only CLEAN (virus-scanned) files can be shared. Downloads use /api/v1/files/{id}/download.
/// </summary>
[ApiController]
[Route("api/v1/projects/{projectId:long}/documents")]
public sealed class ProjectDocumentsController : ControllerBase
{
    private readonly ProjectDocumentService _docs;
    private readonly FileService _files;
    public ProjectDocumentsController(ProjectDocumentService docs, FileService files) { _docs = docs; _files = files; }

    [HttpGet, HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<ProjectDocumentDto>> List(long projectId, [FromQuery] long? phaseId, [FromQuery] string? docType,
        [FromQuery] bool unclassified = false, [FromQuery] long? folderId = null, CancellationToken ct = default) =>
        _docs.ListAsync(projectId, new ProjectDocumentQuery(phaseId, docType, unclassified, folderId), ct);

    /// <summary>multipart/form-data: file, docType, phaseId?, folderId?, title?, previousFileId? (new version of an existing document).</summary>
    [HttpPost, HasPermission(ProjectPermissions.View)]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
    [DisableRequestSizeLimit]
    public async Task<ActionResult<ProjectDocumentDto>> Upload(long projectId, CancellationToken ct)
    {
        var limit = _files.MaxUploadBytes + 1024 * 1024; // allow for multipart overhead
        var sizeFeature = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = limit;
        if (Request.ContentLength > limit) throw ValidationException.For("file", "Tệp vượt quá giới hạn / File exceeds the maximum upload size.");
        if (!Request.HasFormContentType) throw ValidationException.For("file", "Yêu cầu phải là multipart/form-data / multipart/form-data expected.");
        var form = await Request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = limit }, ct);
        var file = form.Files.GetFile("file") ?? throw ValidationException.For("file", "Thiếu tệp / The 'file' field is required.");
        var dto = await _docs.UploadAsync(projectId, new ProjectDocumentUpload(file.FileName, file.ContentType, file.Length, file.OpenReadStream,
            form["docType"].ToString(), OptionalId(form["phaseId"], "phaseId"), form["title"].ToString(), OptionalId(form["previousFileId"], "previousFileId"),
            OptionalId(form["folderId"], "folderId")), ct);
        return StatusCode(StatusCodes.Status201Created, dto);
    }

    private static long? OptionalId(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return long.TryParse(value, out var id) && id > 0 ? id : throw ValidationException.For(field, $"{field} không hợp lệ / Invalid {field}.");
    }

    [HttpPut("{fileId:long}"), HasPermission(ProjectPermissions.View)]
    public Task<ProjectDocumentDto> Classify(long projectId, long fileId, [FromBody] ClassifyDocumentRequest body, CancellationToken ct) =>
        _docs.ClassifyAsync(projectId, fileId, body, ct);

    [HttpPost("{fileId:long}/share"), HasPermission(ProjectPermissions.View)]
    public Task<ProjectDocumentDto> Share(long projectId, long fileId, [FromBody] ShareDocumentRequest body, CancellationToken ct) =>
        _docs.ShareAsync(projectId, fileId, body.Shared, body.RowVersion, ct);

    [HttpGet("{fileId:long}/versions"), HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<ProjectDocumentDto>> Versions(long projectId, long fileId, CancellationToken ct) => _docs.VersionsAsync(projectId, fileId, ct);

    /// <summary>Restricts the document (every version) to project roles / members; empty lists lift the restriction. PM or projects.manage.</summary>
    [HttpPut("{fileId:long}/access"), HasPermission(ProjectPermissions.View)]
    public Task<ProjectDocumentDto> SetAccess(long projectId, long fileId, [FromBody] DocumentAccessRequest body, CancellationToken ct) =>
        _docs.SetAccessAsync(projectId, fileId, body, ct);
}

/// <summary>Custom document folders of a project (tree, max depth 3). Listing: project access; changes: PM or projects.manage.</summary>
[ApiController]
[Route("api/v1/projects/{projectId:long}/document-folders")]
public sealed class ProjectDocumentFoldersController : ControllerBase
{
    private readonly ProjectDocumentService _docs;
    public ProjectDocumentFoldersController(ProjectDocumentService docs) => _docs = docs;

    [HttpGet, HasPermission(ProjectPermissions.View)]
    public Task<IReadOnlyList<ProjectFolderDto>> List(long projectId, CancellationToken ct) => _docs.ListFoldersAsync(projectId, ct);

    [HttpPost, HasPermission(ProjectPermissions.View)]
    public async Task<ActionResult<ProjectFolderDto>> Create(long projectId, [FromBody] FolderRequest body, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await _docs.CreateFolderAsync(projectId, body, ct));

    [HttpPut("{folderId:long}"), HasPermission(ProjectPermissions.View)]
    public async Task<IActionResult> Update(long projectId, long folderId, [FromBody] FolderRequest body, CancellationToken ct)
    { await _docs.UpdateFolderAsync(projectId, folderId, body, ct); return NoContent(); }

    [HttpDelete("{folderId:long}"), HasPermission(ProjectPermissions.View)]
    public async Task<IActionResult> Delete(long projectId, long folderId, CancellationToken ct)
    { await _docs.DeleteFolderAsync(projectId, folderId, ct); return NoContent(); }
}

/// <summary>Customer portal: documents the project team shared with the customer (CLEAN files of the customer's own project only).</summary>
[ApiController]
[Route("api/v1/portal/projects/{projectId:long}/documents")]
public sealed class PortalProjectDocumentsController : ControllerBase
{
    private readonly ProjectDocumentService _docs;
    private readonly PortalService _portal;
    public PortalProjectDocumentsController(ProjectDocumentService docs, PortalService portal) { _docs = docs; _portal = portal; }

    [HttpGet, HasPermission(ProjectPermissions.PortalAccess)]
    public Task<IReadOnlyList<PortalDocumentDto>> List(long projectId, CancellationToken ct)
    { _portal.RequireCustomer(); return _docs.ListForCustomerAsync(projectId, ct); }
}
