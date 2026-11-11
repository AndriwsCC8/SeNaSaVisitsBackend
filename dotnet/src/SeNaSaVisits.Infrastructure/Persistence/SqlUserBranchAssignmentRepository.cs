using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlUserBranchAssignmentRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IUserBranchAssignmentRepository
{
    private const string AssignmentSelect = """
        SELECT a.id AS assignment_id, a.user_id, a.branch_id, a.valid_from, a.valid_until,
               a.assigned_by_user_id, a.reason, a.status, a.created_at, a.updated_at,
               b.id AS branch_id, b.code AS branch_code, b.name AS branch_name,
               b.branch_type_id, b.is_active AS branch_is_active
        FROM user_branch_assignments a
        INNER JOIN branches b ON b.id = a.branch_id
        """;

    public Task<IReadOnlyList<UserBranchAssignment>> ListForUserAsync(long userId, CancellationToken cancellationToken) =>
        QueryAsync($"{AssignmentSelect} WHERE a.user_id = @user_id ORDER BY a.valid_from DESC;", [SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId)], null, cancellationToken);

    public async Task<UserBranchAssignment?> GetByIdAsync(long assignmentId, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync($"{AssignmentSelect} WHERE a.id = @assignment_id;",
            [SqlExecution.Parameter("@assignment_id", SqlDbType.BigInt, assignmentId)], null, cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public Task<IReadOnlyList<UserBranchAssignment>> ListForOverlapCheckAsync(long userId, CancellationToken cancellationToken) =>
        QueryAsync($"{AssignmentSelect} WHERE a.user_id = @user_id;",
            [SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId)], null, cancellationToken);

    public async Task<IReadOnlyList<UserBranchAssignment>> GetHistoryForTransferAsync(long userId, IApplicationTransaction transaction, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT a.id AS assignment_id, a.user_id, a.branch_id, a.valid_from, a.valid_until,
                   a.assigned_by_user_id, a.reason, a.status, a.created_at, a.updated_at,
                   b.id AS branch_id, b.code AS branch_code, b.name AS branch_name,
                   b.branch_type_id, b.is_active AS branch_is_active
            FROM user_branch_assignments a WITH (UPDLOCK, HOLDLOCK)
            INNER JOIN branches b ON b.id = a.branch_id
            WHERE a.user_id = @user_id;
            """;
        return await QueryAsync(sql, [SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId)], transaction, cancellationToken).ConfigureAwait(false);
    }

    public Task SaveTransferChangeAsync(UserBranchAssignment assignment, IApplicationTransaction transaction, CancellationToken cancellationToken) =>
        ExecuteAsync("UPDATE user_branch_assignments SET valid_until = @valid_until, status = @status, updated_at = @updated_at WHERE id = @id;",
            [SqlExecution.Parameter("@valid_until", SqlDbType.DateTime2, assignment.ValidUntil), SqlExecution.Parameter("@status", SqlDbType.NVarChar, Status(assignment.Status), 30), SqlExecution.Parameter("@updated_at", SqlDbType.DateTime2, assignment.UpdatedAt), SqlExecution.Parameter("@id", SqlDbType.BigInt, assignment.Id)], transaction, cancellationToken);

    public async Task<UserBranchAssignment> AddTransferAssignmentAsync(UserBranchAssignment assignment, IApplicationTransaction transaction, CancellationToken cancellationToken)
    {
        await InsertAsync(assignment, transaction, cancellationToken).ConfigureAwait(false);
        return assignment;
    }

    public async Task AddAsync(UserBranchAssignment assignment, CancellationToken cancellationToken)
    {
        await InsertAsync(assignment, null, cancellationToken).ConfigureAwait(false);
    }

    public Task SaveChangesAsync(UserBranchAssignment assignment, CancellationToken cancellationToken) =>
        ExecuteAsync("UPDATE user_branch_assignments SET branch_id = @branch_id, valid_until = @valid_until, reason = @reason, status = @status, updated_at = @updated_at WHERE id = @id;",
            [SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, assignment.BranchId), SqlExecution.Parameter("@valid_until", SqlDbType.DateTime2, assignment.ValidUntil), SqlExecution.Parameter("@reason", SqlDbType.NVarChar, assignment.Reason, 500), SqlExecution.Parameter("@status", SqlDbType.NVarChar, Status(assignment.Status), 30), SqlExecution.Parameter("@updated_at", SqlDbType.DateTime2, assignment.UpdatedAt), SqlExecution.Parameter("@id", SqlDbType.BigInt, assignment.Id)], null, cancellationToken);

    private async Task InsertAsync(UserBranchAssignment assignment, IApplicationTransaction? transaction, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO user_branch_assignments
                (user_id, branch_id, valid_from, valid_until, assigned_by_user_id, reason, status, created_at, updated_at)
            OUTPUT INSERTED.id
            VALUES (@user_id, @branch_id, @valid_from, @valid_until, @assigned_by_user_id, @reason, @status, @created_at, @updated_at);
            """;
        assignment.Id = await SqlExecution.WithConnectionAsync(factory, accessor, transaction, async (connection, dbTransaction) =>
        {
            await using var command = SqlExecution.Command(connection, dbTransaction, sql,
                SqlExecution.Parameter("@user_id", SqlDbType.BigInt, assignment.UserId), SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, assignment.BranchId),
                SqlExecution.Parameter("@valid_from", SqlDbType.DateTime2, assignment.ValidFrom), SqlExecution.Parameter("@valid_until", SqlDbType.DateTime2, assignment.ValidUntil),
                SqlExecution.Parameter("@assigned_by_user_id", SqlDbType.BigInt, assignment.AssignedByUserId), SqlExecution.Parameter("@reason", SqlDbType.NVarChar, assignment.Reason, 500),
                SqlExecution.Parameter("@status", SqlDbType.NVarChar, Status(assignment.Status), 30), SqlExecution.Parameter("@created_at", SqlDbType.DateTime2, assignment.CreatedAt), SqlExecution.Parameter("@updated_at", SqlDbType.DateTime2, assignment.UpdatedAt));
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> ExecuteAsync(string sql, SqlParameter[] parameters, IApplicationTransaction? transaction, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, transaction, async (connection, dbTransaction) =>
        {
            await using var command = SqlExecution.Command(connection, dbTransaction, sql, parameters);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

    private async Task<IReadOnlyList<UserBranchAssignment>> QueryAsync(string sql, SqlParameter[] parameters, IApplicationTransaction? transaction, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, transaction, async (connection, dbTransaction) =>
        {
            await using var command = SqlExecution.Command(connection, dbTransaction, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<UserBranchAssignment>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(SqlMappings.MapAssignment(reader));
            return (IReadOnlyList<UserBranchAssignment>)rows;
        }, cancellationToken).ConfigureAwait(false);

    private static string Status(UserBranchAssignmentStatus status) => status switch
    {
        UserBranchAssignmentStatus.Active => "ACTIVE",
        UserBranchAssignmentStatus.Ended => "ENDED",
        UserBranchAssignmentStatus.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}
