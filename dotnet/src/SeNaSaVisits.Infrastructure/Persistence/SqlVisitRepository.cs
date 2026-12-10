using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;
using SeNaSaVisits.Domain.ValueObjects;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlVisitRepository(
    ISqlConnectionFactory factory,
    ISqlTransactionAccessor accessor,
    IVisitorRepository visitors) : IVisitRepository, IVisitReferenceReader
{
    internal const int ConditionalUpdateConflictErrorNumber = 51001;

    private const string Select = """
        SELECT v.id,v.visitor_id,v.branch_id,v.registered_by_user_id,v.entry_at,v.exit_at,v.reason_id,
               v.destination,v.visited_person,v.status,v.notes,v.completed_by_user_id,v.cancelled_by_user_id,
               v.cancelled_at,v.cancellation_reason,v.created_at,v.updated_at,v.registration_details,v.badge_return_pending,
               vi.identification AS visitor_identification,vi.first_name AS visitor_first_name,vi.last_name AS visitor_last_name,
               vi.phone AS visitor_phone,vi.email AS visitor_email,vi.company AS visitor_company,vi.visitor_type_id,
               vi.is_active AS visitor_is_active,vi.created_at AS visitor_created_at,vi.updated_at AS visitor_updated_at,
               b.code AS branch_code,b.name AS branch_name,b.branch_type_id,b.is_active AS branch_is_active,
               b.created_at AS branch_created_at,b.updated_at AS branch_updated_at,
               r.code AS reason_code,r.name AS reason_name,r.description AS reason_description,r.is_active AS reason_is_active,
               r.created_at AS reason_created_at,r.updated_at AS reason_updated_at,
               reg.id AS registered_user_id,reg.username AS registered_username,reg.first_name AS registered_first_name,reg.last_name AS registered_last_name,
               reg.email AS registered_email,reg.employee_code AS registered_employee_code,reg.password_hash AS registered_password_hash,
               reg.is_active AS registered_is_active,reg.created_at AS registered_created_at,reg.updated_at AS registered_updated_at,
               cb.id AS completed_user_id,cb.username AS completed_username,cb.first_name AS completed_first_name,cb.last_name AS completed_last_name,
               xb.id AS cancelled_user_id,xb.username AS cancelled_username,xb.first_name AS cancelled_first_name,xb.last_name AS cancelled_last_name
        FROM visits v
        INNER JOIN visitors vi ON vi.id=v.visitor_id
        INNER JOIN branches b ON b.id=v.branch_id
        INNER JOIN visit_reasons r ON r.id=v.reason_id
        INNER JOIN users reg ON reg.id=v.registered_by_user_id
        LEFT JOIN users cb ON cb.id=v.completed_by_user_id
        LEFT JOIN users xb ON xb.id=v.cancelled_by_user_id
        """;

    internal static string ProtectedSelectSql =>
        Select.Replace("FROM visits v", "FROM visits v WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal)
        + " WHERE v.id=@id AND v.branch_id=@branch_id;";

    internal const string ConditionalUpdateSql =
        "DECLARE @updated TABLE (id BIGINT NOT NULL); UPDATE visits SET entry_at=@entry_at,exit_at=@exit_at,reason_id=@reason_id,destination=@destination,visited_person=@visited_person,status=@status,notes=@notes,completed_by_user_id=@completed_by,cancelled_by_user_id=@cancelled_by,cancelled_at=@cancelled_at,cancellation_reason=@cancellation_reason,badge_return_pending=@badge_return_pending,updated_at=@updated_at OUTPUT INSERTED.id INTO @updated(id) WHERE id=@id AND branch_id=@branch_id AND status=@expected_status; IF NOT EXISTS (SELECT 1 FROM @updated WHERE id=@id) THROW 51001, 'Visit conditional update conflict.', 1;";

    public async Task<Visit?> GetInBranchAsync(long visitId, long branchId, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync($"{Select} WHERE v.id=@id AND v.branch_id=@branch_id;", [SqlExecution.Parameter("@id", SqlDbType.BigInt, visitId), SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, branchId)], cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public async Task<Visit?> GetForUpdateInBranchAsync(
        long visitId, long branchId, IApplicationTransaction transaction, CancellationToken cancellationToken)
    {
        var scope = RequireScope(transaction);
        var rows = await QueryAsync(ProtectedSelectSql,
            [SqlExecution.Parameter("@id", SqlDbType.BigInt, visitId), SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, branchId)],
            cancellationToken, scope).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public async Task<(IReadOnlyList<Visit> Items, int Total)> SearchInBranchAsync(VisitSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
    {
        var predicates = new List<string> { "v.branch_id=@branch_id" };
        var parameters = new List<SqlParameter> { SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, criteria.BranchId) };
        if (criteria.Status is not null) { predicates.Add("v.status=@status"); parameters.Add(SqlExecution.Parameter("@status", SqlDbType.NVarChar, criteria.Status, 30)); }
        if (criteria.VisitorId is not null) { predicates.Add("v.visitor_id=@visitor_id"); parameters.Add(SqlExecution.Parameter("@visitor_id", SqlDbType.BigInt, criteria.VisitorId)); }
        if (criteria.ReasonId is not null) { predicates.Add("v.reason_id=@reason_id"); parameters.Add(SqlExecution.Parameter("@reason_id", SqlDbType.BigInt, criteria.ReasonId)); }
        if (criteria.DateFromUtc is not null) { predicates.Add("v.entry_at>=@date_from"); parameters.Add(SqlExecution.Parameter("@date_from", SqlDbType.DateTime2, criteria.DateFromUtc)); }
        if (criteria.DateToUtc is not null) { predicates.Add("v.entry_at<@date_to"); parameters.Add(SqlExecution.Parameter("@date_to", SqlDbType.DateTime2, criteria.DateToUtc)); }
        if (criteria.BadgeNumber is not null)
        {
            predicates.Add("vi.is_active=1 AND UPPER(JSON_VALUE(v.registration_details, '$.BadgeNumber')) COLLATE Latin1_General_100_BIN2 = UPPER(@badge_number) COLLATE Latin1_General_100_BIN2");
            parameters.Add(SqlExecution.Parameter("@badge_number", SqlDbType.NVarChar, criteria.BadgeNumber, 50));
        }
        if (!string.IsNullOrWhiteSpace(criteria.Search))
        {
            predicates.Add("(vi.first_name LIKE @search OR vi.last_name LIKE @search OR vi.identification_normalized LIKE @search OR vi.company LIKE @search OR v.destination LIKE @search OR v.visited_person LIKE @search)");
            parameters.Add(SqlExecution.Parameter("@search", SqlDbType.NVarChar, $"%{criteria.Search.Trim()}%", 102));
        }
        var where = " WHERE " + string.Join(" AND ", predicates);
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var count = SqlExecution.Command(connection, transaction, $"SELECT COUNT_BIG(1) FROM visits v INNER JOIN visitors vi ON vi.id=v.visitor_id{where};", parameters.ToArray());
            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            var queryParameters = SqlExecution.CloneParameters(parameters)
                .Append(SqlExecution.Parameter("@offset", SqlDbType.BigInt, Math.Max(0L, (long)page - 1) * pageSize))
                .Append(SqlExecution.Parameter("@page_size", SqlDbType.Int, pageSize)).ToArray();
            await using var command = SqlExecution.Command(connection, transaction, $"{Select}{where} ORDER BY v.entry_at DESC,v.id DESC OFFSET @offset ROWS FETCH NEXT @page_size ROWS ONLY;", queryParameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var items = new List<Visit>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) items.Add(Map(reader));
            return ((IReadOnlyList<Visit>)items, total);
        }, cancellationToken).ConfigureAwait(false);
    }

    private const string BadgeIsReserved = "(v.status='ACTIVE' OR v.badge_return_pending=1)";

    public Task<IReadOnlyList<string>> GetReservedBadgeNumbersAsync(long branchId, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync<IReadOnlyList<string>>(factory, accessor, null, async (connection, transaction) =>
        {
            var sql = $"""
                SELECT DISTINCT badge.number
                FROM dbo.visits v
                CROSS APPLY (VALUES (JSON_VALUE(v.registration_details, '$.BadgeNumber'))) badge(number)
                WHERE v.branch_id=@branch_id AND {BadgeIsReserved} AND badge.number IS NOT NULL;
                """;
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, branchId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var numbers = new List<string>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                numbers.Add(reader.GetString(0));
            return numbers;
        }, cancellationToken);

    public async Task AddAsync(Visit visit, CancellationToken cancellationToken)
    {
        const string sql = "INSERT INTO visits (visitor_id,branch_id,registered_by_user_id,entry_at,exit_at,reason_id,destination,visited_person,status,notes,completed_by_user_id,cancelled_by_user_id,cancelled_at,cancellation_reason,created_at,updated_at,registration_details,badge_return_pending) OUTPUT INSERTED.id VALUES (@visitor_id,@branch_id,@registered_by,@entry_at,NULL,@reason_id,@destination,@visited_person,'ACTIVE',@notes,NULL,NULL,NULL,NULL,@created_at,@updated_at,@registration_details,@badge_return_pending);";
        var details = visit.RegistrationDetails is null ? null : JsonSerializer.Serialize(visit.RegistrationDetails);
        var parameters = Parameters(visit).Append(SqlExecution.Parameter("@registration_details", SqlDbType.NVarChar, details, -1)).ToArray();
        if (visit.RegistrationDetails?.BadgeNumber is not { } badge)
        {
            visit.Id = await ExecuteScalarIdAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            return;
        }

        visit.Id = await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            if (transaction is null) throw new InvalidOperationException("Badge assignment requires a transaction.");
            var check = $"""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource=@lock_resource, @LockMode='Exclusive',
                    @LockOwner='Transaction', @LockTimeout=10000;
                IF @result < 0 SELECT -1;
                ELSE SELECT CASE WHEN EXISTS (
                    SELECT 1 FROM dbo.visits v
                    WHERE v.branch_id=@branch_id
                      AND ((UPPER(JSON_VALUE(v.registration_details, '$.BadgeNumber')) COLLATE Latin1_General_100_BIN2 = UPPER(@badge) COLLATE Latin1_General_100_BIN2
                            AND {BadgeIsReserved})
                        OR (v.status='ACTIVE' AND @contractor=1 AND v.visitor_id=@visitor_id
                            AND (JSON_VALUE(v.registration_details, '$.VisitorTypeCode') IN ('CONTRATISTA','CONTRATISTA_PERMANENTE')
                                OR JSON_VALUE(v.registration_details, '$.VisitorType') IN (N'Contratista',N'Contratista permanente'))))
                ) THEN 0 ELSE 1 END;
                """;
            await using var guard = SqlExecution.Command(connection, transaction, check,
                SqlExecution.Parameter("@lock_resource", SqlDbType.NVarChar, $"SeNaSaVisits.Badges.{visit.BranchId}", 255),
                SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, visit.BranchId),
                SqlExecution.Parameter("@badge", SqlDbType.NVarChar, badge, 50),
                SqlExecution.Parameter("@visitor_id", SqlDbType.BigInt, visit.VisitorId),
                SqlExecution.Parameter("@contractor", SqlDbType.Bit, visit.RegistrationDetails.VisitorTypeCode is "CONTRATISTA" or "CONTRATISTA_PERMANENTE"));
            var available = Convert.ToInt32(await guard.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            if (available < 0) throw new ApplicationConflictException("Badge assignment is busy. Retry the operation.");
            if (available == 0) throw new ApplicationConflictException("The badge is still assigned or the contractor already has an active visit.");
            await using var insert = SqlExecution.Command(connection, transaction, sql, parameters);
            return Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SaveChangesAsync(
        Visit visit, VisitStatus expectedStatus, IApplicationTransaction transaction, CancellationToken cancellationToken)
    {
        var scope = RequireScope(transaction);
        try
        {
            await SqlExecution.WithConnectionAsync(factory, accessor, scope, async (connection, dbTransaction) =>
            {
                await using var command = SqlExecution.Command(connection, dbTransaction, ConditionalUpdateSql,
                    ConditionalUpdateParameters(visit, expectedStatus));
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqlException exception) when (exception.Number == ConditionalUpdateConflictErrorNumber)
        {
            return false;
        }
    }

    public Task<Visitor?> GetVisitorAsync(long visitorId, CancellationToken cancellationToken) => visitors.GetByIdAsync(visitorId, cancellationToken);

    public async Task<VisitReason?> GetReasonAsync(long reasonId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id AS reason_id, code AS reason_code, name AS reason_name, description AS reason_description,
                   is_active AS reason_is_active, created_at AS reason_created_at, updated_at AS reason_updated_at
            FROM visit_reasons WHERE id=@id;
            """;
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, SqlExecution.Parameter("@id", SqlDbType.BigInt, reasonId));
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapReason(reader) : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Branch?> GetBranchAsync(long branchId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id AS branch_id, code AS branch_code, name AS branch_name, branch_type_id,
                   is_active AS branch_is_active, created_at AS branch_created_at, updated_at AS branch_updated_at
            FROM branches WHERE id=@id;
            """;
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, SqlExecution.Parameter("@id", SqlDbType.BigInt, branchId));
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapBranch(reader) : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<User?> GetUserAsync(long userId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT id,username,email,first_name,last_name,employee_code,password_hash,is_active,deactivated_at,created_at,updated_at FROM users WHERE id=@id;";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, SqlExecution.Parameter("@id", SqlDbType.BigInt, userId));
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? new User
                {
                    Id = reader.GetInt64(reader.GetOrdinal("id")), Username = reader.GetString(reader.GetOrdinal("username")),
                    Email = SqlExecution.NullableString(reader, "email"), FirstName = reader.GetString(reader.GetOrdinal("first_name")), LastName = reader.GetString(reader.GetOrdinal("last_name")),
                    EmployeeCode = SqlExecution.NullableString(reader, "employee_code"), PasswordHash = reader.GetString(reader.GetOrdinal("password_hash")), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")),
                    DeactivatedAt = SqlExecution.NullableUtcDateTime(reader, "deactivated_at"), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
                }
                : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Visit>> QueryAsync(string sql, SqlParameter[] parameters, CancellationToken cancellationToken,
        IApplicationTransaction? explicitScope = null) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, explicitScope, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<Visit>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(Map(reader));
            return (IReadOnlyList<Visit>)rows;
        }, cancellationToken).ConfigureAwait(false);

    private static ISqlTransactionScope RequireScope(IApplicationTransaction transaction)
    {
        if (transaction is not SqlServerTransactionScope scope)
            throw new InvalidOperationException("A valid SQL Server transaction scope is required for visit mutations.");
        scope.ThrowIfUsable();
        return scope;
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

    private static SqlParameter[] Parameters(Visit visit) =>
    [
        SqlExecution.Parameter("@id", SqlDbType.BigInt, visit.Id), SqlExecution.Parameter("@visitor_id", SqlDbType.BigInt, visit.VisitorId), SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, visit.BranchId),
        SqlExecution.Parameter("@registered_by", SqlDbType.BigInt, visit.RegisteredByUserId), SqlExecution.Parameter("@entry_at", SqlDbType.DateTime2, visit.EntryAt), SqlExecution.Parameter("@exit_at", SqlDbType.DateTime2, visit.ExitAt),
        SqlExecution.Parameter("@reason_id", SqlDbType.BigInt, visit.ReasonId), SqlExecution.Parameter("@destination", SqlDbType.NVarChar, visit.Destination, 200), SqlExecution.Parameter("@visited_person", SqlDbType.NVarChar, visit.VisitedPerson, 200),
        SqlExecution.Parameter("@status", SqlDbType.NVarChar, Status(visit.Status), 30), SqlExecution.Parameter("@notes", SqlDbType.NVarChar, visit.Notes, 1000), SqlExecution.Parameter("@completed_by", SqlDbType.BigInt, visit.CompletedByUserId),
        SqlExecution.Parameter("@cancelled_by", SqlDbType.BigInt, visit.CancelledByUserId), SqlExecution.Parameter("@cancelled_at", SqlDbType.DateTime2, visit.CancelledAt), SqlExecution.Parameter("@cancellation_reason", SqlDbType.NVarChar, visit.CancellationReason, 500),
        SqlExecution.Parameter("@created_at", SqlDbType.DateTime2, visit.CreatedAt), SqlExecution.Parameter("@updated_at", SqlDbType.DateTime2, visit.UpdatedAt),
        SqlExecution.Parameter("@badge_return_pending", SqlDbType.Bit, visit.BadgeReturnPending)
    ];

    internal static SqlParameter[] ConditionalUpdateParameters(Visit visit, VisitStatus expectedStatus) =>
        Parameters(visit).Concat([SqlExecution.Parameter("@expected_status", SqlDbType.NVarChar, Status(expectedStatus), 30)]).ToArray();

    private static Visit Map(SqlDataReader reader)
    {
        var visitor = new Visitor
        {
            Id = reader.GetInt64(reader.GetOrdinal("visitor_id")), Identification = SqlExecution.NullableString(reader, "visitor_identification") is { } raw ? VisitorIdentification.From(raw) : null,
            FirstName = reader.GetString(reader.GetOrdinal("visitor_first_name")), LastName = reader.GetString(reader.GetOrdinal("visitor_last_name")),
            Phone = SqlExecution.NullableString(reader, "visitor_phone"), Email = SqlExecution.NullableString(reader, "visitor_email"), Company = SqlExecution.NullableString(reader, "visitor_company"),
            VisitorTypeId = SqlExecution.NullableInt64(reader, "visitor_type_id"), IsActive = reader.GetBoolean(reader.GetOrdinal("visitor_is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "visitor_created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "visitor_updated_at")
        };
        var branch = MapBranch(reader);
        var reason = MapReason(reader);
        var registered = MapUser(reader, "registered_user_id", "registered_username", "registered_first_name", "registered_last_name");
        var visit = new Visit
        {
            Id = reader.GetInt64(reader.GetOrdinal("id")), VisitorId = visitor.Id, Visitor = visitor, BranchId = branch.Id, Branch = branch,
            RegisteredByUserId = reader.GetInt64(reader.GetOrdinal("registered_by_user_id")), RegisteredBy = registered,
            EntryAt = SqlExecution.UtcDateTime(reader, "entry_at"), ReasonId = reason.Id, Reason = reason,
            Destination = SqlExecution.NullableString(reader, "destination"), VisitedPerson = SqlExecution.NullableString(reader, "visited_person"), Notes = SqlExecution.NullableString(reader, "notes"),
            RegistrationDetails = SqlExecution.NullableString(reader, "registration_details") is { } details
                ? JsonSerializer.Deserialize<VisitRegistrationDetails>(details) : null,
            CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at"),
            BadgeReturnPending = reader.GetBoolean(reader.GetOrdinal("badge_return_pending"))
        };
        var status = reader.GetString(reader.GetOrdinal("status"));
        if (status == "COMPLETED")
        {
            var completedId = SqlExecution.NullableInt64(reader, "completed_by_user_id");
            var exitAt = SqlExecution.NullableUtcDateTime(reader, "exit_at") ?? throw new InvalidOperationException("Completed visit is missing exit_at.");
            if (completedId is { } userId)
            {
                visit.Complete(userId, exitAt);
                visit.CompletedBy = reader.IsDBNull(reader.GetOrdinal("completed_username")) ? null : MapUser(reader, "completed_user_id", "completed_username", "completed_first_name", "completed_last_name");
            }
            else
            {
                visit.CompleteAutomatically(exitAt);
            }
        }
        else if (status == "CANCELLED")
        {
            var cancelledId = SqlExecution.NullableInt64(reader, "cancelled_by_user_id") ?? throw new InvalidOperationException("Cancelled visit is missing cancelled_by_user_id.");
            var cancelledAt = SqlExecution.NullableUtcDateTime(reader, "cancelled_at") ?? throw new InvalidOperationException("Cancelled visit is missing cancelled_at.");
            var cancellationReason = SqlExecution.NullableString(reader, "cancellation_reason") ?? throw new InvalidOperationException("Cancelled visit is missing cancellation_reason.");
            visit.Cancel(cancelledId, cancelledAt, cancellationReason);
            visit.CancelledBy = reader.IsDBNull(reader.GetOrdinal("cancelled_username")) ? null : MapUser(reader, "cancelled_user_id", "cancelled_username", "cancelled_first_name", "cancelled_last_name");
        }
        else if (status != "ACTIVE") throw new InvalidOperationException($"Unsupported visit status '{status}'.");
        visit.Validate();
        return visit;
    }

    private static User MapUser(SqlDataReader reader, string idColumn, string usernameColumn, string firstNameColumn, string lastNameColumn) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal(idColumn)), Username = reader.GetString(reader.GetOrdinal(usernameColumn)),
        FirstName = reader.GetString(reader.GetOrdinal(firstNameColumn)), LastName = reader.GetString(reader.GetOrdinal(lastNameColumn)),
        PasswordHash = "[not-loaded]", IsActive = true, CreatedAt = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), UpdatedAt = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)
    };

    private static Branch MapBranch(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("branch_id")), Code = reader.GetString(reader.GetOrdinal("branch_code")), Name = reader.GetString(reader.GetOrdinal("branch_name")), BranchTypeId = reader.GetInt64(reader.GetOrdinal("branch_type_id")), IsActive = reader.GetBoolean(reader.GetOrdinal("branch_is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "branch_created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "branch_updated_at")
    };

    private static VisitReason MapReason(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("reason_id")), Code = reader.GetString(reader.GetOrdinal("reason_code")), Name = reader.GetString(reader.GetOrdinal("reason_name")), Description = SqlExecution.NullableString(reader, "reason_description"), IsActive = reader.GetBoolean(reader.GetOrdinal("reason_is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "reason_created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "reason_updated_at")
    };

    private static string Status(Domain.Enums.VisitStatus status) => status switch
    {
        Domain.Enums.VisitStatus.Active => "ACTIVE", Domain.Enums.VisitStatus.Completed => "COMPLETED", Domain.Enums.VisitStatus.Cancelled => "CANCELLED", _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}
