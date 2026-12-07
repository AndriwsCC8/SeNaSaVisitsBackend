namespace SeNaSaVisits.Migrations;

internal sealed partial class DatabaseProvisioner
{
    public Task<(List<string> NewRecords, int Unchanged)> LoadReferenceDataAsync(ReferenceData data, bool apply, CancellationToken token) =>
        ExecuteAsync(async (db, ct) =>
        {
            if (apply && data.IsExample)
                throw new InvalidOperationException("No se puede cargar un archivo de ejemplo.");
            var additions = new List<string>();
            var unchanged = 0;
            var types = new Dictionary<string, long?>(StringComparer.Ordinal);
            foreach (var (table, items, codeLength, nameLength) in new[]
            {
                ("branch_types", data.BranchTypes, 30, 100),
                ("visitor_types", data.VisitorTypes, 50, 100),
                ("visit_reasons", data.VisitReasons, 50, 120)
            })
            {
                foreach (var item in items)
                {
                    var key = $"{table}: {item.Code}";
                    long? id;
                    var existing = await ReadReferenceItemAsync(db, table, item.Code, codeLength, ct);
                    if (existing is not null)
                    {
                        if (!existing.Active || existing.Name != item.Name || existing.Description != item.Description)
                            throw new InvalidOperationException($"{key} ya existe inactivo o con datos distintos.");
                        id = existing.Id;
                        unchanged++;
                    }
                    else
                    {
                        additions.Add(key);
                        id = apply ? (long?)await db.ScalarAsync(
                            $"INSERT dbo.{table} (code,name,description) OUTPUT INSERTED.id VALUES (@code,@name,@description);",
                            ct, Text("@code", item.Code, codeLength), Text("@name", item.Name, nameLength),
                            Text("@description", item.Description, 500)) : null;
                    }
                    if (table == "branch_types")
                        types.Add(item.Code, id);
                }
            }

            foreach (var branch in data.Branches)
            {
                var key = $"branches: {branch.Code}";
                if (!types.TryGetValue(branch.BranchTypeCode, out var typeId))
                {
                    var existingType = await ReadReferenceItemAsync(db, "branch_types", branch.BranchTypeCode, 30, ct);
                    if (existingType is not { Active: true })
                        throw new InvalidOperationException($"{key} requiere un tipo de sucursal activo en la base o en el archivo.");
                    typeId = existingType.Id;
                }

                var existing = await ReadBranchAsync(db, branch.Code, ct);
                if (existing is not null)
                {
                    if (!existing.Active || existing.Name != branch.Name || existing.TypeId != typeId ||
                        existing.Region != branch.Region || existing.Address != branch.Address || existing.Phone != branch.Phone)
                        throw new InvalidOperationException($"{key} ya existe inactiva o con datos distintos.");
                    unchanged++;
                    continue;
                }

                additions.Add(key);
                if (apply)
                {
                    await db.ExecuteAsync("""
                        INSERT dbo.branches (code,name,branch_type_id,region,address,phone)
                        VALUES (@code,@name,@type,@region,@address,@phone);
                        """, ct, Text("@code", branch.Code, 30), Text("@name", branch.Name, 200),
                        Id("@type", typeId ?? throw new InvalidOperationException("El tipo de sucursal aún no se ha creado.")),
                        Text("@region", branch.Region, 100), Text("@address", branch.Address, 300), Text("@phone", branch.Phone, 30));
                }
            }
            return (additions, unchanged);
        }, token);

    private static async Task<StoredReferenceItem?> ReadReferenceItemAsync(Session db, string table, string code, int codeLength, CancellationToken token)
    {
        await using var command = db.Command($"SELECT id,name,description,is_active FROM dbo.{table} WHERE code=@code;",
            Text("@code", code, codeLength));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token)
            ? new StoredReferenceItem(reader.GetInt64(0), reader.GetString(1), ReadNullable(reader, 2), reader.GetBoolean(3))
            : null;
    }

    private static async Task<StoredBranch?> ReadBranchAsync(Session db, string code, CancellationToken token)
    {
        await using var command = db.Command("SELECT name,branch_type_id,region,address,phone,is_active FROM dbo.branches WHERE code=@code;",
            Text("@code", code, 30));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token)
            ? new StoredBranch(reader.GetString(0), reader.GetInt64(1), ReadNullable(reader, 2),
                ReadNullable(reader, 3), ReadNullable(reader, 4), reader.GetBoolean(5))
            : null;
    }

    private static string? ReadNullable(Microsoft.Data.SqlClient.SqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);

    private sealed record StoredReferenceItem(long Id, string Name, string? Description, bool Active);
    private sealed record StoredBranch(string Name, long TypeId, string? Region, string? Address, string? Phone, bool Active);
}
