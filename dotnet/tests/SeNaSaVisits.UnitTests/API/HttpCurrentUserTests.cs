using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using SeNaSaVisits.API.Security;

namespace SeNaSaVisits.UnitTests.API;

public sealed class HttpCurrentUserTests
{
    [Fact]
    public void ReadsIdentityOnlyFromAuthenticatedSubClaim()
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("sub", "42")], "Bearer"))
        };
        var current = new HttpCurrentUser(new HttpContextAccessor { HttpContext = context });

        Assert.Equal(42, current.UserId);
    }

    [Fact]
    public void AnonymousPrincipalCannotProduceIdentity()
    {
        var context = new DefaultHttpContext();
        var current = new HttpCurrentUser(new HttpContextAccessor { HttpContext = context });

        Assert.Throws<UnauthorizedAccessException>(() => _ = current.UserId);
    }

    [Fact]
    public void ClientSuppliedUserIdDoesNotReplaceValidatedSubject()
    {
        var context = new DefaultHttpContext
        {
            Request = { QueryString = new QueryString("?user_id=99") },
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("sub", "42")], "Bearer"))
        };
        var current = new HttpCurrentUser(new HttpContextAccessor { HttpContext = context });

        Assert.Equal(42, current.UserId);
    }
}
