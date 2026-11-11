using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SeNaSaVisits.Infrastructure.Configuration;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlConnectionFactory(IOptions<SqlServerOptions> options) : ISqlConnectionFactory
{
    private readonly string connectionString = Validate(options.Value).ConnectionString;

    public SqlConnection CreateConnection() => new(connectionString);

    private static SqlServerOptions Validate(SqlServerOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value.ConnectionString))
        {
            throw new InvalidOperationException("SQL Server connection string is not configured.");
        }

        return value;
    }
}
