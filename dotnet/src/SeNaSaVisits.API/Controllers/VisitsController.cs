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
[Route("api/visits")]
public sealed class VisitsController(VisitManagementService visits) : ControllerBase
{
    [FromQuery(Name = "branch_id")]
    public long? AssertedBranchId { get; set; }

    [HttpGet]
    [ProducesResponseType(typeof(PageResult<VisitDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(object), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PageResult<VisitDto>>> List(
        [FromQuery] int page = 1,
        [FromQuery(Name = "page_size")] int pageSize = 20,
        [FromQuery(Name = "status")] string? status = null,
        [FromQuery(Name = "visitor_id")] long? visitorId = null,
        [FromQuery(Name = "reason_id")] long? reasonId = null,
        [FromQuery(Name = "date_from")] DateTime? dateFrom = null,
        [FromQuery(Name = "date_to")] DateTime? dateTo = null,
        [FromQuery] string? search = null,
        [FromQuery(Name = "badge_number")] string? badgeNumber = null,
        CancellationToken cancellationToken = default)
    {
        var result = await visits.SearchAsync(new VisitSearchRequest(
            new PageRequest(page, pageSize), status, visitorId, reasonId, dateFrom, dateTo, search, badgeNumber), cancellationToken, AssertedBranchId).ConfigureAwait(false);
        return Ok(result);
    }

    [HttpGet("available-badges")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<IReadOnlyList<string>>> AvailableBadges(CancellationToken cancellationToken) =>
        Ok(await visits.GetAvailableBadgesAsync(cancellationToken, AssertedBranchId).ConfigureAwait(false));

    [HttpGet("contractor-badge")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ContractorBadgeDto>> LookupContractorBadge(
        [FromQuery(Name = "badge_number")] string badgeNumber, CancellationToken cancellationToken) =>
        Ok(await visits.LookupContractorBadgeAsync(badgeNumber, cancellationToken, AssertedBranchId).ConfigureAwait(false));

    [HttpGet("{visit_id}")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(object), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(object), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<VisitDto>> Get([FromRoute(Name = "visit_id")] long visitId, CancellationToken cancellationToken) =>
        Ok(await visits.GetAsync(visitId, cancellationToken, AssertedBranchId).ConfigureAwait(false));

    [HttpPost]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(object), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(object), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(object), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<VisitDto>> Create([FromBody] VisitCreateHttpRequest request, CancellationToken cancellationToken)
    {
        var result = await visits.CreateAsync(request.ToApplicationRequest(), AuditContextFromRequest(), cancellationToken, AssertedBranchId).ConfigureAwait(false);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPatch("{visit_id}")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(object), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(object), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(object), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<VisitDto>> Update(
        [FromRoute(Name = "visit_id")] long visitId, [FromBody] VisitUpdateHttpRequest request, CancellationToken cancellationToken) =>
        Ok(await visits.UpdateAsync(visitId, request.ToApplicationRequest(), AuditContextFromRequest(), cancellationToken, AssertedBranchId).ConfigureAwait(false));

    [HttpPost("{visit_id}/complete")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(object), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(object), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(object), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<VisitDto>> Complete(
        [FromRoute(Name = "visit_id")] long visitId, [FromBody] VisitCompleteHttpRequest request, CancellationToken cancellationToken) =>
        Ok(await visits.CompleteAsync(visitId, request.ToApplicationRequest(), AuditContextFromRequest(), cancellationToken, AssertedBranchId).ConfigureAwait(false));

    [HttpPost("{visit_id}/cancel")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(object), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(object), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(object), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<VisitDto>> Cancel(
        [FromRoute(Name = "visit_id")] long visitId, [FromBody] VisitCancelHttpRequest request, CancellationToken cancellationToken) =>
        Ok(await visits.CancelAsync(visitId, request.ToApplicationRequest(), AuditContextFromRequest(), cancellationToken, AssertedBranchId).ConfigureAwait(false));

    [HttpPost("{visit_id}/return-badge")]
    public async Task<ActionResult<VisitDto>> ReturnBadge([FromRoute(Name = "visit_id")] long visitId, CancellationToken cancellationToken) =>
        Ok(await visits.ConfirmBadgeReturnAsync(visitId, AuditContextFromRequest(), cancellationToken, AssertedBranchId).ConfigureAwait(false));

    private AuditContext AuditContextFromRequest() => new(
        HttpContext.Connection.RemoteIpAddress?.ToString(),
        Request.Headers.UserAgent.ToString(),
        Request.Headers["X-Correlation-ID"].FirstOrDefault());
}
