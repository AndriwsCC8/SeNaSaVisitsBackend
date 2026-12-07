using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using SeNaSaVisits.API.Middleware;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.UnitTests.API;

public sealed class ActiveUserMiddlewareTests
{
    [Fact]
    public async Task ActiveUserReachesNextDelegate()
    {
        var context = AuthenticatedContext(42);
        var nextCalled = false;
        var middleware = new ActiveUserMiddleware(_ => { nextCalled = true; return Task.CompletedTask; });

        await middleware.InvokeAsync(context, new FakeUsers(CreateUser(42, true)));

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task DeactivatedUserIsRejectedOnEveryAuthenticatedRequest()
    {
        var context = AuthenticatedContext(42);
        var nextCalled = false;
        var middleware = new ActiveUserMiddleware(_ => { nextCalled = true; return Task.CompletedTask; });

        await middleware.InvokeAsync(context, new FakeUsers(CreateUser(42, false)));

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Equal("Bearer", context.Response.Headers.WWWAuthenticate.ToString());
    }

    [Fact]
    public async Task UserLookupFailureDoesNotAllowTheRequest()
    {
        var context = AuthenticatedContext(42);
        var nextCalled = false;
        var middleware = new ActiveUserMiddleware(_ => { nextCalled = true; return Task.CompletedTask; });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            middleware.InvokeAsync(context, new ThrowingUsers()));

        Assert.False(nextCalled);
    }

    private static DefaultHttpContext AuthenticatedContext(long userId) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", userId.ToString())], "Bearer"))
    };

    private static User CreateUser(long id, bool active) => new()
    {
        Id = id, Username = "user", FirstName = "Test", LastName = "User", PasswordHash = "not-used", IsActive = active,
        CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
    };

    private sealed class FakeUsers(User user) : IUserRepository
    {
        public Task LockAdministrationAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<User?> GetByIdAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<User?>(user.Id == userId ? user : null);
        public Task<(IReadOnlyList<User> Items, int Total)> SearchAsync(UserSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> UsernameExistsAsync(string username, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmailExistsAsync(string email, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmployeeCodeExistsAsync(string employeeCode, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SaveChangesAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ThrowingUsers : IUserRepository
    {
        public Task LockAdministrationAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<User?> GetByIdAsync(long userId, CancellationToken cancellationToken) => throw new InvalidOperationException("database failure");
        public Task<(IReadOnlyList<User> Items, int Total)> SearchAsync(UserSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> UsernameExistsAsync(string username, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmailExistsAsync(string email, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmployeeCodeExistsAsync(string employeeCode, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SaveChangesAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
