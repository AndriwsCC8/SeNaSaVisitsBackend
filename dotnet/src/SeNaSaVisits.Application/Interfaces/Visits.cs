using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.Application.Interfaces;

public sealed record VisitSearchCriteria(
    long BranchId, string? Status, long? VisitorId, long? ReasonId,
    DateTime? DateFromUtc, DateTime? DateToUtc, string? Search, string? BadgeNumber = null);

public interface IVisitRepository
{
    /// <summary>Must constrain the query by branchId in the data source; a foreign-branch row is returned as absent.</summary>
    Task<Visit?> GetInBranchAsync(long visitId, long branchId, CancellationToken cancellationToken);

    /// <summary>
    /// Reads a branch-scoped visit for mutation while holding the provider's update/serializable lock.
    /// A valid transaction scope is mandatory; implementations must not open another connection.
    /// </summary>
    Task<Visit?> GetForUpdateInBranchAsync(
        long visitId, long branchId, IApplicationTransaction transaction, CancellationToken cancellationToken);

    /// <summary>Applies branch and date/status/reference filters, trims search text, orders by EntryAt DESC then Id DESC, and loads response navigations.</summary>
    Task<(IReadOnlyList<Visit> Items, int Total)> SearchInBranchAsync(
        VisitSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken);

    Task AddAsync(Visit visit, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> GetReservedBadgeNumbersAsync(long branchId, CancellationToken cancellationToken);

    /// <summary>
    /// Conditionally persists changes from a protected read. The implementation must include the visit ID,
    /// its protected branch, and expected previous status in the predicate, returning false on a conflict.
    /// </summary>
    Task<bool> SaveChangesAsync(
        Visit visit, VisitStatus expectedStatus, IApplicationTransaction transaction, CancellationToken cancellationToken);
}

public interface IVisitReferenceReader
{
    Task<Visitor?> GetVisitorAsync(long visitorId, CancellationToken cancellationToken);

    Task<VisitReason?> GetReasonAsync(long reasonId, CancellationToken cancellationToken);

    Task<Branch?> GetBranchAsync(long branchId, CancellationToken cancellationToken);

    Task<User?> GetUserAsync(long userId, CancellationToken cancellationToken);
}
