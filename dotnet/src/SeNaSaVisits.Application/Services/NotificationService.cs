using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Application.Services;

public sealed class NotificationService(BranchAccessService access, IPermissionEvaluator permissions,
    ICurrentUser user, IClock clock, INotificationFeed feed, IRoleRepository roles)
{
    public async Task<IReadOnlyList<NotificationEvent>> ReadAsync(CancellationToken cancellationToken)
    {
        var context = await access.GetCurrentContextAsync(user.UserId, cancellationToken);
        if (context is null) return [];
        var visits = await permissions.HasPermissionAsync(user.UserId, "VIEW_VISITS", context.BranchId, cancellationToken);
        var activeRoles = await roles.ListActiveForUserAsync(user.UserId, cancellationToken);
        var administrator = activeRoles.Any(role => role.Code is "ADMIN" or "SUPER_ADMIN");
        if (!administrator && !activeRoles.Any(role => role.Code == "RECEPTIONIST")) return [];
        return await feed.ReadAsync(context.BranchId, visits, administrator, clock.UtcNow, cancellationToken);
    }
}
