namespace SeNaSaVisits.Application.DTOs;

public sealed record LoginRequest(string Username, string Password);

public sealed record BranchSummaryDto(long Id, string Code, string Name);

public sealed record AuthenticatedUserDto(
    long Id,
    string Username,
    string FirstName,
    string LastName,
    string? Role,
    BranchSummaryDto? Branch);

public sealed record LoginResponse(
    string AccessToken,
    string TokenType,
    AuthenticatedUserDto User);
