using System.Text.Json;
using System.Text.Json.Serialization;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;

namespace SeNaSaVisits.API.DTOs;

/// <summary>Python-compatible flat PATCH body; a missing JSON member remains distinguishable from explicit null.</summary>
public sealed class UserUpdateHttpRequest
{
    [JsonPropertyName("username")]
    public JsonElement Username { get; init; }

    [JsonPropertyName("email")]
    public JsonElement Email { get; init; }

    [JsonPropertyName("first_name")]
    public JsonElement FirstName { get; init; }

    [JsonPropertyName("last_name")]
    public JsonElement LastName { get; init; }

    [JsonPropertyName("employee_code")]
    public JsonElement EmployeeCode { get; init; }

    [JsonPropertyName("role_code")]
    public JsonElement RoleCode { get; init; }

    [JsonPropertyName("password")]
    public JsonElement Password { get; init; }

    public UserUpdateRequest ToApplicationRequest() => new(
        ReadString(Email, "email", maxLength: 254),
        ReadString(FirstName, "first_name", minLength: 1, maxLength: 100),
        ReadString(LastName, "last_name", minLength: 1, maxLength: 100),
        ReadString(EmployeeCode, "employee_code", maxLength: 50),
        ReadString(RoleCode, "role_code", maxLength: 50),
        ReadString(Password, "password", minLength: 8, maxLength: 256),
        ReadString(Username, "username", minLength: 1, maxLength: 80));

    private static FieldUpdate<string?> ReadString(JsonElement element, string field, int minLength = 0, int maxLength = int.MaxValue)
    {
        if (element.ValueKind == JsonValueKind.Undefined)
            return FieldUpdate<string?>.Omitted;
        if (element.ValueKind == JsonValueKind.Null)
            return FieldUpdate<string?>.Specified(null);
        if (element.ValueKind != JsonValueKind.String)
            throw new ApplicationValidationException($"{field} must be a string or null.");

        var value = element.GetString();
        if (value is not null && (value.Length < minLength || value.Length > maxLength))
            throw new ApplicationValidationException($"{field} length is invalid.");
        return FieldUpdate<string?>.Specified(value);
    }
}
