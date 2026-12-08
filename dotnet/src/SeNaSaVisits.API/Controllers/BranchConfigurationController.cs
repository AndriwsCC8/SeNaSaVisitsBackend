using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[ApiController]
[Authorize]
[Route("api/configuration")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
[ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
public sealed class BranchConfigurationController(BranchConfigurationService configuration) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<BranchConfiguration> Read(CancellationToken cancellationToken) =>
        configuration.ReadAsync(cancellationToken);

    [HttpPut]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<BranchConfiguration> Save([FromBody] ConfigurationRequest update, CancellationToken cancellationToken) =>
        configuration.SaveAsync(new BranchConfigurationUpdate(update.Phone, update.Address, update.AutomaticCheckout,
            update.CheckoutTime, update.AuditEnabled, update.IdleSessionMinutes), cancellationToken);

    public sealed record ConfigurationRequest(
        [property: JsonRequired] string? Phone,
        [property: JsonRequired] string? Address,
        [property: JsonRequired] bool AutomaticCheckout,
        [property: JsonRequired] TimeOnly CheckoutTime,
        [property: JsonRequired] bool AuditEnabled,
        [property: JsonRequired] int IdleSessionMinutes);

    [HttpGet("session")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<SessionSettings> ReadSession(CancellationToken cancellationToken) =>
        new(await configuration.ReadIdleMinutesAsync(cancellationToken));

    public sealed record SessionSettings(int IdleSessionMinutes);
}
