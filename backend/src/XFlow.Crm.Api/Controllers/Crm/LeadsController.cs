using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Crm;

namespace XFlow.Crm.Api.Controllers.Crm;

public sealed record CreateLeadRequest
{
    public string? FullName { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? JobTitle { get; init; }
    public string? CompanyName { get; init; }
    public string? TaxCode { get; init; }
    public string? Industry { get; init; }
    public string? CompanySize { get; init; }
    public int? EmployeeCount { get; init; }
    public string? Address { get; init; }
    public string? Province { get; init; }
    public string? Website { get; init; }
    public string? ProductLine { get; init; }
    public string? ProductCode { get; init; }
    public string? Needs { get; init; }
    public string? Message { get; init; }
    public decimal? Budget { get; init; }
    public string? RequestType { get; init; }
    public string? SourceChannel { get; init; }
    public string? SourceWebsite { get; init; }
    public string? UtmSource { get; init; }
    public string? UtmMedium { get; init; }
    public string? UtmCampaign { get; init; }
    public bool MarketingConsent { get; init; }
    public long? OwnerUserId { get; init; }
}

public sealed record AssignLeadRequest(long OwnerUserId);
public sealed record LeadStatusRequest(string Status, string? Reason);

[ApiController]
[Route("api/v1/leads")]
public sealed class LeadsController : ControllerBase
{
    private readonly LeadService _leads;
    private readonly ILeadIntakeService _intake;
    private readonly ICurrentUser _user;

    public LeadsController(LeadService leads, ILeadIntakeService intake, ICurrentUser user) { _leads = leads; _intake = intake; _user = user; }

    [HttpGet, HasPermission(Permissions.LeadsView)]
    public Task<PagedResult<LeadListItemDto>> List([FromQuery] string? status, [FromQuery] string? grade, [FromQuery] long? ownerUserId,
        [FromQuery] string? sourceWebsite, [FromQuery] string? productLine, [FromQuery] string? requestType, [FromQuery] DateTime? from,
        [FromQuery] DateTime? to, [FromQuery] string? qualification, [FromQuery] PageRequest page, CancellationToken ct) =>
        _leads.ListAsync(new LeadQuery(status, grade, ownerUserId, sourceWebsite, productLine, requestType, from, to, qualification), page, ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.LeadsView)]
    public Task<LeadDto> Get(long id, CancellationToken ct) => _leads.GetAsync(id, ct);

    /// <summary>Manual lead entry. Goes through the same intake pipeline as website leads (dedupe, scoring, assignment, task).</summary>
    [HttpPost, HasPermission(Permissions.LeadsCreate)]
    public async Task<ActionResult<LeadIntakeResult>> Create([FromBody] CreateLeadRequest r, CancellationToken ct)
    {
        var channel = Upper(r.SourceChannel) ?? "MANUAL";
        if (!CrmCodes.ManualSourceChannels.Contains(channel))
            throw ValidationException.For("sourceChannel", $"Manual leads accept source channel {string.Join(", ", CrmCodes.ManualSourceChannels)}.");
        // Users who cannot assign leads own the leads they enter; assigners may pick an owner or let round-robin decide.
        var owner = _user.Has(Permissions.LeadsAssign) ? r.OwnerUserId : _user.UserId;
        var result = await _intake.IntakeAsync(new LeadIntakeCommand
        {
            FullName = r.FullName, Phone = r.Phone, Email = r.Email, JobTitle = r.JobTitle, CompanyName = r.CompanyName, TaxCode = r.TaxCode,
            Industry = r.Industry, CompanySize = r.CompanySize, EmployeeCount = r.EmployeeCount, Address = r.Address, Province = r.Province,
            Website = r.Website, ProductLine = r.ProductLine, ProductCode = r.ProductCode, Needs = r.Needs, Message = r.Message, Budget = r.Budget,
            RequestType = Upper(r.RequestType) ?? RequestTypes.Manual, SourceChannel = channel, SourceWebsite = r.SourceWebsite,
            UtmSource = r.UtmSource, UtmMedium = r.UtmMedium, UtmCampaign = r.UtmCampaign, MarketingConsent = r.MarketingConsent, OwnerUserId = owner
        }, ct);
        return CreatedAtAction(nameof(Get), new { id = result.LeadId }, result);
    }

    private static string? Upper(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();

    [HttpPut("{id:long}"), HasPermission(Permissions.LeadsUpdate)]
    public Task<LeadDto> Update(long id, [FromBody] LeadUpdateInput input, CancellationToken ct) => _leads.UpdateAsync(id, input, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.LeadsDelete)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _leads.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:long}/assign"), HasPermission(Permissions.LeadsAssign)]
    public Task<LeadDto> Assign(long id, [FromBody] AssignLeadRequest r, CancellationToken ct) => _leads.AssignAsync(id, r.OwnerUserId, ct);

    [HttpPost("{id:long}/status"), HasPermission(Permissions.LeadsUpdate)]
    public Task<LeadDto> Status(long id, [FromBody] LeadStatusRequest r, CancellationToken ct) => _leads.ChangeStatusAsync(id, r.Status, r.Reason, ct);

    [HttpPost("{id:long}/rescore"), HasPermission(Permissions.LeadsUpdate)]
    public Task<LeadDto> Rescore(long id, CancellationToken ct) => _leads.RescoreAsync(id, ct);

    [HttpGet("{id:long}/duplicates"), HasPermission(Permissions.LeadsView)]
    public Task<IReadOnlyList<LeadListItemDto>> Duplicates(long id, CancellationToken ct) => _leads.DuplicatesAsync(id, ct);

    [HttpPost("{id:long}/convert"), HasPermission(Permissions.LeadsConvert)]
    public Task<LeadConvertResult> Convert(long id, [FromBody] LeadConvertInput input, CancellationToken ct) => _leads.ConvertAsync(id, input, ct);

    [HttpPost("import"), HasPermission(Permissions.LeadsImport)]
    [RequestSizeLimit(LeadImportService.MaxFileBytes + 64 * 1024)]
    public async Task<LeadImportResult> Import(IFormFile? file, [FromForm] long? ownerUserId, [FromServices] LeadImportService import, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw ValidationException.For("file", "Please upload a .xlsx or .csv file.");
        if (file.Length > LeadImportService.MaxFileBytes) throw ValidationException.For("file", "The file is larger than 10 MB.");
        if (ownerUserId is not null && !_user.Has(Permissions.LeadsAssign)) throw new ForbiddenException("You cannot choose the owner of imported leads.");
        await using var s = file.OpenReadStream();
        return await import.ImportAsync(s, file.FileName, ownerUserId, ct);
    }

    [HttpGet("import-template"), HasPermission(Permissions.LeadsImport)]
    public IActionResult ImportTemplate() =>
        File(LeadImportService.BuildTemplate(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "mau-nhap-lead.xlsx");
}
