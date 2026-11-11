using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlCatalogRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : ICatalogReader, IBranchRepository
{
    public async Task<Branch?> GetByIdAsync(long branchId, CancellationToken cancellationToken)
    {
        var rows = await ListBranchesAsync(branchId, true, cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public Task<IReadOnlyList<Branch>> ListBranchesAsync(long? branchId, bool includeInactive, CancellationToken cancellationToken)
    {
        var filter = branchId is null ? "" : " AND b.id = @branch_id";
        var active = includeInactive ? "" : " AND b.is_active = 1";
        const string select = "SELECT b.id,b.code,b.name,b.branch_type_id,b.region,b.address,b.phone,b.is_active,b.created_at,b.updated_at FROM branches b WHERE 1=1";
        return QueryAsync($"{select}{active}{filter} ORDER BY b.name,b.id;", branchId is null ? [] : [SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, branchId)], MapBranch, cancellationToken);
    }

    public Task<IReadOnlyList<BranchType>> ListBranchTypesAsync(bool includeInactive, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT id,code,name,description,is_active,created_at,updated_at FROM branch_types{(includeInactive ? "" : " WHERE is_active = 1")} ORDER BY name,id;", [], MapBranchType, cancellationToken);

    public Task<IReadOnlyList<VisitorType>> ListVisitorTypesAsync(bool includeInactive, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT id,code,name,description,is_active,created_at,updated_at FROM visitor_types{(includeInactive ? "" : " WHERE is_active = 1")} ORDER BY name,id;", [], SqlVisitorTypeRepository.Map, cancellationToken);

    public Task<IReadOnlyList<VisitReason>> ListVisitReasonsAsync(bool includeInactive, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT id,code,name,description,is_active,created_at,updated_at FROM visit_reasons{(includeInactive ? "" : " WHERE is_active = 1")} ORDER BY name,id;", [], MapVisitReason, cancellationToken);

    public Task<IReadOnlyList<Role>> ListRolesAsync(bool includeInactive, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT id,code,name,description,is_active,created_at,updated_at FROM roles{(includeInactive ? "" : " WHERE is_active = 1")} ORDER BY name,id;", [], MapRole, cancellationToken);

    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, SqlParameter[] parameters, Func<SqlDataReader, T> map, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<T>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(map(reader));
            return (IReadOnlyList<T>)rows;
        }, cancellationToken).ConfigureAwait(false);

    private static Branch MapBranch(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("id")), Code = reader.GetString(reader.GetOrdinal("code")), Name = reader.GetString(reader.GetOrdinal("name")),
        BranchTypeId = reader.GetInt64(reader.GetOrdinal("branch_type_id")), Region = SqlExecution.NullableString(reader, "region"), Address = SqlExecution.NullableString(reader, "address"),
        Phone = SqlExecution.NullableString(reader, "phone"), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
    };

    private static Role MapRole(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("id")), Code = reader.GetString(reader.GetOrdinal("code")), Name = reader.GetString(reader.GetOrdinal("name")),
        Description = SqlExecution.NullableString(reader, "description"), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
    };

    private static BranchType MapBranchType(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("id")), Code = reader.GetString(reader.GetOrdinal("code")), Name = reader.GetString(reader.GetOrdinal("name")),
        Description = SqlExecution.NullableString(reader, "description"), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
    };

    private static VisitReason MapVisitReason(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("id")), Code = reader.GetString(reader.GetOrdinal("code")), Name = reader.GetString(reader.GetOrdinal("name")),
        Description = SqlExecution.NullableString(reader, "description"), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
    };
}
