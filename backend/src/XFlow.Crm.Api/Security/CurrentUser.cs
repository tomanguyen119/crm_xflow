using System.Security.Claims;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Api.Security;

public static class CrmClaims
{
    public const string Permission = "perm", DataScope = "scope", Department = "dept", Customer = "cust", UserType = "utype", Stamp = "stamp";
}

/// <summary>Reads the principal from the HTTP context. Integration requests set ActorType=INTEGRATION via HttpContext.Items.</summary>
public sealed class HttpCurrentUser : ICurrentUser
{
    public const string IntegrationAppItem = "xflow.integration.app";
    private readonly IHttpContextAccessor _http;
    private IReadOnlySet<string>? _perms;
    public HttpCurrentUser(IHttpContextAccessor http) => _http = http;

    private ClaimsPrincipal? P => _http.HttpContext?.User;
    private string? Claim(string t) => P?.FindFirst(t)?.Value;

    public long? UserId => long.TryParse(Claim(ClaimTypes.NameIdentifier) ?? Claim("sub"), out var id) ? id : null;
    public string? DisplayName => IntegrationApp ?? Claim(ClaimTypes.Name) ?? Claim("name");
    public string ActorType => IntegrationApp is not null ? "INTEGRATION" : IsAuthenticated ? "USER" : "ANONYMOUS";
    public bool IsAuthenticated => P?.Identity?.IsAuthenticated == true || IntegrationApp is not null;
    public long? DepartmentId => long.TryParse(Claim(CrmClaims.Department), out var d) ? d : null;
    public long? CustomerId => long.TryParse(Claim(CrmClaims.Customer), out var c) ? c : null;
    public DataScope DataScope => IntegrationApp is not null ? DataScope.All : Enum.TryParse<DataScope>(Claim(CrmClaims.DataScope), true, out var s) ? s : DataScope.Own;
    public IReadOnlySet<string> Permissions => _perms ??= (P?.FindAll(CrmClaims.Permission).Select(c => c.Value) ?? Array.Empty<string>()).ToHashSet();
    public string? IpAddress => _http.HttpContext?.Connection.RemoteIpAddress?.ToString();
    public string? CorrelationId => _http.HttpContext?.TraceIdentifier;
    private string? IntegrationApp => _http.HttpContext?.Items[IntegrationAppItem] as string;
}
