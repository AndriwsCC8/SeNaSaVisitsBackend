using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Application.Services;

public sealed class BranchConfigurationService(IBranchConfigurationStore store, BranchAccessService access,
    IUserRepository users, ICurrentUser user, ITransactionRunner transactions, AuditService audit)
{
    public async Task<BranchConfiguration> ReadAsync(CancellationToken cancellationToken) =>
        await ReadBranchAsync(await RequireAdministratorAsync(cancellationToken), cancellationToken);

    public async Task<int> ReadIdleMinutesAsync(CancellationToken cancellationToken)
    {
        var context = await access.GetCurrentContextAsync(user.UserId, cancellationToken);
        return context is null ? 30 : (await ReadBranchAsync(context.BranchId, cancellationToken)).IdleSessionMinutes;
    }

    public async Task<BranchConfiguration> SaveAsync(BranchConfigurationUpdate update, CancellationToken cancellationToken)
    {
        var branchId = await RequireAdministratorAsync(cancellationToken);
        if (update.Phone?.Length > 30 || update.Address?.Length > 300 ||
            update.IdleSessionMinutes is not (5 or 10 or 15 or 30 or 60) ||
            update.CheckoutTime.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new ApplicationValidationException("Invalid branch configuration.");

        update = update with { Phone = Clean(update.Phone), Address = Clean(update.Address) };
        return await transactions.ExecuteAsync(async ct =>
        {
            if (!await store.SaveAsync(branchId, update, ct))
                throw new ApplicationNotFoundException("The current branch is no longer active.");
            await audit.RecordAsync(user.UserId, "UPDATE_BRANCH_CONFIGURATION", "Branch", branchId, branchId,
                newValues: new Dictionary<string, object?>
                {
                    ["automatic_checkout"] = update.AutomaticCheckout, ["checkout_time"] = update.CheckoutTime.ToString("HH:mm"),
                    ["audit_enabled"] = update.AuditEnabled, ["idle_session_minutes"] = update.IdleSessionMinutes
                }, cancellationToken: ct);
            return await ReadBranchAsync(branchId, ct);
        }, cancellationToken);
    }

    private async Task<long> RequireAdministratorAsync(CancellationToken cancellationToken)
    {
        var actor = await users.GetByIdAsync(user.UserId, cancellationToken);
        if (actor is not { IsActive: true } || !actor.UserRoles.Any(assignment => assignment.IsActive &&
            assignment.Role is { IsActive: true, Code: "ADMIN" or "SUPER_ADMIN" }))
            throw new ApplicationForbiddenException("Branch configuration requires an administrative role.");
        return (await access.RequireCurrentContextAsync(user.UserId, cancellationToken)).BranchId;
    }

    private async Task<BranchConfiguration> ReadBranchAsync(long branchId, CancellationToken cancellationToken) =>
        await store.ReadAsync(branchId, cancellationToken)
            ?? throw new ApplicationNotFoundException("The current branch is no longer active.");

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
