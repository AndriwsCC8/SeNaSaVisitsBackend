using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Application.Interfaces;

/// <summary>Reads the minimum persisted user graph required to authenticate credentials.</summary>
public interface IAuthenticationUserReader
{
    Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken);
}

/// <summary>Verifies an existing password hash without exposing a hashing algorithm to Application.</summary>
public interface IPasswordVerifier
{
    bool Verify(string password, string passwordHash);
}

/// <summary>Issues an access credential; token format, signing and configuration belong to an outer adapter.</summary>
public interface IAccessTokenIssuer
{
    string IssueAccessToken(long userId);
}
