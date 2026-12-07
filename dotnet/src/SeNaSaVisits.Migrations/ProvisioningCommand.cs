using System.Text;
using SeNaSaVisits.Application.Validators;

namespace SeNaSaVisits.Migrations;

internal sealed record AdminIdentity(string Username, string FirstName, string LastName, string? Email, string BranchCode);

internal sealed record ProvisioningCommand(string Name, ReferenceData? Data = null, bool Apply = false,
    bool ValidateOnly = false, AdminIdentity? Admin = null, long ActorId = 0)
{
    public static async Task<ProvisioningCommand> ParseAsync(string[] args, CancellationToken token)
    {
        switch (args)
        {
            case ["seed-authorization"]:
                return new("seed-authorization");
            case ["load-reference-data", "--file", var file, var mode] when mode is "--validate-only" or "--dry-run" or "--apply":
                var data = await ReferenceData.LoadAsync(file, token);
                if (mode == "--apply" && data.IsExample)
                    throw new InvalidOperationException("No se puede cargar un archivo de ejemplo.");
                return new("load-reference-data", Data: data, Apply: mode == "--apply", ValidateOnly: mode == "--validate-only");
            case ["sync-role-permissions", "--assigned-by-user-id", var id] when long.TryParse(id, out var actorId) && actorId > 0:
                return new("sync-role-permissions", ActorId: actorId);
            case ["bootstrap-first-admin", "--confirm-initialization", .. var options]:
                return new("bootstrap-first-admin", Admin: ParseAdmin(options));
            default:
                throw new InvalidOperationException("Comando u opciones inválidos. Usa --help para consultar el formato.");
        }
    }

    public static string ReadPassword()
    {
        if (Console.IsInputRedirected)
            throw new InvalidOperationException("El primer administrador requiere una terminal interactiva para la contraseña.");
        var password = ReadSecret("Contraseña inicial: ");
        if (password != ReadSecret("Confirma la contraseña: "))
            throw new InvalidOperationException("Las contraseñas no coinciden.");
        return password;
    }

    private static AdminIdentity ParseAdmin(string[] args)
    {
        string[] allowed = ["--username", "--first-name", "--last-name", "--email", "--branch-code"];
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (args.Length % 2 != 0)
            throw new InvalidOperationException("Cada opción requiere un valor.");
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!allowed.Contains(args[i], StringComparer.Ordinal) || !options.TryAdd(args[i], args[i + 1]))
                throw new InvalidOperationException("Opción desconocida o duplicada.");
        }

        var email = ReferenceData.Optional(options.GetValueOrDefault("--email"), "--email", 254);
        if (email is { Length: > 0 })
            email = InputValidators.ValidateEmail(email);
        return new AdminIdentity(
            ReferenceData.Required(options.GetValueOrDefault("--username"), "--username", 80),
            ReferenceData.Required(options.GetValueOrDefault("--first-name"), "--first-name", 100),
            ReferenceData.Required(options.GetValueOrDefault("--last-name"), "--last-name", 100),
            string.IsNullOrEmpty(email) ? null : email,
            ReferenceData.Code(options.GetValueOrDefault("--branch-code")?.Trim().ToUpperInvariant(), "--branch-code", 30));
    }

    private static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        var value = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return value.ToString();
            }
            if (key.Key == ConsoleKey.Backspace && value.Length > 0)
                value.Length--;
            else if (!char.IsControl(key.KeyChar))
                value.Append(key.KeyChar);
        }
    }
}
