using System.Globalization;
using System.Security.Claims;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.API.Security;

public sealed class HttpCurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    public long UserId
    {
        get
        {
            var principal = httpContextAccessor.HttpContext?.User;
            if (principal?.Identity?.IsAuthenticated != true)
                throw new UnauthorizedAccessException("An authenticated user is required.");

            var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? principal.FindFirstValue("sub");
            if (!long.TryParse(subject, NumberStyles.None, CultureInfo.InvariantCulture, out var userId) || userId <= 0)
                throw new UnauthorizedAccessException("The authenticated subject is invalid.");
            return userId;
        }
    }
}
