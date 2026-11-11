using Microsoft.Data.SqlClient;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlServerTransactionScope : ISqlTransactionScope
{
    private readonly SqlConnection connection;
    private readonly SqlTransaction transaction;
    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private bool disposed;

    private SqlServerTransactionScope(SqlConnection connection, SqlTransaction transaction)
    {
        this.connection = connection;
        this.transaction = transaction;
    }

    public bool IsCompleted { get; private set; }

    internal SqlConnection Connection => connection;

    internal SqlTransaction Transaction => transaction;

    internal void ThrowIfUsable()
    {
        ThrowIfDisposedOrCompleted();
    }

    public static async Task<SqlServerTransactionScope> BeginAsync(
        ISqlConnectionFactory connectionFactory, CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            return new SqlServerTransactionScope(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposedOrCompleted();
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            IsCompleted = true;
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (disposed || IsCompleted) return;
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            IsCompleted = true;
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        Exception? cleanupError = null;
        try
        {
            if (disposed) return;
            if (!IsCompleted)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    IsCompleted = true;
                }
                catch (Exception exception)
                {
                    cleanupError = exception;
                }
            }

            disposed = true;
            try { await transaction.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { cleanupError = cleanupError is null ? exception : new AggregateException(cleanupError, exception); }
            try { await connection.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { cleanupError = cleanupError is null ? exception : new AggregateException(cleanupError, exception); }
        }
        finally
        {
            lifecycleGate.Release();
        }

        if (cleanupError is not null) throw cleanupError;
    }

    private void ThrowIfDisposedOrCompleted()
    {
        if (disposed) throw new ObjectDisposedException(nameof(SqlServerTransactionScope));
        if (IsCompleted) throw new InvalidOperationException("The transaction has already completed.");
    }
}

public sealed class SqlServerTransactionScopeFactory(ISqlConnectionFactory connectionFactory) : ISqlTransactionScopeFactory
{
    public async Task<ISqlTransactionScope> BeginAsync(CancellationToken cancellationToken) =>
        await SqlServerTransactionScope.BeginAsync(connectionFactory, cancellationToken).ConfigureAwait(false);
}
