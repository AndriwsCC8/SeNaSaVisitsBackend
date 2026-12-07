using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;
using SeNaSaVisits.Infrastructure.Authentication;
using SeNaSaVisits.Infrastructure.Persistence;

namespace SeNaSaVisits.Migrations;

internal sealed partial class DatabaseProvisioner(string connectionString)
{
    private static readonly AuthorizationCatalog Catalog = ReadCatalog();
    private const string AdminRole = "SUPER_ADMIN";
    private readonly ISqlConnectionFactory connections = new ProvisioningConnections(connectionString);
    private readonly AmbientSqlTransactionAccessor accessor = new();

    public Task<(int Roles, int Permissions)> SeedAuthorizationAsync(CancellationToken token) =>
        ExecuteAsync(async (db, ct) =>
        {
            var rolesCreated = 0;
            var permissionsCreated = 0;
            foreach (var role in Catalog.Roles)
            {
                if (await FindAuthorizationAsync(db, "roles", role.Code, ct) is { } existing)
                {
                    if (!existing.Active) throw new InvalidOperationException($"El rol {role.Code} existe inactivo.");
                    continue;
                }
                await db.ExecuteAsync("INSERT dbo.roles (code,name,description) VALUES (@code,@name,@description);", ct,
                    Text("@code", role.Code, 50), Text("@name", role.Name, 100), Text("@description", role.Description, 500));
                rolesCreated++;
            }

            foreach (var permission in Catalog.Permissions)
            {
                if (await FindAuthorizationAsync(db, "permissions", permission.Code, ct) is { } existing)
                {
                    if (!existing.Active || existing.Scope != permission.Scope)
                        throw new InvalidOperationException($"El permiso {permission.Code} existe inactivo o con otro ámbito.");
                    continue;
                }
                await db.ExecuteAsync("""
                    INSERT dbo.permissions (code,name,description,resource,action,scope)
                    VALUES (@code,@name,@name,@resource,@action,@scope);
                    """, ct, Text("@code", permission.Code, 80), Text("@name", permission.Name, 120),
                    Text("@resource", permission.Resource, 80), Text("@action", permission.Action, 80), Text("@scope", permission.Scope, 20));
                permissionsCreated++;
            }
            return (rolesCreated, permissionsCreated);
        }, token);

    public Task<int> SyncRolePermissionsAsync(long actorId, CancellationToken token) =>
        ExecuteAsync(async (db, ct) =>
        {
            if (await db.ScalarAsync("SELECT id FROM dbo.users WHERE id=@id AND is_active=1;", ct, Id("@id", actorId)) is not long)
                throw new InvalidOperationException("El usuario asignador no existe o está inactivo.");
            return await AddGrantsAsync(db, actorId, await LoadCatalogIdsAsync(db, ct), ct);
        }, token);

