using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SeNaSaVisits.Migrations;

internal sealed record ReferenceItem(string Code, string Name, string? Description);
internal sealed record ReferenceBranch(string Code, string Name, string BranchTypeCode,
    string? Region, string? Address, string? Phone);

internal sealed record ReferenceData
{
    public bool IsExample { get; init; }
    public ReferenceItem[] BranchTypes { get; init; } = [];
    public ReferenceBranch[] Branches { get; init; } = [];
    public ReferenceItem[] VisitorTypes { get; init; } = [];
    public ReferenceItem[] VisitReasons { get; init; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true
    };

    public static async Task<ReferenceData> LoadAsync(string file, CancellationToken token)
    {
        await using var stream = File.OpenRead(file);
        var raw = await JsonSerializer.DeserializeAsync<ReferenceData>(stream, JsonOptions, token)
            ?? throw new InvalidOperationException("El archivo debe contener un objeto JSON.");
        var data = raw with
        {
            BranchTypes = Normalize(raw.BranchTypes, "branch_types", 30, 100),
            VisitorTypes = Normalize(raw.VisitorTypes, "visitor_types", 50, 100),
            VisitReasons = Normalize(raw.VisitReasons, "visit_reasons", 50, 120),
            Branches = raw.Branches.Select(item =>
            {
                if (item is null) throw new InvalidOperationException("branches contiene un registro nulo.");
                return new ReferenceBranch(Code(item.Code, "branches.code", 30),
                    Required(item.Name, "branches.name", 200),
                    Code(item.BranchTypeCode, "branches.branch_type_code", 30),
                    Optional(item.Region, "branches.region", 100), Optional(item.Address, "branches.address", 300),
                    Optional(item.Phone, "branches.phone", 30));
            }).ToArray()
        };

        var branches = data.Branches.Select(item => item.Code);
        RequireUnique(branches, "branches");
        var codes = branches.Concat(data.BranchTypes.Concat(data.VisitorTypes).Concat(data.VisitReasons).Select(item => item.Code));
        return data with { IsExample = data.IsExample || codes.Any(IsExampleCode) ||
            data.Branches.Any(branch => IsExampleCode(branch.BranchTypeCode)) };
    }

    private static ReferenceItem[] Normalize(ReferenceItem[] items, string group, int codeLength, int nameLength)
    {
        var result = items.Select(item =>
        {
            if (item is null) throw new InvalidOperationException($"{group} contiene un registro nulo.");
            return new ReferenceItem(Code(item.Code, $"{group}.code", codeLength),
                Required(item.Name, $"{group}.name", nameLength), Optional(item.Description, $"{group}.description", 500));
        }).ToArray();
        RequireUnique(result.Select(item => item.Code), group);
        return result;
    }

    public static string Code(string? value, string field, int max)
    {
        var code = Required(value, field, max);
        if (!Regex.IsMatch(code, @"\A[A-Z0-9_-]+\z"))
            throw new InvalidOperationException($"{field} solo admite A-Z, 0-9, guion y guion bajo.");
        return code;
    }

    public static string Required(string? value, string field, int max) =>
        Optional(value, field, max) is { Length: > 0 } result
            ? result : throw new InvalidOperationException($"{field} es obligatorio.");

    public static string? Optional(string? value, string field, int max)
    {
        var text = value?.Trim();
        return text?.Length > max ? throw new InvalidOperationException($"{field} supera {max} caracteres.") : text;
    }

    private static bool IsExampleCode(string code) =>
        code.StartsWith("EJEMPLO_", StringComparison.Ordinal) || code.StartsWith("EXAMPLE_", StringComparison.Ordinal);

    private static void RequireUnique(IEnumerable<string> codes, string group)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (codes.Any(code => !seen.Add(code)))
            throw new InvalidOperationException($"{group} contiene códigos duplicados.");
    }
}
