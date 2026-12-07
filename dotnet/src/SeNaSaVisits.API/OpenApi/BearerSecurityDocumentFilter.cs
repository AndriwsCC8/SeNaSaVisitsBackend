using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace SeNaSaVisits.API.OpenApi;

internal sealed class BearerSecurityDocumentFilter : IDocumentFilter
{
    internal const string SchemeId = "HTTPBearer";

    public void Apply(OpenApiDocument document, DocumentFilterContext context)
    {
        foreach (var description in context.ApiDescriptions)
        {
            var metadata = description.ActionDescriptor.EndpointMetadata;
            if (!metadata.OfType<IAuthorizeData>().Any() || metadata.OfType<IAllowAnonymous>().Any() ||
                description.HttpMethod is not { } method ||
                !document.Paths.TryGetValue("/" + description.RelativePath, out var path) ||
                path.Operations is null || !path.Operations.TryGetValue(new HttpMethod(method), out var operation))
                continue;

            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(SchemeId, document)] = []
            });
        }
    }
}
