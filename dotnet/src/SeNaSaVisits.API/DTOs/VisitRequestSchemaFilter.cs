using Microsoft.OpenApi;
using SeNaSaVisits.API.DTOs;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace SeNaSaVisits.API.DTOs;

/// <summary>Documents strict Python-compatible visit request bodies while retaining their typed OpenAPI fields.</summary>
public sealed class VisitRequestSchemaFilter : ISchemaFilter
{
    private static readonly HashSet<Type> StrictRequestTypes =
    [
        typeof(VisitCreateHttpRequest), typeof(VisitUpdateHttpRequest),
        typeof(VisitCompleteHttpRequest), typeof(VisitCancelHttpRequest)
    ];

    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (StrictRequestTypes.Contains(context.Type) && schema is OpenApiSchema mutableSchema)
        {
            mutableSchema.AdditionalProperties = null;
            mutableSchema.AdditionalPropertiesAllowed = false;
        }
    }
}
