namespace XFlow.Crm.Core.Common;

/// <summary>Base class for expected business errors. Mapped to HTTP problem responses by the API.</summary>
public abstract class AppException : Exception
{
    protected AppException(string code, string message) : base(message) => Code = code;
    public string Code { get; }
}

public sealed class NotFoundException : AppException
{
    public NotFoundException(string entity, object id) : base("not_found", $"{entity} '{id}' was not found.") { }
}

public sealed class ValidationException : AppException
{
    public ValidationException(string message, IDictionary<string, string[]>? errors = null)
        : base("validation_failed", message) => Errors = errors ?? new Dictionary<string, string[]>();
    public IDictionary<string, string[]> Errors { get; }

    public static ValidationException For(string field, string message) =>
        new(message, new Dictionary<string, string[]> { [field] = new[] { message } });
}

public sealed class ConflictException : AppException
{
    public ConflictException(string message) : base("conflict", message) { }
}

public sealed class ForbiddenException : AppException
{
    public ForbiddenException(string message = "You do not have permission to perform this action.") : base("forbidden", message) { }
    /// <summary>403 with a specific stable code (e.g. target_has_more_permissions) so clients can explain the refusal.</summary>
    public ForbiddenException(string code, string message) : base(code, message) { }
}

public sealed class BusinessRuleException : AppException
{
    public BusinessRuleException(string code, string message) : base(code, message) { }
}
