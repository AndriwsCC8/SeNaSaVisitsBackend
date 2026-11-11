using Argon2id.PasswordHasher;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Authentication;

public sealed class Argon2PasswordVerifier : IPasswordVerifier
{
    private readonly Argon2idPasswordHasher hasher = new();

    public bool Verify(string password, string passwordHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(passwordHash))
            return false;

        try
        {
            return hasher.VerifyPassword(password, passwordHash);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }
}
