using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Api.Controllers.Sales;

[ApiController]
[Route("api/v1/products")]
public sealed class ProductsController : ControllerBase
{
    private readonly IProductCatalogService _svc;
    public ProductsController(IProductCatalogService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ProductsView)]
    public Task<PagedResult<ProductDto>> List([FromQuery] string? productLine, [FromQuery] bool? isActive, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = false, CancellationToken ct = default) =>
        _svc.ListProductsAsync(new ProductQuery(productLine, isActive), new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.ProductsView)]
    public Task<ProductDto> Get(long id, CancellationToken ct) => _svc.GetProductAsync(id, ct);

    [HttpPost, HasPermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductDto>> Create([FromBody] ProductRequest body, CancellationToken ct)
    {
        var dto = await _svc.CreateProductAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.ProductsManage)]
    public Task<ProductDto> Update(long id, [FromBody] ProductRequest body, CancellationToken ct) => _svc.UpdateProductAsync(id, body, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteProductAsync(id, ct); return NoContent(); }

    [HttpPost("{id:long}/modules"), HasPermission(Permissions.ProductsManage)]
    public Task<ProductModuleDto> AddModule(long id, [FromBody] ProductModuleRequest body, CancellationToken ct) => _svc.AddModuleAsync(id, body, ct);
}

[ApiController]
[Route("api/v1/product-modules")]
public sealed class ProductModulesController : ControllerBase
{
    private readonly IProductCatalogService _svc;
    public ProductModulesController(IProductCatalogService svc) => _svc = svc;

    [HttpPut("{id:long}"), HasPermission(Permissions.ProductsManage)]
    public Task<ProductModuleDto> Update(long id, [FromBody] ProductModuleRequest body, CancellationToken ct) => _svc.UpdateModuleAsync(id, body, ct);

    [HttpDelete("{id:long}"), HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) { await _svc.DeleteModuleAsync(id, ct); return NoContent(); }
}

[ApiController]
[Route("api/v1/price-lists")]
public sealed class PriceListsController : ControllerBase
{
    private readonly IProductCatalogService _svc;
    public PriceListsController(IProductCatalogService svc) => _svc = svc;

    [HttpGet, HasPermission(Permissions.ProductsView)]
    public Task<PagedResult<PriceListDto>> List([FromQuery] bool? isActive, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, [FromQuery] string? sortBy = null, [FromQuery] bool sortDesc = true, CancellationToken ct = default) =>
        _svc.ListPriceListsAsync(isActive, new PageRequest(page, pageSize, search, sortBy, sortDesc), ct);

    [HttpGet("{id:long}"), HasPermission(Permissions.ProductsView)]
    public Task<PriceListDto> Get(long id, CancellationToken ct) => _svc.GetPriceListAsync(id, ct);

    /// <summary>Active unit price for a product/module/item type on a date (default today) in a currency (default VND).</summary>
    [HttpGet("lookup"), HasPermission(Permissions.ProductsView)]
    public Task<PriceLookupResult> Lookup([FromQuery] long productId, [FromQuery] long? moduleId, [FromQuery] string itemType = "LICENSE",
        [FromQuery] string? currency = null, [FromQuery] DateTime? date = null, CancellationToken ct = default) =>
        _svc.LookupPriceAsync(productId, moduleId, itemType, currency, date, ct);

    [HttpPost, HasPermission(Permissions.ProductsManage)]
    public async Task<ActionResult<PriceListDto>> Create([FromBody] PriceListRequest body, CancellationToken ct)
    {
        var dto = await _svc.CreatePriceListAsync(body, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:long}"), HasPermission(Permissions.ProductsManage)]
    public Task<PriceListDto> Update(long id, [FromBody] PriceListRequest body, CancellationToken ct) => _svc.UpdatePriceListAsync(id, body, ct);

    [HttpPut("{id:long}/items"), HasPermission(Permissions.ProductsManage)]
    public Task<PriceListDto> ReplaceItems(long id, [FromBody] List<PriceListItemRequest> items, CancellationToken ct) => _svc.ReplaceItemsAsync(id, items, ct);
}
