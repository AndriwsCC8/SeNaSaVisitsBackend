namespace SeNaSaVisits.Application.Interfaces;

public sealed record BranchConfiguration(long BranchId, string BranchName, string? Phone, string? Address,
    bool AutomaticCheckout, TimeOnly CheckoutTime, bool AuditEnabled, int IdleSessionMinutes);

public sealed record BranchConfigurationUpdate(string? Phone, string? Address, bool AutomaticCheckout,
    TimeOnly CheckoutTime, bool AuditEnabled, int IdleSessionMinutes);

public interface IBranchConfigurationStore
{
    Task<BranchConfiguration?> ReadAsync(long branchId, CancellationToken cancellationToken);
    Task<bool> SaveAsync(long branchId, BranchConfigurationUpdate update, CancellationToken cancellationToken);
    Task RunAutomaticCheckoutsAsync(DateTime utcNow, CancellationToken cancellationToken);
}
