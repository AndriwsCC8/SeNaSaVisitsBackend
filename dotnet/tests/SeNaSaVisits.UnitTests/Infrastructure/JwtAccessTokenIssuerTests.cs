using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Infrastructure.Authentication;
using SeNaSaVisits.Infrastructure.Configuration;

namespace SeNaSaVisits.UnitTests.Infrastructure;

public sealed class JwtAccessTokenIssuerTests
{
    private const string Secret = "offline-only-test-secret-key-at-least-32";
    private static readonly DateTime IssuedAt = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EmitsPythonCompatibleHs256Claims()
    {
        var issuer = CreateIssuer(IssuedAt, 30);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(issuer.IssueAccessToken(42));

        Assert.Equal("HS256", token.Header.Alg);
        Assert.Equal("42", token.Claims.Single(claim => claim.Type == JwtRegisteredClaimNames.Sub).Value);
        Assert.Equal("access", token.Claims.Single(claim => claim.Type == "type").Value);
        Assert.Equal(EpochTime.GetIntDate(IssuedAt).ToString(), token.Claims.Single(claim => claim.Type == JwtRegisteredClaimNames.Iat).Value);
        Assert.Equal(IssuedAt.AddMinutes(30), token.ValidTo.ToUniversalTime());
        Assert.Null(token.Issuer);
        Assert.Null(token.Audiences.SingleOrDefault());
    }

    [Fact]
    public void ValidatesSignatureAndRejectsTamperingAndOtherAlgorithms()
    {
        var issuer = CreateIssuer(IssuedAt, 30);
        var token = issuer.IssueAccessToken(42);
        var parameters = ValidationParameters(validateLifetime: false);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };

        var principal = handler.ValidateToken(token, parameters, out _);
        Assert.Equal("42", principal.FindFirst("sub")?.Value);

        var parts = token.Split('.');
        parts[2] = parts[2][..^1] + (parts[2].EndsWith('A') ? "B" : "A");
        Assert.ThrowsAny<SecurityTokenException>(() => handler.ValidateToken(string.Join('.', parts), parameters, out _));

        var alternate = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims: [new Claim(JwtRegisteredClaimNames.Sub, "42")],
            notBefore: IssuedAt,
            expires: IssuedAt.AddMinutes(30),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('x', 48))), SecurityAlgorithms.HmacSha384)));
        Assert.ThrowsAny<SecurityTokenException>(() => handler.ValidateToken(alternate, parameters, out _));
    }

    [Fact]
    public void RejectsExpiredTokenWithZeroClockSkew()
    {
        var issuer = CreateIssuer(DateTime.UtcNow.AddMinutes(-31), 30);
        var token = issuer.IssueAccessToken(42);

        Assert.Throws<SecurityTokenExpiredException>(() =>
            new JwtSecurityTokenHandler().ValidateToken(token, ValidationParameters(validateLifetime: true), out _));
    }

    [Fact]
    public void InvalidConfigurationFailsBeforeTokenEmission()
    {
        Assert.Throws<InvalidOperationException>(() => CreateIssuer(IssuedAt, 30, "short"));
        Assert.Throws<InvalidOperationException>(() => CreateIssuer(IssuedAt, 30, Secret, "HS384"));
        Assert.Throws<InvalidOperationException>(() => CreateIssuer(IssuedAt, 0));
    }

    private static JwtAccessTokenIssuer CreateIssuer(DateTime now, int minutes, string secret = Secret, string algorithm = "HS256") =>
        new(Options.Create(new JwtOptions { SecretKey = secret, Algorithm = algorithm, AccessTokenExpireMinutes = minutes }), new FakeClock(now));

    private static TokenValidationParameters ValidationParameters(bool validateLifetime) => new()
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateLifetime = validateLifetime,
        ClockSkew = TimeSpan.Zero
    };

    private sealed class FakeClock(DateTime now) : IClock
    {
        public DateTime UtcNow => now;
    }
}
