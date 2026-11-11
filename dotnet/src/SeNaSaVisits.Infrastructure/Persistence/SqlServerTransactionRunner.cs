using SeNaSaVisits.Application.Interfaces;
using System.Runtime.ExceptionServices;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlServerTransactionRunner(
    ISqlTransactionScopeFactory scopeFactory,
    IWritableSqlTransactionAccessor transactionAccessor) : ITransactionRunner
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
        ExecuteWithTransactionAsync((_, token) => operation(token), cancellationToken);

    public async Task<T> ExecuteWithTransactionAsync<T>(
        Func<IApplicationTransaction, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (transactionAccessor.Current is not null)
        {
            throw new InvalidOperationException("Nested SQL transaction scopes are not supported.");
        }

        var scope = await scopeFactory.BeginAsync(cancellationToken).ConfigureAwait(false);
        transactionAccessor.Current = scope;
        try
        {
            var result = await operation(scope, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        catch (Exception primaryException)
        {
            var secondary = new List<Exception>();
            try
            {
                await scope.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollbackException)
            {
                secondary.Add(rollbackException);
            }
            finally
            {
                transactionAccessor.Current = null;
                try
                {
                    await scope.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception disposeException)
                {
                    secondary.Add(disposeException);
                }
            }

            if (secondary.Count > 0)
            {
                throw new AggregateException("The transaction failed and cleanup also reported errors.", [primaryException, .. secondary]);
            }

            ExceptionDispatchInfo.Capture(primaryException).Throw();
            throw;
        }
        finally
        {
            if (transactionAccessor.Current == scope)
            {
                transactionAccessor.Current = null;
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

public sealed class AmbientSqlTransactionAccessor : IWritableSqlTransactionAccessor
{
    private static readonly AsyncLocal<ISqlTransactionScope?> Ambient = new();

    public ISqlTransactionScope? Current
    {
        get => Ambient.Value;
        set => Ambient.Value = value;
    }
}
