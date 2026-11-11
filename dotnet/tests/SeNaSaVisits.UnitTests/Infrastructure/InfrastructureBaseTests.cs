using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Infrastructure.Configuration;
using SeNaSaVisits.Infrastructure.Extensions;
using SeNaSaVisits.Infrastructure.Persistence;

namespace SeNaSaVisits.UnitTests.Infrastructure;

public sealed class InfrastructureBaseTests
{
    [Fact]
    public void ServiceRegistrationDoesNotOpenAConnection()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SqlServer:ConnectionString"] = "Server=localhost;Database=Test;Integrated Security=True;TrustServerCertificate=True"
            })
            .Build();

        services.AddSeNaSaInfrastructure(configuration);
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<ISqlConnectionFactory>();
        using var connection = factory.CreateConnection();

        Assert.False(connection.State == System.Data.ConnectionState.Open);
    }

    [Fact]
    public void ServiceRegistrationResolvesVisitorAndCatalogAdapters()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SqlServer:ConnectionString"] = "Server=localhost;Database=Test;Integrated Security=True;TrustServerCertificate=True"
            })
            .Build();

        services.AddSeNaSaInfrastructure(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<SqlVisitorRepository>(scope.ServiceProvider.GetRequiredService<IVisitorRepository>());
        Assert.IsType<SqlVisitorTypeRepository>(scope.ServiceProvider.GetRequiredService<IVisitorTypeRepository>());
        Assert.IsType<SqlCatalogRepository>(scope.ServiceProvider.GetRequiredService<ICatalogReader>());
        Assert.IsType<SqlCatalogRepository>(scope.ServiceProvider.GetRequiredService<IBranchRepository>());
        Assert.IsType<SqlUserRepository>(scope.ServiceProvider.GetRequiredService<IUserRepository>());
        Assert.IsType<SqlUserRepository>(scope.ServiceProvider.GetRequiredService<IAuthenticationUserReader>());
        Assert.IsType<SeNaSaVisits.Infrastructure.Authentication.Argon2PasswordVerifier>(scope.ServiceProvider.GetRequiredService<IPasswordVerifier>());
        Assert.IsType<SqlRoleRepository>(scope.ServiceProvider.GetRequiredService<IRoleRepository>());
        Assert.IsType<SqlVisitRepository>(scope.ServiceProvider.GetRequiredService<IVisitRepository>());
        Assert.IsType<SqlVisitRepository>(scope.ServiceProvider.GetRequiredService<IVisitReferenceReader>());
        Assert.IsType<SqlDashboardRepository>(scope.ServiceProvider.GetRequiredService<IDashboardReader>());
        Assert.IsType<SqlVisitReportRepository>(scope.ServiceProvider.GetRequiredService<IVisitReportReader>());
    }

    [Fact]
    public void ConnectionFactoryCreatesClosedConnectionOnDemand()
    {
        var options = Options.Create(new SqlServerOptions
        {
            ConnectionString = "Server=localhost;Database=Test;Integrated Security=True"
        });
        var factory = new SqlConnectionFactory(options);

        using var connection = factory.CreateConnection();

        Assert.IsType<SqlConnection>(connection);
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
        Assert.Contains("Database=Test", connection.ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConnectionFactoryRejectsMissingConnectionStringBeforeOpeningAnything()
    {
        var options = Options.Create(new SqlServerOptions { ConnectionString = string.Empty });

        Assert.Throws<InvalidOperationException>(() => new SqlConnectionFactory(options));
    }

    [Fact]
    public async Task RunnerBeginsBeforeWorkUsesOneScopeCommitsAndDisposes()
    {
        var events = new List<string>();
        var scope = new FakeScope(events);
        var runner = CreateRunner(scope);
        IApplicationTransaction? received = null;

        var result = await runner.ExecuteWithTransactionAsync((transaction, _) =>
        {
            received = transaction;
            events.Add("work");
            return Task.FromResult(42);
        }, default);

        Assert.Equal(42, result);
        Assert.Same(scope, received);
        Assert.Equal(["begin", "work", "commit", "dispose"], events);
    }

    [Fact]
    public async Task RunnerRollsBackDisposesAndPreservesOriginalException()
    {
        var events = new List<string>();
        var scope = new FakeScope(events);
        var runner = CreateRunner(scope);
        var expected = new InvalidOperationException("original");

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteWithTransactionAsync<int>((_, _) => throw expected, default));

        Assert.Same(expected, actual);
        Assert.Equal(["begin", "rollback", "dispose"], events);
    }

    [Fact]
    public async Task RunnerRollsBackWhenTheScopeOperationFails()
    {
        var events = new List<string>();
        var scope = new FakeScope(events) { ThrowOnCommit = true };
        var runner = CreateRunner(scope);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteWithTransactionAsync<int>((_, _) => Task.FromResult(1), default));

        Assert.Contains("rollback", events);
        Assert.Contains("dispose", events);
        Assert.DoesNotContain("commit", events);
    }

    [Fact]
    public async Task NestedScopeIsRejectedBeforeOpeningAnotherTransaction()
    {
        var events = new List<string>();
        var scope = new FakeScope(events);
        var factory = new FakeScopeFactory(scope);
        var runner = new SqlServerTransactionRunner(factory, new AmbientSqlTransactionAccessor());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteWithTransactionAsync(async (_, token) =>
            {
                await runner.ExecuteWithTransactionAsync<int>((_, _) => Task.FromResult(1), token);
                return 1;
            }, default));

        Assert.Equal(1, factory.BeginCount);
        Assert.Equal(["begin", "rollback", "dispose"], events);
    }

    [Fact]
    public async Task AmbientAccessorIsClearedAfterSuccessAndFailure()
    {
        var accessor = new AmbientSqlTransactionAccessor();
        var scope = new FakeScope([]);
        var runner = new SqlServerTransactionRunner(new FakeScopeFactory(scope), accessor);

        await runner.ExecuteWithTransactionAsync((transaction, _) =>
        {
            Assert.Same(scope, accessor.Current);
            return Task.FromResult(1);
        }, default);
        Assert.Null(accessor.Current);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteWithTransactionAsync<int>((_, _) => throw new InvalidOperationException("failure"), default));
        Assert.Null(accessor.Current);
    }

    private static SqlServerTransactionRunner CreateRunner(FakeScope scope) =>
        new(new FakeScopeFactory(scope), new AmbientSqlTransactionAccessor());

    private sealed class FakeScopeFactory(FakeScope scope) : ISqlTransactionScopeFactory
    {
        public int BeginCount { get; private set; }
        public Task<ISqlTransactionScope> BeginAsync(CancellationToken cancellationToken)
        {
            BeginCount++;
            scope.Events.Add("begin");
            return Task.FromResult<ISqlTransactionScope>(scope);
        }
    }

    private sealed class FakeScope(List<string> events) : ISqlTransactionScope
    {
        public List<string> Events { get; } = events;
        public bool ThrowOnCommit { get; init; }
        public bool IsCompleted { get; private set; }
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnCommit) throw new InvalidOperationException("commit failure");
            Events.Add("commit");
            IsCompleted = true;
            return Task.CompletedTask;
        }
        public Task RollbackAsync(CancellationToken cancellationToken)
        {
            Events.Add("rollback");
            IsCompleted = true;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            Events.Add("dispose");
            return ValueTask.CompletedTask;
        }
    }
}
