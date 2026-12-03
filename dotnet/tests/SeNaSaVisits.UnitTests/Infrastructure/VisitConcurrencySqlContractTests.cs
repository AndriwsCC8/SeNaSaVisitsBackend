using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;
using SeNaSaVisits.Infrastructure.Persistence;

namespace SeNaSaVisits.UnitTests.Infrastructure;

public sealed class VisitConcurrencySqlContractTests
{
    [Fact]
    public void ProtectedReadUsesUpdateAndSerializableHintsAndBranchScopedPredicates()
    {
        var sql = SqlVisitRepository.ProtectedSelectSql;

        Assert.Contains("FROM visits v WITH (UPDLOCK, HOLDLOCK)", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE v.id=@id AND v.branch_id=@branch_id", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("NOLOCK", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConditionalWriteUsesOutputCaptureAndThrowsWhenExpectedRowWasNotUpdated()
    {
        var sql = SqlVisitRepository.ConditionalUpdateSql;

        Assert.Contains("OUTPUT INSERTED.id INTO @updated(id)", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE id=@id AND branch_id=@branch_id AND status=@expected_status", sql, StringComparison.Ordinal);
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM @updated WHERE id=@id) THROW 51001", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@@ROWCOUNT", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConditionalWriteCommandBindsVisitBranchAndExpectedStatusAsTypedParameters()
    {
        var visit = new Visit { Id = 91, BranchId = 12 };
        var parameters = SqlVisitRepository.ConditionalUpdateParameters(visit, VisitStatus.Active);
        using var connection = new SqlConnection("Server=localhost;Database=Test;Integrated Security=True;TrustServerCertificate=True");
        using var command = SqlExecution.Command(connection, null, SqlVisitRepository.ConditionalUpdateSql, parameters);

        Assert.Equal("ACTIVE", GetParameter(command, "@expected_status").Value);
        Assert.Equal(SqlDbType.NVarChar, GetParameter(command, "@expected_status").SqlDbType);
        Assert.Equal(30, GetParameter(command, "@expected_status").Size);
        Assert.Equal(91L, GetParameter(command, "@id").Value);
        Assert.Equal(12L, GetParameter(command, "@branch_id").Value);
        Assert.Equal(SqlDbType.BigInt, GetParameter(command, "@id").SqlDbType);
        Assert.Equal(SqlDbType.BigInt, GetParameter(command, "@branch_id").SqlDbType);
    }

    [Fact]
    public async Task ProtectedReadRejectsMissingOrForeignScopeBeforeCreatingAConnection()
    {
        var repository = new SqlVisitRepository(new ThrowingConnectionFactory(), new EmptyTransactionAccessor(), new EmptyVisitorRepository());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.GetForUpdateInBranchAsync(91, 12, new FakeApplicationTransaction(), default));

        Assert.Contains("valid SQL Server transaction scope is required", exception.Message, StringComparison.Ordinal);
    }

    private static SqlParameter GetParameter(SqlCommand command, string name) => command.Parameters[name];

    private sealed class FakeApplicationTransaction : IApplicationTransaction;

    private sealed class ThrowingConnectionFactory : ISqlConnectionFactory
    {
        public SqlConnection CreateConnection() => throw new Xunit.Sdk.XunitException("Protected read must not create a new connection.");
    }

    private sealed class EmptyTransactionAccessor : ISqlTransactionAccessor
    {
        public ISqlTransactionScope? Current => null;
    }

    private sealed class EmptyVisitorRepository : IVisitorRepository
    {
        public Task<Visitor?> GetByIdAsync(long visitorId, CancellationToken cancellationToken) => Task.FromResult<Visitor?>(null);
        public Task<(IReadOnlyList<Visitor> Items, int Total)> SearchAsync(VisitorSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult<(IReadOnlyList<Visitor>, int)>(([], 0));
        public Task<bool> IdentificationExistsAsync(string normalizedIdentification, long? excludingVisitorId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task AddAsync(Visitor visitor, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SaveChangesAsync(Visitor visitor, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
