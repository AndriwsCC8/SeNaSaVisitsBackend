using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using SeNaSaVisits.API.Controllers;

namespace SeNaSaVisits.UnitTests.API;

public sealed class UsersControllerTests
{
    [Fact]
    public void ExposesExactlyTheTenPythonUserRoutesAndRequiresAuthentication()
    {
        Assert.NotNull(typeof(UsersController).GetCustomAttributes(typeof(AuthorizeAttribute), true).SingleOrDefault());
        var routes = typeof(UsersController).GetMethods()
            .SelectMany(method => method.GetCustomAttributes(typeof(HttpMethodAttribute), true).Cast<HttpMethodAttribute>()
                .Select(attribute => $"{attribute.HttpMethods.Single()} {attribute.Template ?? string.Empty}"))
            .OrderBy(value => value)
            .ToArray();

        Assert.Equal(
        [
            "GET ", "GET {userId:long}", "GET {userId:long}/assignments", "GET {userId:long}/roles",
            "PATCH {userId:long}", "POST ", "POST {userId:long}/activate", "POST {userId:long}/assignments",
            "POST {userId:long}/deactivate", "POST {userId:long}/transfer"
        ], routes);
    }

    [Fact]
    public void ListUsesPythonQueryParameterNamesAndDefaults()
    {
        var method = typeof(UsersController).GetMethod(nameof(UsersController.List))!;
        var parameters = method.GetParameters();

        Assert.Equal("page", parameters[0].Name);
        Assert.Equal(1, parameters[0].DefaultValue);
        Assert.Equal("pageSize", parameters[1].Name);
        Assert.Equal("page_size", parameters[1].GetCustomAttributes(typeof(FromQueryAttribute), true).Cast<FromQueryAttribute>().Single().Name);
        Assert.Equal(20, parameters[1].DefaultValue);
        Assert.Equal("is_active", parameters.Single(parameter => parameter.Name == "isActive").GetCustomAttributes(typeof(FromQueryAttribute), true).Cast<FromQueryAttribute>().Single().Name);
        Assert.Equal("branch_id", parameters.Single(parameter => parameter.Name == "branchId").GetCustomAttributes(typeof(FromQueryAttribute), true).Cast<FromQueryAttribute>().Single().Name);
        Assert.Equal("role_code", parameters.Single(parameter => parameter.Name == "roleCode").GetCustomAttributes(typeof(FromQueryAttribute), true).Cast<FromQueryAttribute>().Single().Name);
    }
}
