using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Authorize]
[Route("api/audit-logs")]
public sealed class AuditLogsController(AuditQueryService audit) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PageResult<AuditDto>>> List(
        [FromQuery] int page = 1,
        [FromQuery(Name = "page_size")] int pageSize = 50,
        [FromQuery(Name = "actor_user_id")] long? actorUserId = null,
        [FromQuery] string? action = null,
        [FromQuery(Name = "entity_type")] string? entityType = null,
        [FromQuery(Name = "entity_id")] long? entityId = null,
        [FromQuery(Name = "branch_id")] long? branchId = null,
        [FromQuery(Name = "date_from")] DateTime? dateFrom = null,
        [FromQuery(Name = "date_to")] DateTime? dateTo = null,
        CancellationToken cancellationToken = default)
    {
        var request = new AuditSearchRequest
        {
            Page = new PageRequest(page, pageSize),
            ActorUserId = actorUserId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            BranchId = branchId,
            DateFrom = dateFrom,
            DateTo = dateTo
        };
        return Ok(await audit.SearchAsync(request, cancellationToken).ConfigureAwait(false));
    }
}
