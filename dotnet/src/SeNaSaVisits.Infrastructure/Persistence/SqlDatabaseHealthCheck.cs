using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlDatabaseHealthCheck(ISqlConnectionFactory connections) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var connection = connections.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is 1 ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }
}
