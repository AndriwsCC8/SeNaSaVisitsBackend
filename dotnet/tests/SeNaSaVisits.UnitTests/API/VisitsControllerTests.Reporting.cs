using System.Net;
using System.Text.Json;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.UnitTests.API;

public sealed partial class VisitsControllerTests
{
    private const string ReportPath = "/api/reports/visits";

    [Fact]
    public async Task DashboardOperationsReturnBranchScopedActivityAndOccupancy()
    {
        using var factory = new VisitsApiFactory();
        using var client = factory.AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/dashboard/operations")).StatusCode);
        factory.State.GrantRole("VIEW_DASHBOARD");
        using var result = JsonDocument.Parse(await client.GetStringAsync("/api/dashboard/operations?branch_id=8"));
        Assert.Equal(7, factory.State.Dashboard.LastQuery.Branch);
        Assert.Equal("OVERDUE", result.RootElement.GetProperty("events")[0].GetProperty("kind").GetString());
        Assert.Equal(2, result.RootElement.GetProperty("areas")[0].GetProperty("active_visits").GetInt32());
    }

    [Fact]
    public async Task DashboardPermissionDoesNotGrantAccessToReports()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_DASHBOARD");
        using var client = factory.AuthenticatedClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard/summary")).StatusCode);
        Assert.Equal(7, factory.State.Dashboard.LastQuery.Branch);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ReportPath)).StatusCode);
    }

    [Fact]
    public async Task AnalyticsUsesReportPermissionsAndCurrentBranch()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_DASHBOARD");
        using var client = factory.AuthenticatedClient();
        const string route = ReportPath + "/analytics?month=";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(route + "2026-12")).StatusCode);
        factory.State.GrantRole("VIEW_REPORTS");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(route + "2026-13")).StatusCode);
        using var result = JsonDocument.Parse(await client.GetStringAsync(route + "2026-12&branch_id=8"));
        Assert.Equal(7L, factory.State.Reports.LastScope);
        Assert.Equal("2026-12", result.RootElement.GetProperty("months")[0].GetProperty("month").GetString());
        factory.State.SetScope("VIEW_GLOBAL_REPORTS", PermissionScope.Global);
        factory.State.Permissions.RoleGrants.Add("VIEW_GLOBAL_REPORTS");
        factory.State.Permissions.SuperAdministrator = true;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(route + "2026-12")).StatusCode);
        Assert.Null(factory.State.Reports.LastScope);
    }

    [Theory]
    [InlineData("summary", "total_visits", "3")]
    [InlineData("visits-by-day", "date", "\"2026-12-03\"")]
    [InlineData("visits-by-status", "code", "\"ACTIVE\"")]
    [InlineData("visits-by-reason", "code", "\"PURPOSE\"")]
    public async Task DashboardUsesCurrentBranchAndNormalizesDates(string route, string property, string expected)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_REPORTS");
        using var client = factory.AuthenticatedClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync(
            "/api/dashboard/" + route + "?branch_id=8&date_from=2026-12-03T08:00:00-04:00&date_to=2026-12-04T00:00:00"));
        var body = document.RootElement;
        Assert.Equal("branch", body.GetProperty("scope").GetString());
        Assert.Equal(7, body.GetProperty("branch_id").GetInt64());
        var item = route == "summary" ? body : body.GetProperty("items")[0];
        Assert.Equal(expected, item.GetProperty(property).GetRawText());
        Assert.Equal((7L, Now, Now.Date.AddDays(1)), factory.State.Dashboard.LastQuery);
    }

    [Fact]
    public async Task DashboardAndReportEnforcePermissionsAndBranchScope()
    {
        using var factory = new VisitsApiFactory();
        using var anonymous = factory.CreateClient();
        using var client = factory.AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/dashboard/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(ReportPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/dashboard/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ReportPath)).StatusCode);

        factory.State.GrantRole("VIEW_REPORTS");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ReportPath + "?branch_id=8")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(ReportPath + "/summary?group_by=branch")).StatusCode);
        Assert.Null(factory.State.Reports.LastFilters);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ReportPath + "?branch_id=7")).StatusCode);
        Assert.Equal(7, factory.State.Reports.LastScope);
        factory.State.Assignments.HasCurrentAssignment = false;
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/dashboard/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ReportPath)).StatusCode);

        factory.State.SetScope("VIEW_GLOBAL_REPORTS", PermissionScope.Global);
        factory.State.Permissions.RoleGrants.Add("VIEW_GLOBAL_REPORTS");
        factory.State.Permissions.SuperAdministrator = true;
        factory.State.AddDirectGrant("VIEW_GLOBAL_REPORTS", PermissionEffect.Deny, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ReportPath)).StatusCode);
        factory.State.ClearDirectGrants();
        using var global = JsonDocument.Parse(await client.GetStringAsync("/api/dashboard/summary"));
        Assert.Equal("global", global.RootElement.GetProperty("scope").GetString());
        Assert.Equal(JsonValueKind.Null, global.RootElement.GetProperty("branch_id").ValueKind);
        Assert.Null(factory.State.Dashboard.LastQuery.Branch);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ReportPath + "?branch_id=9")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ReportPath + "/summary?group_by=branch&branch_id=8")).StatusCode);
        Assert.Null(factory.State.Reports.LastScope);
        Assert.Equal(8, factory.State.Reports.LastFilters!.BranchId);
        using var empty = JsonDocument.Parse(await client.GetStringAsync(ReportPath + "?branch_id=8"));
        Assert.Equal(0, empty.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(0, empty.RootElement.GetProperty("total_pages").GetInt32());
        Assert.Empty(empty.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task DetailedReportBindsFiltersPaginatesAndMasksIdentification()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_REPORTS", "VIEW_VISITOR_CONTACT");
        using var client = factory.AuthenticatedClient();
        using var defaults = JsonDocument.Parse(await client.GetStringAsync(ReportPath));
        Assert.Equal(25, defaults.RootElement.GetProperty("page_size").GetInt32());
        using var document = JsonDocument.Parse(await client.GetStringAsync(ReportPath +
            "?page=2&page_size=10&status=COMPLETED&reason_id=44&visitor_id=33&registered_by_user_id=77&branch_id=7" +
            "&date_from=2026-12-03T08:00:00-04:00&date_to=2026-12-04T00:00:00&search=Main%20Entrance"));
        Assert.Equal((2, 10), factory.State.Reports.LastPage);
        Assert.Equal(new VisitReportSearch("COMPLETED", 44, 33, 77, 7, Now, Now.Date.AddDays(1), "Main Entrance"),
            factory.State.Reports.LastFilters);
        var body = document.RootElement;
        Assert.Equal(26, body.GetProperty("total").GetInt32());
        Assert.Equal(3, body.GetProperty("total_pages").GetInt32());
        var item = body.GetProperty("items")[0];
        Assert.Equal(5000000001L, item.GetProperty("id").GetInt64());
        Assert.Equal("2026-12-03T12:00:00Z", item.GetProperty("entry_at").GetString());
        Assert.Equal(77, item.GetProperty("registered_by").GetProperty("id").GetInt64());
        var visitor = item.GetProperty("visitor");
        Assert.Equal("123***6789", visitor.GetProperty("identification").GetString());
        Assert.False(visitor.TryGetProperty("phone", out _));
        Assert.False(visitor.TryGetProperty("email", out _));
    }

    [Theory]
    [InlineData("status")]
    [InlineData("reason")]
    [InlineData("registered_by")]
    public async Task SummaryReportUsesContractGroupingNames(string groupBy)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_REPORTS");
        using var client = factory.AuthenticatedClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync(ReportPath + "/summary?group_by=" + groupBy));
        Assert.Equal(groupBy, document.RootElement.GetProperty("group_by").GetString());
        Assert.Equal(groupBy, factory.State.Reports.LastGroup);
        Assert.Equal(7, factory.State.Reports.LastScope);
        Assert.Equal(3, document.RootElement.GetProperty("items")[0].GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("reports/visits?page=0")]
    [InlineData("reports/visits?page_size=101")]
    [InlineData("reports/visits?status=")]
    [InlineData("reports/visits?status=completed")]
    [InlineData("reports/visits?visitor_id=invalid")]
    [InlineData("reports/visits/summary")]
    [InlineData("reports/visits/summary?group_by=2")]
    [InlineData("reports/visits/summary?group_by=RegisteredBy")]
    [InlineData("dashboard/summary?date_from=invalid")]
    [InlineData("dashboard/visits-by-day?date_from=2026-12-03T12:00:00Z&date_to=2026-12-03T08:00:00-04:00")]
    public async Task DashboardAndReportRejectInvalidQueries(string path)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_REPORTS");
        using var client = factory.AuthenticatedClient();
        using var response = await client.GetAsync("/api/" + path);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Null(factory.State.Reports.LastFilters);
        Assert.Null(factory.State.Dashboard.LastQuery.Branch);
    }

    [Fact]
    public async Task ReportsReturn404ForUnknownReferencesAndDocumentAllDashboardAndReportRoutes()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_REPORTS");
        using var client = factory.AuthenticatedClient();
        foreach (var filter in new[] { "visitor_id", "reason_id", "registered_by_user_id" })
        {
            using var response = await client.GetAsync(ReportPath + "?" + filter + "=99");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var swagger = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = swagger.RootElement.GetProperty("paths").EnumerateObject()
            .Where(path => path.Name.StartsWith("/api/dashboard/", StringComparison.Ordinal) ||
                path.Name.StartsWith("/api/reports/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(8, paths.Length);
        Assert.All(paths, path => Assert.Equal("get", Assert.Single(path.Value.EnumerateObject()).Name));
        var report = paths.Single(path => path.Name == ReportPath).Value.GetProperty("get");
        Assert.Equal(new[] { "branch_id", "date_from", "date_to", "page", "page_size", "reason_id", "registered_by_user_id", "search", "status", "visitor_id" },
            report.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).Order());
    }

    private sealed class DashboardReadDouble : IDashboardReader
    {
        public (long? Branch, DateTime? From, DateTime? To) LastQuery { get; private set; }

        public Task<DashboardAggregate> GetSummaryAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken) =>
            Record(branchId, dateFromUtc, dateToUtc, new DashboardAggregate(3, 1, 1, 1, 2));

        public Task<IReadOnlyList<DashboardDay>> GetVisitsByDayAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken) =>
            Record<IReadOnlyList<DashboardDay>>(branchId, dateFromUtc, dateToUtc, [new(DateOnly.FromDateTime(Now), 3)]);

        public Task<IReadOnlyList<DistributionItem>> GetVisitsByStatusAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken) =>
            Record<IReadOnlyList<DistributionItem>>(branchId, dateFromUtc, dateToUtc, [new("ACTIVE", "ACTIVE", 1)]);

        public Task<IReadOnlyList<DistributionItem>> GetVisitsByReasonAsync(long? branchId, DateTime? dateFromUtc, DateTime? dateToUtc, CancellationToken cancellationToken) =>
            Record<IReadOnlyList<DistributionItem>>(branchId, dateFromUtc, dateToUtc, [new("PURPOSE", "Visit purpose", 3)]);

        public Task<DashboardOperations> GetOperationsAsync(long? branchId, DateTime nowUtc, CancellationToken cancellationToken) =>
            Record(branchId, nowUtc, null, new DashboardOperations([new(10, "OVERDUE", nowUtc.AddMinutes(-5), "Recepción")],
                [new("Recepción", 2)]));

        private Task<T> Record<T>(long? branchId, DateTime? from, DateTime? to, T result)
        {
            LastQuery = (branchId, from, to);
            return Task.FromResult(result);
        }
    }

    private sealed class VisitReportReadDouble : IVisitReportReader
    {
        public VisitReportSearch? LastFilters { get; private set; }
        public long? LastScope { get; private set; }
        public string? LastGroup { get; private set; }
        public (int Page, int PageSize) LastPage { get; private set; }

        public Task<(IReadOnlyList<VisitReportRow> Items, int Total)> SearchAsync(
            VisitReportSearch filters, long? scopedBranchId, int page, int pageSize, CancellationToken cancellationToken)
        {
            LastFilters = filters;
            LastScope = scopedBranchId;
            LastPage = (page, pageSize);
            if (filters.BranchId == 8)
                return Task.FromResult<(IReadOnlyList<VisitReportRow>, int)>(([], 0));
            var row = new VisitReportRow(5000000001, Now, Now.AddMinutes(10), "COMPLETED", "Main Entrance",
                null, null, 33, "123456789", "Test", "Visitor", null, 7, "B7", "Branch 7",
                44, "PURPOSE", "Visit purpose", 77, "test-user", "Test", "User", 77, null, null, null);
            return Task.FromResult<(IReadOnlyList<VisitReportRow>, int)>(([row], 26));
        }

        public Task<IReadOnlyList<DistributionItem>> GroupAsync(
            VisitReportSearch filters, long? scopedBranchId, string groupBy, CancellationToken cancellationToken)
        {
            LastFilters = filters;
            LastScope = scopedBranchId;
            LastGroup = groupBy;
            return Task.FromResult<IReadOnlyList<DistributionItem>>([new("test-code", "Test label", 3)]);
        }

        public Task<VisitReportAnalytics> AnalyticsAsync(DateOnly month, long? scopedBranchId, CancellationToken cancellationToken)
        {
            LastScope = scopedBranchId;
            return Task.FromResult(new VisitReportAnalytics([new(month.ToString("yyyy-MM"), 2, 1, 10)], [], []));
        }

        public Task<bool> BranchExistsAndIsActiveAsync(long branchId, CancellationToken cancellationToken) => Task.FromResult(branchId is 7 or 8);
        public Task<bool> ReasonExistsAsync(long reasonId, CancellationToken cancellationToken) => Task.FromResult(reasonId == 44);
        public Task<bool> VisitorExistsAsync(long visitorId, CancellationToken cancellationToken) => Task.FromResult(visitorId == 33);
        public Task<bool> UserExistsAsync(long userId, CancellationToken cancellationToken) => Task.FromResult(userId == 77);
    }
}
