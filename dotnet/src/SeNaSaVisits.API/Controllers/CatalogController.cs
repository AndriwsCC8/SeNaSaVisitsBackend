using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Authorize]
public sealed class CatalogController(CatalogService catalogs) : ControllerBase
{
    [HttpGet("api/branches")]
    [ProducesResponseType(typeof(IReadOnlyList<BranchCatalogResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<BranchCatalogResponse>>> Branches(
        [FromQuery(Name = "include_inactive")] bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        var items = await catalogs.ListBranchesAsync(includeInactive, cancellationToken).ConfigureAwait(false);
        return Ok(items.Select(item => new BranchCatalogResponse(
            item.Id, item.Code, item.Name, item.BranchTypeId ?? throw new InvalidOperationException("Branch catalog item is missing branch_type_id."),
            item.IsActive ?? throw new InvalidOperationException("Branch catalog item is missing is_active."),
            item.Region, item.Address, item.Phone)).ToArray());
    }

    [HttpGet("api/branch-types")]
    [ProducesResponseType(typeof(IReadOnlyList<SimpleCatalogResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SimpleCatalogResponse>>> BranchTypes(
        [FromQuery(Name = "include_inactive")] bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        var items = await catalogs.ListBranchTypesAsync(includeInactive, cancellationToken).ConfigureAwait(false);
        return Ok(items.Select(ToSimple).ToArray());
    }

    [HttpGet("api/visitor-types")]
    [ProducesResponseType(typeof(IReadOnlyList<SimpleCatalogResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SimpleCatalogResponse>>> VisitorTypes(
        [FromQuery(Name = "include_inactive")] bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        var items = await catalogs.ListVisitorTypesAsync(includeInactive, cancellationToken).ConfigureAwait(false);
        return Ok(items.Select(ToSimple).ToArray());
    }

    [HttpGet("api/visit-reasons")]
    [ProducesResponseType(typeof(IReadOnlyList<SimpleCatalogResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SimpleCatalogResponse>>> VisitReasons(
        [FromQuery(Name = "include_inactive")] bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        var items = await catalogs.ListVisitReasonsAsync(includeInactive, cancellationToken).ConfigureAwait(false);
        return Ok(items.Select(ToSimple).ToArray());
    }

    [HttpGet("api/roles")]
    [ProducesResponseType(typeof(IReadOnlyList<RoleCatalogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<RoleCatalogDto>>> Roles(CancellationToken cancellationToken = default)
    {
        return Ok(await catalogs.ListRolesAsync(cancellationToken).ConfigureAwait(false));
    }

    private static SimpleCatalogResponse ToSimple(CatalogItemDto item) => new(
        item.Id, item.Code, item.Name, item.IsActive ?? throw new InvalidOperationException("Catalog item is missing is_active."));
}

public sealed record SimpleCatalogResponse(long Id, string Code, string Name, bool IsActive);

public sealed record BranchCatalogResponse(long Id, string Code, string Name, long BranchTypeId, bool IsActive,
    string? Region = null, string? Address = null, string? Phone = null);
