using System.Globalization;
using System.Security.Claims;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.API.Middleware;

public sealed class ActiveUserMiddleware
{
    private readonly RequestDelegate next;

    public ActiveUserMiddleware(RequestDelegate next) => this.next = next;

    public async Task InvokeAsync(HttpContext context, IUserRepository users)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var subject = context.User.FindFirstValue("sub");
            if (!long.TryParse(subject, NumberStyles.None, CultureInfo.InvariantCulture, out var userId) || userId <= 0)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            var user = await users.GetByIdAsync(userId, context.RequestAborted).ConfigureAwait(false);
            if (user is null || !user.IsActive)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }
        }

        await next(context).ConfigureAwait(false);
    }
}
