using Microsoft.AspNetCore.Mvc;
using XFlow.Crm.Api.Security;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Identity;

namespace XFlow.Crm.Api.Controllers.Identity;

[ApiController]
[Route("api/v1/audit-logs")]
public sealed class AuditLogsController : ControllerBase
{
    private readonly AuditLogQueryService _audit;
    public AuditLogsController(AuditLogQueryService audit) => _audit = audit;

    [HttpGet]
    [HasPermission(Permissions.AuditView)]
    public Task<PagedResult<AuditLogDto>> List([FromQuery] string? entityType, [FromQuery] long? entityId, [FromQuery] long? userId,
        [FromQuery] string? action, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        _audit.ListAsync(new AuditLogQuery(page, pageSize, entityType, entityId, userId, action, from, to, search), ct);
}
