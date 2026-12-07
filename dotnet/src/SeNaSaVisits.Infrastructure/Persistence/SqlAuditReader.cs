using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlAuditReader(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IAuditReader
{
    public async Task<(IReadOnlyList<AuditLog> Items, int Total)> SearchAsync(
        AuditSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
    {
        var predicates = new List<string>();
        var parameters = new List<SqlParameter>();
        AddOptional(predicates, parameters, "actor_user_id", "@actor_user_id", SqlDbType.BigInt, criteria.ActorUserId);
        AddOptional(predicates, parameters, "action", "@action", SqlDbType.NVarChar, criteria.Action, 60);
        AddOptional(predicates, parameters, "entity_type", "@entity_type", SqlDbType.NVarChar, criteria.EntityType, 80);
        AddOptional(predicates, parameters, "entity_id", "@entity_id", SqlDbType.BigInt, criteria.EntityId);
        AddOptional(predicates, parameters, "branch_id", "@branch_id", SqlDbType.BigInt, criteria.BranchId);
        AddOptional(predicates, parameters, "created_at", "@date_from", SqlDbType.DateTime2, criteria.DateFromUtc, comparisonOperator: ">=");
        AddOptional(predicates, parameters, "created_at", "@date_to", SqlDbType.DateTime2, criteria.DateToUtc, comparisonOperator: "<");
        var where = predicates.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", predicates);
        var countSql = $"SELECT COUNT_BIG(1) FROM audit_logs{where};";
        var listSql = $"SELECT id, actor_user_id, action, entity_type, entity_id, branch_id, old_values, new_values, ip_address, user_agent, correlation_id, created_at FROM audit_logs{where} ORDER BY created_at DESC, id DESC OFFSET @offset ROWS FETCH NEXT @page_size ROWS ONLY;";
        parameters.Add(SqlExecution.Parameter("@offset", SqlDbType.BigInt, Math.Max(0L, (long)page - 1) * pageSize));
        parameters.Add(SqlExecution.Parameter("@page_size", SqlDbType.Int, pageSize));
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var count = SqlExecution.Command(connection, transaction, countSql,
                SqlExecution.CloneParameters(parameters.Where(p => p.ParameterName is not "@offset" and not "@page_size")));
            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            await using var list = SqlExecution.Command(connection, transaction, listSql, SqlExecution.CloneParameters(parameters));
            await using var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<AuditLog>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(Map(reader));
            return ((IReadOnlyList<AuditLog>)rows, total);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void AddOptional(List<string> predicates, List<SqlParameter> parameters, string column,
        string parameterName, SqlDbType type, object? value, int? size = null, string? comparisonOperator = null)
    {
        if (value is null) return;
        predicates.Add(comparisonOperator is null ? $"{column} = {parameterName}" : $"{column} {comparisonOperator} {parameterName}");
        parameters.Add(SqlExecution.Parameter(parameterName, type, value, size));
    }

    private static AuditLog Map(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("id")), ActorUserId = SqlExecution.NullableInt64(reader, "actor_user_id"),
        Action = reader.GetString(reader.GetOrdinal("action")), EntityType = reader.GetString(reader.GetOrdinal("entity_type")),
        EntityId = SqlExecution.NullableInt64(reader, "entity_id"), BranchId = SqlExecution.NullableInt64(reader, "branch_id"),
        OldValues = SqlExecution.NullableString(reader, "old_values"), NewValues = SqlExecution.NullableString(reader, "new_values"),
        IpAddress = SqlExecution.NullableString(reader, "ip_address"), UserAgent = SqlExecution.NullableString(reader, "user_agent"),
        CorrelationId = SqlExecution.NullableString(reader, "correlation_id"), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at")
    };
}
