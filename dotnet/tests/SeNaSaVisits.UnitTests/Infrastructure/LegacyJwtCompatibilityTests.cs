using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Infrastructure.Authentication;
using SeNaSaVisits.Infrastructure.Configuration;

namespace SeNaSaVisits.UnitTests.Infrastructure;

public sealed class LegacyJwtCompatibilityTests
{
    private const string Secret = "offline-cross-language-test-secret-32";
    // Test fixture issued by the retired backend's PyJWT library with the dummy key above.
    private const string LegacyToken = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiI0MiIsInR5cGUiOiJhY2Nlc3MiLCJpYXQiOjE3MzU2ODk2MDAsImV4cCI6MTczNTY5MTQwMH0.pKkjBHXyz07Pqig3KS7pdrMWrp6wzJCyCNi7OWTHyDg";
    private static readonly DateTime IssuedAt = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DotNetValidatesTheSignedLegacyToken()
    {
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(LegacyToken,
            new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = true,
                LifetimeValidator = (start, end, _, _) => (start is null || start <= IssuedAt.AddMinutes(1)) &&
                    end == IssuedAt.AddMinutes(30)
            }, out _);

        Assert.Equal("42", principal.FindFirst("sub")?.Value);
        Assert.Equal("access", principal.FindFirst("type")?.Value);
    }

    [Fact]
    public void IssuedTokenMatchesTheLegacyCompactHs256Contract()
    {
        var issuer = new JwtAccessTokenIssuer(
            Options.Create(new JwtOptions { SecretKey = Secret, Algorithm = "HS256", AccessTokenExpireMinutes = 30 }),
            new FakeClock(IssuedAt));
        var parts = issuer.IssueAccessToken(42).Split('.');
        Assert.Equal(3, parts.Length);

        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"));
        Assert.Equal(Base64UrlEncoder.Encode(signature), parts[2]);
        using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[0]));
        using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[1]));
        Assert.Equal("HS256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("42", payload.RootElement.GetProperty("sub").GetString());
        Assert.Equal("access", payload.RootElement.GetProperty("type").GetString());
        Assert.Equal(1735689600, payload.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(1735691400, payload.RootElement.GetProperty("exp").GetInt64());
    }

    private sealed record FakeClock(DateTime UtcNow) : IClock;
}
