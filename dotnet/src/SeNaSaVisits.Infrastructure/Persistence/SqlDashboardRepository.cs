using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlDashboardRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IDashboardReader
{
    public async Task<DashboardAggregate> GetSummaryAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken)
    {
        var (where, parameters) = Filters(branchId, dateFromUtc, dateToUtc);
        const string select = "SELECT COUNT_BIG(1),COALESCE(SUM(CASE WHEN status='ACTIVE' THEN 1 ELSE 0 END),0),COALESCE(SUM(CASE WHEN status='COMPLETED' THEN 1 ELSE 0 END),0),COALESCE(SUM(CASE WHEN status='CANCELLED' THEN 1 ELSE 0 END),0),COUNT(DISTINCT visitor_id) FROM visits";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, $"{select}{where};", parameters);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return new DashboardAggregate(0, 0, 0, 0, 0);
            return new DashboardAggregate(Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)), Convert.ToInt32(reader.GetValue(2)), Convert.ToInt32(reader.GetValue(3)), Convert.ToInt32(reader.GetValue(4)));
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<DashboardDay>> GetVisitsByDayAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT CAST(entry_at AS date) AS visit_date,COUNT_BIG(1) AS total FROM visits{Filters(branchId, dateFromUtc, dateToUtc).Where} GROUP BY CAST(entry_at AS date) ORDER BY CAST(entry_at AS date);", Filters(branchId, dateFromUtc, dateToUtc).Parameters, reader => new DashboardDay(DateOnly.FromDateTime(reader.GetDateTime(reader.GetOrdinal("visit_date"))), Convert.ToInt32(reader.GetInt64(reader.GetOrdinal("total")))), cancellationToken);

    public Task<IReadOnlyList<DistributionItem>> GetVisitsByStatusAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT status AS code,status AS label,COUNT_BIG(1) AS total FROM visits{Filters(branchId, dateFromUtc, dateToUtc).Where} GROUP BY status ORDER BY status;", Filters(branchId, dateFromUtc, dateToUtc).Parameters, MapDistribution, cancellationToken);

    public Task<IReadOnlyList<DistributionItem>> GetVisitsByReasonAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT r.code,r.name AS label,COUNT_BIG(1) AS total FROM visits v INNER JOIN visit_reasons r ON r.id=v.reason_id{Filters(branchId, dateFromUtc, dateToUtc, "v.").Where} GROUP BY r.code,r.name ORDER BY r.name;", Filters(branchId, dateFromUtc, dateToUtc, "v.").Parameters, MapDistribution, cancellationToken);

    public Task<DashboardOperations> GetOperationsAsync(long? branchId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        const string sql = """
            WITH scoped AS (
                SELECT id,status,entry_at,exit_at,cancelled_at,
                    NULLIF(LTRIM(RTRIM(JSON_VALUE(registration_details,'$.Department'))),N'') AS area,
                    TRY_CONVERT(int,JSON_VALUE(registration_details,'$.EstimatedMinutes')) AS minutes,
                    TRY_CONVERT(date,JSON_VALUE(registration_details,'$.ExpectedEndDate')) AS end_date
                FROM dbo.visits
                WHERE (@branch_id IS NULL OR branch_id=@branch_id)
            ), deadlines AS (
                SELECT id,status,area,CASE
                    WHEN end_date < '9999-12-31' THEN DATEADD(hour,28,CONVERT(datetime2,end_date))
                    WHEN minutes BETWEEN 1 AND 1440 AND entry_at < '9999-12-30' THEN DATEADD(minute,minutes,entry_at)
                END AS due_at
                FROM scoped WHERE status='ACTIVE'
            ), alerts AS (
                SELECT TOP (3) id,N'OVERDUE' AS kind,due_at AS occurred_at,area
                FROM deadlines WHERE due_at < @now ORDER BY due_at DESC,id DESC
            ), activity AS (
                SELECT TOP (3) s.id,e.kind,e.occurred_at,s.area
                FROM scoped s CROSS APPLY (VALUES (N'ENTRY',s.entry_at),(N'EXIT',s.exit_at),(N'CANCELLED',s.cancelled_at)) e(kind,occurred_at)
                WHERE e.occurred_at <= @now
                ORDER BY e.occurred_at DESC,s.id DESC,e.kind
            )
            SELECT id,kind,occurred_at,area FROM alerts
            UNION ALL SELECT id,kind,occurred_at,area FROM activity
            ORDER BY occurred_at DESC,id DESC,kind;

            SELECT COALESCE(NULLIF(LTRIM(RTRIM(JSON_VALUE(registration_details,'$.Department'))),N''),N'Sin área registrada') AS area,
                   COUNT_BIG(*) AS active_visits
            FROM dbo.visits WHERE status='ACTIVE' AND entry_at <= @now AND (@branch_id IS NULL OR branch_id=@branch_id)
            GROUP BY COALESCE(NULLIF(LTRIM(RTRIM(JSON_VALUE(registration_details,'$.Department'))),N''),N'Sin área registrada')
            ORDER BY active_visits DESC,area;
            """;
        return SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, branchId),
                SqlExecution.Parameter("@now", SqlDbType.DateTime2, nowUtc));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var events = new List<DashboardEvent>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                events.Add(new DashboardEvent(reader.GetInt64(0), reader.GetString(1),
                    SqlExecution.UtcDateTime(reader, "occurred_at"), SqlExecution.NullableString(reader, "area")));
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            var areas = new List<DashboardArea>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                areas.Add(new DashboardArea(reader.GetString(0), Convert.ToInt32(reader.GetInt64(1))));
            return new DashboardOperations(events, areas);
        }, cancellationToken);
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, SqlParameter[] parameters, Func<SqlDataReader, T> map, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<T>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(map(reader));
            return (IReadOnlyList<T>)rows;
        }, cancellationToken).ConfigureAwait(false);

    private static (string Where, SqlParameter[] Parameters) Filters(long? branchId, DateTime? from, DateTime? to, string prefix = "")
    {
        var clauses = new List<string>();
        var parameters = new List<SqlParameter>();
        if (branchId is not null) { clauses.Add($"{prefix}branch_id=@branch_id"); parameters.Add(SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, branchId)); }
        if (from is not null) { clauses.Add($"{prefix}entry_at>=@date_from"); parameters.Add(SqlExecution.Parameter("@date_from", SqlDbType.DateTime2, from)); }
        if (to is not null) { clauses.Add($"{prefix}entry_at<@date_to"); parameters.Add(SqlExecution.Parameter("@date_to", SqlDbType.DateTime2, to)); }
        return (clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses), parameters.ToArray());
    }

    private static DistributionItem MapDistribution(SqlDataReader reader) => new(reader.GetString(reader.GetOrdinal("code")), reader.GetString(reader.GetOrdinal("label")), Convert.ToInt32(reader.GetInt64(reader.GetOrdinal("total"))));
}
