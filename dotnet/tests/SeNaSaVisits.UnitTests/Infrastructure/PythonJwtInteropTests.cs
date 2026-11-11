using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using SeNaSaVisits.Infrastructure.Authentication;
using SeNaSaVisits.Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.UnitTests.Infrastructure;

public sealed class PythonJwtInteropTests
{
    private const string Secret = "offline-cross-language-test-secret-32";
    private static readonly DateTime IssuedAt = DateTime.UtcNow.AddMinutes(-1);

    [Fact]
    public void PythonIssuedTokenIsAcceptedByDotNet()
    {
        var token = RunPython($"import jwt; print(jwt.encode({{'sub':'42','type':'access','iat':{Epoch(IssuedAt)},'exp':{Epoch(IssuedAt.AddMinutes(30))}}}, {JsonSerializer.Serialize(Secret)}, algorithm='HS256'))");
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
            .ValidateToken(token, ValidationParameters(), out _);

        Assert.Equal("42", principal.FindFirst("sub")?.Value);
        Assert.Equal("access", principal.FindFirst("type")?.Value);
    }

    [Fact]
    public void DotNetIssuedTokenIsAcceptedByPython()
    {
        var issuer = new JwtAccessTokenIssuer(
            Options.Create(new JwtOptions { SecretKey = Secret, Algorithm = "HS256", AccessTokenExpireMinutes = 30 }),
            new FakeClock(IssuedAt));
        var token = issuer.IssueAccessToken(42);
        var json = RunPython($"import jwt, json; print(json.dumps(jwt.decode({JsonSerializer.Serialize(token)}, {JsonSerializer.Serialize(Secret)}, algorithms=['HS256'])))");
        var claims = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

        Assert.Equal("42", claims["sub"].GetString());
        Assert.Equal("access", claims["type"].GetString());
        Assert.Equal(Epoch(IssuedAt), claims["iat"].GetInt64());
        Assert.Equal(Epoch(IssuedAt.AddMinutes(30)), claims["exp"].GetInt64());
    }

    private static TokenValidationParameters ValidationParameters() => new()
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };

    private static long Epoch(DateTime value) => EpochTime.GetIntDate(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static string RunPython(string code)
    {
        var root = FindRepositoryRoot();
        var python = Path.Combine(root, ".venv", "Scripts", "python.exe");
        if (!File.Exists(python)) throw new InvalidOperationException("Python virtual environment is not available.");
        var startInfo = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(code);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start Python.");
        var output = process.StandardOutput.ReadToEnd().Trim();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return output;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, ".venv"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private sealed class FakeClock(DateTime now) : IClock
    {
        public DateTime UtcNow => now;
    }
}
