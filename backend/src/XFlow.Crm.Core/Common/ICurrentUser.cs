namespace XFlow.Crm.Core.Common;

public enum DataScope { Own = 0, Department = 1, All = 2, Customer = -1 }

/// <summary>The authenticated principal executing the current operation (user, integration or system).</summary>
public interface ICurrentUser
{
    long? UserId { get; }
    string? DisplayName { get; }
    string ActorType { get; }               // USER, INTEGRATION, SYSTEM, AUTOMATION
    bool IsAuthenticated { get; }
    long? DepartmentId { get; }
    long? CustomerId { get; }               // set for customer-portal users
    DataScope DataScope { get; }
    IReadOnlySet<string> Permissions { get; }
    string? IpAddress { get; }
    string? CorrelationId { get; }
    bool Has(string permission) => Permissions.Contains(permission);
}

public sealed class SystemUser : ICurrentUser
{
    public SystemUser(string actorType = "SYSTEM", string? name = "system") { ActorType = actorType; DisplayName = name; }
    public long? UserId => null;
    public string? DisplayName { get; }
    public string ActorType { get; }
    public bool IsAuthenticated => true;
    public long? DepartmentId => null;
    public long? CustomerId => null;
    public DataScope DataScope => DataScope.All;
    public IReadOnlySet<string> Permissions { get; } = new HashSet<string>(new[] { "*" });
    public string? IpAddress => null;
    public string? CorrelationId => null;
}
