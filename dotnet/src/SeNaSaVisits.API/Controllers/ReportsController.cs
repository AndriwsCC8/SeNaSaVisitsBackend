using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.API.DTOs;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Authorize]
[Route("api/reports/visits")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
[ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
[ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
public sealed class ReportsController(VisitReportService reports) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<VisitReportResponse> List(
        [FromQuery] VisitReportHttpQuery query,
        [FromQuery] int page = 1,
        [FromQuery(Name = "page_size")] int pageSize = 25,
        CancellationToken cancellationToken = default) =>
        reports.SearchAsync(query.ToFilters(), new PageRequest(page, pageSize), cancellationToken);

    [HttpGet("summary")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<VisitReportSummaryResponse> Summary(
        [FromQuery] VisitReportHttpQuery query,
        [FromQuery(Name = "group_by"), Required] string groupBy,
        CancellationToken cancellationToken)
    {
        var grouping = groupBy switch
        {
            "status" => VisitReportGroupBy.Status,
            "reason" => VisitReportGroupBy.Reason,
            "registered_by" => VisitReportGroupBy.RegisteredBy,
            "branch" => VisitReportGroupBy.Branch,
            _ => throw new ApplicationValidationException("The report grouping is invalid.")
        };
        return reports.SummaryAsync(query.ToFilters(), grouping, cancellationToken);
    }
}
