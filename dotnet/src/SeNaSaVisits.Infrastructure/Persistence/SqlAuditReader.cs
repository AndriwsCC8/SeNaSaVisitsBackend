using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlAuditReader(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IAuditReader
{
    public async Task<(IReadOnlyList<AuditReadRow> Items, int Total)> SearchAsync(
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
        var listSql = $"""
            WITH audit_page AS (
                SELECT id, actor_user_id, action, entity_type, entity_id, branch_id, old_values, new_values,
                    ip_address, user_agent, correlation_id, created_at
                FROM audit_logs{where}
                ORDER BY created_at DESC, id DESC OFFSET @offset ROWS FETCH NEXT @page_size ROWS ONLY
            )
            SELECT log.*, actor.username AS actor_username, entity.username AS entity_username,
                actor_branch.name AS actor_branch_name
            FROM audit_page log
            LEFT JOIN users actor ON actor.id=log.actor_user_id
            LEFT JOIN users entity ON log.entity_type=N'User' AND entity.id=log.entity_id
            OUTER APPLY (
                SELECT TOP (1) a.branch_id
                FROM user_branch_assignments a
                WHERE a.user_id=log.actor_user_id AND a.status IN ('ACTIVE', 'ENDED')
                    AND a.valid_from<=log.created_at AND (a.valid_until IS NULL OR a.valid_until>log.created_at)
                ORDER BY a.valid_from DESC, a.id DESC
            ) assignment
            LEFT JOIN branches actor_branch ON actor_branch.id=assignment.branch_id
            ORDER BY log.created_at DESC, log.id DESC;
            """;
        parameters.Add(SqlExecution.Parameter("@offset", SqlDbType.BigInt, Math.Max(0L, (long)page - 1) * pageSize));
        parameters.Add(SqlExecution.Parameter("@page_size", SqlDbType.Int, pageSize));
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var count = SqlExecution.Command(connection, transaction, countSql,
                SqlExecution.CloneParameters(parameters.Where(p => p.ParameterName is not "@offset" and not "@page_size")));
            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            await using var list = SqlExecution.Command(connection, transaction, listSql, SqlExecution.CloneParameters(parameters));
            await using var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<AuditReadRow>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(new AuditReadRow(Map(reader), SqlExecution.NullableString(reader, "actor_username"),
                    SqlExecution.NullableString(reader, "entity_username"), SqlExecution.NullableString(reader, "actor_branch_name")));
            return ((IReadOnlyList<AuditReadRow>)rows, total);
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
