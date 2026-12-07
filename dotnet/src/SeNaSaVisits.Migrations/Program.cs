using Microsoft.Data.SqlClient;
using SeNaSaVisits.Migrations;
using System.Text.Json;

if (args.Length == 0 || args is ["--help"])
{
    Console.WriteLine("""
        Uso: SeNaSaVisits.Migrations <comando>
          status | apply | fingerprint
          seed-authorization
          load-reference-data --file <archivo> --validate-only|--dry-run|--apply
          bootstrap-first-admin --confirm-initialization --username <usuario> --first-name <nombre>
            --last-name <apellido> --branch-code <código> [--email <correo>]
          sync-role-permissions --assigned-by-user-id <id>
        Configura SqlServer__ConnectionString para los comandos que acceden a SQL Server.
        """);
    return args.Length == 0 ? 2 : 0;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

try
{
    var isMigration = args is ["status" or "apply" or "fingerprint"];
    var command = isMigration ? null : await ProvisioningCommand.ParseAsync(args, cancellation.Token);
    if (command is { ValidateOnly: true })
    {
        Console.WriteLine("Archivo válido.");
        return 0;
    }

    var connectionString = Environment.GetEnvironmentVariable("SqlServer__ConnectionString");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        Console.Error.WriteLine("SqlServer__ConnectionString is required.");
        return 2;
    }
    var target = new SqlConnectionStringBuilder(connectionString);
    if (string.IsNullOrWhiteSpace(target.InitialCatalog) ||
        new[] { "master", "model", "msdb", "tempdb" }.Contains(target.InitialCatalog, StringComparer.OrdinalIgnoreCase) ||
        !string.IsNullOrEmpty(target.AttachDBFilename))
    {
        Console.Error.WriteLine("Select an existing application database explicitly in Initial Catalog.");
        return 2;
    }

    if (isMigration)
        await new SqlMigrator(target.ConnectionString).RunAsync(args[0], cancellation.Token);
    else if (command is not null)
        await RunProvisioningAsync(command, target, cancellation.Token);
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Migration cancelled. Uncommitted changes were rolled back.");
    return 1;
}
catch (SqlException exception)
{
    Console.Error.WriteLine($"SQL Server rejected the migration operation (error {exception.Number}).");
    return 1;
}
catch (ArgumentException)
{
    Console.Error.WriteLine("The SQL Server connection string is invalid.");
    return 2;
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (JsonException exception)
{
    Console.Error.WriteLine($"Archivo de referencia inválido. Revisa el formato en {exception.Path ?? "$"}.");
    return 2;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("No se pudo leer el archivo indicado.");
    return 2;
}

static async Task RunProvisioningAsync(ProvisioningCommand command, SqlConnectionStringBuilder target, CancellationToken token)
{
    var provisioner = new DatabaseProvisioner(target.ConnectionString);
    Console.WriteLine($"Base de datos: {target.InitialCatalog}");
    switch (command)
    {
        case { Name: "seed-authorization" }:
            var (roles, permissions) = await provisioner.SeedAuthorizationAsync(token);
            Console.WriteLine($"Roles creados: {roles}. Permisos creados: {permissions}.");
            break;
        case { Name: "load-reference-data", Data: { } data }:
            var (records, unchanged) = await provisioner.LoadReferenceDataAsync(data, command.Apply, token);
            Console.WriteLine($"{(command.Apply ? "Creados" : "Se crearían")}: {records.Count}. Sin cambios: {unchanged}.");
            foreach (var record in records) Console.WriteLine($"  + {record}");
            break;
        case { Name: "bootstrap-first-admin", Admin: { } admin }:
            var (userId, branchId, created) = await provisioner.BootstrapAdminAsync(admin, ProvisioningCommand.ReadPassword(), token);
            Console.WriteLine($"Administrador {(created ? "creado" : "ya configurado")}. Usuario ID={userId}. Sucursal ID={branchId}.");
            break;
        case { Name: "sync-role-permissions" }:
            var grants = await provisioner.SyncRolePermissionsAsync(command.ActorId, token);
            Console.WriteLine($"Asignaciones RolePermission creadas: {grants}.");
            break;
    }
}
