using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.UnitTests.API;

public sealed partial class VisitsControllerTests
{
    private const string DatabaseHealthPath = "/api/health/db";
    private const string PermissionPath = "/api/auth/permissions/";

    [Theory]
    [InlineData(false, HttpStatusCode.OK, "ok", "ok")]
    [InlineData(true, HttpStatusCode.ServiceUnavailable, "degraded", "unavailable")]
    public async Task DatabaseProbeReturnsOnlyPublicStatus(
        bool fails, HttpStatusCode expectedCode, string expectedStatus, string expectedDatabase)
    {
        using var factory = new VisitsApiFactory();
        factory.State.DatabaseHealth.Fails = fails;
        // A token for an inactive account must not trigger the active-user middleware on this probe.
        factory.State.Users.IsActive = false;
        using var client = factory.AuthenticatedClient();
        using var response = await client.GetAsync(DatabaseHealthPath);
        Assert.Equal(expectedCode, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedStatus, body.RootElement.GetProperty("status").GetString());
        Assert.Equal("ok", body.RootElement.GetProperty("api").GetString());
        Assert.Equal(expectedDatabase, body.RootElement.GetProperty("database").GetString());
        Assert.Equal("SeNaSa Visits API", body.RootElement.GetProperty("service").GetString());
        Assert.Equal(4, body.RootElement.EnumerateObject().Count());
        Assert.Equal(1, factory.State.DatabaseHealth.Calls);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/health")).StatusCode);
        Assert.Equal(1, factory.State.DatabaseHealth.Calls);
    }

    [Fact]
    public async Task PermissionDiagnosticRequiresAnActiveAuthenticatedUser()
    {
        using var factory = new VisitsApiFactory();
        using var anonymous = factory.CreateClient();
        using var invalid = factory.BearerClient("invalid-token");
        using var expired = factory.BearerClient(Token(expired: true));
        using var client = factory.AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(PermissionPath + "VIEW_VISITS")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.GetAsync(PermissionPath + "VIEW_VISITS")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync(PermissionPath + "VIEW_VISITS")).StatusCode);
        factory.State.Users.IsActive = false;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(PermissionPath + "VIEW_VISITS")).StatusCode);
    }

    [Fact]
    public async Task PermissionDiagnosticUsesEffectiveGlobalAndBranchPermissions()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        factory.State.SetScope("VIEW_GLOBAL_REPORTS", PermissionScope.Global);
        factory.State.Permissions.RoleGrants.Add("VIEW_GLOBAL_REPORTS");
        using var client = factory.AuthenticatedClient();
        Assert.False(await CheckPermission(client, "VIEW_GLOBAL_REPORTS"));
        factory.State.AddDirectGrant("VIEW_GLOBAL_REPORTS", PermissionEffect.Allow, null);
        Assert.False(await CheckPermission(client, "VIEW_GLOBAL_REPORTS"));
        factory.State.ClearDirectGrants();
        factory.State.Permissions.SuperAdministrator = true;
        Assert.True(await CheckPermission(client, "VIEW_GLOBAL_REPORTS"));
        Assert.False(await CheckPermission(client, "VIEW_GLOBAL_REPORTS", "?branch_id=7"));
        Assert.False(await CheckPermission(client, "VIEW_VISITS"));
        Assert.False(await CheckPermission(client, "VIEW_VISITS", "?branch_id=8"));
        Assert.True(await CheckPermission(client, "VIEW_VISITS", "?branch_id=7"));
        factory.State.AddDirectGrant("VIEW_VISITS", PermissionEffect.Allow, 7);
        factory.State.AddDirectGrant("VIEW_VISITS", PermissionEffect.Deny, 7);
        Assert.False(await CheckPermission(client, "VIEW_VISITS", "?branch_id=7"));
        factory.State.ClearDirectGrants();
        factory.State.Permissions.RoleGrants.Remove("VIEW_VISITS");
        factory.State.AddDirectGrant("VIEW_VISITS", PermissionEffect.Allow, 7);
        Assert.True(await CheckPermission(client, "VIEW_VISITS", "?branch_id=7"));
        factory.State.Assignments.HasCurrentAssignment = false;
        Assert.False(await CheckPermission(client, "VIEW_VISITS", "?branch_id=7"));
        Assert.True(await CheckPermission(client, "VIEW_GLOBAL_REPORTS"));
        Assert.False(await CheckPermission(client, "UNKNOWN_PERMISSION"));
        Assert.False(await CheckPermission(client, new string('A', 81)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.GetAsync(PermissionPath + "VIEW_VISITS?branch_id=invalid")).StatusCode);
        Assert.Empty(factory.State.Audit.Items);
    }

    [Fact]
    public async Task BothDiagnosticsAreDocumentedAsGetWithTheirContracts()
    {
        using var factory = new VisitsApiFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = document.RootElement.GetProperty("paths");
        var health = Assert.Single(paths.GetProperty(DatabaseHealthPath).EnumerateObject());
        Assert.Equal("get", health.Name);
        Assert.True(health.Value.GetProperty("responses").TryGetProperty("503", out _));
        var permissions = Assert.Single(paths.GetProperty(PermissionPath + "{permission_code}").EnumerateObject());
        Assert.Equal("get", permissions.Name);
        Assert.Equal(new[] { "branch_id", "permission_code" }, permissions.Value.GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("name").GetString()).Order());
    }

    private static async Task<bool> CheckPermission(HttpClient client, string permissionCode, string query = "")
    {
        using var body = JsonDocument.Parse(await client.GetStringAsync(PermissionPath + permissionCode + query));
        Assert.Equal(permissionCode, body.RootElement.GetProperty("permission").GetString());
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        return body.RootElement.GetProperty("allowed").GetBoolean();
    }

    private static void ConfigureDatabaseHealthDouble(IServiceCollection services, DatabaseHealthDouble probe)
    {
        services.PostConfigure<HealthCheckServiceOptions>(options =>
        {
            var productionCheck = Assert.Single(options.Registrations, check => check.Name == "sql-server");
            options.Registrations.Remove(productionCheck);
            options.Registrations.Add(new HealthCheckRegistration(productionCheck.Name, probe,
                productionCheck.FailureStatus, productionCheck.Tags, productionCheck.Timeout));
        });
    }

    private sealed class DatabaseHealthDouble : IHealthCheck
    {
        public bool Fails { get; set; }
        public int Calls { get; private set; }

        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fails) throw new TimeoutException("fictional diagnostic detail");
            return Task.FromResult(HealthCheckResult.Healthy());
        }
    }
}
