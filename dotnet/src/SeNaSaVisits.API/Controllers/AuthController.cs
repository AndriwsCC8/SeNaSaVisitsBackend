using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.API.DTOs;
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
    [HttpPost("renew")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<LoginResponse>> Renew(CancellationToken cancellationToken)
    {
        return Ok(await authentication.RenewAsync(cancellationToken).ConfigureAwait(false));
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

    [Authorize]
    [HttpGet("permissions/{permission_code}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PermissionCheckResponse>> CheckPermission(
        [FromRoute(Name = "permission_code")] string permissionCode,
        [FromQuery(Name = "branch_id")] long? branchId,
        [FromServices] IPermissionEvaluator permissions,
        [FromServices] ICurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        var allowed = permissionCode.Length <= 80 &&
            await permissions.HasPermissionAsync(currentUser.UserId, permissionCode, branchId, cancellationToken)
                .ConfigureAwait(false);
        return Ok(new PermissionCheckResponse(permissionCode, allowed));
    }
}
