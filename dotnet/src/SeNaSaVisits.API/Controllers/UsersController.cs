using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.API.DTOs;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Authorize]
[Route("api/users")]
public sealed class UsersController(UserManagementService users) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PageResult<UserDto>>> List(
        [FromQuery] int page = 1,
        [FromQuery(Name = "page_size")] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery(Name = "is_active")] bool? isActive = null,
        [FromQuery(Name = "branch_id")] long? branchId = null,
        [FromQuery(Name = "role_code")] string? roleCode = null,
        CancellationToken cancellationToken = default)
    {
        return Ok(await users.SearchAsync(new UserSearchRequest(new PageRequest(page, pageSize), search, isActive, branchId, roleCode), cancellationToken).ConfigureAwait(false));
    }

    [HttpGet("{userId:long}")]
    public async Task<ActionResult<UserDto>> Get(long userId, CancellationToken cancellationToken) =>
        Ok(await users.GetAsync(userId, cancellationToken).ConfigureAwait(false));

    [HttpPost]
    public async Task<ActionResult<UserDto>> Create(UserCreateRequest request, CancellationToken cancellationToken)
    {
        var result = await users.CreateAsync(request, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPatch("{userId:long}")]
    public async Task<ActionResult<UserDto>> Update(long userId, UserUpdateHttpRequest request, CancellationToken cancellationToken) =>
        Ok(await users.UpdateAsync(userId, request.ToApplicationRequest(), AuditContextFromRequest(), cancellationToken).ConfigureAwait(false));

    [HttpPost("{userId:long}/activate")]
    public async Task<ActionResult<UserDto>> Activate(long userId, CancellationToken cancellationToken) =>
        Ok(await users.SetActiveAsync(userId, true, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false));

    [HttpPost("{userId:long}/deactivate")]
    public async Task<ActionResult<UserDto>> Deactivate(long userId, CancellationToken cancellationToken) =>
        Ok(await users.SetActiveAsync(userId, false, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false));

    [HttpGet("{userId:long}/assignments")]
    public async Task<ActionResult<IReadOnlyList<AssignmentDto>>> Assignments(long userId, CancellationToken cancellationToken) =>
        Ok(await users.ListAssignmentsAsync(userId, cancellationToken).ConfigureAwait(false));

    [HttpPost("{userId:long}/assignments")]
    public async Task<ActionResult<AssignmentDto>> Assign(long userId, UserAssignmentRequest request, CancellationToken cancellationToken)
    {
        var result = await users.AssignBranchAsync(userId, request, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPost("{userId:long}/transfer")]
    public async Task<ActionResult<AssignmentDto>> Transfer(long userId, UserTransferRequest request, CancellationToken cancellationToken) =>
        Ok(await users.TransferAsync(userId, request, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false));

    [HttpGet("{userId:long}/roles")]
    public async Task<ActionResult<IReadOnlyList<RoleDto>>> Roles(long userId, CancellationToken cancellationToken) =>
        Ok(await users.ListRolesAsync(userId, cancellationToken).ConfigureAwait(false));

    private AuditContext AuditContextFromRequest() => new(
        HttpContext.Connection.RemoteIpAddress?.ToString(),
        Request.Headers.UserAgent.ToString(),
        Request.Headers["X-Correlation-ID"].FirstOrDefault());
}
