namespace XFlow.Crm.Api.Modules;

/// <summary>HTTP pipeline hooks for the Integration module (middleware, rate limiting). Owned by the Integration module team.</summary>
public static class IntegrationPipeline
{
    public static WebApplication UseIntegrationModule(this WebApplication app)
    {
        return app;
    }
}
