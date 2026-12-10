using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SeNaSaVisits.Migrations;

internal sealed class SqlMigrator(string connectionString)
{
    internal const string LockSql = """
        SET XACT_ABORT ON;
        SET ANSI_NULLS, ANSI_PADDING, ANSI_WARNINGS, ARITHABORT, CONCAT_NULL_YIELDS_NULL, QUOTED_IDENTIFIER ON;
        SET NUMERIC_ROUNDABORT OFF;
        DECLARE @lock_result int;
        EXEC @lock_result = sys.sp_getapplock @Resource = N'SeNaSaVisits.SchemaMigrations',
            @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000;
        IF @lock_result < 0 THROW 51000, 'Could not acquire the schema migration lock.', 1;
        """;
    private static readonly Migration[] Migrations =
    [
        new(1, "001_initial_schema.sql", "526E3A05F6C3D45F91986B4AD1FBC6AF6CC5AD9B0BBE36F43CA72AFC96C1DDC6"),
        new(2, "002_notification_utc_default.sql", "3859A14B310373BAD24AC79D6B92CC098F1163D20AE3EEFF727848ECEE994D81"),
        new(3, "003_user_logical_deletion.sql", "743BFCD0692731049A223502B31FAB47D33352EEB342CB92362EA7680C762DD4"),
        new(4, "004_visit_registration_details.sql", "E69F28D3ABEF8A3603B39DAB6E8D17289378ECF140FD341F653F11E199C8F44D"),
        new(5, "005_branch_configuration.sql", "E417CBCA4056873D4F99BF40B7D6F6F5CF95A030DCCAD3C44B1DB84B820E66E5"),
        new(6, "006_visitor_branch_scope.sql", "C6A332BF15B82C42123238321D455DA1FED6E84BF47BFBC859609D1BA7DA0EC2"),
        new(7, "007_physical_badge_return.sql", "D0EC0AA58882AD0B17CF4DFAE08F463326DB92809AD9706B9D680FDF94DC9DAF"),
        new(8, "008_receptionist_dashboard.sql", "D0EC0AA58882AD0B17CF4DFAE08F463326DB92809AD9706B9D680FDF94DC9DAF")
    ];

    public async Task RunAsync(string mode, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);
        var session = new MigrationSession(connection, transaction);
        await session.ExecuteAsync(LockSql, token);

        if (!Equals(await session.ScalarAsync("SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION');", token), 1))
            throw new InvalidOperationException("The migration account needs VIEW DEFINITION on the target database.");

        if (mode == "fingerprint")
        {
            Console.WriteLine(await GetSchemaChecksumAsync(session, token));
            await transaction.CommitAsync(token);
            return;
        }

        var hasJournal = await session.HasTableAsync("senasa_schema_migrations", token);
        var installed = hasJournal ? await ReadJournalAsync(session, token) : await ReadLegacyAsync(session, token);
        await CheckSchemaAsync(session, installed, token);

        Console.WriteLine($"Database: {connection.Database}");
        Console.WriteLine($"Verified schema: {installed}/{Migrations.Length} ({(hasJournal ? ".NET journal" : installed > 0 ? "Alembic history" : "empty database")}).");
        if (mode == "status")
        {
            Console.WriteLine($"Pending schema migrations: {Migrations.Length - installed}.");
            await transaction.CommitAsync(token);
            return;
        }

        if (!hasJournal)
        {
            await session.ExecuteAsync("""
                CREATE TABLE dbo.senasa_schema_migrations
                (
                    version int NOT NULL PRIMARY KEY,
                    script_sha256 char(64) NOT NULL,
                    adopted_from_alembic bit NOT NULL,
                    applied_at datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME()
                );
                """, token);
            foreach (var migration in Migrations.Take(installed))
                await RecordAsync(session, migration, adopted: true, token);
        }

        foreach (var migration in Migrations.Skip(installed))
        {
            foreach (var batch in Regex.Split(migration.Script, @"(?m)^\s*GO[ \t]*$", RegexOptions.IgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                    await session.ExecuteAsync(batch, token);
            }

            await CheckSchemaAsync(session, migration.Version, token);
            await RecordAsync(session, migration, adopted: false, token);
        }

        await transaction.CommitAsync(token);
        Console.WriteLine($"Applied {Migrations.Length - installed} migration(s); adopted {(hasJournal ? 0 : installed)} from Alembic.");
    }

