using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Application.Services;

public sealed class NotificationService(BranchAccessService access, IPermissionEvaluator permissions,
    ICurrentUser user, IClock clock, INotificationFeed feed, IRoleRepository roles)
{
    public async Task<IReadOnlyList<NotificationEvent>> ReadAsync(CancellationToken cancellationToken)
    {
        var activeRoles = await roles.ListActiveForUserAsync(user.UserId, cancellationToken);
        var superAdministrator = activeRoles.Any(role => role.Code == "SUPER_ADMIN");
        var administrator = superAdministrator || activeRoles.Any(role => role.Code == "ADMIN");
        if (!administrator && !activeRoles.Any(role => role.Code == "RECEPTIONIST")) return [];
        var context = await access.GetCurrentContextAsync(user.UserId, cancellationToken);
        if (context is null && !superAdministrator) return [];
        var visits = context is not null &&
            await permissions.HasPermissionAsync(user.UserId, "VIEW_VISITS", context.BranchId, cancellationToken);
        return await feed.ReadAsync(context?.BranchId, visits, administrator, superAdministrator, clock.UtcNow, cancellationToken);
    }
}
