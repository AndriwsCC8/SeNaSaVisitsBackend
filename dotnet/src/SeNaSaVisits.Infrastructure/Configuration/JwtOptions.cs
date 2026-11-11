namespace SeNaSaVisits.Infrastructure.Configuration;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string SecretKey { get; set; } = string.Empty;
    public string Algorithm { get; set; } = "HS256";
    public int AccessTokenExpireMinutes { get; set; } = 30;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SecretKey) || SecretKey.Length < 32)
            throw new InvalidOperationException("Jwt:SecretKey must contain at least 32 characters.");
        if (!string.Equals(Algorithm, "HS256", StringComparison.Ordinal))
            throw new InvalidOperationException("Jwt:Algorithm must be HS256.");
        if (AccessTokenExpireMinutes <= 0)
            throw new InvalidOperationException("Jwt:AccessTokenExpireMinutes must be greater than zero.");
    }
}
