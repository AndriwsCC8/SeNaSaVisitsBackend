using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Persistence;

internal static class SqlExecution
{
    public static async Task<T> WithConnectionAsync<T>(
        ISqlConnectionFactory factory,
        ISqlTransactionAccessor accessor,
        IApplicationTransaction? explicitScope,
        Func<SqlConnection, SqlTransaction?, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var scope = explicitScope as ISqlTransactionScope ?? accessor.Current;
        if (scope is SqlServerTransactionScope sqlScope)
        {
            sqlScope.ThrowIfUsable();
            return await operation(sqlScope.Connection, sqlScope.Transaction).ConfigureAwait(false);
        }

        if (scope is not null)
        {
            throw new InvalidOperationException("The transaction scope is not a SQL Server scope owned by Infrastructure.");
        }

        await using var connection = factory.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await operation(connection, null).ConfigureAwait(false);
    }

    public static SqlCommand Command(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        params SqlParameter[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;
        command.Parameters.AddRange(parameters);
        return command;
    }

    public static SqlParameter Parameter(string name, SqlDbType type, object? value, int? size = null)
    {
        var parameter = new SqlParameter(name, type) { Value = value ?? DBNull.Value };
        if (size is not null) parameter.Size = size.Value;
        return parameter;
    }

    public static SqlParameter[] CloneParameters(IEnumerable<SqlParameter> parameters) =>
        parameters.Select(parameter => Parameter(parameter.ParameterName, parameter.SqlDbType,
            parameter.Value is DBNull ? null : parameter.Value, parameter.Size > 0 ? parameter.Size : null)).ToArray();

    public static DateTime UtcDateTime(SqlDataReader reader, string column)
    {
        return DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal(column)), DateTimeKind.Utc);
    }

    public static DateTime? NullableUtcDateTime(SqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal)
            ? null
            : DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
    }

    public static string? NullableString(SqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    public static long? NullableInt64(SqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
    }
}
