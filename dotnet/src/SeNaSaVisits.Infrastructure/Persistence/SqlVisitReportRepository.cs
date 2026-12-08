using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlVisitReportRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IVisitReportReader
{
    private const string From = "FROM visits v INNER JOIN visitors vi ON vi.id=v.visitor_id INNER JOIN branches b ON b.id=v.branch_id INNER JOIN visit_reasons r ON r.id=v.reason_id INNER JOIN users u ON u.id=v.registered_by_user_id";

    public async Task<(IReadOnlyList<VisitReportRow> Items, int Total)> SearchAsync(VisitReportSearch filters, long? scopedBranchId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var built = BuildFilters(filters, scopedBranchId);
        const string projection = "SELECT v.id,v.entry_at,v.exit_at,v.status,v.destination,v.visited_person,v.notes,vi.id AS visitor_id,vi.identification AS visitor_identification,vi.first_name AS visitor_first_name,vi.last_name AS visitor_last_name,vi.company AS visitor_company,b.id AS branch_id,b.code AS branch_code,b.name AS branch_name,r.id AS reason_id,r.code AS reason_code,r.name AS reason_name,u.id AS registered_by_id,u.username,u.first_name AS registered_first_name,u.last_name AS registered_last_name,v.completed_by_user_id,v.cancelled_by_user_id,v.cancelled_at,v.cancellation_reason";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var count = SqlExecution.Command(connection, transaction, $"SELECT COUNT_BIG(1) {From}{built.Where};", SqlExecution.CloneParameters(built.Parameters));
            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            var queryParameters = SqlExecution.CloneParameters(built.Parameters)
                .Append(SqlExecution.Parameter("@offset", SqlDbType.BigInt, Math.Max(0L, (long)page - 1) * pageSize))
                .Append(SqlExecution.Parameter("@page_size", SqlDbType.Int, pageSize)).ToArray();
            await using var command = SqlExecution.Command(connection, transaction, $"{projection} {From}{built.Where} ORDER BY v.entry_at DESC,v.id DESC OFFSET @offset ROWS FETCH NEXT @page_size ROWS ONLY;", queryParameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var items = new List<VisitReportRow>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) items.Add(Map(reader));
            return ((IReadOnlyList<VisitReportRow>)items, total);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DistributionItem>> GroupAsync(VisitReportSearch filters, long? scopedBranchId, string groupBy, CancellationToken cancellationToken)
    {
        var built = BuildFilters(filters, scopedBranchId);
        var (select, group) = groupBy switch
        {
            "status" => ("v.status AS code,v.status AS label", "v.status"),
            "reason" => ("r.code AS code,r.name AS label", "r.code,r.name"),
            "registered_by" => ("u.username AS code,CONCAT(u.first_name,' ',u.last_name) AS label", "u.username,u.first_name,u.last_name"),
            "branch" => ("b.code AS code,b.name AS label", "b.code,b.name"),
            _ => throw new ArgumentOutOfRangeException(nameof(groupBy))
        };
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, $"SELECT {select},COUNT_BIG(1) AS total {From}{built.Where} GROUP BY {group};", built.Parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<DistributionItem>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(new DistributionItem(reader.GetString(reader.GetOrdinal("code")), reader.GetString(reader.GetOrdinal("label")), Convert.ToInt32(reader.GetInt64(reader.GetOrdinal("total")))));
            return (IReadOnlyList<DistributionItem>)rows;
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<VisitReportAnalytics> AnalyticsAsync(DateOnly month, long? scopedBranchId, CancellationToken cancellationToken)
    {
        // The Dominican Republic uses UTC-04 year-round for these reporting periods.
        DateTime UtcStart(DateOnly date) => date.ToDateTime(new TimeOnly(4, 0), DateTimeKind.Utc);
        const string sql = """
            SELECT CONVERT(char(7), DATEADD(hour, -4, entry_at), 120) AS period,
                COUNT(*) AS total, COUNT(DISTINCT visitor_id) AS unique_visitors,
                AVG(CASE WHEN status='COMPLETED' AND exit_at>=entry_at
                    THEN DATEDIFF_BIG(second, entry_at, exit_at)/60.0 END) AS average_minutes
            FROM visits
            WHERE entry_at>=@history AND entry_at<@end AND (@branch IS NULL OR branch_id=@branch)
            GROUP BY CONVERT(char(7), DATEADD(hour, -4, entry_at), 120)
            ORDER BY period;

            SELECT department.name, COUNT(*) AS total
            FROM visits
            CROSS APPLY (VALUES (COALESCE(NULLIF(TRIM(JSON_VALUE(registration_details,'$.Department')),N''),N'Sin departamento'))) AS department(name)
            WHERE entry_at>=@start AND entry_at<@end AND (@branch IS NULL OR branch_id=@branch)
            GROUP BY department.name
            ORDER BY total DESC, department.name;

            SELECT DATEPART(hour, DATEADD(hour, -4, entry_at)) AS local_hour, COUNT(*) AS total
            FROM visits
            WHERE entry_at>=@start AND entry_at<@end AND (@branch IS NULL OR branch_id=@branch)
            GROUP BY DATEPART(hour, DATEADD(hour, -4, entry_at))
            ORDER BY local_hour;
            """;

        return SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@history", SqlDbType.DateTime2, UtcStart(month.AddMonths(-5))),
                SqlExecution.Parameter("@start", SqlDbType.DateTime2, UtcStart(month)),
                SqlExecution.Parameter("@end", SqlDbType.DateTime2, UtcStart(month.AddMonths(1))),
                SqlExecution.Parameter("@branch", SqlDbType.BigInt, scopedBranchId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var months = new List<ReportMonthMetrics>();
            var departments = new List<DistributionItem>();
            var hours = new List<ReportHour>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                months.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : (double)reader.GetDecimal(3)));
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var name = reader.GetString(0);
                departments.Add(new(name, name, reader.GetInt32(1)));
            }
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                hours.Add(new(reader.GetInt32(0), reader.GetInt32(1)));
            return new VisitReportAnalytics(months, departments, hours);
        }, cancellationToken);
    }

    public Task<bool> BranchExistsAndIsActiveAsync(long branchId, CancellationToken cancellationToken) => ExistsAsync("SELECT TOP (1) 1 FROM branches WHERE id=@id AND is_active=1;", branchId, cancellationToken);
    public Task<bool> ReasonExistsAsync(long reasonId, CancellationToken cancellationToken) => ExistsAsync("SELECT TOP (1) 1 FROM visit_reasons WHERE id=@id;", reasonId, cancellationToken);
    public Task<bool> VisitorExistsAsync(long visitorId, CancellationToken cancellationToken) => ExistsAsync("SELECT TOP (1) 1 FROM visitors WHERE id=@id;", visitorId, cancellationToken);
    public Task<bool> UserExistsAsync(long userId, CancellationToken cancellationToken) => ExistsAsync("SELECT TOP (1) 1 FROM users WHERE id=@id;", userId, cancellationToken);

    private async Task<bool> ExistsAsync(string sql, long id, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, SqlExecution.Parameter("@id", SqlDbType.BigInt, id));
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        }, cancellationToken).ConfigureAwait(false);

    private static (string Where, SqlParameter[] Parameters) BuildFilters(VisitReportSearch filters, long? scopedBranchId)
    {
        var clauses = new List<string>();
        var parameters = new List<SqlParameter>();
        if (scopedBranchId is not null) { clauses.Add("v.branch_id=@scope_branch_id"); parameters.Add(SqlExecution.Parameter("@scope_branch_id", SqlDbType.BigInt, scopedBranchId)); }
        if (filters.BranchId is not null) { clauses.Add("v.branch_id=@branch_id"); parameters.Add(SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, filters.BranchId)); }
        if (filters.Status is not null) { clauses.Add("v.status=@status"); parameters.Add(SqlExecution.Parameter("@status", SqlDbType.NVarChar, filters.Status, 30)); }
        if (filters.ReasonId is not null) { clauses.Add("v.reason_id=@reason_id"); parameters.Add(SqlExecution.Parameter("@reason_id", SqlDbType.BigInt, filters.ReasonId)); }
        if (filters.VisitorId is not null) { clauses.Add("v.visitor_id=@visitor_id"); parameters.Add(SqlExecution.Parameter("@visitor_id", SqlDbType.BigInt, filters.VisitorId)); }
        if (filters.RegisteredByUserId is not null) { clauses.Add("v.registered_by_user_id=@registered_by"); parameters.Add(SqlExecution.Parameter("@registered_by", SqlDbType.BigInt, filters.RegisteredByUserId)); }
        if (filters.DateFromUtc is not null) { clauses.Add("v.entry_at>=@date_from"); parameters.Add(SqlExecution.Parameter("@date_from", SqlDbType.DateTime2, filters.DateFromUtc)); }
        if (filters.DateToUtc is not null) { clauses.Add("v.entry_at<@date_to"); parameters.Add(SqlExecution.Parameter("@date_to", SqlDbType.DateTime2, filters.DateToUtc)); }
        if (!string.IsNullOrWhiteSpace(filters.Search))
        {
            clauses.Add("(vi.identification_normalized LIKE @search OR vi.first_name LIKE @search OR vi.last_name LIKE @search OR vi.company LIKE @search OR v.destination LIKE @search OR v.visited_person LIKE @search)");
            parameters.Add(SqlExecution.Parameter("@search", SqlDbType.NVarChar, $"%{filters.Search.Trim()}%", 102));
        }
        return (clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses), parameters.ToArray());
    }

    private static VisitReportRow Map(SqlDataReader reader) => new(
        reader.GetInt64(reader.GetOrdinal("id")), SqlExecution.UtcDateTime(reader, "entry_at"), SqlExecution.NullableUtcDateTime(reader, "exit_at"), reader.GetString(reader.GetOrdinal("status")),
        SqlExecution.NullableString(reader, "destination"), SqlExecution.NullableString(reader, "visited_person"), SqlExecution.NullableString(reader, "notes"), reader.GetInt64(reader.GetOrdinal("visitor_id")),
        SqlExecution.NullableString(reader, "visitor_identification"), reader.GetString(reader.GetOrdinal("visitor_first_name")), reader.GetString(reader.GetOrdinal("visitor_last_name")), SqlExecution.NullableString(reader, "visitor_company"),
        reader.GetInt64(reader.GetOrdinal("branch_id")), reader.GetString(reader.GetOrdinal("branch_code")), reader.GetString(reader.GetOrdinal("branch_name")), reader.GetInt64(reader.GetOrdinal("reason_id")), reader.GetString(reader.GetOrdinal("reason_code")), reader.GetString(reader.GetOrdinal("reason_name")),
        reader.GetInt64(reader.GetOrdinal("registered_by_id")), reader.GetString(reader.GetOrdinal("username")), reader.GetString(reader.GetOrdinal("registered_first_name")), reader.GetString(reader.GetOrdinal("registered_last_name")),
        SqlExecution.NullableInt64(reader, "completed_by_user_id"), SqlExecution.NullableInt64(reader, "cancelled_by_user_id"), SqlExecution.NullableUtcDateTime(reader, "cancelled_at"), SqlExecution.NullableString(reader, "cancellation_reason"));
}
