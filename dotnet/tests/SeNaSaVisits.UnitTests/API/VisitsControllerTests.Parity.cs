using System.Text.Json;

namespace SeNaSaVisits.UnitTests.API;

public sealed partial class VisitsControllerTests
{
    [Fact]
    public async Task OpenApiMatchesFastApiMethodsPathsAndParameterNames()
    {
        // Snapshot from main.app.openapi() with the default /api prefix.
        const string pythonContract = """
            GET /|
            GET /api/audit-logs|action,actor_user_id,branch_id,date_from,date_to,entity_id,entity_type,page,page_size
            POST /api/auth/login|
            GET /api/auth/me|
            GET /api/auth/permissions/{permission_code}|branch_id,permission_code
            GET /api/branch-types|include_inactive
            GET /api/branches|include_inactive
            GET /api/configuration|
            PUT /api/configuration|
            GET /api/configuration/session|
            GET /api/dashboard/summary|date_from,date_to
            GET /api/dashboard/operations|
            GET /api/dashboard/visits-by-day|date_from,date_to
            GET /api/dashboard/visits-by-reason|date_from,date_to
            GET /api/dashboard/visits-by-status|date_from,date_to
            GET /api/health|
            GET /api/health/db|
            GET /api/notifications|
            GET /api/reports/visits|branch_id,date_from,date_to,page,page_size,reason_id,registered_by_user_id,search,status,visitor_id
            GET /api/reports/visits/analytics|month
            GET /api/reports/visits/summary|branch_id,date_from,date_to,group_by,reason_id,registered_by_user_id,search,status,visitor_id
            GET /api/roles|
            GET /api/users|branch_id,is_active,page,page_size,role_code,search
            POST /api/users|
            GET /api/users/{user_id}|user_id
            PATCH /api/users/{user_id}|user_id
            POST /api/users/{user_id}/activate|user_id
            GET /api/users/{user_id}/assignments|user_id
            POST /api/users/{user_id}/assignments|user_id
            POST /api/users/{user_id}/deactivate|user_id
            GET /api/users/{user_id}/roles|user_id
            POST /api/users/{user_id}/transfer|user_id
            GET /api/visit-reasons|include_inactive
            GET /api/visitor-types|include_inactive
            GET /api/visitors|branch_id,is_active,page,page_size,search,visitor_type_id
            POST /api/visitors|branch_id
            GET /api/visitors/lookup|branch_id,page,page_size,search
            GET /api/visitors/{visitor_id}|branch_id,visitor_id
            PATCH /api/visitors/{visitor_id}|branch_id,visitor_id
            POST /api/visitors/{visitor_id}/activate|branch_id,visitor_id
            POST /api/visitors/{visitor_id}/deactivate|branch_id,visitor_id
            GET /api/visits|badge_number,branch_id,date_from,date_to,page,page_size,reason_id,search,status,visitor_id
            POST /api/visits|branch_id
            GET /api/visits/{visit_id}|branch_id,visit_id
            PATCH /api/visits/{visit_id}|branch_id,visit_id
            POST /api/visits/{visit_id}/cancel|branch_id,visit_id
            POST /api/visits/{visit_id}/complete|branch_id,visit_id
            """;

        using var factory = new VisitsApiFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var actual = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation =>
            {
                var names = operation.Value.TryGetProperty("parameters", out var parameters)
                    ? parameters.EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).Order(StringComparer.Ordinal)
                    : Enumerable.Empty<string?>();
                return $"{operation.Name.ToUpperInvariant()} {path.Name}|{string.Join(',', names)}";
            }))
            .Order(StringComparer.Ordinal);

        var expected = pythonContract.Split('\n').Select(line => line.TrimEnd('\r'))
            .Append("DELETE /api/users/{user_id}|user_id")
            .Append("GET /api/visits/contractor-badge|badge_number,branch_id")
            .Append("GET /api/visits/available-badges|branch_id")
            .Append("POST /api/visits/{visit_id}/return-badge|branch_id,visit_id").Order(StringComparer.Ordinal);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task OpenApiMatchesFastApiBearerRequirementsAndCreateStatusCodes()
    {
        using var factory = new VisitsApiFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var root = document.RootElement;
        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("HTTPBearer");
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        foreach (var path in root.GetProperty("paths").EnumerateObject())
        {
            var isPublic = path.Name is "/" or "/api/health" or "/api/health/db" or "/api/auth/login";
            foreach (var operation in path.Value.EnumerateObject())
            {
                var requiresBearer = operation.Value.TryGetProperty("security", out var requirements) &&
                    requirements.EnumerateArray().Any(item => item.TryGetProperty("HTTPBearer", out _));
                Assert.True(requiresBearer != isPublic, $"Unexpected bearer requirement for {operation.Name} {path.Name}");

                var createsResource = operation.Name == "post" &&
                    path.Name is "/api/users" or "/api/users/{user_id}/assignments" or "/api/visitors" or "/api/visits";
                var responses = operation.Value.GetProperty("responses");
                var expectedStatus = operation.Name == "delete" ? "204" : createsResource ? "201" : "200";
                Assert.True(responses.TryGetProperty(expectedStatus, out _), $"{operation.Name} {path.Name}");
            }
        }
    }
}
