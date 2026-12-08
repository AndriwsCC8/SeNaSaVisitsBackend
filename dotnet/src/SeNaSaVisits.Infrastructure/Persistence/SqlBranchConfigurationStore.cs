using System.Data;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlBranchConfigurationStore(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor)
    : IBranchConfigurationStore
{
    public Task<BranchConfiguration?> ReadAsync(long branchId, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync<BranchConfiguration?>(factory, accessor, null, async (connection, transaction) =>
        {
            const string sql = """
                SELECT id, name, phone, address, automatic_checkout, checkout_time, audit_enabled, idle_session_minutes
                FROM dbo.branches WHERE id=@id AND is_active=1;
                """;
            await using var cmd = SqlExecution.Command(connection, transaction, sql, SqlExecution.Parameter("@id", SqlDbType.BigInt, branchId));
            await using var row = await cmd.ExecuteReaderAsync(cancellationToken);
            return await row.ReadAsync(cancellationToken)
                ? new BranchConfiguration(row.GetInt64(0), row.GetString(1), SqlExecution.NullableString(row, "phone"),
                    SqlExecution.NullableString(row, "address"), row.GetBoolean(4), TimeOnly.FromTimeSpan(row.GetTimeSpan(5)),
                    row.GetBoolean(6), row.GetInt32(7))
                : null;
        }, cancellationToken);

    public Task<bool> SaveAsync(long branchId, BranchConfigurationUpdate update, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            const string sql = """
                UPDATE dbo.branches SET phone=@phone, address=@address, automatic_checkout=@automatic_checkout,
                    checkout_time=@checkout_time, audit_enabled=@audit_enabled, idle_session_minutes=@idle_minutes,
                    updated_at=SYSUTCDATETIME()
                WHERE id=@id AND is_active=1;
                """;
            await using var cmd = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@id", SqlDbType.BigInt, branchId),
                SqlExecution.Parameter("@phone", SqlDbType.NVarChar, update.Phone, 30),
                SqlExecution.Parameter("@address", SqlDbType.NVarChar, update.Address, 300),
                SqlExecution.Parameter("@automatic_checkout", SqlDbType.Bit, update.AutomaticCheckout),
                SqlExecution.Parameter("@checkout_time", SqlDbType.Time, update.CheckoutTime.ToTimeSpan()),
                SqlExecution.Parameter("@audit_enabled", SqlDbType.Bit, update.AuditEnabled),
                SqlExecution.Parameter("@idle_minutes", SqlDbType.Int, update.IdleSessionMinutes));
            return await cmd.ExecuteNonQueryAsync(cancellationToken) == 1;
        }, cancellationToken);

    public Task RunAutomaticCheckoutsAsync(DateTime utcNow, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            // Close only visits that already existed at the latest scheduled cutoff in Dominican time.
            const string sql = """
                DECLARE @closed TABLE (id bigint, branch_id bigint, exit_at datetime2);
                DECLARE @local_date date = CONVERT(date, DATEADD(hour, -4, @now));
                UPDATE v SET status='COMPLETED', exit_at=cutoff.exit_at, updated_at=@now
                OUTPUT inserted.id, inserted.branch_id, inserted.exit_at INTO @closed
                FROM dbo.visits v
                JOIN dbo.branches b ON b.id=v.branch_id
                CROSS APPLY (VALUES (DATEADD(minute, 240 + DATEDIFF(minute, CONVERT(time,'00:00'), b.checkout_time),
                    CONVERT(datetime2, @local_date)))) AS today(exit_at)
                CROSS APPLY (VALUES (CASE WHEN today.exit_at<=@now THEN today.exit_at
                    ELSE DATEADD(day, -1, today.exit_at) END)) AS cutoff(exit_at)
                WHERE b.is_active=1 AND b.automatic_checkout=1 AND v.status='ACTIVE' AND v.entry_at<=cutoff.exit_at
                    AND (TRY_CONVERT(date, JSON_VALUE(v.registration_details,'$.ExpectedEndDate')) IS NULL
                         OR TRY_CONVERT(date, JSON_VALUE(v.registration_details,'$.ExpectedEndDate')) <=
                            CONVERT(date, DATEADD(hour,-4,cutoff.exit_at)));

                INSERT dbo.audit_logs (action, entity_type, entity_id, branch_id, new_values, created_at)
                SELECT 'AUTO_CHECKOUT_VISIT', 'Visit', c.id, c.branch_id,
                    (SELECT 'COMPLETED' AS status, c.exit_at AS exit_at FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), @now
                FROM @closed c JOIN dbo.branches b ON b.id=c.branch_id
                WHERE b.audit_enabled=1;
                """;
            await using var cmd = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@now", SqlDbType.DateTime2, utcNow));
            return await cmd.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
}
