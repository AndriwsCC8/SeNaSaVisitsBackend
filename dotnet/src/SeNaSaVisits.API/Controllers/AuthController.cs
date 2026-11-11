using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(AuthenticationService authentication) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost("login")]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var auditContext = new AuditContext(
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            Request.Headers["X-Correlation-ID"].FirstOrDefault());
        var response = await authentication.LoginAsync(request, auditContext, cancellationToken).ConfigureAwait(false);
        return Ok(response);
    }

    [Authorize]
    [HttpGet("me")]
    [ProducesResponseType(typeof(AuthenticatedUserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthenticatedUserDto>> Me(CancellationToken cancellationToken)
    {
        var response = await authentication.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        return Ok(response);
    }
}
