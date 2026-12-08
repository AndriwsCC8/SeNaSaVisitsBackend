using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.API.DTOs;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Authorize]
[Route("api/dashboard")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
[ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
public sealed class DashboardController(DashboardService dashboard) : ControllerBase
{
    [HttpGet("operations")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<DashboardOperations> Operations(CancellationToken cancellationToken) => dashboard.OperationsAsync(cancellationToken);

    [HttpGet("summary")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<DashboardSummaryDto> Summary([FromQuery] ReportDateQuery query, CancellationToken cancellationToken) =>
        dashboard.SummaryAsync(new ScopedDateRequest(query.DateFrom, query.DateTo), cancellationToken);

    [HttpGet("visits-by-day")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<DashboardSeriesDto> VisitsByDay([FromQuery] ReportDateQuery query, CancellationToken cancellationToken) =>
        dashboard.VisitsByDayAsync(new ScopedDateRequest(query.DateFrom, query.DateTo), cancellationToken);

    [HttpGet("visits-by-status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<DashboardDistributionDto> VisitsByStatus([FromQuery] ReportDateQuery query, CancellationToken cancellationToken) =>
        dashboard.VisitsByStatusAsync(new ScopedDateRequest(query.DateFrom, query.DateTo), cancellationToken);

    [HttpGet("visits-by-reason")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<DashboardDistributionDto> VisitsByReason([FromQuery] ReportDateQuery query, CancellationToken cancellationToken) =>
        dashboard.VisitsByReasonAsync(new ScopedDateRequest(query.DateFrom, query.DateTo), cancellationToken);
}
