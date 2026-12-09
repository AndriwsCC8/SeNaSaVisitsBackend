using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlUserRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IUserRepository, IAuthenticationUserReader
{
    public Task LockAdministrationAsync(CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            if (transaction is null)
                throw new InvalidOperationException("User administration requires an active transaction.");

            const string sql = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = N'SeNaSaVisits.UserAdministration',
                    @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
                SELECT @result;
                """;
            await using var command = SqlExecution.Command(connection, transaction, sql);
            if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) < 0)
                throw new ApplicationConflictException("User administration is busy. Retry the operation.");
            return true;
        }, cancellationToken);

    private const string UserColumns = """
        u.id,u.username,u.email,u.first_name,u.last_name,u.employee_code,u.password_hash,
               u.is_active,u.deactivated_at,u.created_at,u.updated_at,
               r.id AS role_id,r.code AS role_code,r.name AS role_name,r.description AS role_description,
               r.is_active AS role_is_active,r.created_at AS role_created_at,r.updated_at AS role_updated_at,
               a.id AS assignment_id,a.user_id AS assignment_user_id,a.branch_id AS assignment_branch_id,
               a.valid_from,a.valid_until,a.assigned_by_user_id,a.reason,a.status,
               a.created_at AS assignment_created_at,a.updated_at AS assignment_updated_at,
               b.id AS branch_id,b.code AS branch_code,b.name AS branch_name,b.branch_type_id,b.is_active AS branch_is_active
        """;

    private const string UserJoins = """
        LEFT JOIN user_roles ur ON ur.user_id = u.id AND ur.is_active = 1
        LEFT JOIN roles r ON r.id = ur.role_id
        LEFT JOIN user_branch_assignments a ON a.user_id = u.id
        LEFT JOIN branches b ON b.id = a.branch_id
        """;

    private const string UserSelect = "SELECT " + UserColumns + " FROM users u " + UserJoins;

    public async Task<User?> GetByIdAsync(long userId, CancellationToken cancellationToken)
    {
        var rows = await QueryUsersAsync($"{UserSelect} WHERE u.id = @id AND u.deleted_at IS NULL;", [SqlExecution.Parameter("@id", SqlDbType.BigInt, userId)], cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public async Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken)
    {
        var rows = await QueryUsersAsync($"{UserSelect} WHERE u.username = @username AND u.deleted_at IS NULL;",
            [SqlExecution.Parameter("@username", SqlDbType.NVarChar, username, 80)], cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public async Task<(IReadOnlyList<User> Items, int Total)> SearchAsync(UserSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
    {
        var predicates = new List<string> { "u.deleted_at IS NULL" };
        var parameters = new List<SqlParameter>();
        if (criteria.IsActive is not null) { predicates.Add("u.is_active = @is_active"); parameters.Add(SqlExecution.Parameter("@is_active", SqlDbType.Bit, criteria.IsActive)); }
        if (criteria.BranchId is not null)
        {
            predicates.Add("EXISTS (SELECT 1 FROM user_branch_assignments af WHERE af.user_id = u.id AND af.branch_id = @branch_id AND af.status = 'ACTIVE' AND af.valid_from <= @at_utc AND (af.valid_until IS NULL OR af.valid_until > @at_utc))");
            parameters.Add(SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, criteria.BranchId));
        }
        if (!string.IsNullOrWhiteSpace(criteria.RoleCode))
        {
            predicates.Add("EXISTS (SELECT 1 FROM user_roles urf INNER JOIN roles rf ON rf.id = urf.role_id WHERE urf.user_id = u.id AND urf.is_active = 1 AND rf.is_active = 1 AND rf.code = @role_code)");
            parameters.Add(SqlExecution.Parameter("@role_code", SqlDbType.NVarChar, criteria.RoleCode, 50));
        }
        if (!string.IsNullOrWhiteSpace(criteria.Search))
        {
            predicates.Add("(u.username LIKE @search OR u.first_name LIKE @search OR u.last_name LIKE @search OR u.employee_code LIKE @search)");
            parameters.Add(SqlExecution.Parameter("@search", SqlDbType.NVarChar, $"%{criteria.Search.Trim()}%", 102));
        }
        parameters.Add(SqlExecution.Parameter("@at_utc", SqlDbType.DateTime2, criteria.AtUtc));
        var where = " WHERE " + string.Join(" AND ", predicates);
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var count = SqlExecution.Command(connection, transaction, $"SELECT COUNT_BIG(1) FROM users u{where};", SqlExecution.CloneParameters(parameters));
            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            var listParameters = SqlExecution.CloneParameters(parameters)
                .Append(SqlExecution.Parameter("@offset", SqlDbType.BigInt, Math.Max(0L, (long)page - 1) * pageSize))
                .Append(SqlExecution.Parameter("@page_size", SqlDbType.Int, pageSize))
                .ToArray();
            // Page by user ID before joining history and roles, which can produce multiple rows per user.
            var pageSql = $"SELECT u.id FROM users u{where} ORDER BY u.id ASC OFFSET @offset ROWS FETCH NEXT @page_size ROWS ONLY";
            var listSql = $"""
                SELECT {UserColumns},last_login.created_at AS last_access_at
                FROM ({pageSql}) page
                INNER JOIN users u ON u.id = page.id
                OUTER APPLY (
                    SELECT TOP (1) a.created_at
                    FROM dbo.audit_logs a
                    WHERE a.actor_user_id = u.id AND a.action = N'LOGIN'
                    ORDER BY a.created_at DESC
                ) last_login
                {UserJoins}
                ORDER BY u.id ASC;
                """;
            await using var command = SqlExecution.Command(connection, transaction, listSql, listParameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var users = ReadUsers(reader, includeLastAccess: true);
            return ((IReadOnlyList<User>)users, total);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> UsernameExistsAsync(string username, long? excludingUserId, CancellationToken cancellationToken) => ExistsAsync("username", username, excludingUserId, cancellationToken);
    public Task<bool> EmailExistsAsync(string email, long? excludingUserId, CancellationToken cancellationToken) => ExistsAsync("email", email, excludingUserId, cancellationToken);
    public Task<bool> EmployeeCodeExistsAsync(string employeeCode, long? excludingUserId, CancellationToken cancellationToken) => ExistsAsync("employee_code", employeeCode, excludingUserId, cancellationToken);

    public async Task AddAsync(User user, CancellationToken cancellationToken)
    {
        const string sql = "INSERT INTO users (username,email,first_name,last_name,employee_code,password_hash,is_active,deactivated_at,created_at,updated_at) OUTPUT INSERTED.id VALUES (@username,@email,@first_name,@last_name,@employee_code,@password_hash,@is_active,@deactivated_at,@created_at,@updated_at);";
        user.Id = await ExecuteScalarIdAsync(sql, Parameters(user), cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveChangesAsync(User user, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE users SET username=@username,email=@email,first_name=@first_name,last_name=@last_name,employee_code=@employee_code,password_hash=@password_hash,is_active=@is_active,deactivated_at=@deactivated_at,updated_at=@updated_at,deleted_at=@deleted_at WHERE id=@id AND deleted_at IS NULL;";
        var parameters = Parameters(user, true).Append(SqlExecution.Parameter("@deleted_at", SqlDbType.DateTime2, user.DeletedAt)).ToArray();
        if (await ExecuteAsync(sql, parameters, cancellationToken).ConfigureAwait(false) == 0)
            throw new ApplicationNotFoundException("The requested user does not exist.");
    }

    private async Task<bool> ExistsAsync(string column, string value, long? excludingUserId, CancellationToken cancellationToken)
    {
        if (column is not ("username" or "email" or "employee_code")) throw new ArgumentOutOfRangeException(nameof(column));
        var sql = $"SELECT TOP (1) 1 FROM users WHERE {column} = @value AND (@excluded_id IS NULL OR id <> @excluded_id);";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, SqlExecution.Parameter("@value", SqlDbType.NVarChar, value, 254), SqlExecution.Parameter("@excluded_id", SqlDbType.BigInt, excludingUserId));
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<long> ExecuteScalarIdAsync(string sql, SqlParameter[] parameters, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);

    private Task<int> ExecuteAsync(string sql, SqlParameter[] parameters, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private async Task<IReadOnlyList<User>> QueryUsersAsync(string sql, SqlParameter[] parameters, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return (IReadOnlyList<User>)ReadUsers(reader);
        }, cancellationToken).ConfigureAwait(false);

    private static List<User> ReadUsers(SqlDataReader reader, bool includeLastAccess = false)
    {
        var users = new Dictionary<long, User>();
        while (reader.Read())
        {
            var userId = reader.GetInt64(reader.GetOrdinal("id"));
            if (!users.TryGetValue(userId, out var user))
            {
                user = new User
                {
                    Id = userId, Username = reader.GetString(reader.GetOrdinal("username")), Email = SqlExecution.NullableString(reader, "email"),
                    FirstName = reader.GetString(reader.GetOrdinal("first_name")), LastName = reader.GetString(reader.GetOrdinal("last_name")),
                    EmployeeCode = SqlExecution.NullableString(reader, "employee_code"), PasswordHash = reader.GetString(reader.GetOrdinal("password_hash")),
                    IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")), DeactivatedAt = SqlExecution.NullableUtcDateTime(reader, "deactivated_at"),
                    CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at"),
                    LastAccessAt = includeLastAccess ? SqlExecution.NullableUtcDateTime(reader, "last_access_at") : null
                };
                users.Add(userId, user);
            }
            if (!reader.IsDBNull(reader.GetOrdinal("role_id")))
            {
                var roleId = reader.GetInt64(reader.GetOrdinal("role_id"));
                if (user.UserRoles.All(item => item.RoleId != roleId))
                {
                    var role = new Role
                    {
                        Id = roleId, Code = reader.GetString(reader.GetOrdinal("role_code")), Name = reader.GetString(reader.GetOrdinal("role_name")),
                        Description = SqlExecution.NullableString(reader, "role_description"), IsActive = reader.GetBoolean(reader.GetOrdinal("role_is_active")),
                        CreatedAt = SqlExecution.UtcDateTime(reader, "role_created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "role_updated_at")
                    };
                    user.UserRoles.Add(new UserRole { RoleId = role.Id, Role = role, UserId = user.Id, IsActive = true });
                }
            }
            if (!reader.IsDBNull(reader.GetOrdinal("assignment_id")))
            {
                var assignmentId = reader.GetInt64(reader.GetOrdinal("assignment_id"));
                if (user.BranchAssignments.All(item => item.Id != assignmentId))
                {
                    var branch = new Branch
                    {
                        Id = reader.GetInt64(reader.GetOrdinal("branch_id")), Code = reader.GetString(reader.GetOrdinal("branch_code")), Name = reader.GetString(reader.GetOrdinal("branch_name")),
                        BranchTypeId = reader.GetInt64(reader.GetOrdinal("branch_type_id")), IsActive = reader.GetBoolean(reader.GetOrdinal("branch_is_active"))
                    };
                    user.BranchAssignments.Add(new UserBranchAssignment
                    {
                        Id = assignmentId, UserId = user.Id, BranchId = branch.Id, Branch = branch,
                        ValidFrom = SqlExecution.UtcDateTime(reader, "valid_from"), ValidUntil = SqlExecution.NullableUtcDateTime(reader, "valid_until"),
                        AssignedByUserId = reader.GetInt64(reader.GetOrdinal("assigned_by_user_id")), Reason = SqlExecution.NullableString(reader, "reason"),
                        Status = SqlMappings.AssignmentStatus(reader.GetString(reader.GetOrdinal("status"))),
                        CreatedAt = SqlExecution.UtcDateTime(reader, "assignment_created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "assignment_updated_at")
                    });
                }
            }
        }
        return users.Values.ToList();
    }

    private static SqlParameter[] Parameters(User user, bool includeId = false) =>
    [
        SqlExecution.Parameter("@id", SqlDbType.BigInt, user.Id), SqlExecution.Parameter("@username", SqlDbType.NVarChar, user.Username, 80),
        SqlExecution.Parameter("@email", SqlDbType.NVarChar, user.Email, 254), SqlExecution.Parameter("@first_name", SqlDbType.NVarChar, user.FirstName, 100),
        SqlExecution.Parameter("@last_name", SqlDbType.NVarChar, user.LastName, 100), SqlExecution.Parameter("@employee_code", SqlDbType.NVarChar, user.EmployeeCode, 50),
        SqlExecution.Parameter("@password_hash", SqlDbType.NVarChar, user.PasswordHash, 255), SqlExecution.Parameter("@is_active", SqlDbType.Bit, user.IsActive),
        SqlExecution.Parameter("@deactivated_at", SqlDbType.DateTime2, user.DeactivatedAt), SqlExecution.Parameter("@created_at", SqlDbType.DateTime2, user.CreatedAt), SqlExecution.Parameter("@updated_at", SqlDbType.DateTime2, user.UpdatedAt)
    ];
}

public sealed class SqlRoleRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IRoleRepository
{
    public async Task<Role?> GetByCodeAsync(string roleCode, CancellationToken cancellationToken)
    {
        const string sql = "SELECT id,code,name,description,is_active,created_at,updated_at FROM roles WHERE code = @code;";
        var rows = await QueryAsync(sql, [SqlExecution.Parameter("@code", SqlDbType.NVarChar, roleCode, 50)], cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public Task<IReadOnlyList<Role>> ListActiveForUserAsync(long userId, CancellationToken cancellationToken) =>
        QueryAsync("SELECT r.id,r.code,r.name,r.description,r.is_active,r.created_at,r.updated_at FROM user_roles ur INNER JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=@user_id AND ur.is_active=1 AND r.is_active=1 ORDER BY r.id;", [SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId)], cancellationToken);

    public async Task ReplaceActiveRoleAsync(long userId, Role role, long assignedByUserId, DateTime atUtc, CancellationToken cancellationToken)
    {
        await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var revoke = SqlExecution.Command(connection, transaction, "UPDATE user_roles SET is_active=0,revoked_at=@at,updated_at=@at WHERE user_id=@user_id AND is_active=1;", SqlExecution.Parameter("@at", SqlDbType.DateTime2, atUtc), SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId));
            await revoke.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await using var insert = SqlExecution.Command(connection, transaction, "INSERT INTO user_roles (user_id,role_id,assigned_by_user_id,assigned_at,revoked_at,is_active,created_at,updated_at) VALUES (@user_id,@role_id,@assigned_by,@at,NULL,1,@at,@at);", SqlExecution.Parameter("@user_id", SqlDbType.BigInt, userId), SqlExecution.Parameter("@role_id", SqlDbType.BigInt, role.Id), SqlExecution.Parameter("@assigned_by", SqlDbType.BigInt, assignedByUserId), SqlExecution.Parameter("@at", SqlDbType.DateTime2, atUtc));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Role>> QueryAsync(string sql, SqlParameter[] parameters, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var result = new List<Role>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(MapRole(reader));
            return (IReadOnlyList<Role>)result;
        }, cancellationToken).ConfigureAwait(false);

    internal static Role MapRole(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("id")), Code = reader.GetString(reader.GetOrdinal("code")), Name = reader.GetString(reader.GetOrdinal("name")),
        Description = SqlExecution.NullableString(reader, "description"), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
    };
}
