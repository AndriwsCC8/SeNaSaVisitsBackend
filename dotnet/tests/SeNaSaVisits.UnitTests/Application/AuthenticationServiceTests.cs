using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.UnitTests.Application;

public sealed class AuthenticationServiceTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task LoginVerifiesPasswordAuditsAndReturnsBearerTokenAndUserSummary()
    {
        var user = CreateUser();
        var reader = new FakeAuthenticationUserReader { User = user };
        var verifier = new FakePasswordVerifier(true);
        var tokens = new FakeTokenIssuer();
        var auditWriter = new RecordingAuditWriter();
        var service = CreateService(reader, verifier, tokens, auditWriter, user);

        var result = await service.LoginAsync(new LoginRequest("alice", "secret"), null, default);

        Assert.Equal("access-token", result.AccessToken);
        Assert.Equal("bearer", result.TokenType);
        Assert.Equal(user.Id, result.User.Id);
        Assert.Equal("ADMIN", result.User.Role);
        Assert.Equal("S01", result.User.Branch?.Code);
        Assert.Equal("LOGIN", auditWriter.Log?.Action);
        Assert.Equal("secret", verifier.Password);
        Assert.Equal(user.PasswordHash, verifier.Hash);
    }

    [Fact]
    public async Task LoginRejectsInactiveUserWithoutVerifyingPasswordOrAuditing()
    {
        var user = CreateUser();
        user.IsActive = false;
        var verifier = new FakePasswordVerifier(true);
        var auditWriter = new RecordingAuditWriter();
        var service = CreateService(new FakeAuthenticationUserReader { User = user }, verifier,
            new FakeTokenIssuer(), auditWriter, user);

        await Assert.ThrowsAsync<ApplicationAuthenticationException>(() =>
            service.LoginAsync(new LoginRequest("alice", "secret"), null, default));

        Assert.Null(verifier.Password);
        Assert.Null(auditWriter.Log);
    }

    [Fact]
    public async Task LoginReturnsSameAuthenticationErrorForInvalidPasswordAndUnknownUser()
    {
        var verifier = new FakePasswordVerifier(false);
        var service = CreateService(new FakeAuthenticationUserReader { User = CreateUser() }, verifier,
            new FakeTokenIssuer(), new RecordingAuditWriter(), CreateUser());

        await Assert.ThrowsAsync<ApplicationAuthenticationException>(() =>
            service.LoginAsync(new LoginRequest("alice", "wrong"), null, default));

        verifier = new FakePasswordVerifier(true);
        service = CreateService(new FakeAuthenticationUserReader(), verifier,
            new FakeTokenIssuer(), new RecordingAuditWriter(), CreateUser());
        await Assert.ThrowsAsync<ApplicationAuthenticationException>(() =>
            service.LoginAsync(new LoginRequest("missing", "secret"), null, default));
    }

    [Fact]
    public async Task CurrentUserLoadsByTrustedIdentityAndRejectsInactiveUser()
    {
        var user = CreateUser();
        var service = CreateService(new FakeAuthenticationUserReader(), new FakePasswordVerifier(false),
            new FakeTokenIssuer(), new RecordingAuditWriter(), user);

        var result = await service.GetCurrentUserAsync(default);

        Assert.Equal(user.Id, result.Id);
        Assert.Equal("alice", result.Username);
        Assert.Equal("S01", result.Branch?.Code);

        user.IsActive = false;
        await Assert.ThrowsAsync<ApplicationAuthenticationException>(() => service.GetCurrentUserAsync(default));
    }

    private static AuthenticationService CreateService(
        FakeAuthenticationUserReader reader,
        FakePasswordVerifier verifier,
        FakeTokenIssuer tokens,
        RecordingAuditWriter auditWriter,
        User currentUser)
    {
        return new AuthenticationService(reader, new FakeUserRepository(currentUser), verifier, tokens,
            new FakeClock(), new FakeCurrentUser(currentUser.Id), new AuditService(auditWriter, new FakeClock()));
    }

    private static User CreateUser()
    {
        var role = new Role { Id = 5, Code = "ADMIN", Name = "Administrator", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var branch = new Branch { Id = 7, Code = "S01", Name = "Central", BranchTypeId = 1, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var user = new User
        {
            Id = 3, Username = "alice", FirstName = "Alice", LastName = "User", PasswordHash = "argon2-hash",
            IsActive = true, CreatedAt = Now, UpdatedAt = Now
        };
        user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id, Role = role, IsActive = true, AssignedAt = Now, CreatedAt = Now, UpdatedAt = Now });
        user.BranchAssignments.Add(new UserBranchAssignment
        {
            Id = 9, UserId = user.Id, BranchId = branch.Id, Branch = branch, ValidFrom = Now.AddHours(-1),
            Status = UserBranchAssignmentStatus.Active, AssignedByUserId = 2, CreatedAt = Now, UpdatedAt = Now
        });
        return user;
    }

    private sealed class FakeAuthenticationUserReader : IAuthenticationUserReader
    {
        public User? User { get; init; }
        public Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken) =>
            Task.FromResult(User?.Username == username ? User : null);
    }

    private sealed class FakeUserRepository(User currentUser) : IUserRepository
    {
        public Task LockAdministrationAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<User?> GetByIdAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<User?>(currentUser.Id == userId ? currentUser : null);
        public Task<(IReadOnlyList<User> Items, int Total)> SearchAsync(UserSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> UsernameExistsAsync(string username, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmailExistsAsync(string email, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmployeeCodeExistsAsync(string employeeCode, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SaveChangesAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakePasswordVerifier(bool result) : IPasswordVerifier
    {
        public string? Password { get; private set; }
        public string? Hash { get; private set; }
        public bool Verify(string password, string passwordHash) { Password = password; Hash = passwordHash; return result; }
    }

    private sealed class FakeTokenIssuer : IAccessTokenIssuer
    {
        public string IssueAccessToken(long userId) => "access-token";
    }

    private sealed class FakeCurrentUser(long userId) : ICurrentUser
    {
        public long UserId => userId;
    }

    private sealed class FakeClock : IClock
    {
        public DateTime UtcNow => Now;
    }

    private sealed class RecordingAuditWriter : IAuditWriter
    {
        public AuditLog? Log { get; private set; }
        public Task AppendAsync(AuditLog auditLog, CancellationToken cancellationToken, IApplicationTransaction? transaction = null)
        {
            Log = auditLog;
            return Task.CompletedTask;
        }
    }
}
