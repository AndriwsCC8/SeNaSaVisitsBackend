using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.ValueObjects;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlVisitorTypeRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IVisitorTypeRepository
{
    public async Task<VisitorType?> GetByIdAsync(long visitorTypeId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT id, code, name, description, is_active, created_at, updated_at FROM visitor_types WHERE id = @id;";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql, SqlExecution.Parameter("@id", SqlDbType.BigInt, visitorTypeId));
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static VisitorType Map(SqlDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("id")), Code = reader.GetString(reader.GetOrdinal("code")),
        Name = reader.GetString(reader.GetOrdinal("name")), Description = SqlExecution.NullableString(reader, "description"),
        IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
    };
}

public sealed class SqlVisitorRepository(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : IVisitorRepository
{
    private const string Select = """
        SELECT v.id, v.identification, v.identification_normalized, v.first_name, v.last_name,
               v.phone, v.email, v.company, v.visitor_type_id, v.created_branch_id, v.is_active, v.created_at, v.updated_at,
               t.id AS type_id, t.code AS type_code, t.name AS type_name, t.description AS type_description,
               t.is_active AS type_is_active, t.created_at AS type_created_at, t.updated_at AS type_updated_at
        FROM visitors v LEFT JOIN visitor_types t ON t.id = v.visitor_type_id
        """;

    public async Task<Visitor?> GetByIdAsync(long visitorId, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync($"{Select} WHERE v.id = @id;", [SqlExecution.Parameter("@id", SqlDbType.BigInt, visitorId)], null, cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    public async Task<(IReadOnlyList<Visitor> Items, int Total)> SearchAsync(VisitorSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
    {
        var predicates = new List<string>();
        var parameters = new List<SqlParameter>();
        if (criteria.VisitorId is not null)
        {
            predicates.Add("v.id=@visitor_id");
            parameters.Add(SqlExecution.Parameter("@visitor_id", SqlDbType.BigInt, criteria.VisitorId));
        }
        const string branchPredicate = """
            (v.created_branch_id=@branch_id OR EXISTS (
                SELECT 1 FROM dbo.visits history WHERE history.visitor_id=v.id AND history.branch_id=@branch_id))
            """;
        if (criteria.BranchId is not null)
        {
            parameters.Add(SqlExecution.Parameter("@branch_id", SqlDbType.BigInt, criteria.BranchId));
            if (!criteria.AllowExactDocumentLookup) predicates.Add(branchPredicate);
        }
        if (criteria.IsActive is not null) { predicates.Add("v.is_active = @is_active"); parameters.Add(SqlExecution.Parameter("@is_active", SqlDbType.Bit, criteria.IsActive)); }
        if (criteria.VisitorTypeId is not null) { predicates.Add("v.visitor_type_id = @visitor_type_id"); parameters.Add(SqlExecution.Parameter("@visitor_type_id", SqlDbType.BigInt, criteria.VisitorTypeId)); }
        if (!string.IsNullOrWhiteSpace(criteria.Search))
        {
            parameters.Add(SqlExecution.Parameter("@pattern", SqlDbType.NVarChar, $"%{criteria.Search.Trim()}%", 102));
            var document = VisitorIdentification.From(criteria.Search)?.NormalizedValue;
            var exactDocument = "v.identification_normalized = @document";
            var columns = "v.first_name LIKE @pattern OR v.last_name LIKE @pattern OR CONCAT(v.first_name, ' ', v.last_name) LIKE @pattern OR v.identification_normalized LIKE @pattern OR v.identification_normalized = @document OR v.company LIKE @pattern";
            parameters.Add(SqlExecution.Parameter("@document", SqlDbType.NVarChar, document, 100));
            if (CedulaDigits(document) is { } digits)
            {
                exactDocument = "v.identification_normalized IN (@digits, @formatted_document)";
                parameters.Add(SqlExecution.Parameter("@digits", SqlDbType.NVarChar, digits, 11));
                parameters.Add(SqlExecution.Parameter("@formatted_document", SqlDbType.NVarChar, FormatCedula(digits), 13));
            }
            if (criteria.IncludeContact) columns += " OR v.email LIKE @pattern OR v.phone LIKE @pattern";
            predicates.Add(criteria.AllowExactDocumentLookup && criteria.BranchId is not null
                ? $"(({branchPredicate} AND ({columns} OR {exactDocument})) OR {exactDocument})"
                : $"({columns} OR {exactDocument})");
        }
        var where = predicates.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", predicates);
        var countSql = $"SELECT COUNT_BIG(1) FROM visitors v{where};";
        var pageSql = $"{Select}{where} ORDER BY v.id OFFSET @offset ROWS FETCH NEXT @page_size ROWS ONLY";
        var listSql = criteria.IncludeVisitSummary ? $"""
            WITH visitor_page AS ({pageSql})
            SELECT p.*, summary.branch_visit_count, summary.last_branch_visit_at
            FROM visitor_page p
            CROSS APPLY (
                SELECT COUNT_BIG(*) AS branch_visit_count, MAX(v.entry_at) AS last_branch_visit_at
                FROM dbo.visits v WHERE v.visitor_id=p.id AND v.branch_id=@branch_id
            ) summary
            ORDER BY p.id;
            """ : pageSql + ";";
        parameters.Add(SqlExecution.Parameter("@offset", SqlDbType.Int, Math.Max(0, page - 1) * pageSize));
        parameters.Add(SqlExecution.Parameter("@page_size", SqlDbType.Int, pageSize));
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var count = SqlExecution.Command(connection, transaction, countSql,
                SqlExecution.CloneParameters(parameters.Where(p => p.ParameterName is not "@offset" and not "@page_size")));
            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            await using var command = SqlExecution.Command(connection, transaction, listSql, SqlExecution.CloneParameters(parameters));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var items = new List<Visitor>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) items.Add(Map(reader, criteria.IncludeVisitSummary));
            return ((IReadOnlyList<Visitor>)items, total);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> IdentificationExistsAsync(string normalizedIdentification, long? excludingVisitorId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT TOP (1) 1 FROM visitors WHERE identification_normalized = @normalized AND (@excluded_id IS NULL OR id <> @excluded_id);";
        return await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@normalized", SqlDbType.NVarChar, normalizedIdentification, 50), SqlExecution.Parameter("@excluded_id", SqlDbType.BigInt, excludingVisitorId));
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task AddAsync(Visitor visitor, CancellationToken cancellationToken)
    {
        const string sql = "INSERT INTO visitors (identification,identification_normalized,first_name,last_name,phone,email,company,visitor_type_id,created_branch_id,is_active,created_at,updated_at) OUTPUT INSERTED.id VALUES (@identification,@normalized,@first_name,@last_name,@phone,@email,@company,@type_id,@created_branch_id,@active,@created_at,@updated_at);";
        visitor.Id = await SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            var parameters = Parameters(visitor);
            await EnsureCedulaAvailableAsync(connection, transaction, visitor, cancellationToken).ConfigureAwait(false);
            await EnsurePhoneAvailableAsync(connection, transaction, visitor, cancellationToken).ConfigureAwait(false);
            await using var command = SqlExecution.Command(connection, transaction, sql, parameters);
            try
            {
                return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (SqlException exception) when (IsDuplicateIdentification(exception))
            {
                throw new ApplicationConflictException("The identification is already registered.");
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task SaveChangesAsync(Visitor visitor, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync(factory, accessor, null, async (connection, transaction) =>
        {
            const string sql = "UPDATE visitors SET identification=@identification,identification_normalized=@normalized,first_name=@first_name,last_name=@last_name,phone=@phone,email=@email,company=@company,visitor_type_id=@type_id,is_active=@active,updated_at=@updated_at WHERE id=@id;";
            await EnsureCedulaAvailableAsync(connection, transaction, visitor, cancellationToken).ConfigureAwait(false);
            await EnsurePhoneAvailableAsync(connection, transaction, visitor, cancellationToken).ConfigureAwait(false);
            await using var command = SqlExecution.Command(connection, transaction, sql, Parameters(visitor, true));
            try
            {
                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SqlException exception) when (IsDuplicateIdentification(exception))
            {
                throw new ApplicationConflictException("The identification is already registered.");
            }
        }, cancellationToken);

    private static bool IsDuplicateIdentification(SqlException exception) =>
        (exception.Number is 2601 or 2627) &&
        exception.Message.Contains("ux_visitors_identification_normalized", StringComparison.OrdinalIgnoreCase);

    private static string? CedulaDigits(string? identification)
    {
        var digits = identification?.Replace("-", "", StringComparison.Ordinal);
        return digits is { Length: 11 } && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    private static string FormatCedula(string digits) => $"{digits[..3]}-{digits[3..10]}-{digits[10..]}";

    private static async Task EnsureCedulaAvailableAsync(SqlConnection connection, SqlTransaction? transaction,
        Visitor visitor, CancellationToken cancellationToken)
    {
        if (CedulaDigits(visitor.IdentificationNormalized) is not { } digits) return;
        if (transaction is null) throw new InvalidOperationException("Identification validation requires a transaction.");

        const string sql = """
            DECLARE @lock_result int;
            EXEC @lock_result = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=10000;
            IF @lock_result < 0 BEGIN SELECT -1; RETURN; END;

            IF EXISTS (SELECT 1 FROM dbo.visitors WHERE id=@id AND identification_normalized=@current_value)
            BEGIN SELECT 1; RETURN; END;

            SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.visitors
                WHERE id<>@id AND REPLACE(identification_normalized, '-', '')=@digits) THEN 0 ELSE 1 END;
            """;
        await using var command = SqlExecution.Command(connection, transaction, sql,
            SqlExecution.Parameter("@resource", SqlDbType.NVarChar, "SeNaSaVisits.VisitorCedula." + digits, 255),
            SqlExecution.Parameter("@id", SqlDbType.BigInt, visitor.Id),
            SqlExecution.Parameter("@current_value", SqlDbType.NVarChar, visitor.IdentificationNormalized, 50),
            SqlExecution.Parameter("@digits", SqlDbType.NVarChar, digits, 11));
        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        if (result < 0) throw new ApplicationConflictException("The identification is being updated. Retry the operation.");
        if (result == 0)
            throw new ApplicationConflictException("The identification is already registered.");
    }

    private static async Task EnsurePhoneAvailableAsync(SqlConnection connection, SqlTransaction? transaction,
        Visitor visitor, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(visitor.Phone)) return;
        if (transaction is null) throw new InvalidOperationException("Phone validation requires a transaction.");

        // A Dominican number may be entered with or without the NANP country code.
        var digits = string.Concat(visitor.Phone.Where(char.IsAsciiDigit));
        if (digits.Length == 11 && digits[0] == '1' && digits[1..4] is "809" or "829" or "849")
            digits = digits[1..];

        const string sql = """
            DECLARE @lock_result int;
            EXEC @lock_result = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=10000;
            IF @lock_result < 0 BEGIN SELECT -1; RETURN; END;

            -- Keep unchanged legacy contacts editable, while validating any new contact or sharing classification.
            IF EXISTS (SELECT 1 FROM dbo.visitors current_visitor
                WHERE current_visitor.id=@id AND current_visitor.phone=@phone
                    AND ISNULL(current_visitor.company,N'')=ISNULL(@company,N'')
                    AND ISNULL(current_visitor.visitor_type_id,0)=ISNULL(@type_id,0))
            BEGIN SELECT 1; RETURN; END;

            DECLARE @company_phone bit = CASE WHEN NULLIF(TRIM(@company), N'') IS NOT NULL
                AND EXISTS (SELECT 1 FROM dbo.visitor_types WHERE id=@type_id
                            AND code IN ('CONTRATISTA','CONTRATISTA_PERMANENTE')) THEN 1 ELSE 0 END;

            SELECT CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.visitors v
                LEFT JOIN dbo.visitor_types t ON t.id=v.visitor_type_id
                CROSS APPLY (VALUES (REPLACE(TRANSLATE(v.phone,N'+()-.'+NCHAR(9),N'      '),N' ',N''))) n(digits)
                CROSS APPLY (VALUES (CASE WHEN LEN(n.digits)=11 AND LEFT(n.digits,4) IN ('1809','1829','1849')
                    THEN SUBSTRING(n.digits,2,10) ELSE n.digits END)) normalized(phone)
                WHERE v.id<>@id AND normalized.phone=@normalized
                  AND (@company_phone=0 OR ISNULL(t.code,'') NOT IN ('CONTRATISTA','CONTRATISTA_PERMANENTE')
                       OR UPPER(TRIM(ISNULL(v.company,N''))) COLLATE Latin1_General_100_BIN2
                        <> UPPER(TRIM(@company)) COLLATE Latin1_General_100_BIN2)
            ) THEN 0 ELSE 1 END;
            """;
        await using var command = SqlExecution.Command(connection, transaction, sql,
            SqlExecution.Parameter("@resource", SqlDbType.NVarChar, "SeNaSaVisits.VisitorPhone." + digits, 255),
            SqlExecution.Parameter("@normalized", SqlDbType.NVarChar, digits, 30),
            SqlExecution.Parameter("@id", SqlDbType.BigInt, visitor.Id),
            SqlExecution.Parameter("@phone", SqlDbType.NVarChar, visitor.Phone, 30),
            SqlExecution.Parameter("@company", SqlDbType.NVarChar, visitor.Company, 200),
            SqlExecution.Parameter("@type_id", SqlDbType.BigInt, visitor.VisitorTypeId));
        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        if (result < 0) throw new ApplicationConflictException("The phone number is being updated. Retry the operation.");
        if (result == 0) throw new ApplicationConflictException("The phone number is already registered.");
    }

    private async Task<IReadOnlyList<Visitor>> QueryAsync(string sql, SqlParameter[] parameters, IApplicationTransaction? transaction, CancellationToken cancellationToken) =>
        await SqlExecution.WithConnectionAsync(factory, accessor, transaction, async (connection, dbTransaction) =>
        {
            await using var command = SqlExecution.Command(connection, dbTransaction, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<Visitor>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(Map(reader));
            return (IReadOnlyList<Visitor>)rows;
        }, cancellationToken).ConfigureAwait(false);

    private static SqlParameter[] Parameters(Visitor visitor, bool includeId = false) =>
    [
        SqlExecution.Parameter("@id", SqlDbType.BigInt, visitor.Id), SqlExecution.Parameter("@identification", SqlDbType.NVarChar, visitor.Identification?.RawValue, 50),
        SqlExecution.Parameter("@normalized", SqlDbType.NVarChar, visitor.IdentificationNormalized, 50), SqlExecution.Parameter("@first_name", SqlDbType.NVarChar, visitor.FirstName, 100),
        SqlExecution.Parameter("@last_name", SqlDbType.NVarChar, visitor.LastName, 100), SqlExecution.Parameter("@phone", SqlDbType.NVarChar, visitor.Phone, 30),
        SqlExecution.Parameter("@email", SqlDbType.NVarChar, visitor.Email, 254), SqlExecution.Parameter("@company", SqlDbType.NVarChar, visitor.Company, 200),
        SqlExecution.Parameter("@created_branch_id", SqlDbType.BigInt, visitor.CreatedBranchId),
        SqlExecution.Parameter("@type_id", SqlDbType.BigInt, visitor.VisitorTypeId), SqlExecution.Parameter("@active", SqlDbType.Bit, visitor.IsActive),
        SqlExecution.Parameter("@created_at", SqlDbType.DateTime2, visitor.CreatedAt), SqlExecution.Parameter("@updated_at", SqlDbType.DateTime2, visitor.UpdatedAt)
    ];

    private static Visitor Map(SqlDataReader reader, bool includeVisitSummary = false)
    {
        var raw = SqlExecution.NullableString(reader, "identification");
        var visitor = new Visitor
        {
            Id = reader.GetInt64(reader.GetOrdinal("id")), Identification = raw is null ? null : VisitorIdentification.From(raw),
            FirstName = reader.GetString(reader.GetOrdinal("first_name")), LastName = reader.GetString(reader.GetOrdinal("last_name")),
            Phone = SqlExecution.NullableString(reader, "phone"), Email = SqlExecution.NullableString(reader, "email"), Company = SqlExecution.NullableString(reader, "company"),
            CreatedBranchId = SqlExecution.NullableInt64(reader, "created_branch_id"),
            BranchVisitCount = includeVisitSummary ? SqlExecution.NullableInt64(reader, "branch_visit_count") : null,
            LastBranchVisitAt = includeVisitSummary ? SqlExecution.NullableUtcDateTime(reader, "last_branch_visit_at") : null,
            VisitorTypeId = SqlExecution.NullableInt64(reader, "visitor_type_id"), IsActive = reader.GetBoolean(reader.GetOrdinal("is_active")),
            CreatedAt = SqlExecution.UtcDateTime(reader, "created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "updated_at")
        };
        if (visitor.VisitorTypeId is not null && !reader.IsDBNull(reader.GetOrdinal("type_id")))
        {
            visitor.VisitorType = new VisitorType
            {
                Id = reader.GetInt64(reader.GetOrdinal("type_id")), Code = reader.GetString(reader.GetOrdinal("type_code")),
                Name = reader.GetString(reader.GetOrdinal("type_name")), Description = SqlExecution.NullableString(reader, "type_description"),
                IsActive = reader.GetBoolean(reader.GetOrdinal("type_is_active")), CreatedAt = SqlExecution.UtcDateTime(reader, "type_created_at"), UpdatedAt = SqlExecution.UtcDateTime(reader, "type_updated_at")
            };
        }
        return visitor;
    }
}