    public Task<(long UserId, long BranchId, bool Created)> BootstrapAdminAsync(AdminIdentity input, string password, CancellationToken token)
    {
        if (password.Length is < 12 or > 256 || !password.Any(char.IsLower) ||
            !password.Any(char.IsUpper) || !password.Any(char.IsDigit))
            throw new InvalidOperationException("La contraseña debe tener entre 12 y 256 caracteres, con mayúscula, minúscula y número.");

        return ExecuteAsync(async (db, ct) =>
        {
            // Hold the users table even when it is empty. Ordinary API writes must not race initialization.
            var userCount = (long)(await db.ScalarAsync("SELECT COUNT_BIG(1) FROM dbo.users WITH (TABLOCKX, HOLDLOCK);", ct))!;
            var catalog = await LoadCatalogIdsAsync(db, ct);
            var branchId = await db.ScalarAsync("SELECT id FROM dbo.branches WHERE code=@code AND is_active=1;", ct,
                Text("@code", input.BranchCode, 30)) as long?
                ?? throw new InvalidOperationException("La sucursal indicada no existe o está inactiva.");

            var users = new SqlUserRepository(connections, accessor);
            var assignments = new SqlUserBranchAssignmentRepository(connections, accessor);
            var source = new SqlAuthorizationRepository(connections, accessor);
            var now = DateTime.UtcNow;
            now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
            var clock = new ProvisioningClock(now);
            var branchAccess = new BranchAccessService(source, clock);
            var evaluator = new PermissionService(source, branchAccess, clock);

            if (userCount > 0)
            {
                var existing = await users.GetByUsernameAsync(input.Username, ct);
                if (existing is null || existing.Username != input.Username)
                    throw new InvalidOperationException("Ya existen usuarios. La inicialización no puede promover cuentas existentes.");
                var current = await branchAccess.GetCurrentContextAsync(existing.Id, ct);
                if (!existing.IsActive || current?.BranchId != branchId ||
                    !existing.UserRoles.Any(role => role.IsActive && role.RoleId == catalog.Roles[AdminRole]))
                    throw new InvalidOperationException("El usuario existente no tiene la configuración inicial esperada.");

                foreach (var permission in Catalog.Permissions)
                {
                    if (await db.ScalarAsync("""
                        SELECT id FROM dbo.role_permissions WHERE role_id=@role AND permission_id=@permission AND is_active=1;
                        """, ct, Id("@role", catalog.Roles[AdminRole]), Id("@permission", catalog.Permissions[permission.Code])) is not long)
                        throw new InvalidOperationException($"Al rol {AdminRole} le falta el permiso {permission.Code}.");
                }
                await VerifyPermissionsAsync(evaluator, existing.Id, branchId, ct);
                return (existing.Id, branchId, false);
            }

            var admin = new User
            {
                Username = input.Username, FirstName = input.FirstName, LastName = input.LastName, Email = input.Email,
                PasswordHash = new Argon2PasswordHasher().Hash(password), CreatedAt = now, UpdatedAt = now
            };
            await users.AddAsync(admin, ct);
            await db.ExecuteAsync("""
                INSERT dbo.user_roles (user_id,role_id,assigned_by_user_id)
                VALUES (@user,@role,@user);
                """, ct, Id("@user", admin.Id), Id("@role", catalog.Roles[AdminRole]));
            await assignments.AddAsync(new UserBranchAssignment
            {
                UserId = admin.Id, BranchId = branchId, AssignedByUserId = admin.Id,
                Status = UserBranchAssignmentStatus.Active, ValidFrom = now,
                CreatedAt = now, UpdatedAt = now, Reason = "Asignación inicial del primer administrador"
            }, ct);
            await AddGrantsAsync(db, admin.Id, catalog, ct);
            await VerifyPermissionsAsync(evaluator, admin.Id, branchId, ct);
            return (admin.Id, branchId, true);
        }, token);
    }

    private static async Task VerifyPermissionsAsync(PermissionService evaluator, long userId, long branchId, CancellationToken token)
    {
        foreach (var permission in Catalog.Permissions)
        {
            if (!await evaluator.HasPermissionAsync(userId, permission.Code, permission.Scope == "BRANCH" ? branchId : null, token))
                throw new InvalidOperationException($"El administrador no obtiene el permiso efectivo {permission.Code}.");
        }
    }

    private static async Task<int> AddGrantsAsync(Session db, long actor, CatalogIds ids, CancellationToken token)
    {
        var created = 0;
        foreach (var (role, codes) in Catalog.Grants)
        foreach (var code in codes)
        {
            created += await db.ExecuteAsync("""
                INSERT dbo.role_permissions (role_id,permission_id,assigned_by_user_id)
                SELECT @role,@permission,@actor WHERE NOT EXISTS
                    (SELECT 1 FROM dbo.role_permissions WHERE role_id=@role AND permission_id=@permission AND is_active=1);
                """, token, Id("@role", ids.Roles[role]), Id("@permission", ids.Permissions[code]), Id("@actor", actor));
        }
        return created;
    }

