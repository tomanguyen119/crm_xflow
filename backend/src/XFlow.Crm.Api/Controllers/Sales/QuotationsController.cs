using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

[ApiController]
[Route("api/v1/quotations")]
public sealed class QuotationsController : ControllerBase
{
    private readonly IQuotationService _svc;
    public QuotationsController(IQuotationService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.QuotationsView)]
    public Task<PagedResult<QuotationDto>> List([FromQuery] string? status, [FromQuery] long? customerId, [FromQuery] long? opportunityId,
        [FromQuery] string? quotationType, [FromQuery] long? ownerUserId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _svc.ListAsync(new QuotationQuery(status, customerId, opportunityId, quotationType, ownerUserId), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.QuotationsView)]
    public Task<QuotationDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost, HasPermission(Permissions.QuotationsCreate)]
    public async Task<ActionResult<QuotationDto>> Create([FromBody] QuotationRequest body, CancellationToken ct)
    {
        var dto = await _svc.CreateAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.QuotationsUpdate)]
    public Task<QuotationDto> Update(long id, [FromBody] QuotationRequest body, CancellationToken ct) => _svc.UpdateAsync(id, body, ct);

    [HttpPost("{id:long}/submit"), HasPermission(Permissions.QuotationsUpdate)]
    public Task<QuotationDto> Submit(long id, CancellationToken ct) => _svc.SubmitAsync(id, ct);

    [HttpPost("{id:long}/approve"), HasPermission(Permissions.QuotationsApprove)]
    public Task<QuotationDto> Approve(long id, [FromBody] NoteRequest? body, CancellationToken ct) => _svc.ApproveAsync(id, body?.Note, ct);

    [HttpPost("{id:long}/reject"), HasPermission(Permissions.QuotationsApprove)]
    public Task<QuotationDto> Reject(long id, [FromBody] NoteRequest body, CancellationToken ct) => _svc.RejectAsync(id, body.Note, ct);

    [HttpPost("{id:long}/send"), HasPermission(Permissions.QuotationsSend)]
    public Task<QuotationDto> Send(long id, CancellationToken ct) => _svc.SendAsync(id, ct);

    [HttpPost("{id:long}/accept"), HasPermission(Permissions.QuotationsUpdate)]
    public Task<QuotationDto> Accept(long id, CancellationToken ct) => _svc.AcceptAsync(id, ct);

    [HttpPost("{id:long}/decline"), HasPermission(Permissions.QuotationsUpdate)]
    public Task<QuotationDto> Decline(long id, [FromBody] NoteRequest? body, CancellationToken ct) => _svc.DeclineAsync(id, body?.Note, ct);

    [HttpPost("{id:long}/new-version"), HasPermission(Permissions.QuotationsCreate)]
    public Task<QuotationDto> NewVersion(long id, CancellationToken ct) => _svc.NewVersionAsync(id, ct);

    [HttpGet("{id:long}/pdf"), HasPermission(Permissions.QuotationsView)]
    public async Task<IActionResult> Pdf(long id, [FromQuery] string? lang, CancellationToken ct)
    {
        var language = lang ?? User.FindFirst("lang")?.Value ?? "vi";
        var (content, fileName) = await _svc.RenderPdfAsync(id, language, ct);
        return File(content, "application/pdf", fileName);
    }
}
