using Argon2id.PasswordHasher;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Authentication;

public sealed class Argon2PasswordHasher : IPasswordHasher
{
    private readonly Argon2idPasswordHasher hasher = new(new Argon2idOptions
    {
        MemorySizeKib = 65536,
        Iterations = 3,
        DegreeOfParallelism = 4,
        SaltSizeBytes = 16,
        HashSizeBytes = 32
    });

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        return hasher.HashPassword(password);
    }
}
