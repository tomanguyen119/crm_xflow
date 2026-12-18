using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>
/// Per-scope override of <see cref="ICurrentUser"/>. Background workers create a DI scope, set <see cref="Actor"/> to an
/// AUTOMATION/SYSTEM principal and only then resolve services, so audit rows and outbox events are attributed correctly.
/// </summary>
public sealed class ActorOverride
{
    public ICurrentUser? Actor { get; set; }
}

public static class ActorScope
{
    public static readonly ICurrentUser Automation = new SystemUser("AUTOMATION", "automation");
    public static readonly ICurrentUser Scheduler = new SystemUser("SYSTEM", "scheduler");

    /// <summary>Creates a DI scope whose ICurrentUser is the given background actor.</summary>
    public static AsyncServiceScope Create(IServiceProvider root, ICurrentUser actor)
    {
        var scope = root.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ActorOverride>().Actor = actor;
        return scope;
    }

    /// <summary>
    /// Decorates the host's ICurrentUser registration: when a scope has an ActorOverride, it wins; otherwise the original
    /// implementation (HTTP user) is used. Must be called after the host registered ICurrentUser.
    /// </summary>
    public static IServiceCollection AddActorOverride(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(OverridableCurrentUserMarker))) return services; // already decorated
        services.AddScoped<ActorOverride>();
        var original = services.LastOrDefault(d => d.ServiceType == typeof(ICurrentUser));
        if (original is null)
        {
            services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ActorOverride>().Actor ?? new SystemUser());
            services.AddSingleton<OverridableCurrentUserMarker>();
            return services;
        }
        services.Remove(original);
        Func<IServiceProvider, ICurrentUser> inner = original switch
        {
            { ImplementationType: { } t } => sp => (ICurrentUser)ActivatorUtilities.GetServiceOrCreateInstance(sp, t),
            { ImplementationFactory: { } f } => sp => (ICurrentUser)f(sp),
            { ImplementationInstance: ICurrentUser i } => _ => i,
            _ => _ => new SystemUser()
        };
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ActorOverride>().Actor ?? inner(sp));
        services.AddSingleton<OverridableCurrentUserMarker>();
        return services;
    }

    private sealed class OverridableCurrentUserMarker { }
}
