namespace XFlow.Crm.Api.Modules;

/// <summary>HTTP pipeline hooks for the Identity module (middleware, rate limiting). Owned by the Identity module team.</summary>
public static class IdentityPipeline
{
    public static WebApplication UseIdentityModule(this WebApplication app)
    {
        // Applies endpoint policies declared with [EnableRateLimiting] (e.g. "login").
        // NOTE: must be called once per pipeline; if other modules need rate limiting, move this call to Program.cs.
        app.UseRateLimiter();
        return app;
    }
}
