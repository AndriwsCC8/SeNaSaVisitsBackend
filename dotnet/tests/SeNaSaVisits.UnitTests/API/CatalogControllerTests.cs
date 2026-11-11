using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.API.Controllers;

namespace SeNaSaVisits.UnitTests.API;

public sealed class CatalogControllerTests
{
    [Fact]
    public void ExposesExactlyTheFivePythonCatalogRoutesAndRequiresAuthentication()
    {
        Assert.NotNull(typeof(CatalogController).GetCustomAttributes(typeof(AuthorizeAttribute), true).SingleOrDefault());
        var routes = typeof(CatalogController).GetMethods()
            .SelectMany(method => method.GetCustomAttributes(typeof(HttpGetAttribute), true).Cast<HttpGetAttribute>())
            .Select(attribute => attribute.Template)
            .Where(value => value is not null)
            .Select(value => value!)
            .OrderBy(value => value)
            .ToArray();

        Assert.Equal(["api/branch-types", "api/branches", "api/roles", "api/visit-reasons", "api/visitor-types"], routes);
    }

    [Fact]
    public void ResponseRecordsUsePythonSnakeCaseFieldNames()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var branch = JsonSerializer.Serialize(new BranchCatalogResponse(7, "S01", "Central", 1, true), options);
        var simple = JsonSerializer.Serialize(new SimpleCatalogResponse(2, "PUBLIC", "Public", true), options);

        Assert.Contains("\"branch_type_id\":1", branch);
        Assert.Contains("\"is_active\":true", branch);
        Assert.Contains("\"id\":2", simple);
        Assert.Contains("\"is_active\":true", simple);
    }

    [Fact]
    public void FourFilteredEndpointsBindPythonQueryNameAndDefaultFalse()
    {
        var methods = new[]
        {
            nameof(CatalogController.Branches), nameof(CatalogController.BranchTypes),
            nameof(CatalogController.VisitorTypes), nameof(CatalogController.VisitReasons)
        };

        foreach (var methodName in methods)
        {
            var parameter = typeof(CatalogController).GetMethod(methodName)!
                .GetParameters().Single(parameter => parameter.Name == "includeInactive");
            var query = parameter.GetCustomAttributes(typeof(FromQueryAttribute), true)
                .Cast<FromQueryAttribute>().Single();

            Assert.Equal("include_inactive", query.Name);
            Assert.Equal(false, parameter.DefaultValue);
        }

        var roles = typeof(CatalogController).GetMethod(nameof(CatalogController.Roles))!;
        Assert.DoesNotContain(roles.GetParameters(), parameter => parameter.Name == "includeInactive");
    }
}
