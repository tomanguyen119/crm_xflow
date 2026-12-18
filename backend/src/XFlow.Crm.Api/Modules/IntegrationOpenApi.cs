using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace XFlow.Crm.Api.Modules;

/// <summary>
/// OpenAPI grouping of the Integration Hub: tag names used by its controllers, tag descriptions and an "x-tagGroups"
/// extension (ReDoc / Scalar) that groups the public website API, its administration and trials / licences.
/// </summary>
public sealed class IntegrationOpenApi : IDocumentFilter
{
    public const string PublicTag = "Integration · Public website API";
    public const string AdminTag = "Integration · Administration";
    public const string TrialsTag = "Integration · Trials";
    public const string LicensesTag = "Integration · Licence activations";
    public const string GroupName = "Integration Hub";

    private static readonly (string Name, string Description)[] Tags =
    {
        (PublicTag, "Called by the product websites / partners with X-Api-Key + HMAC signature (see docs/INTEGRATION_GUIDE.md). Each endpoint requires a scope."),
        (AdminTag, "Client application registration, API keys, webhook subscriptions and request / delivery logs (integration.manage)."),
        (TrialsTag, "Product trials created by website trial requests or by staff."),
        (LicensesTag, "Activation keys of signed contracts, activated by the websites on a domain / instance."),
    };

    public void Apply(OpenApiDocument doc, DocumentFilterContext context)
    {
        doc.Tags ??= new List<OpenApiTag>();
        foreach (var (name, description) in Tags)
        {
            var tag = doc.Tags.FirstOrDefault(t => t.Name == name);
            if (tag is null) doc.Tags.Add(new OpenApiTag { Name = name, Description = description });
            else tag.Description = description;
        }
        var groups = new OpenApiArray
        {
            new OpenApiObject
            {
                ["name"] = new OpenApiString(GroupName),
                ["tags"] = new OpenApiArray { new OpenApiString(PublicTag), new OpenApiString(AdminTag), new OpenApiString(TrialsTag), new OpenApiString(LicensesTag) },
            },
        };
        doc.Extensions["x-tagGroups"] = groups;
    }
}
