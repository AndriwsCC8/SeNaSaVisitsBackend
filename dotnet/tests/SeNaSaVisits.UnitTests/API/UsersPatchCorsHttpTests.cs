using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Encodings.Web;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.API.DTOs;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.UnitTests.API;

public sealed class UsersPatchCorsHttpTests
{
    private const string AllowedOrigin = "http://localhost:5173";

    [Fact]
    public async Task PatchUsernameTrimsAndRejectsDuplicatesAndEmptyValues()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        using var client = factory.CreateAuthenticatedClient();
        Assert.Equal(HttpStatusCode.Conflict, (await Patch(client, """{"username":"office-admin"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Patch(client, """{"username":"   "}""")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Patch(client, """{"username":null}""")).StatusCode);
        Assert.Equal(0, factory.State.Users.SaveCount);

        using var response = await Patch(client, """{"username":" renamed-user "}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("renamed-user", factory.State.User.Username);
        Assert.Contains("renamed-user", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PatchPasswordStoresOnlyHashAndRejectsResetOfSuperadministratorByOrdinaryAdmin()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var client = factory.CreateAuthenticatedClient();
        var response = await Patch(client, """{"password":"NuevaClave123"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("test-hash", factory.State.User.PasswordHash);
        Assert.DoesNotContain("test-hash", await response.Content.ReadAsStringAsync());

        factory.State.TargetIsSuperAdministrator = true;
        var denied = await Patch(client, """{"password":"NoDebeAplicarse123"}""");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(1, factory.State.Users.SaveCount);
    }

    [Theory]
    [InlineData(false, true, HttpStatusCode.Forbidden)]
    [InlineData(true, false, HttpStatusCode.Conflict)]
    [InlineData(true, true, HttpStatusCode.OK)]
    public async Task DeactivatingSuperadministratorRequiresSuperadminActorAndActivePeerInSameOffice(bool actorIsSuperAdmin, bool hasPeer, HttpStatusCode expected)
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        factory.State.TargetIsSuperAdministrator = true;
        var target = factory.State.User;
        factory.State.IsSuperAdministrator = actorIsSuperAdmin;
        factory.State.Users.HasSameOfficePeer = hasPeer;
        var client = factory.CreateAuthenticatedClient();

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/users/7/deactivate", null)).StatusCode);
        var response = await client.PostAsync("/api/users/41/deactivate", null);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected != HttpStatusCode.OK, target.IsActive);
    }

    [Theory]
    [InlineData("AUDITOR", 12, true)]
    [InlineData("RECEPTIONIST", 12, true)]
    [InlineData("AUDITOR", 13, false)]
    [InlineData("ADMIN", 12, false)]
    [InlineData("SUPER_ADMIN", 12, false)]
    public async Task OfficeAdministratorCanOnlyManageLowerRolesInOwnOffice(string role, int branchId, bool allowed)
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        factory.State.TargetRole = role;
        factory.State.User.BranchAssignments.Single().BranchId = branchId;
        using var client = factory.CreateAuthenticatedClient();

        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            (await Patch(client, """{"first_name":"Edited"}""")).StatusCode);
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            (await client.PostAsync("/api/users/41/deactivate", null)).StatusCode);
        Assert.Equal(allowed ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden,
            (await client.DeleteAsync("/api/users/41")).StatusCode);
        Assert.Equal(allowed, factory.State.User.DeletedAt.HasValue);
        Assert.Equal(allowed ? 3 : 0, factory.State.Users.SaveCount);
    }

    [Theory]
    [InlineData("ADMIN")]
    [InlineData("SUPER_ADMIN")]
    [InlineData("admin")]
    public async Task OfficeAdministratorCannotPromoteLowerAccountToAdministrativeRole(string role)
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        using var client = factory.CreateAuthenticatedClient();
        var response = await Patch(client, System.Text.Json.JsonSerializer.Serialize(new { role_code = role }));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, factory.State.Users.SaveCount);
    }

    [Fact]
    public async Task SuperAdministratorDeletesAnotherAccountWithoutRemovingTheHistoricalRecord()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        factory.State.IsSuperAdministrator = true;
        var client = factory.CreateAuthenticatedClient();

        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync("/api/users/7")).StatusCode);
        var response = await client.DeleteAsync("/api/users/41");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.NotNull(factory.State.User.DeletedAt);
        Assert.False(factory.State.User.IsActive);
        Assert.Equal(1, factory.State.Users.SaveCount);
    }

    [Fact]
    public async Task PatchPlainJsonUpdatesOneFieldAndPreservesOmittedFields()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var client = factory.CreateAuthenticatedClient();

        var response = await Patch(client, "{\"first_name\":\"Carlos\"}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Carlos", factory.State.User.FirstName);
        Assert.Equal("OldLast", factory.State.User.LastName);
        Assert.Equal("old@example.test", factory.State.User.Email);
        Assert.Contains("\"first_name\":\"Carlos\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PatchPlainJsonUpdatesMultipleFields()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var response = await Patch(factory.CreateAuthenticatedClient(), "{\"first_name\":\"Carlos\",\"email\":\"carlos@example.test\"}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Carlos", factory.State.User.FirstName);
        Assert.Equal("carlos@example.test", factory.State.User.Email);
    }

    [Fact]
    public async Task PatchExplicitNullIsSpecifiedButPreservesPythonServiceSemantics()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var response = await Patch(factory.CreateAuthenticatedClient(), "{\"email\":null}");
        var json = System.Text.Json.JsonDocument.Parse("{\"email\":null}");
        var request = System.Text.Json.JsonSerializer.Deserialize<UserUpdateHttpRequest>(json, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower
        })!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(request.ToApplicationRequest().Email.IsSpecified);
        Assert.Null(request.ToApplicationRequest().Email.Value);
        Assert.Equal("old@example.test", factory.State.User.Email);
    }

    [Fact]
    public async Task PatchEmptyObjectAndUnknownPropertiesAreAcceptedWithoutChangingKnownFields()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var client = factory.CreateAuthenticatedClient();

        var empty = await Patch(client, "{}");
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Equal("OldFirst", factory.State.User.FirstName);

        var extra = await Patch(client, "{\"not_in_python_model\":\"ignored\"}");
        Assert.Equal(HttpStatusCode.OK, extra.StatusCode);
        Assert.Equal("OldFirst", factory.State.User.FirstName);
    }

    [Theory]
    [InlineData("{\"first_name\":\"\"}")]
    [InlineData("{\"first_name\":123}")]
    [InlineData("{\"email\":false}")]
    [InlineData("{\"first_name\":")]
    public async Task PatchInvalidPayloadReturns422WithoutUpdating(string json)
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var response = await Patch(factory.CreateAuthenticatedClient(), json);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("OldFirst", factory.State.User.FirstName);
        Assert.Equal(0, factory.State.Users.SaveCount);
    }

    [Fact]
    public async Task PatchOmittedPropertyIsNotModified()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var response = await Patch(factory.CreateAuthenticatedClient(), "{\"last_name\":\"Changed\"}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("OldFirst", factory.State.User.FirstName);
        Assert.Equal("Changed", factory.State.User.LastName);
    }

    [Fact]
    public async Task PatchRequiresAuthenticationAndReturnsForbiddenWithoutManageUsers()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var anonymous = await Patch(factory.CreateClient(), "{\"first_name\":\"X\"}");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        factory.State.AllowManageUsers = false;
        var forbidden = await Patch(factory.CreateAuthenticatedClient(), "{\"first_name\":\"X\"}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal("OldFirst", factory.State.User.FirstName);
    }

    [Fact]
    public async Task AllowedOriginPreflightAllowsPatchAuthorizationAndContentTypeWithoutCredentials()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/users/41")
        {
            Headers =
            {
                { "Origin", AllowedOrigin },
                { "Access-Control-Request-Method", "PATCH" },
                { "Access-Control-Request-Headers", "authorization,content-type" }
            }
        };

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(AllowedOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("PATCH", response.Headers.GetValues("Access-Control-Allow-Methods").Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("authorization", response.Headers.GetValues("Access-Control-Allow-Headers").Single(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Access-Control-Allow-Credentials", response.Headers.Select(header => header.Key));
    }

    [Fact]
    public async Task DisallowedOriginAndEmptyPolicyDoNotReturnAllowOrigin()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        using var client = factory.CreateClient();
        using var denied = new HttpRequestMessage(HttpMethod.Options, "/api/users/41");
        denied.Headers.Add("Origin", "https://unapproved.example");
        denied.Headers.Add("Access-Control-Request-Method", "PATCH");
        var deniedResponse = await client.SendAsync(denied);
        Assert.False(deniedResponse.Headers.Contains("Access-Control-Allow-Origin"));

        using var emptyFactory = new UsersApiFactory([]);
        using var emptyRequest = new HttpRequestMessage(HttpMethod.Options, "/api/users/41");
        emptyRequest.Headers.Add("Origin", AllowedOrigin);
        emptyRequest.Headers.Add("Access-Control-Request-Method", "PATCH");
        var emptyResponse = await emptyFactory.CreateClient().SendAsync(emptyRequest);
        Assert.False(emptyResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task NoOriginRequestRemainsUsableAndAuthorizedErrorKeepsCorsHeader()
    {
        using var factory = new UsersApiFactory([AllowedOrigin]);
        var client = factory.CreateAuthenticatedClient();
        var noOrigin = await Patch(client, "{\"first_name\":\"Ok\"}");
        Assert.Equal(HttpStatusCode.OK, noOrigin.StatusCode);
        Assert.False(noOrigin.Headers.Contains("Access-Control-Allow-Origin"));

        factory.State.AllowManageUsers = false;
        using var corsRequest = new HttpRequestMessage(HttpMethod.Patch, "/api/users/41")
        {
            Content = JsonContent("{\"first_name\":\"Forbidden\"}")
        };
        corsRequest.Headers.Add("Origin", AllowedOrigin);
        corsRequest.Headers.Add("X-Test-Authenticated", "true");
        var forbidden = await client.SendAsync(corsRequest);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(AllowedOrigin, forbidden.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    private static async Task<HttpResponseMessage> Patch(HttpClient client, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/users/41") { Content = JsonContent(json) };
        return await client.SendAsync(request);
    }

    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    public sealed class UsersApiFactory(string[] origins) : WebApplicationFactory<Program>
    {
        public UserApiTestState State { get; } = new();

        public HttpClient CreateAuthenticatedClient()
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Add("X-Test-Authenticated", "true");
            return client;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(origins.Length == 0 ? "Production" : "Development");
            builder.UseSetting("Jwt:SecretKey", "test-jwt-secret-not-for-production-12345");
            builder.UseSetting("Jwt:Algorithm", "HS256");
            builder.UseSetting("Jwt:AccessTokenExpireMinutes", "30");
            builder.UseSetting("SqlServer:ConnectionString", "Server=unused;Database=unused;Integrated Security=True;TrustServerCertificate=True");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["Jwt:SecretKey"] = "test-jwt-secret-not-for-production-12345",
                    ["Jwt:Algorithm"] = "HS256",
                    ["Jwt:AccessTokenExpireMinutes"] = "30",
                    ["SqlServer:ConnectionString"] = "Server=unused;Database=unused;Integrated Security=True;TrustServerCertificate=True"
                };
                configuration.AddInMemoryCollection(settings);
            });
            builder.ConfigureTestServices(services =>
            {
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestAuthenticationHandler.TestScheme;
                    options.DefaultChallengeScheme = TestAuthenticationHandler.TestScheme;
                    options.DefaultForbidScheme = TestAuthenticationHandler.TestScheme;
                }).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.TestScheme, _ => { });

                services.RemoveAll<UserManagementService>();
                services.RemoveAll<IUserRepository>();
                services.AddSingleton(State.Users);
                services.AddSingleton<IUserRepository>(provider => provider.GetRequiredService<UserApiUsersFake>());
                services.RemoveAll<IRoleRepository>();
                services.AddSingleton<IRoleRepository>(new UserApiRolesFake(State));
                services.RemoveAll<IUserBranchAssignmentRepository>();
                services.AddSingleton<IUserBranchAssignmentRepository, UserApiAssignmentsFake>();
                services.RemoveAll<IBranchRepository>();
                services.AddSingleton<IBranchRepository, UserApiBranchesFake>();
                services.RemoveAll<IPasswordHasher>();
                services.AddSingleton<IPasswordHasher, UserApiPasswordHasherFake>();
                services.RemoveAll<ICurrentUser>();
                services.AddScoped<ICurrentUser>(_ => new UserApiCurrentUser());
                services.RemoveAll<IPermissionEvaluator>();
                services.AddSingleton<IPermissionEvaluator>(State.Permissions);
                services.RemoveAll<ITransactionRunner>();
                services.AddSingleton<ITransactionRunner, UserApiTransactionRunner>();
                services.RemoveAll<IAuditWriter>();
                services.AddSingleton<IAuditWriter, UserApiAuditWriter>();
                services.AddScoped<UserManagementService>();
            });
        }
    }

    public sealed class UserApiTestState
    {
        public bool IsSuperAdministrator { get; set; }
        public string TargetRole { get; set; } = "RECEPTIONIST";
        public bool TargetIsSuperAdministrator { set => TargetRole = value ? "SUPER_ADMIN" : "RECEPTIONIST"; }
        public User User { get; } = new()
        {
            Id = 41, Username = "patch-user", Email = "old@example.test", FirstName = "OldFirst", LastName = "OldLast",
            PasswordHash = "not-used", IsActive = true, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        public bool AllowManageUsers { get; set; } = true;
        public UserApiUsersFake Users { get; }
        public UserApiPermissionEvaluator Permissions { get; }

        public UserApiTestState()
        {
            var actor = new User { Id = 7, IsActive = true, Username = "office-admin", FirstName = "Office", LastName = "Admin", PasswordHash = "test" };
            foreach (var user in new[] { actor, User })
                user.BranchAssignments.Add(new UserBranchAssignment
                {
                    UserId = user.Id, BranchId = 12, Branch = new Branch { Id = 12, Code = "CENTRAL", Name = "Sede Central" },
                    ValidFrom = DateTime.UtcNow.AddDays(-1), Status = UserBranchAssignmentStatus.Active
                });
            Users = new UserApiUsersFake(User, actor);
            Permissions = new UserApiPermissionEvaluator(this);
        }
    }

    public sealed class UserApiUsersFake(User user, User actor) : IUserRepository
    {
        public Task LockAdministrationAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public int SaveCount { get; private set; }
        public bool HasSameOfficePeer { get; set; }
        public Task<User?> GetByIdAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<User?>(user.Id == userId ? user : actor.Id == userId ? actor : null);
        public Task<(IReadOnlyList<User> Items, int Total)> SearchAsync(UserSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
        {
            Assert.Equal(12L, criteria.BranchId);
            Assert.True(criteria.IsActive);
            Assert.Equal("SUPER_ADMIN", criteria.RoleCode);
            return Task.FromResult<(IReadOnlyList<User>, int)>(HasSameOfficePeer
                ? ([user, new User { Id = 42, Username = "peer", FirstName = "Peer", LastName = "Admin", PasswordHash = "test" }], 2)
                : ([user], 1));
        }
        public Task<bool> UsernameExistsAsync(string username, long? excludingUserId, CancellationToken cancellationToken) =>
            Task.FromResult(new[] { user, actor }.Any(item => item.Id != excludingUserId &&
                string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase)));
        public Task<bool> EmailExistsAsync(string email, long? excludingUserId, CancellationToken cancellationToken) => Task.FromResult(user.Email == email && user.Id != excludingUserId);
        public Task<bool> EmployeeCodeExistsAsync(string employeeCode, long? excludingUserId, CancellationToken cancellationToken) => Task.FromResult(user.EmployeeCode == employeeCode && user.Id != excludingUserId);
        public Task AddAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SaveChangesAsync(User updated, CancellationToken cancellationToken) { SaveCount++; return Task.CompletedTask; }
    }

    public sealed class UserApiPermissionEvaluator(UserApiTestState state) : IPermissionEvaluator
    {
        public Task<bool> HasPermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken) =>
            Task.FromResult(state.AllowManageUsers && permissionCode == "MANAGE_USERS" && branchId is null);
        public Task RequirePermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken) =>
            state.AllowManageUsers ? Task.CompletedTask : Task.FromException(new ApplicationForbiddenException("Forbidden."));
    }

    public sealed class UserApiRolesFake(UserApiTestState state) : IRoleRepository
    {
        public Task<Role?> GetByCodeAsync(string roleCode, CancellationToken cancellationToken) =>
            Task.FromResult<Role?>(new Role { Code = roleCode.Trim().ToUpperInvariant(), Name = roleCode });
        public Task<IReadOnlyList<Role>> ListActiveForUserAsync(long userId, CancellationToken cancellationToken)
        {
            var code = userId == 7 ? (state.IsSuperAdministrator ? "SUPER_ADMIN" : "ADMIN") : state.TargetRole;
            return Task.FromResult<IReadOnlyList<Role>>([new Role { Code = code, Name = code }]);
        }
        public Task ReplaceActiveRoleAsync(long userId, Role role, long assignedByUserId, DateTime atUtc, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    public sealed class UserApiAssignmentsFake : IUserBranchAssignmentRepository
    {
        public Task<IReadOnlyList<UserBranchAssignment>> ListForUserAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UserBranchAssignment>>([]);
        public Task<UserBranchAssignment?> GetByIdAsync(long assignmentId, CancellationToken cancellationToken) => Task.FromResult<UserBranchAssignment?>(null);
        public Task<IReadOnlyList<UserBranchAssignment>> ListForOverlapCheckAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UserBranchAssignment>>([]);
        public Task<IReadOnlyList<UserBranchAssignment>> GetHistoryForTransferAsync(long userId, IApplicationTransaction transaction, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UserBranchAssignment>>([]);
        public Task SaveTransferChangeAsync(UserBranchAssignment assignment, IApplicationTransaction transaction, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<UserBranchAssignment> AddTransferAssignmentAsync(UserBranchAssignment assignment, IApplicationTransaction transaction, CancellationToken cancellationToken) => Task.FromResult(assignment);
        public Task AddAsync(UserBranchAssignment assignment, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SaveChangesAsync(UserBranchAssignment assignment, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class UserApiBranchesFake : IBranchRepository
    {
        public Task<Branch?> GetByIdAsync(long branchId, CancellationToken cancellationToken) => Task.FromResult<Branch?>(null);
    }

    public sealed class UserApiPasswordHasherFake : IPasswordHasher { public string Hash(string password) => "test-hash"; }
    public sealed class UserApiCurrentUser : ICurrentUser { public long UserId => 7; }

    public sealed class UserApiTransactionRunner : ITransactionRunner
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) => operation(cancellationToken);
        public Task<T> ExecuteWithTransactionAsync<T>(Func<IApplicationTransaction, CancellationToken, Task<T>> operation, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    public sealed class UserApiAuditWriter : IAuditWriter
    {
        public Task AppendAsync(AuditLog auditLog, CancellationToken cancellationToken, IApplicationTransaction? transaction = null) => Task.CompletedTask;
    }

    public sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string TestScheme = "PatchIntegrationTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Authenticated", out var value) || value != "true")
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("sub", "7"), new Claim("type", "access")], TestScheme);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), TestScheme)));
        }
    }
}
