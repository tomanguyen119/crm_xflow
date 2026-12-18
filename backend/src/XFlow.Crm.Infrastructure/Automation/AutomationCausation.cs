using System.Data;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>
/// Per-scope causation of events published by module services that a workflow action calls (quotation, contract, ticket ...).
/// Those services publish with depth 0; inside an action scope every event they publish gets at least the execution's depth + 1
/// and its correlation id, so the engine's infinite-loop guard (<c>MaxCausationDepth</c>) also covers events raised by services.
/// </summary>
public sealed class CausationOverride
{
    public int? MinDepth { get; set; }
    public string? CorrelationId { get; set; }
}

internal sealed class CausationEventPublisher : IEventPublisher
{
    private readonly IEventPublisher _inner;
    private readonly CausationOverride _override;
    public CausationEventPublisher(IEventPublisher inner, CausationOverride @override) { _inner = inner; _override = @override; }

    public Task<long> PublishAsync(IDbConnection conn, IDbTransaction? tx, DomainEventMessage e, CancellationToken ct = default)
    {
        if (_override.MinDepth is { } d && e.CausationDepth < d)
            e = e with { CausationDepth = d, CorrelationId = e.CorrelationId ?? _override.CorrelationId };
        return _inner.PublishAsync(conn, tx, e, ct);
    }
}

public static class CausationRegistration
{
    /// <summary>Decorates the host's IEventPublisher with <see cref="CausationEventPublisher"/> (must run after it was registered).</summary>
    public static IServiceCollection AddCausationOverride(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(CausationOverride))) return services;
        services.AddScoped<CausationOverride>();
        var original = services.LastOrDefault(d => d.ServiceType == typeof(IEventPublisher));
        if (original is null) return services;
        services.Remove(original);
        Func<IServiceProvider, IEventPublisher> inner = original switch
        {
            { ImplementationType: { } t } => sp => (IEventPublisher)ActivatorUtilities.GetServiceOrCreateInstance(sp, t),
            { ImplementationFactory: { } f } => sp => (IEventPublisher)f(sp),
            { ImplementationInstance: IEventPublisher i } => _ => i,
            _ => throw new InvalidOperationException("Unsupported IEventPublisher registration")
        };
        services.Add(new ServiceDescriptor(typeof(IEventPublisher),
            sp => new CausationEventPublisher(inner(sp), sp.GetRequiredService<CausationOverride>()), original.Lifetime));
        return services;
    }
}
