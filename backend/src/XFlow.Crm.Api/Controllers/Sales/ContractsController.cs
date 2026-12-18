using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

[ApiController]
[Route("api/v1/contracts")]
public sealed class ContractsController : ControllerBase
{
    private readonly IContractService _svc;
    public ContractsController(IContractService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ContractsView)]
    public Task<PagedResult<ContractDto>> List([FromQuery] string? status, [FromQuery] long? customerId, [FromQuery] long? ownerUserId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _svc.ListAsync(new ContractQuery(status, customerId, ownerUserId), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.ContractsView)]
    public Task<ContractDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpPost("from-quotation"), HasPermission(Permissions.ContractsCreate)]
    public async Task<ActionResult<ContractDto>> CreateFromQuotation([FromBody] CreateContractRequest body, CancellationToken ct)
    {
        var dto = await _svc.CreateFromQuotationAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractDto> Update(long id, [FromBody] UpdateContractRequest body, CancellationToken ct) => _svc.UpdateAsync(id, body, ct);

    [HttpPut("{id:long}/payment-schedule"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractDto> ReplaceSchedule(long id, [FromBody] List<InstallmentRequest> body, CancellationToken ct) => _svc.ReplaceScheduleAsync(id, body, ct);

    [HttpPost("{id:long}/submit"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractDto> Submit(long id, CancellationToken ct) => _svc.SubmitAsync(id, ct);

    [HttpPost("{id:long}/approve"), HasPermission(Permissions.ContractsApprove)]
    public Task<ContractDto> Approve(long id, CancellationToken ct) => _svc.ApproveAsync(id, ct);

    [HttpPost("{id:long}/sign"), HasPermission(Permissions.ContractsSign)]
    public Task<ContractDto> Sign(long id, [FromBody] SignContractRequest body, CancellationToken ct) => _svc.SignAsync(id, body, ct);

    [HttpPost("{id:long}/status"), HasPermission(Permissions.ContractsUpdate)]
    public Task<ContractDto> ChangeStatus(long id, [FromBody] ContractStatusRequest body, CancellationToken ct) => _svc.ChangeStatusAsync(id, body, ct);

    [HttpPost("{id:long}/renewal-quotation"), HasPermission(Permissions.QuotationsCreate)]
    public Task<QuotationDto> RenewalQuotation(long id, [FromBody] RenewalQuotationRequest body, CancellationToken ct) => _svc.CreateRenewalQuotationAsync(id, body, ct);

    [HttpGet("esign/status"), HasPermission(Permissions.ContractsView)]
    public ESignStatusDto ESignStatus() => _svc.GetESignStatus();

    /// <summary>Sends the final contract document (PDF) to the configured eContract provider. multipart: file, signers (JSON array).</summary>
    [HttpPost("{id:long}/esign"), HasPermission(Permissions.ContractsSign)]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<ContractDto> ESign(long id, IFormFile? file, [FromForm] string? signers, CancellationToken ct)
    {
        if (!_svc.GetESignStatus().Configured)
            throw new BusinessRuleException("esign_not_configured", "No electronic signature (eContract) provider is configured.");
        if (file is null || file.Length == 0) throw ValidationException.For("file", "The contract document is required.");
        List<ESignSigner>? list;
        try { list = JsonSerializer.Deserialize<List<ESignSigner>>(signers ?? "[]", new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { throw ValidationException.For("signers", "signers must be a JSON array."); }
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        return await _svc.RequestESignatureAsync(id, ms.ToArray(), Path.GetFileName(file.FileName), list ?? new List<ESignSigner>(), ct);
    }
}
