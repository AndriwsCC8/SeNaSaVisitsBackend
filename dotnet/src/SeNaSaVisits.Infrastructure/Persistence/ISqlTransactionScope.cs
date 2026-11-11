using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Persistence;

public interface ISqlTransactionScope : IApplicationTransaction, IAsyncDisposable
{
    bool IsCompleted { get; }

    Task CommitAsync(CancellationToken cancellationToken);

    Task RollbackAsync(CancellationToken cancellationToken);
}

public interface ISqlTransactionScopeFactory
{
    Task<ISqlTransactionScope> BeginAsync(CancellationToken cancellationToken);
}

public interface ISqlTransactionAccessor
{
    ISqlTransactionScope? Current { get; }
}

public interface IWritableSqlTransactionAccessor : ISqlTransactionAccessor
{
    new ISqlTransactionScope? Current { get; set; }
}
