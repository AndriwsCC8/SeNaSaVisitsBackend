using System.Net;
using System.Text.Json;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.UnitTests.API;

public sealed partial class VisitsControllerTests
{
    private const string AuditPath = "/api/audit-logs";
    private const string AuditPermission = "VIEW_AUDIT_LOGS";

    [Fact]
    public async Task AuditIsReadOnlyAndExposesPythonQueryNamesInSwagger()
    {
        using var factory = new VisitsApiFactory();
        using var client = factory.AuthenticatedClient();
        using var swagger = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var operations = swagger.RootElement.GetProperty("paths").GetProperty(AuditPath).EnumerateObject();
        var operation = Assert.Single(operations);
        Assert.Equal("get", operation.Name);
        Assert.Equal(
            new[] { "action", "actor_user_id", "branch_id", "date_from", "date_to", "entity_id", "entity_type", "page", "page_size" },
            operation.Value.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).Order());

        using var response = await client.PostAsync(AuditPath, null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Null(factory.State.AuditReader.LastCriteria);
    }

    [Fact]
    public async Task AuditReturnsPagedSnakeCaseWithRedactedHistoricalDetails()
    {
        using var factory = new VisitsApiFactory();
        factory.State.SetScope(AuditPermission, PermissionScope.Global);
        factory.State.Permissions.RoleGrants.Add(AuditPermission);
        factory.State.Users.GrantSuperAdministrator();
        using var client = factory.AuthenticatedClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync(AuditPath));
        var body = document.RootElement;
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(50, body.GetProperty("page_size").GetInt32());
        Assert.Equal(4, body.GetProperty("total").GetInt32());
        var items = body.GetProperty("items");
        Assert.Equal(4999999998L, items[0].GetProperty("id").GetInt64());
        Assert.Equal(5000000001L, items[1].GetProperty("id").GetInt64());
        Assert.Equal(5000000000L, items[2].GetProperty("id").GetInt64());
        Assert.Equal(77L, items[1].GetProperty("actor_user_id").GetInt64());
        Assert.Equal("fictional-target", items[0].GetProperty("entity_username").GetString());
        Assert.Equal("fictional-actor", items[1].GetProperty("actor_username").GetString());
        Assert.Equal("Sede Central", items[1].GetProperty("actor_branch_name").GetString());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("branch_id").ValueKind);
        Assert.Equal("2026-12-03T12:00:00Z", items[1].GetProperty("created_at").GetString());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("old_values").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[2].GetProperty("old_values").ValueKind);
        using var details = JsonDocument.Parse(items[1].GetProperty("new_values").GetString()!);
        var nested = Assert.Single(details.RootElement.EnumerateObject());
        Assert.Equal("nested", nested.Name);
        Assert.Equal("status", Assert.Single(nested.Value[0].EnumerateObject()).Name);

        using var filtered = JsonDocument.Parse(await client.GetStringAsync(AuditPath +
            "?page=2&page_size=1&actor_user_id=77&action=UPDATE_USER&entity_type=User&entity_id=5000000010&branch_id=8" +
            "&date_from=2026-12-03T08:00:00-04:00&date_to=2026-12-04T00:00:00"));
        var reader = factory.State.AuditReader;
        Assert.Equal((2, 1), reader.LastPage);
        Assert.Equal(new AuditSearchCriteria(77, "UPDATE_USER", "User", 5000000010, 8, Now, Now.Date.AddDays(1)), reader.LastCriteria);
        Assert.Equal(DateTimeKind.Utc, reader.LastCriteria!.DateFromUtc!.Value.Kind);
        Assert.Equal(DateTimeKind.Utc, reader.LastCriteria.DateToUtc!.Value.Kind);
        Assert.Equal(1, filtered.RootElement.GetProperty("total").GetInt32());
        Assert.Empty(filtered.RootElement.GetProperty("items").EnumerateArray());
        using var maxPageSize = await client.GetAsync(AuditPath + "?page_size=100");
        Assert.Equal(HttpStatusCode.OK, maxPageSize.StatusCode);
        Assert.Empty(factory.State.Audit.Items);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page_size=101")]
    [InlineData("page_size=0")]
    [InlineData("actor_user_id=invalid")]
    [InlineData("date_from=invalid")]
    [InlineData("date_from=2026-12-03T12:00:00Z&date_to=2026-12-03T08:00:00-04:00")]
    public async Task AuditRejectsInvalidFiltersBeforeReading(string query)
    {
        using var factory = new VisitsApiFactory();
        factory.State.SetScope(AuditPermission, PermissionScope.Global);
        factory.State.Permissions.RoleGrants.Add(AuditPermission);
        factory.State.Users.GrantSuperAdministrator();
        using var client = factory.AuthenticatedClient();
        using var response = await client.GetAsync(AuditPath + "?" + query);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Null(factory.State.AuditReader.LastCriteria);
    }

    [Fact]
    public async Task AuditRequiresAnActiveUserAndGlobalPermissionEvenWithBranchFilter()
    {
        using var factory = new VisitsApiFactory();
        using var anonymous = factory.CreateClient();
        using var invalid = factory.BearerClient("invalid-token");
        using var expired = factory.BearerClient(Token(expired: true));
        using var authenticated = factory.AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(AuditPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.GetAsync(AuditPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync(AuditPath)).StatusCode);
        factory.State.Users.IsActive = false;
        Assert.Equal(HttpStatusCode.Unauthorized, (await authenticated.GetAsync(AuditPath)).StatusCode);
        factory.State.Users.IsActive = true;
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(AuditPath)).StatusCode);
        factory.State.GrantRole(AuditPermission);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(AuditPath + "?branch_id=7")).StatusCode);
        factory.State.SetScope(AuditPermission, PermissionScope.Global);
        factory.State.AddDirectGrant(AuditPermission, PermissionEffect.Allow, null);
        factory.State.AddDirectGrant(AuditPermission, PermissionEffect.Deny, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(AuditPath)).StatusCode);
        Assert.Null(factory.State.AuditReader.LastCriteria);

        factory.State.ClearDirectGrants();
        factory.State.Permissions.RoleGrants.Clear();
        factory.State.AddDirectGrant(AuditPermission, PermissionEffect.Allow, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(AuditPath)).StatusCode);
        Assert.Null(factory.State.AuditReader.LastCriteria);
        factory.State.Users.GrantSuperAdministrator();
        Assert.Equal(HttpStatusCode.OK, (await authenticated.GetAsync(AuditPath)).StatusCode);
    }

    [Fact]
    public async Task AuditMasksRecognizedPersistenceFailures()
    {
        using var factory = new VisitsApiFactory();
        factory.State.SetScope(AuditPermission, PermissionScope.Global);
        factory.State.Permissions.RoleGrants.Add(AuditPermission);
        factory.State.Users.GrantSuperAdministrator();
        factory.State.AuditReader.Fail = true;
        using var client = factory.AuthenticatedClient();
        using var response = await client.GetAsync(AuditPath);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter!.Delta);
        Assert.DoesNotContain("internal-storage-detail", await response.Content.ReadAsStringAsync());
    }

    private sealed class FakeAuditReader : IAuditReader
    {
        public AuditSearchCriteria? LastCriteria { get; private set; }
        public (int Page, int PageSize) LastPage { get; private set; }
        public bool Fail { get; set; }

        public Task<(IReadOnlyList<AuditReadRow> Items, int Total)> SearchAsync(
            AuditSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
        {
            LastCriteria = criteria;
            LastPage = (page, pageSize);
            if (Fail) throw new TimeoutException("internal-storage-detail");

            AuditLog[] logs =
            [
                new()
                {
                    Id = 5000000001, ActorUserId = 77, Action = "UPDATE_USER", EntityType = "User", CreatedAt = Now,
                    OldValues = "invalid historical JSON",
                    NewValues = """{"email":"private@example.test","nested":[{"phone":"5550001122","Password-Hash":"hidden","connection_string":"hidden","access_token":"hidden","jwt_secret":"hidden","status":"ACTIVE"}]}"""
                },
                new() { Id = 5000000000, BranchId = 7, Action = "CREATE_VISIT", EntityType = "Visit", CreatedAt = Now, OldValues = "\"unstructured historical value\"" },
                new() { Id = 4999999999, BranchId = 8, ActorUserId = 77, Action = "UPDATE_USER", EntityType = "User", EntityId = 5000000010, CreatedAt = Now },
                new() { Id = 4999999998, BranchId = 8, ActorUserId = 77, Action = "UPDATE_USER", EntityType = "User", EntityId = 5000000010, CreatedAt = Now.Date.AddDays(1) }
            ];
            var visible = logs.Where(log =>
                (criteria.ActorUserId is null || log.ActorUserId == criteria.ActorUserId) &&
                (criteria.Action is null || log.Action == criteria.Action) &&
                (criteria.EntityType is null || log.EntityType == criteria.EntityType) &&
                (criteria.EntityId is null || log.EntityId == criteria.EntityId) &&
                (criteria.BranchId is null || log.BranchId == criteria.BranchId) &&
                (criteria.DateFromUtc is null || log.CreatedAt >= criteria.DateFromUtc) &&
                (criteria.DateToUtc is null || log.CreatedAt < criteria.DateToUtc))
                .OrderByDescending(log => log.CreatedAt).ThenByDescending(log => log.Id).ToArray();
            return Task.FromResult<(IReadOnlyList<AuditReadRow>, int)>((visible.Skip((page - 1) * pageSize).Take(pageSize).Select(log => new AuditReadRow(log,
                log.ActorUserId == 77 ? "fictional-actor" : null,
                log.EntityId == 5000000010 ? "fictional-target" : null,
                log.ActorUserId == 77 ? "Sede Central" : null)).ToArray(), visible.Length));
        }
    }
}