    private static async Task<int> ReadLegacyAsync(MigrationSession session, CancellationToken token)
    {
        if (!await session.HasTableAsync("alembic_version", token))
        {
            if (Equals(await session.ScalarAsync(
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM sys.objects WHERE is_ms_shipped = 0) THEN 1 ELSE 0 END;", token), 1))
                throw new InvalidOperationException("The database is not empty and has no recognized migration history.");
            return 0;
        }

        await using var command = session.Command("SELECT version_num FROM dbo.alembic_version;");
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            throw new InvalidOperationException("The Alembic history is empty.");
        var revision = reader.GetString(0);
        if (await reader.ReadAsync(token))
            throw new InvalidOperationException("Multiple Alembic heads are unsupported.");
        return revision switch
        {
            "df98eb51ee34" => 1,
            "276b94986df8" => 2,
            _ => throw new InvalidOperationException("The Alembic revision is unsupported.")
        };
    }

    private static async Task<int> ReadJournalAsync(MigrationSession session, CancellationToken token)
    {
        await using var command = session.Command("SELECT version, script_sha256 FROM dbo.senasa_schema_migrations ORDER BY version;");
        await using var reader = await command.ExecuteReaderAsync(token);
        var count = 0;
        while (await reader.ReadAsync(token))
        {
            if (count >= Migrations.Length || reader.GetInt32(0) != Migrations[count].Version ||
                !string.Equals(reader.GetString(1), Migrations[count].Checksum, StringComparison.Ordinal))
                throw new InvalidOperationException("The .NET migration journal has a gap, an unknown version, or a modified script.");
            count++;
        }
        if (count == 0)
            throw new InvalidOperationException("The .NET migration journal is empty.");
        return count;
    }

    private static async Task CheckSchemaAsync(MigrationSession session, int version, CancellationToken token)
    {
        if (version == 0) return;
        if (!string.Equals(await GetSchemaChecksumAsync(session, token), Migrations[version - 1].SchemaChecksum, StringComparison.Ordinal))
            throw new InvalidOperationException($"The database schema does not match expected revision {version}. No migrations were applied.");
    }

    private static async Task<string> GetSchemaChecksumAsync(MigrationSession session, CancellationToken token)
    {
        await using var command = session.Command(ReadResource("schema_signature.sql"));
        await using var reader = await command.ExecuteReaderAsync(token);
        var json = new StringBuilder();
        while (await reader.ReadAsync(token))
            json.Append(reader.GetString(0));
        return Digest(json.ToString());
    }

    private static async Task RecordAsync(MigrationSession session, Migration migration, bool adopted, CancellationToken token)
    {
        await using var command = session.Command("""
            INSERT dbo.senasa_schema_migrations (version, script_sha256, adopted_from_alembic)
            VALUES (@version, @checksum, @adopted);
            """);
        command.Parameters.Add("@version", SqlDbType.Int).Value = migration.Version;
        command.Parameters.Add("@checksum", SqlDbType.Char, 64).Value = migration.Checksum;
        command.Parameters.Add("@adopted", SqlDbType.Bit).Value = adopted;
        await command.ExecuteNonQueryAsync(token);
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(SqlMigrator).Assembly.GetManifestResourceStream($"SeNaSaVisits.Migrations.Sql.{name}")
            ?? throw new InvalidOperationException($"Missing embedded SQL resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record Migration(int Version, string Resource, string SchemaChecksum)
    {
        public string Script { get; } = ReadResource(Resource);
        public string Checksum => Digest(Script);
    }

    private sealed class MigrationSession(SqlConnection connection, SqlTransaction transaction)
    {
        public SqlCommand Command(string text) => new(text, connection, transaction) { CommandTimeout = 90 };

        public async Task<object?> ScalarAsync(string text, CancellationToken token)
        {
            await using var command = Command(text);
            return await command.ExecuteScalarAsync(token);
        }

        public async Task ExecuteAsync(string text, CancellationToken token)
        {
            await using var command = Command(text);
            await command.ExecuteNonQueryAsync(token);
        }

        public async Task<bool> HasTableAsync(string name, CancellationToken token)
        {
            await using var command = Command("SELECT OBJECT_ID(@name, N'U');");
            command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = $"dbo.{name}";
            return await command.ExecuteScalarAsync(token) is int;
        }
    }
}
