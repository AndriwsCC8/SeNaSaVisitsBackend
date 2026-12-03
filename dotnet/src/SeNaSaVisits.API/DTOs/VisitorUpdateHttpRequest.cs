using System.Text.Json;
using System.Text.Json.Serialization;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;

namespace SeNaSaVisits.API.DTOs;

/// <summary>Flat visitor PATCH contract matching Python while preserving member presence.</summary>
public sealed class VisitorUpdateHttpRequest
{
    [JsonPropertyName("first_name")] public JsonElement FirstName { get; init; }
    [JsonPropertyName("last_name")] public JsonElement LastName { get; init; }
    [JsonPropertyName("identification")] public JsonElement Identification { get; init; }
    [JsonPropertyName("phone")] public JsonElement Phone { get; init; }
    [JsonPropertyName("email")] public JsonElement Email { get; init; }
    [JsonPropertyName("company")] public JsonElement Company { get; init; }
    [JsonPropertyName("visitor_type_id")] public JsonElement VisitorTypeId { get; init; }

    public VisitorUpdateRequest ToApplicationRequest() => new(
        ReadString(FirstName, "first_name", 1, 100),
        ReadString(LastName, "last_name", 1, 100),
        ReadString(Identification, "identification", maximumLength: 50),
        ReadString(Phone, "phone", maximumLength: 30),
        ReadString(Email, "email", maximumLength: 254),
        ReadString(Company, "company", maximumLength: 200),
        ReadInt64(VisitorTypeId, "visitor_type_id"));

    private static FieldUpdate<string?> ReadString(JsonElement element, string field, int minimumLength = 0, int maximumLength = int.MaxValue)
    {
        if (element.ValueKind == JsonValueKind.Undefined) return FieldUpdate<string?>.Omitted;
        if (element.ValueKind == JsonValueKind.Null) return FieldUpdate<string?>.Specified(null);
        if (element.ValueKind != JsonValueKind.String)
            throw new ApplicationValidationException($"{field} must be a string or null.");
        var value = element.GetString();
        if (value is not null && (value.Length < minimumLength || value.Length > maximumLength))
            throw new ApplicationValidationException($"{field} length is invalid.");
        return FieldUpdate<string?>.Specified(value);
    }

    private static FieldUpdate<long?> ReadInt64(JsonElement element, string field)
    {
        if (element.ValueKind == JsonValueKind.Undefined) return FieldUpdate<long?>.Omitted;
        if (element.ValueKind == JsonValueKind.Null) return FieldUpdate<long?>.Specified(null);
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
            throw new ApplicationValidationException($"{field} must be an integer or null.");
        return FieldUpdate<long?>.Specified(value);
    }
}
