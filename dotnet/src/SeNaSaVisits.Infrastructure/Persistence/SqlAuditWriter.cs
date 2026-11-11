using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlAuditWriter(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IAuditWriter
{
    public async Task AppendAsync(AuditLog auditLog, CancellationToken cancellationToken, IApplicationTransaction? transaction = null)
    {
        const string sql = """
            INSERT INTO audit_logs
                (actor_user_id, action, entity_type, entity_id, branch_id, old_values, new_values,
                 ip_address, user_agent, correlation_id, created_at)
            VALUES
                (@actor_user_id, @action, @entity_type, @entity_id, @branch_id, @old_values, @new_values,
                 @ip_address, @user_agent, @correlation_id, @created_at);
            """;
        await SqlExecution.WithConnectionAsync(factory, accessor, transaction, async (connection, dbTransaction) =>
        {
            await using var command = SqlExecution.Command(connection, dbTransaction, sql,
                SqlExecution.Parameter("@actor_user_id", System.Data.SqlDbType.BigInt, auditLog.ActorUserId),
                SqlExecution.Parameter("@action", System.Data.SqlDbType.NVarChar, auditLog.Action, 60),
                SqlExecution.Parameter("@entity_type", System.Data.SqlDbType.NVarChar, auditLog.EntityType, 80),
                SqlExecution.Parameter("@entity_id", System.Data.SqlDbType.BigInt, auditLog.EntityId),
                SqlExecution.Parameter("@branch_id", System.Data.SqlDbType.BigInt, auditLog.BranchId),
                SqlExecution.Parameter("@old_values", System.Data.SqlDbType.NVarChar, auditLog.OldValues),
                SqlExecution.Parameter("@new_values", System.Data.SqlDbType.NVarChar, auditLog.NewValues),
                SqlExecution.Parameter("@ip_address", System.Data.SqlDbType.VarChar, auditLog.IpAddress, 45),
                SqlExecution.Parameter("@user_agent", System.Data.SqlDbType.NVarChar, auditLog.UserAgent, 500),
                SqlExecution.Parameter("@correlation_id", System.Data.SqlDbType.NVarChar, auditLog.CorrelationId, 100),
                SqlExecution.Parameter("@created_at", System.Data.SqlDbType.DateTime2, auditLog.CreatedAt));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }
}
