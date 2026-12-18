namespace XFlow.Crm.Api.Modules;

/// <summary>HTTP pipeline hooks for the Identity module (middleware, rate limiting). Owned by the Identity module team.</summary>
public static class IdentityPipeline
{
    public static WebApplication UseIdentityModule(this WebApplication app)
    {
        return app;
    }
}
