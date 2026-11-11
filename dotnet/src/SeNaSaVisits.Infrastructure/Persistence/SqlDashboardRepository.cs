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
