using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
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
using SeNaSaVisits.API.Controllers;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;
using SeNaSaVisits.Domain.ValueObjects;

namespace SeNaSaVisits.UnitTests.API;

public sealed class VisitorsControllerTests
{
    private const string Origin = "http://localhost:5173";
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void VisitorRoutesRequireAuthentication()
    {
        Assert.NotNull(typeof(VisitorsController).GetCustomAttributes(typeof(AuthorizeAttribute), true).SingleOrDefault());
        var routes = typeof(VisitorsController).GetMethods()
            .SelectMany(method => method.GetCustomAttributes(typeof(HttpMethodAttribute), true).Cast<HttpMethodAttribute>()
                .SelectMany(attribute => attribute.HttpMethods.Select(verb => $"{verb} {attribute.Template ?? string.Empty}")))
            .OrderBy(route => route).ToArray();
        Assert.Equal(
        [
            "GET ", "GET {visitor_id}", "GET lookup", "PATCH {visitor_id}", "POST ",
            "POST {visitor_id}/activate", "POST {visitor_id}/deactivate"
        ], routes);
    }

    [Fact]
    public async Task ListMasksContactAndDoesNotSearchContactWithoutPermission()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("VIEW_VISITORS");
        using var client = factory.AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visitors?branch_id=99")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visitors?branch_id=invalid")).StatusCode);
        var response = await client.GetAsync("/api/visitors?search=secret&page_size=20");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"contact_masked\":true", body);
        Assert.DoesNotContain("5551234567", body);
        Assert.DoesNotContain("visitor@example.test", body);
        Assert.False(factory.State.Visitors.LastCriteria!.IncludeContact);
        Assert.Equal(20, factory.State.Visitors.LastPageSize);
    }

    [Fact]
    public async Task OutsideBranchRecordsAreHiddenOutsideVisitLookup()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("VIEW_VISITORS", "UPDATE_VISITOR");
        factory.State.Visitors.OutsideBranch = true;
        using var client = factory.AuthenticatedClient();
        using var list = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/visitors"));
        Assert.Equal(0, list.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(3L, factory.State.Visitors.LastCriteria!.BranchId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/visitors/9")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/visitors/9/deactivate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visitors/lookup?search=AB-123")).StatusCode);
        factory.State.Grant("CREATE_VISIT");
        var lookup = await client.GetStringAsync("/api/visitors/lookup?search=AB-123");
        Assert.Contains("contact_masked", lookup);
        Assert.True(factory.State.Visitors.LastCriteria!.AllowExactDocumentLookup);
        Assert.False(factory.State.Visitors.LastCriteria.IncludeContact);
    }

    [Fact]
    public async Task ReceptionistCannotEditOrChangeVisitorStatusEvenWithUpdatePermission()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Users.RoleCode = "RECEPTIONIST";
        factory.State.Grant("UPDATE_VISITOR");
        using var client = factory.AuthenticatedClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/visitors/9/deactivate", null)).StatusCode);
        using var patch = new HttpRequestMessage(HttpMethod.Patch, "/api/visitors/9")
        {
            Content = new StringContent("""{"first_name":"Edited"}""", Encoding.UTF8, "application/json")
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(patch)).StatusCode);
        Assert.Null(factory.State.Audit.Last);
    }

    [Fact]
    public async Task ContactPermissionReturnsContactAndEnablesContactSearch()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("VIEW_VISITORS", "VIEW_VISITOR_CONTACT");
        var response = await factory.AuthenticatedClient().GetAsync("/api/visitors?search=visitor%40example.test");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("visitor@example.test", body);
        Assert.Contains("5551234567", body);
        Assert.Contains("\"contact_masked\":false", body);
        Assert.True(factory.State.Visitors.LastCriteria!.IncludeContact);

        var detail = await factory.AuthenticatedClient().GetAsync("/api/visitors/9");
        var detailBody = await detail.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Contains("visitor@example.test", detailBody);
        Assert.Contains("5551234567", detailBody);
        Assert.Contains("\"contact_masked\":false", detailBody);
    }

    [Fact]
    public async Task DetailAndCreateDoNotLeakContactWithoutContactPermission()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("VIEW_VISITORS", "CREATE_VISITOR");
        var client = factory.AuthenticatedClient();

        var detail = await client.GetAsync("/api/visitors/9");
        var detailBody = await detail.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.DoesNotContain("visitor@example.test", detailBody);
        Assert.DoesNotContain("5551234567", detailBody);
        Assert.Contains("\"contact_masked\":true", detailBody);

        var create = await client.PostAsync("/api/visitors", Json("""
            {"first_name":"New","last_name":"Visitor","identification":" ab- 123 ","phone":"5551234567","email":"visitor@example.test","company":"Org","visitor_type_id":2}
            """));
        var createBody = await create.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.DoesNotContain("visitor@example.test", createBody);
        Assert.DoesNotContain("5551234567", createBody);
        Assert.Equal("ab- 123", factory.State.Visitors.LastAdded!.Identification!.RawValue);
        Assert.Equal("AB-123", factory.State.Visitors.LastAdded.IdentificationNormalized);
        Assert.Equal("CREATE_VISITOR", factory.State.Audit.Last!.Action);
        Assert.DoesNotContain("identification", factory.State.Audit.Last.NewValues ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateRejectsDuplicateIdentificationAndInvalidType()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("CREATE_VISITOR");
        factory.State.Visitors.ExistingNormalized = "AB-123";
        var client = factory.AuthenticatedClient();
        var payload = """{"first_name":"Ana","last_name":"Test","identification":"ab-123"}""";

        var duplicate = await client.PostAsync("/api/visitors", Json(payload));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(0, factory.State.Visitors.AddCount);

        factory.State.Visitors.ExistingNormalized = null;
        factory.State.Types.Type = new VisitorType { Id = 2, Code = "T", Name = "Inactive", IsActive = false };
        var invalidType = await client.PostAsync("/api/visitors", Json("""{"first_name":"Ana","last_name":"Test","visitor_type_id":2}"""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidType.StatusCode);
    }

    [Fact]
    public async Task PatchPreservesOmittedFieldsAndMapsNullablePropertiesAccordingToApplicationContract()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("UPDATE_VISITOR", "VIEW_VISITOR_CONTACT");
        var client = factory.AuthenticatedClient();

        var update = await client.PatchAsync("/api/visitors/9", Json("""{"first_name":"New Name","identification":null,"email":null,"visitor_type_id":null}"""));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("New Name", factory.State.Visitors.Current.FirstName);
        Assert.Null(factory.State.Visitors.Current.Identification);
        Assert.Null(factory.State.Visitors.Current.Email);
        Assert.Null(factory.State.Visitors.Current.VisitorTypeId);
        Assert.Equal("5551234567", factory.State.Visitors.Current.Phone);

        var phoneNull = await client.PatchAsync("/api/visitors/9", Json("""{"phone":null}"""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, phoneNull.StatusCode);
        Assert.Equal("5551234567", factory.State.Visitors.Current.Phone);

        var phoneEmpty = await client.PatchAsync("/api/visitors/9", Json("""{"phone":""}"""));
        Assert.Equal(HttpStatusCode.OK, phoneEmpty.StatusCode);
        Assert.Null(factory.State.Visitors.Current.Phone);
    }

    [Fact]
    public async Task ActivateAndDeactivateUseUpdateVisitorPermissionAndAudit()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("UPDATE_VISITOR");
        var client = factory.AuthenticatedClient();

        var deactivate = await client.PostAsync("/api/visitors/9/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        Assert.False(factory.State.Visitors.Current.IsActive);
        Assert.Equal("UPDATE_VISITOR", factory.State.Audit.Last!.Action);

        var activate = await client.PostAsync("/api/visitors/9/activate", null);
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        Assert.True(factory.State.Visitors.Current.IsActive);
    }

    [Fact]
    public async Task UpdateAndActivationResponsesMaskContactWithoutContactPermission()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("UPDATE_VISITOR");
        var client = factory.AuthenticatedClient();

        var update = await client.PatchAsync("/api/visitors/9", Json("""{"company":"New Org"}"""));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updateBody = await update.Content.ReadAsStringAsync();
        Assert.Contains("\"contact_masked\":true", updateBody);
        Assert.DoesNotContain("visitor@example.test", updateBody);
        Assert.DoesNotContain("5551234567", updateBody);

        var deactivate = await client.PostAsync("/api/visitors/9/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        var deactivateBody = await deactivate.Content.ReadAsStringAsync();
        Assert.Contains("\"contact_masked\":true", deactivateBody);
        Assert.DoesNotContain("visitor@example.test", deactivateBody);
        Assert.DoesNotContain("5551234567", deactivateBody);
    }

    [Fact]
    public async Task VisitorEndpointsRequireAuthenticationAndCorrectBranchPermission()
    {
        using var factory = new VisitorsApiFactory();
        var anonymous = await factory.CreateClient().GetAsync("/api/visitors");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var client = factory.AuthenticatedClient();
        var forbidden = await client.GetAsync("/api/visitors");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        factory.State.Grant("VIEW_VISITORS");
        factory.State.Assignments.HasCurrentAssignment = false;
        var noBranch = await client.GetAsync("/api/visitors");
        Assert.Equal(HttpStatusCode.Forbidden, noBranch.StatusCode);
    }

    [Fact]
    public async Task MissingVisitorReturnsNotFoundWithoutSensitiveDetails()
    {
        using var factory = new VisitorsApiFactory();
        factory.State.Grant("VIEW_VISITORS");
        factory.State.Visitors.Missing = true;

        var response = await factory.AuthenticatedClient().GetAsync("/api/visitors/404");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("visitor@example.test", body);
        Assert.DoesNotContain("5551234567", body);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private sealed class VisitorsApiFactory : WebApplicationFactory<Program>
    {
        public VisitorsState State { get; } = new();

        public HttpClient AuthenticatedClient()
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Add("X-Test-Authenticated", "true");
            return client;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Jwt:SecretKey", "test-jwt-secret-not-for-production-12345");
            builder.UseSetting("Jwt:Algorithm", "HS256");
            builder.UseSetting("Jwt:AccessTokenExpireMinutes", "30");
            builder.UseSetting("SqlServer:ConnectionString", "Server=unused;Database=unused;Integrated Security=True;TrustServerCertificate=True");
            builder.ConfigureTestServices(services =>
            {
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                    options.DefaultForbidScheme = TestAuthHandler.SchemeName;
                }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                services.RemoveAll<ICurrentUser>();
                services.AddScoped<ICurrentUser>(_ => new FakeCurrentUser());
                services.RemoveAll<IUserRepository>();
                services.AddSingleton<IUserRepository>(State.Users);
                services.RemoveAll<IVisitorRepository>();
                services.AddSingleton<IVisitorRepository>(State.Visitors);
                services.RemoveAll<IVisitorTypeRepository>();
                services.AddSingleton<IVisitorTypeRepository>(State.Types);
                services.RemoveAll<IPermissionEvaluator>();
                services.AddSingleton<IPermissionEvaluator>(State.Permissions);
                services.RemoveAll<IBranchAssignmentReader>();
                services.AddSingleton<IBranchAssignmentReader>(State.Assignments);
                services.RemoveAll<ITransactionRunner>();
                services.AddSingleton<ITransactionRunner, FakeTransactions>();
                services.RemoveAll<IAuditWriter>();
                services.AddSingleton<IAuditWriter>(State.Audit);
                services.RemoveAll<VisitorManagementService>();
                services.AddScoped<VisitorManagementService>();
            });
        }
    }

    private sealed class VisitorsState
    {
        public FakeUsers Users { get; } = new();
        public FakeVisitors Visitors { get; } = new();
        public FakeVisitorTypes Types { get; } = new();
        public FakePermissions Permissions { get; } = new();
        public FakeAssignments Assignments { get; } = new();
        public RecordingAudit Audit { get; } = new();
        public void Grant(params string[] permissions) => Permissions.Allowed.UnionWith(permissions);
    }

    private sealed class FakeCurrentUser : ICurrentUser { public long UserId => 77; }
    private sealed class FakeClock : IClock { public DateTime UtcNow => Now; }

    private sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "VisitorsIntegrationTest";
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Authenticated", out var value) || value != "true") return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("sub", "77"), new Claim("type", "access")], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class FakePermissions : IPermissionEvaluator
    {
        public HashSet<string> Allowed { get; } = [];
        public Task<bool> HasPermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken) => Task.FromResult(Allowed.Contains(permissionCode) && branchId == 3);
        public Task RequirePermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken) =>
            Allowed.Contains(permissionCode) && branchId == 3 ? Task.CompletedTask : Task.FromException(new ApplicationForbiddenException("Forbidden"));
    }

    private sealed class FakeAssignments : IBranchAssignmentReader
    {
        public bool HasCurrentAssignment { get; set; } = true;
        public Task<IReadOnlyList<CurrentBranchAssignment>> GetCurrentAssignmentsAsync(long userId, DateTime atUtc, CancellationToken cancellationToken)
        {
            if (!HasCurrentAssignment) return Task.FromResult<IReadOnlyList<CurrentBranchAssignment>>([]);
            var branch = new Branch { Id = 3, Code = "B03", Name = "Branch", BranchTypeId = 1, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
            var assignment = new UserBranchAssignment { Id = 4, UserId = userId, BranchId = 3, Branch = branch, ValidFrom = Now.AddDays(-1), AssignedByUserId = 1, Status = UserBranchAssignmentStatus.Active, CreatedAt = Now, UpdatedAt = Now };
            return Task.FromResult<IReadOnlyList<CurrentBranchAssignment>>([new CurrentBranchAssignment(assignment, true)]);
        }
    }

    private sealed class FakeVisitors : IVisitorRepository
    {
        public Visitor Current { get; private set; } = new()
        {
            Id = 9, Identification = VisitorIdentification.From("AB-123"), FirstName = "Vis", LastName = "Iter",
            Phone = "5551234567", Email = "visitor@example.test", Company = "Org", VisitorTypeId = 2,
            IsActive = true, CreatedAt = Now, UpdatedAt = Now,
            VisitorType = new VisitorType { Id = 2, Code = "T", Name = "Type", IsActive = true, CreatedAt = Now, UpdatedAt = Now }
        };
        public Visitor? LastAdded { get; private set; }
        public string? ExistingNormalized { get; set; }
        public int AddCount { get; private set; }
        public bool OutsideBranch { get; set; }
        public bool Missing { get; set; }
        public VisitorSearchCriteria? LastCriteria { get; private set; }
        public int LastPageSize { get; private set; }
        public Task<Visitor?> GetByIdAsync(long visitorId, CancellationToken cancellationToken) => Task.FromResult<Visitor?>(!Missing && Current.Id == visitorId ? Current : null);
        public Task<(IReadOnlyList<Visitor> Items, int Total)> SearchAsync(VisitorSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
        {
            LastCriteria = criteria; LastPageSize = pageSize;
            if (Missing || (criteria.VisitorId is not null && criteria.VisitorId != Current.Id) ||
                (OutsideBranch && !criteria.AllowExactDocumentLookup))
                return Task.FromResult(((IReadOnlyList<Visitor>)[], 0));
            return Task.FromResult(((IReadOnlyList<Visitor>)[Current], 1));
        }
        public Task<bool> IdentificationExistsAsync(string normalizedIdentification, long? excludingVisitorId, CancellationToken cancellationToken) => Task.FromResult(ExistingNormalized == normalizedIdentification);
        public Task AddAsync(Visitor visitor, CancellationToken cancellationToken) { AddCount++; visitor.Id = 10; LastAdded = visitor; Current = visitor; return Task.CompletedTask; }
        public Task SaveChangesAsync(Visitor visitor, CancellationToken cancellationToken) { Current = visitor; return Task.CompletedTask; }
    }

    private sealed class FakeVisitorTypes : IVisitorTypeRepository
    {
        public VisitorType? Type { get; set; }
        public Task<VisitorType?> GetByIdAsync(long visitorTypeId, CancellationToken cancellationToken) => Task.FromResult(Type?.Id == visitorTypeId ? Type : Type is null && visitorTypeId == 2 ? new VisitorType { Id = 2, Code = "T", Name = "Type", IsActive = true, CreatedAt = Now, UpdatedAt = Now } : null);
    }

    private sealed class FakeTransactions : ITransactionRunner
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) => operation(cancellationToken);
        public Task<T> ExecuteWithTransactionAsync<T>(Func<IApplicationTransaction, CancellationToken, Task<T>> operation, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class RecordingAudit : IAuditWriter
    {
        public AuditLog? Last { get; private set; }
        public Task AppendAsync(AuditLog auditLog, CancellationToken cancellationToken, IApplicationTransaction? transaction = null) { Last = auditLog; return Task.CompletedTask; }
    }

    private sealed class FakeUsers : IUserRepository
    {
        public Task LockAdministrationAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        private readonly User user = new() { Id = 77, Username = "actor", FirstName = "A", LastName = "B", PasswordHash = "unused", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        public string RoleCode { get; set; } = "ADMIN";

        public Task<User?> GetByIdAsync(long userId, CancellationToken cancellationToken)
        {
            if (userId != user.Id) return Task.FromResult<User?>(null);
            user.UserRoles.Clear();
            user.UserRoles.Add(new UserRole { Role = new Role { Code = RoleCode, Name = RoleCode } });
            return Task.FromResult<User?>(user);
        }
        public Task<(IReadOnlyList<User> Items, int Total)> SearchAsync(UserSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> UsernameExistsAsync(string username, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmailExistsAsync(string email, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmployeeCodeExistsAsync(string employeeCode, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SaveChangesAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
