using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.API.DTOs;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Authorize]
[Route("api/visitors")]
public sealed class VisitorsController(VisitorManagementService visitors) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(PageResult<VisitorDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PageResult<VisitorDto>>> List(
        [FromQuery] int page = 1,
        [FromQuery(Name = "page_size")] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery(Name = "is_active")] bool? isActive = null,
        [FromQuery(Name = "visitor_type_id")] long? visitorTypeId = null,
        CancellationToken cancellationToken = default)
    {
        var result = await visitors.SearchAsync(
            new VisitorSearchRequest(new PageRequest(page, pageSize), search, isActive, visitorTypeId), cancellationToken).ConfigureAwait(false);
        return Ok(result);
    }

    [HttpGet("{visitorId:long}")]
    [ProducesResponseType(typeof(VisitorDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<VisitorDto>> Get(long visitorId, CancellationToken cancellationToken) =>
        Ok(await visitors.GetAsync(visitorId, cancellationToken).ConfigureAwait(false));

    [HttpPost]
    [ProducesResponseType(typeof(VisitorDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<VisitorDto>> Create(VisitorCreateRequest request, CancellationToken cancellationToken)
    {
        var result = await visitors.CreateAsync(request, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPatch("{visitorId:long}")]
    [ProducesResponseType(typeof(VisitorDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<VisitorDto>> Update(long visitorId, VisitorUpdateHttpRequest request, CancellationToken cancellationToken) =>
        Ok(await visitors.UpdateAsync(visitorId, request.ToApplicationRequest(), AuditContextFromRequest(), cancellationToken).ConfigureAwait(false));

    [HttpPost("{visitorId:long}/activate")]
    [ProducesResponseType(typeof(VisitorDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<VisitorDto>> Activate(long visitorId, CancellationToken cancellationToken) =>
        Ok(await visitors.SetActiveAsync(visitorId, true, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false));

    [HttpPost("{visitorId:long}/deactivate")]
    [ProducesResponseType(typeof(VisitorDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<VisitorDto>> Deactivate(long visitorId, CancellationToken cancellationToken) =>
        Ok(await visitors.SetActiveAsync(visitorId, false, AuditContextFromRequest(), cancellationToken).ConfigureAwait(false));

    private AuditContext AuditContextFromRequest() => new(
        HttpContext.Connection.RemoteIpAddress?.ToString(),
        Request.Headers.UserAgent.ToString(),
        Request.Headers["X-Correlation-ID"].FirstOrDefault());
}
