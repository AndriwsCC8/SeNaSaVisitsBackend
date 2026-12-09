namespace SeNaSaVisits.Application.Interfaces;

public sealed record NotificationEvent(string Key, string Kind, DateTime OccurredAt, long? VisitId, string? Subject, string? ActorName);

public interface INotificationFeed
{
    Task<IReadOnlyList<NotificationEvent>> ReadAsync(long branchId, bool visits, bool administrator,
        DateTime nowUtc, CancellationToken cancellationToken);
}
