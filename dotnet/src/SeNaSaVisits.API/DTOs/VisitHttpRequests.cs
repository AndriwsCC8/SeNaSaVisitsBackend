using System.Text.Json;
using System.Text.Json.Serialization;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.API.DTOs;

/// <summary>HTTP create payload. Server identity and branch are intentionally not client-bindable.</summary>
public sealed class VisitCreateHttpRequest
{
    [JsonPropertyName("visitor_id")] public required long VisitorId { get; init; }
    [JsonPropertyName("reason_id")] public required long ReasonId { get; init; }
    [JsonPropertyName("entry_at")] public DateTime? EntryAt { get; init; }
    [JsonPropertyName("destination")] public string? Destination { get; init; }
    [JsonPropertyName("visited_person")] public string? VisitedPerson { get; init; }
    [JsonPropertyName("notes")] public string? Notes { get; init; }
    [JsonPropertyName("registration_details")] public VisitRegistrationDetails? RegistrationDetails { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }

    public VisitCreateRequest ToApplicationRequest()
    {
        RejectUnknown(AdditionalProperties);
        ValidateMaxLength(Destination, 200, "destination");
        ValidateMaxLength(VisitedPerson, 200, "visited_person");
        ValidateMaxLength(Notes, 1000, "notes");
        return new VisitCreateRequest(VisitorId, ReasonId, EntryAt, Destination, VisitedPerson, Notes, RegistrationDetails);
    }

    internal static void ValidateMaxLength(string? value, int maximumLength, string field)
    {
        if (value is not null && value.Length > maximumLength)
            throw new ApplicationValidationException($"{field} exceeds the maximum length of {maximumLength}.");
    }

    internal static void RejectUnknown(Dictionary<string, JsonElement>? additionalProperties)
    {
        if (additionalProperties is { Count: > 0 })
            throw new ApplicationValidationException("The request contains unsupported fields.");
    }
}

/// <summary>PATCH body that preserves omitted versus explicitly null fields without exposing FieldUpdate in JSON.</summary>
public sealed class VisitUpdateHttpRequest
{
    private long? reasonId;
    private string? destination;
    private string? visitedPerson;
    private string? notes;

    [JsonPropertyName("reason_id")]
    public long? ReasonId { get => reasonId; init { reasonId = value; ReasonIdSpecified = true; } }
    [JsonPropertyName("destination")]
    public string? Destination { get => destination; init { destination = value; DestinationSpecified = true; } }
    [JsonPropertyName("visited_person")]
    public string? VisitedPerson { get => visitedPerson; init { visitedPerson = value; VisitedPersonSpecified = true; } }
    [JsonPropertyName("notes")]
    public string? Notes { get => notes; init { notes = value; NotesSpecified = true; } }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }

    [JsonIgnore] public bool ReasonIdSpecified { get; private set; }
    [JsonIgnore] public bool DestinationSpecified { get; private set; }
    [JsonIgnore] public bool VisitedPersonSpecified { get; private set; }
    [JsonIgnore] public bool NotesSpecified { get; private set; }

    public VisitUpdateRequest ToApplicationRequest()
    {
        VisitCreateHttpRequest.RejectUnknown(AdditionalProperties);
        VisitCreateHttpRequest.ValidateMaxLength(Destination, 200, "destination");
        VisitCreateHttpRequest.ValidateMaxLength(VisitedPerson, 200, "visited_person");
        VisitCreateHttpRequest.ValidateMaxLength(Notes, 1000, "notes");
        return new VisitUpdateRequest(
            ReasonIdSpecified ? FieldUpdate<long?>.Specified(ReasonId) : FieldUpdate<long?>.Omitted,
            DestinationSpecified ? FieldUpdate<string?>.Specified(Destination) : FieldUpdate<string?>.Omitted,
            VisitedPersonSpecified ? FieldUpdate<string?>.Specified(VisitedPerson) : FieldUpdate<string?>.Omitted,
            NotesSpecified ? FieldUpdate<string?>.Specified(Notes) : FieldUpdate<string?>.Omitted);
    }
}

public sealed class VisitCompleteHttpRequest
{
    [JsonPropertyName("exit_at")] public DateTime? ExitAt { get; init; }
    [JsonPropertyName("badge_returned")] public bool BadgeReturned { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }

    public VisitCompleteRequest ToApplicationRequest()
    {
        VisitCreateHttpRequest.RejectUnknown(AdditionalProperties);
        return new VisitCompleteRequest(ExitAt, BadgeReturned);
    }
}

public sealed class VisitCancelHttpRequest
{
    [JsonPropertyName("cancellation_reason")] public string? CancellationReason { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }

    public VisitCancelRequest ToApplicationRequest()
    {
        VisitCreateHttpRequest.RejectUnknown(AdditionalProperties);
        if (CancellationReason is null || CancellationReason.Length is < 1 or > 500)
            throw new ApplicationValidationException("cancellation_reason length must be between 1 and 500.");
        return new VisitCancelRequest(CancellationReason);
    }
}
