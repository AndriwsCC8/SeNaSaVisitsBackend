using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.API.Controllers;

namespace SeNaSaVisits.UnitTests.API;

public sealed class AuthControllerTests
{
    [Fact]
    public void ExposesOnlyTheApprovedAuthenticationRoutes()
    {
        var controllerRoute = Assert.Single(typeof(AuthController).GetCustomAttributes(typeof(RouteAttribute), true).Cast<RouteAttribute>());
        Assert.Equal("api/auth", controllerRoute.Template);

        var login = typeof(AuthController).GetMethod(nameof(AuthController.Login))!;
        var me = typeof(AuthController).GetMethod(nameof(AuthController.Me))!;
        Assert.NotNull(login.GetCustomAttributes(typeof(AllowAnonymousAttribute), true).SingleOrDefault());
        Assert.NotNull(me.GetCustomAttributes(typeof(AuthorizeAttribute), true).SingleOrDefault());
        Assert.Equal("login", Assert.Single(login.GetCustomAttributes(typeof(HttpPostAttribute), true).Cast<HttpPostAttribute>()).Template);
        Assert.Equal("me", Assert.Single(me.GetCustomAttributes(typeof(HttpGetAttribute), true).Cast<HttpGetAttribute>()).Template);
    }
}
