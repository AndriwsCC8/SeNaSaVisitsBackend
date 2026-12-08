namespace SeNaSaVisits.Domain.Entities;

public sealed record VisitRegistrationDetails(string? BadgeNumber, string? Management, string Department, string Floor,
    int? EstimatedMinutes, DateOnly? ExpectedEndDate, string? ReasonDetail, IReadOnlyList<VisitEquipment> Equipment,
    string? VisitorType = null, string? VisitorTypeCode = null);

public sealed record VisitEquipment(string Type, string? Brand, string? Model, string? Serial, string? Description);
