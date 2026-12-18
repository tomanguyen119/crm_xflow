using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

/// <summary>Product packages / editions (a versioned set of modules + user tier + list price + maintenance %).</summary>
[ApiController]
[Route("api/v1/product-packages")]
public sealed class ProductPackagesController : ControllerBase
{
    private readonly ProductPackageService _svc;
    public ProductPackagesController(ProductPackageService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ProductsView)]
    public Task<PagedResult<ProductPackageDto>> List([FromQuery] long? productId, [FromQuery] bool? isActive, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = false, CancellationToken ct = default) =>
        _svc.ListAsync(productId, isActive, new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.ProductsView)]
    public Task<ProductPackageDto> Get(long id, CancellationToken ct) => _svc.GetAsync(id, ct);

    [HttpGet("{id:long}/versions/{versionNo:int}"), HasPermission(Permissions.ProductsView)]
    public Task<ProductPackageVersionDto> GetVersion(long id, int versionNo, CancellationToken ct) => _svc.GetVersionAsync(id, versionNo, ct);

    [HttpPost, HasPermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductPackageDto>> Create([FromBody] ProductPackageRequest body, CancellationToken ct)
    {
        var dto = await _svc.CreateAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.ProductsManage)]
    public Task<ProductPackageDto> Update(long id, [FromBody] ProductPackageRequest body, CancellationToken ct) => _svc.UpdateAsync(id, body, ct);

    [HttpPost("{id:long}/active"), HasPermission(Permissions.ProductsManage)]
    public Task<ProductPackageDto> SetActive(long id, [FromBody] ProductPackageActiveRequest body, CancellationToken ct) => _svc.SetActiveAsync(id, body, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteAsync(id, ct); return NoContent(); }
}
