using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlAuthorizationRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) :
    IPermissionDataSource, IBranchAssignmentReader
{
    public Task<bool> HasActiveRoleAsync(long userId, string roleCode, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            const string sql = """
                SELECT TOP (1) 1 FROM user_roles ur
                JOIN roles r ON r.id=ur.role_id
                WHERE ur.user_id=@id AND ur.is_active=1 AND r.is_active=1 AND r.code=@role;
                """;
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@id", SqlDbType.BigInt, userId),
                SqlExecution.Parameter("@role", SqlDbType.NVarChar, roleCode, 50));
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        }, cancellationToken);

    public async Task<bool?> GetUserActiveAsync(long userId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT is_active FROM users WHERE id = @id;";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@id", SqlDbType.BigInt, userId));
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return value is null || value is DBNull ? (bool?)null : Convert.ToBoolean(value);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Permission?> GetPermissionAsync(string code, CancellationToken cancellationToken)
    {
        const string sql = "SELECT id, code, name, description, resource, action, scope, is_active, created_at, updated_at FROM permissions WHERE code = @code;";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@code", SqlDbType.NVarChar, code, 80));
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
            return new Permission
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")), Code = reader.GetString(reader.GetOrdinal("code")),
                Name = reader.GetString(reader.GetOrdinal("name")), Description = SqlExecution.NullableString(reader, "description"),
                Resource = reader.GetString(reader.GetOrdinal("resource")), Action = reader.GetString(reader.GetOrdinal("action")),
                Scope = SqlMappings.PermissionScope(reader.GetString(reader.GetOrdinal("scope"))),
                IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")),
                CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyCollection<UserPermission>> GetDirectGrantsAsync(long userId, long permissionId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT id, user_id, permission_id, branch_id, effect, valid_from, valid_until, assigned_by_user_id, is_active, created_at FROM user_permissions WHERE user_id = @user_id AND permission_id = @permission_id;";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId), SqlExecution.Parameter("@permission_id", SqlDbType.BigInt, permissionId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var result = new List<UserPermission>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(new UserPermission
                {
                    Id = reader.GetInt64(reader.GetOrdinal("id")), UserId = reader.GetInt64(reader.GetOrdinal("user_id")),
                    PermissionId = reader.GetInt64(reader.GetOrdinal("permission_id")), BranchId = SqlExecution.NullableInt64(reader, "branch_id"),
                    Effect = SqlMappings.PermissionEffect(reader.GetString(reader.GetOrdinal("effect"))),
                    ValidFrom = SqlExecution.UtcDateTime(reader, "valid_from"), ValidUntil = SqlExecution.NullableUtcDateTime(reader, "valid_until"),
                    AssignedByUserId = reader.GetInt64(reader.GetOrdinal("assigned_by_user_id")), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")),
                    CreatedAt = SqlExecution.UtcDateTime(reader, "created_at")
                });
            }
            return (IReadOnlyCollection<UserPermission>)result;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> HasActiveRoleGrantAsync(long userId, long permissionId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT TOP (1) 1
            FROM user_roles ur
            INNER JOIN roles r ON r.id = ur.role_id
            INNER JOIN role_permissions rp ON rp.role_id = r.id
            WHERE ur.user_id = @user_id AND ur.is_active = 1 AND r.is_active = 1
              AND rp.permission_id = @permission_id AND rp.is_active = 1;
            """;
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId), SqlExecution.Parameter("@permission_id", SqlDbType.BigInt, permissionId));
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CurrentBranchAssignment>> GetCurrentAssignmentsAsync(long userId, DateTime atUtc, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT a.id AS assignment_id, a.user_id, a.branch_id, a.valid_from, a.valid_until,
                   a.assigned_by_user_id, a.reason, a.status, a.created_at, a.updated_at,
                   b.id AS branch_id, b.code AS branch_code, b.name AS branch_name,
                   b.branch_type_id, b.is_active AS branch_is_active
            FROM user_branch_assignments a
            INNER JOIN branches b ON b.id = a.branch_id
            WHERE a.user_id = @user_id AND a.status = 'ACTIVE'
              AND a.valid_from <= @at_utc
              AND (a.valid_until IS NULL OR a.valid_until > @at_utc);
            """;
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId), SqlExecution.Parameter("@at_utc", SqlDbType.DateTime2, atUtc));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var result = new List<CurrentBranchAssignment>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var assignment = SqlMappings.MapAssignment(reader);
                result.Add(new CurrentBranchAssignment(assignment, assignment.Branch?.IsActive == true));
            }
            return (IReadOnlyList<CurrentBranchAssignment>)result;
        }, cancellationToken).ConfigureAwait(false);
    }
}