    private static async Task<CatalogIds> LoadCatalogIdsAsync(Session db, CancellationToken token)
    {
        var roles = new Dictionary<string, long>(StringComparer.Ordinal);
        var permissions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var role in Catalog.Roles)
        {
            var entry = await FindAuthorizationAsync(db, "roles", role.Code, token);
            if (entry is not { Active: true })
                throw new InvalidOperationException($"Falta el rol activo {role.Code}. Ejecuta seed-authorization.");
            roles.Add(role.Code, entry.Id);
        }
        foreach (var permission in Catalog.Permissions)
        {
            var entry = await FindAuthorizationAsync(db, "permissions", permission.Code, token);
            if (entry is not { Active: true } || entry.Scope != permission.Scope)
                throw new InvalidOperationException($"Falta el permiso activo {permission.Code} con el ámbito aprobado. Ejecuta seed-authorization.");
            permissions.Add(permission.Code, entry.Id);
        }
        return new CatalogIds(roles, permissions);
    }

    private static async Task<AuthorizationEntry?> FindAuthorizationAsync(Session db, string table, string code, CancellationToken token)
    {
        var sql = table == "roles"
            ? "SELECT id,is_active,CAST(NULL AS nvarchar(20)) FROM dbo.roles WHERE code=@code;"
            : "SELECT id,is_active,scope FROM dbo.permissions WHERE code=@code;";
        await using var command = db.Command(sql, Text("@code", code, 80));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token)
            ? new AuthorizationEntry(reader.GetInt64(0), reader.GetBoolean(1), reader.IsDBNull(2) ? null : reader.GetString(2))
            : null;
    }

    private Task<T> ExecuteAsync<T>(Func<Session, CancellationToken, Task<T>> operation, CancellationToken token) =>
        new SqlServerTransactionRunner(new SqlServerTransactionScopeFactory(connections), accessor)
            .ExecuteWithTransactionAsync(async (scope, ct) =>
            {
                var db = new Session((SqlServerTransactionScope)scope);
                await db.ExecuteAsync(SqlMigrator.LockSql, ct);
                return await operation(db, ct);
            }, token);

    private static SqlParameter Text(string name, string? value, int size) =>
        SqlExecution.Parameter(name, SqlDbType.NVarChar, value, size);
    private static SqlParameter Id(string name, long id) => SqlExecution.Parameter(name, SqlDbType.BigInt, id);

    private static AuthorizationCatalog ReadCatalog()
    {
        using var resource = typeof(DatabaseProvisioner).Assembly.GetManifestResourceStream("SeNaSaVisits.Migrations.authorization-catalog.json")
            ?? throw new InvalidOperationException("No se encontró el catálogo de autorización.");
        return JsonSerializer.Deserialize<AuthorizationCatalog>(resource, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
            ?? throw new InvalidOperationException("El catálogo de autorización está vacío.");
    }

    private sealed record CatalogRole(string Code, string Name, string Description);
    private sealed record CatalogPermission(string Code, string Name, string Resource, string Action, string Scope);
    private sealed record AuthorizationCatalog(CatalogRole[] Roles, CatalogPermission[] Permissions, Dictionary<string, string[]> Grants);
    private sealed record AuthorizationEntry(long Id, bool Active, string? Scope);
    private sealed record CatalogIds(Dictionary<string, long> Roles, Dictionary<string, long> Permissions);

    private sealed class ProvisioningConnections(string connectionString) : ISqlConnectionFactory
    {
        public SqlConnection CreateConnection() => new(connectionString);
    }

    private sealed record ProvisioningClock(DateTime UtcNow) : IClock;

    private sealed class Session(SqlServerTransactionScope scope)
    {
        public SqlCommand Command(string sql, params SqlParameter[] parameters) =>
            SqlExecution.Command(scope.Connection, scope.Transaction, sql, parameters);

        public async Task<object?> ScalarAsync(string sql, CancellationToken token, params SqlParameter[] parameters)
        {
            await using var command = Command(sql, parameters);
            return await command.ExecuteScalarAsync(token);
        }

        public async Task<int> ExecuteAsync(string sql, CancellationToken token, params SqlParameter[] parameters)
        {
            await using var command = Command(sql, parameters);
            return await command.ExecuteNonQueryAsync(token);
        }
    }
}
