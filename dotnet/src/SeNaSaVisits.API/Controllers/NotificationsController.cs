using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;

namespace SeNaSaVisits.API.Controllers;

[Authorize]
[ApiController]
[Route("api/notifications")]
public sealed class NotificationsController(NotificationService notifications) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<NotificationEvent>> Read(CancellationToken cancellationToken) =>
        notifications.ReadAsync(cancellationToken);
}
