using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;
using SeNaSaVisits.Domain.ValueObjects;
using SeNaSaVisits.Infrastructure.Authentication;
using SeNaSaVisits.Infrastructure.Persistence;

namespace SeNaSaVisits.UnitTests.Infrastructure;

public sealed class SqlServerPhase4CIntegrationTests
{
    internal const string ConnectionVariable = "SENASA_4C_TEST_SQLSERVER";

    [Phase4CSqlServerFact]
    public async Task ReadsSchemaAndExecutesOperationalQueriesAgainstSqlServer()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var accessor = new AmbientSqlTransactionAccessor();
        var health = new SqlDatabaseHealthCheck(factory);
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync(new HealthCheckContext(), ct)).Status);

        var dashboard = new SqlDashboardRepository(factory, accessor);
        var from = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(1);
        const long unusedBranchId = -1;
        var totals = await dashboard.GetSummaryAsync(unusedBranchId, from, to, ct);
        Assert.Equal(new DashboardAggregate(0, 0, 0, 0, 0), totals);
        Assert.Empty(await dashboard.GetVisitsByDayAsync(unusedBranchId, from, to, ct));
        Assert.Empty(await dashboard.GetVisitsByStatusAsync(unusedBranchId, from, to, ct));
        Assert.Empty(await dashboard.GetVisitsByReasonAsync(unusedBranchId, from, to, ct));

        var reports = new SqlVisitReportRepository(factory, accessor);
        var filters = new VisitReportSearch("ACTIVE", null, null, null, null, from, to, "4C");
        var report = await reports.SearchAsync(filters, unusedBranchId, int.MaxValue, 100, ct);
        Assert.Empty(report.Items);
        Assert.Equal(0, report.Total);
        foreach (var group in new[] { "status", "reason", "registered_by", "branch" })
            Assert.Empty(await reports.GroupAsync(filters, unusedBranchId, group, ct));

        var audit = new SqlAuditReader(factory, accessor);
        var logs = await audit.SearchAsync(new AuditSearchCriteria(null, "4C", null, null, unusedBranchId, from, to),
            int.MaxValue, 100, ct);
        Assert.Empty(logs.Items);
        Assert.Equal(0, logs.Total);
    }

    [Phase4CSqlServerFact]
    public async Task GlobalUserNotificationsExcludeOperationalEventsFromOtherBranches()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var accessor = new AmbientSqlTransactionAccessor();
        var feed = new SqlNotificationFeed(factory, accessor);
        var now = DateTime.UtcNow;
        await using var scope = await SqlServerTransactionScope.BeginAsync(factory, ct);
        accessor.Current = scope;
        try
        {
            await using var fixture = SqlExecution.Command(scope.Connection, scope.Transaction, """
                DECLARE @actor bigint, @actor_branch bigint, @activity_branch bigint;
                SELECT TOP (1) @actor=a.user_id, @actor_branch=a.branch_id
                FROM dbo.user_branch_assignments a
                JOIN dbo.users u ON u.id=a.user_id AND u.is_active=1
                WHERE a.status='ACTIVE' AND a.valid_from<@now AND (a.valid_until IS NULL OR a.valid_until>@now)
                ORDER BY a.id;
                SELECT TOP (1) @activity_branch=id FROM dbo.branches WHERE is_active=1 AND id<>@actor_branch ORDER BY id;

                SELECT @actor_branch, @activity_branch;
                INSERT dbo.audit_logs (actor_user_id, action, entity_type, entity_id, branch_id, created_at, new_values)
                OUTPUT inserted.id, inserted.action, inserted.new_values
                VALUES (@actor,N'CREATE_USER',N'User',@actor,@activity_branch,@now,NULL),
                       (@actor,N'UPDATE_USER',N'User',@actor,NULL,@now,N'{"role_code":"RECEPTIONIST"}'),
                       (@actor,N'UPDATE_USER',N'User',@actor,@activity_branch,@now,N'{"first_name":"QA"}'),
                       (@actor,N'ASSIGN_USER_BRANCH',N'UserBranchAssignment',1,@activity_branch,@now,NULL),
                       (@actor,N'MOVE_USER_BRANCH',N'User',@actor,@activity_branch,@now,NULL),
                       (@actor,N'UPDATE_BRANCH_CONFIGURATION',N'Branch',@activity_branch,@activity_branch,@now,NULL);

                INSERT dbo.visits (visitor_id,branch_id,registered_by_user_id,entry_at,exit_at,reason_id,status,registration_details)
                OUTPUT inserted.id
                SELECT v.visitor_id,@activity_branch,@actor,DATEADD(hour,-2,@now),
                    CASE WHEN fixture.status='COMPLETED' THEN DATEADD(hour,-1,@now) END,
                    v.reason_id,fixture.status,N'{"EstimatedMinutes":60,"Equipment":[]}'
                FROM (SELECT TOP (1) visitor_id,reason_id FROM dbo.visits ORDER BY id) v
                CROSS JOIN (VALUES ('ACTIVE'),('COMPLETED')) fixture(status);
                """, SqlExecution.Parameter("@now", SqlDbType.DateTime2, now));
            long ownBranch;
            long remoteBranch;
            var keys = new Dictionary<string, string>();
            var visitIds = new List<long>();
            await using (var results = await fixture.ExecuteReaderAsync(ct))
            {
                Assert.True(await results.ReadAsync(ct));
                ownBranch = results.GetInt64(0);
                remoteBranch = results.GetInt64(1);
                Assert.True(await results.NextResultAsync(ct));
                while (await results.ReadAsync(ct))
                {
                    var kind = results.GetString(1);
                    if (kind == "UPDATE_USER" && results.GetString(2).Contains("role_code", StringComparison.Ordinal))
                        kind = "CHANGE_USER_ROLE";
                    keys[kind] = $"{kind}:{results.GetInt64(0)}";
                }
                Assert.True(await results.NextResultAsync(ct));
                while (await results.ReadAsync(ct)) visitIds.Add(results.GetInt64(0));
            }
            Assert.Equal(2, visitIds.Count);
            var global = await feed.ReadAsync(ownBranch, true, true, true, now.AddSeconds(1), ct);
            var entry = Assert.Single(global, item => item.Key == keys["CREATE_USER"]);
            Assert.Equal(remoteBranch, entry.BranchId);
            Assert.NotNull(entry.BranchName);
            Assert.NotNull(entry.ActorName);
            Assert.NotNull(entry.ActorBranchName);
            Assert.NotEqual(entry.BranchName, entry.ActorBranchName);
            Assert.Contains(global, item => item.Key == keys["CHANGE_USER_ROLE"] && item.BranchId == ownBranch);
            Assert.Contains(global, item => item.Key == keys["ASSIGN_USER_BRANCH"]);
            Assert.Contains(global, item => item.Key == keys["MOVE_USER_BRANCH"]);
            Assert.DoesNotContain(global, item => item.Key == keys["UPDATE_USER"] ||
                item.Key == keys["UPDATE_BRANCH_CONFIGURATION"] || (item.VisitId is { } id && visitIds.Contains(id)));
            var local = await feed.ReadAsync(remoteBranch, true, true, false, now.AddSeconds(1), ct);
            Assert.Contains(local, item => item.Key == entry.Key && item.ActorBranchName is null);
            Assert.Contains(local, item => item.Key == keys["UPDATE_BRANCH_CONFIGURATION"]);
            foreach (var kind in new[] { "ENTRY", "EXIT", "OVERDUE" })
                Assert.Contains(local, item => item.Kind == kind && item.VisitId is { } id && visitIds.Contains(id));
            var other = await feed.ReadAsync(ownBranch, true, true, false, now.AddSeconds(1), ct);
            Assert.DoesNotContain(other, item => item.Key == entry.Key);
            await scope.RollbackAsync(ct);
        }
        finally
        {
            accessor.Current = null;
        }
    }

    [Phase4CSqlServerFact]
    public async Task VisitorContactsRejectDuplicateDocumentsAndOnlyShareCompanyPhonesAmongContractors()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var accessor = new AmbientSqlTransactionAccessor();
        var visitors = new SqlVisitorRepository(factory, accessor);
        var branchId = RequiredId("SENASA_4C_BRANCH_ID");
        await using var scope = await SqlServerTransactionScope.BeginAsync(factory, ct);
        accessor.Current = scope;
        try
        {
            async Task<long> TypeId(string code)
            {
                await using var command = SqlExecution.Command(scope.Connection, scope.Transaction,
                    "SELECT id FROM dbo.visitor_types WHERE code=@code;", SqlExecution.Parameter("@code", SqlDbType.NVarChar, code, 50));
                return (long)(await command.ExecuteScalarAsync(ct))!;
            }

            var citizen = await TypeId("CIUDADANO");
            var contractor = await TypeId("CONTRATISTA");
            var permanent = await TypeId("CONTRATISTA_PERMANENTE");
            var stamp = Guid.NewGuid().ToString("N")[..10];
            var lastDigits = Random.Shared.Next(1000, 9999).ToString();
            var first = new Visitor
            {
                FirstName = "Prueba", LastName = "Visitante", Identification = VisitorIdentification.From("QA" + stamp),
                Phone = "809-000-" + lastDigits, VisitorTypeId = citizen, Company = "Empresa QA",
                CreatedBranchId = branchId, IsActive = true, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            var second = new Visitor
            {
                FirstName = "Prueba", LastName = "Contratista", Identification = VisitorIdentification.From("qa" + stamp.ToUpperInvariant()),
                VisitorTypeId = permanent, Company = "empresa qa",
                CreatedBranchId = branchId, IsActive = true, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            await visitors.AddAsync(first, ct);
            var duplicateDocument = await Assert.ThrowsAsync<ApplicationConflictException>(() => visitors.AddAsync(second, ct));
            Assert.Equal("The identification is already registered.", duplicateDocument.Message);

            var cedula = Random.Shared.NextInt64(10000000000, 99999999999).ToString();
            first.Identification = VisitorIdentification.From($"{cedula[..3]}-{cedula[3..10]}-{cedula[10..]}");
            await visitors.SaveChangesAsync(first, ct);
            second.Identification = VisitorIdentification.From(cedula);
            await Assert.ThrowsAsync<ApplicationConflictException>(() => visitors.AddAsync(second, ct));

            second.Identification = VisitorIdentification.From("QB" + stamp);
            second.Phone = "+1 (809) 000-" + lastDigits;
            var duplicatePhone = await Assert.ThrowsAsync<ApplicationConflictException>(() => visitors.AddAsync(second, ct));
            Assert.Equal("The phone number is already registered.", duplicatePhone.Message);

            first.VisitorTypeId = contractor;
            await visitors.SaveChangesAsync(first, ct);
            await visitors.AddAsync(second, ct);
            second.Company = "Otra empresa";
            await Assert.ThrowsAsync<ApplicationConflictException>(() => visitors.SaveChangesAsync(second, ct));
            second.Company = "Empresa QA";
            second.VisitorTypeId = citizen;
            await Assert.ThrowsAsync<ApplicationConflictException>(() => visitors.SaveChangesAsync(second, ct));
            await scope.RollbackAsync(ct);
        }
        finally
        {
            accessor.Current = null;
        }
    }

    [Phase4CSqlServerFact]
    public async Task ListsVisitAfterAutomaticCheckoutWithoutAnOperator()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var accessor = new AmbientSqlTransactionAccessor();
        var visits = new SqlVisitRepository(factory, accessor, new SqlVisitorRepository(factory, accessor));
        var visitId = RequiredId("SENASA_4C_VISIT_ID");
        var branchId = RequiredId("SENASA_4C_BRANCH_ID");

        await using var scope = await SqlServerTransactionScope.BeginAsync(factory, ct);
        accessor.Current = scope;
        try
        {
            var original = await visits.GetInBranchAsync(visitId, branchId, ct);
            Assert.NotNull(original);
            Assert.Equal(VisitStatus.Active, original.Status);
            var cutoff = original.EntryAt.AddHours(-4).Date.AddDays(1).AddHours(22);

            await using var command = SqlExecution.Command(scope.Connection, scope.Transaction, """
                UPDATE dbo.branches SET automatic_checkout = 1, checkout_time = '18:00'
                WHERE id = @branch;
                UPDATE dbo.visits SET badge_return_pending = 1,
                    registration_details = '{"BadgeNumber":"QA-RETURN","Department":"QA","Floor":"1","Equipment":[]}'
                WHERE id = @visit AND branch_id = @branch;
                """, SqlExecution.Parameter("@branch", SqlDbType.BigInt, branchId),
                SqlExecution.Parameter("@visit", SqlDbType.BigInt, visitId));
            Assert.Equal(2, await command.ExecuteNonQueryAsync(ct));

            var settings = new SqlBranchConfigurationStore(factory, accessor);
            await settings.RunAutomaticCheckoutsAsync(cutoff.AddMinutes(1), ct);
            await settings.RunAutomaticCheckoutsAsync(cutoff.AddDays(1).AddMinutes(1), ct);

            var query = new VisitSearchCriteria(branchId, "COMPLETED", original.VisitorId, null, null, null, null);
            var result = await visits.SearchInBranchAsync(query, 1, 100, ct);
            var visit = Assert.Single(result.Items, item => item.Id == visitId);
            Assert.Equal(VisitStatus.Completed, visit.Status);
            Assert.Equal(cutoff, visit.ExitAt);
            Assert.Null(visit.CompletedByUserId);
            Assert.Null(visit.CompletedBy);
            Assert.True(visit.BadgeReturnPending);
            Assert.Contains("QA-RETURN", await visits.GetReservedBadgeNumbersAsync(branchId, ct));

            var replacement = new Visit
            {
                BranchId = branchId, VisitorId = visit.VisitorId, RegisteredByUserId = visit.RegisteredByUserId,
                ReasonId = visit.ReasonId, EntryAt = cutoff.AddDays(2), CreatedAt = cutoff.AddDays(2),
                UpdatedAt = cutoff.AddDays(2), RegistrationDetails = visit.RegistrationDetails, BadgeReturnPending = true
            };
            await Assert.ThrowsAsync<ApplicationConflictException>(() => visits.AddAsync(replacement, ct));
            visit.BadgeReturnPending = false;
            Assert.True(await visits.SaveChangesAsync(visit, VisitStatus.Completed, scope, ct));
            Assert.DoesNotContain("QA-RETURN", await visits.GetReservedBadgeNumbersAsync(branchId, ct));
            await visits.AddAsync(replacement, ct);
            Assert.True(replacement.Id > 0);
            await scope.RollbackAsync(ct);
        }
        finally
        {
            accessor.Current = null;
        }
    }

    [Phase4CSqlServerFact]
    public async Task ProtectedVisitReadAndUpdateAreSerializedAndChangesRollBackWithAudit()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var accessor = new AmbientSqlTransactionAccessor();
        var visitors = new SqlVisitorRepository(factory, accessor);
        var visits = new SqlVisitRepository(factory, accessor, visitors);
        var audit = new SqlAuditWriter(factory, accessor);
        var visitId = RequiredId("SENASA_4C_VISIT_ID");
        var branchId = RequiredId("SENASA_4C_BRANCH_ID");
        var correlationId = Guid.NewGuid().ToString("N");

        await using var first = await SqlServerTransactionScope.BeginAsync(factory, ct);
        await using var second = await SqlServerTransactionScope.BeginAsync(factory, ct);
        await SetLockTimeout(second, ct);

        var visit = await visits.GetForUpdateInBranchAsync(visitId, branchId, first, ct)
            ?? throw new InvalidOperationException("The fixture visit does not exist in the specified test branch.");
        Assert.Equal(VisitStatus.Active, visit.Status);
        Assert.NotEqual(first.Connection.ClientConnectionId, second.Connection.ClientConnectionId);
        var originalNotes = visit.Notes;
        var blocked = await Assert.ThrowsAsync<SqlException>(() => visits.GetForUpdateInBranchAsync(visitId, branchId, second, ct));
        Assert.Equal(1222, blocked.Number);

        visit.Notes = $"4C rollback check {correlationId}";
        Assert.False(await visits.SaveChangesAsync(visit, VisitStatus.Completed, first, ct));
        Assert.True(await visits.SaveChangesAsync(visit, VisitStatus.Active, first, ct));
        await audit.AppendAsync(new AuditLog
        {
            ActorUserId = visit.RegisteredByUserId,
            Action = "UPDATE_VISIT",
            EntityType = "Visit",
            EntityId = visit.Id,
            BranchId = branchId,
            CorrelationId = correlationId,
            CreatedAt = DateTime.UtcNow
        }, ct, first);
        Assert.Equal(1L, await CountAudit(first, correlationId, ct));
        await first.RollbackAsync(ct);

        var reread = await visits.GetForUpdateInBranchAsync(visitId, branchId, second, ct);
        Assert.NotNull(reread);
        Assert.Equal(originalNotes, reread.Notes);
        Assert.Equal(0L, await CountAudit(second, correlationId, ct));
        await second.RollbackAsync(ct);

        var runner = new SqlServerTransactionRunner(new SqlServerTransactionScopeFactory(factory), accessor);
        var constraintFailure = await Assert.ThrowsAsync<SqlException>(() => runner.ExecuteWithTransactionAsync(
            async (transaction, token) =>
            {
                var locked = await visits.GetForUpdateInBranchAsync(visitId, branchId, transaction, token);
                Assert.NotNull(locked);
                locked.Notes = "4C update preceding a failed audit";
                Assert.True(await visits.SaveChangesAsync(locked, VisitStatus.Active, transaction, token));
                await audit.AppendAsync(new AuditLog
                {
                    ActorUserId = -1,
                    Action = "UPDATE_VISIT",
                    EntityType = "Visit",
                    EntityId = visitId,
                    BranchId = branchId,
                    CreatedAt = DateTime.UtcNow
                }, token, transaction);
                return true;
            }, ct));
        Assert.Equal(547, constraintFailure.Number);
        Assert.Equal(originalNotes, (await visits.GetInBranchAsync(visitId, branchId, ct))!.Notes);
    }

    [Phase4CSqlServerFact]
    public async Task TransferHistoryReadProtectsAnEmptyRangeAgainstAConcurrentInsert()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var assignments = new SqlUserBranchAssignmentRepository(factory, new AmbientSqlTransactionAccessor());
        var userId = RequiredId("SENASA_4C_UNASSIGNED_USER_ID");
        var branchId = RequiredId("SENASA_4C_BRANCH_ID");
        var now = DateTime.UtcNow;
        var assignment = new UserBranchAssignment
        {
            UserId = userId,
            BranchId = branchId,
            AssignedByUserId = userId,
            Status = UserBranchAssignmentStatus.Active,
            ValidFrom = now,
            CreatedAt = now,
            UpdatedAt = now
        };

        await using var first = await SqlServerTransactionScope.BeginAsync(factory, ct);
        await using var second = await SqlServerTransactionScope.BeginAsync(factory, ct);
        Assert.NotEqual(first.Connection.ClientConnectionId, second.Connection.ClientConnectionId);
        await SetLockTimeout(second, ct);
        Assert.Empty(await assignments.GetHistoryForTransferAsync(userId, first, ct));

        var blocked = await Assert.ThrowsAsync<SqlException>(() => assignments.AddTransferAssignmentAsync(assignment, second, ct));
        Assert.Equal(1222, blocked.Number);
        await first.RollbackAsync(ct);

        var inserted = await assignments.AddTransferAssignmentAsync(assignment, second, ct);
        Assert.True(inserted.Id > 0);
        Assert.Equal(inserted.Id, Assert.Single(await assignments.GetHistoryForTransferAsync(userId, second, ct)).Id);
        await second.RollbackAsync(ct);
        Assert.Empty(await assignments.ListForUserAsync(userId, ct));
    }

    [Phase4CSqlServerFact]
    public async Task VisitCompletionAndCancellationRaceCommitsExactlyOneTransitionAndAudit()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var accessor = new AmbientSqlTransactionAccessor();
        var visits = new SqlVisitRepository(factory, accessor, new SqlVisitorRepository(factory, accessor));
        var branchId = RequiredId("SENASA_4C_BRANCH_ID");
        var fixture = await visits.GetInBranchAsync(RequiredId("SENASA_4C_VISIT_ID"), branchId, ct);
        Assert.NotNull(fixture);
        using var host = new DatabaseApiFactory(factory);
        using var client = CreateActorClient(host, fixture.RegisteredByUserId);
        const string fixtureDates = "date_from=2026-12-03T00:00:00Z&date_to=2026-12-04T00:00:00Z";
        using var visitsPage = JsonDocument.Parse(await client.GetStringAsync("/api/visits?page=1&page_size=20&" + fixtureDates, ct));
        Assert.Contains(visitsPage.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetInt64() == fixture.Id);
        using var distantPage = JsonDocument.Parse(await client.GetStringAsync("/api/visits?page=2147483647&page_size=100", ct));
        Assert.Empty(distantPage.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/visits/{RequiredId("SENASA_4C_OTHER_VISIT_ID")}", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.GetAsync($"/api/visits?branch_id={RequiredId("SENASA_4C_OTHER_BRANCH_ID")}", ct)).StatusCode);
        using var dashboard = JsonDocument.Parse(await client.GetStringAsync(
            "/api/dashboard/visits-by-day?date_from=2026-12-03T00:00:00Z&date_to=2026-12-04T00:00:00Z", ct));
        Assert.Equal("2026-12-03", dashboard.RootElement.GetProperty("items")[0].GetProperty("date").GetString());
        using var report = JsonDocument.Parse(await client.GetStringAsync("/api/reports/visits?" + fixtureDates, ct));
        var reportItem = Assert.Single(report.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(fixture.Id, reportItem.GetProperty("id").GetInt64());
        Assert.Equal("001***00-1", reportItem.GetProperty("visitor").GetProperty("identification").GetString());
        using var grouped = JsonDocument.Parse(await client.GetStringAsync(
            "/api/reports/visits/summary?group_by=status&" + fixtureDates, ct));
        var group = Assert.Single(grouped.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("ACTIVE", group.GetProperty("code").GetString());
        Assert.Equal(1, group.GetProperty("total").GetInt32());

        using var created = await client.PostAsJsonAsync("/api/visits",
            new { visitor_id = fixture.VisitorId, reason_id = fixture.ReasonId }, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
        var visitId = body.RootElement.GetProperty("id").GetInt64();
        var path = $"/api/visits/{visitId}";
        var responses = await Task.WhenAll(
            client.PostAsJsonAsync(path + "/complete", new { }, ct),
            client.PostAsJsonAsync(path + "/cancel", new { cancellation_reason = "Test de concurrencia 4C" }, ct));
        AssertSingleCommit(responses);

        var persisted = await visits.GetInBranchAsync(visitId, branchId, ct);
        Assert.NotNull(persisted);
        Assert.Equal(responses[0].StatusCode == HttpStatusCode.OK ? VisitStatus.Completed : VisitStatus.Cancelled, persisted.Status);
        var reader = new SqlAuditReader(factory, accessor);
        var audit = await reader.SearchAsync(new AuditSearchCriteria(null, null, "Visit", visitId, branchId, null, null), 1, 10, ct);
        Assert.Equal(2, audit.Total);
        Assert.Single(audit.Items, item => item.Log.Action == "CREATE_VISIT");
        Assert.Single(audit.Items, item => item.Log.Action == (persisted.Status == VisitStatus.Completed ? "CHECKOUT_VISIT" : "CANCEL_VISIT"));
        foreach (var response in responses) response.Dispose();
    }

    [Phase4CSqlServerFact]
    public async Task ConcurrentTransfersCommitOneCloseInsertAndAuditAfterRealLogin()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var factory = CreateFactory();
        var accessor = new AmbientSqlTransactionAccessor();
        var assignments = new SqlUserBranchAssignmentRepository(factory, accessor);
        var branchId = RequiredId("SENASA_4C_BRANCH_ID");
        var targetBranchId = RequiredId("SENASA_4C_OTHER_BRANCH_ID");
        var actorId = RequiredId("SENASA_4C_ACTOR_ID");
        var effectiveAt = DateTime.UtcNow.Date;
        var password = $"4C-{Guid.NewGuid():N}";
        var user = new User
        {
            Username = $"fixture-4c-{Guid.NewGuid():N}",
            FirstName = "Prueba",
            LastName = "Transferencia",
            PasswordHash = new Argon2PasswordHasher().Hash(password),
            CreatedAt = effectiveAt,
            UpdatedAt = effectiveAt
        };
        await new SqlUserRepository(factory, accessor).AddAsync(user, ct);
        await assignments.AddAsync(new UserBranchAssignment
        {
            UserId = user.Id, BranchId = branchId, AssignedByUserId = actorId,
            Status = UserBranchAssignmentStatus.Active, ValidFrom = effectiveAt.AddDays(-1),
            CreatedAt = effectiveAt, UpdatedAt = effectiveAt
        }, ct);

        using var host = new DatabaseApiFactory(factory);
        using var subject = host.CreateClient();
        using var login = await subject.PostAsJsonAsync("/api/auth/login", new { username = user.Username, password }, ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        subject.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            token.RootElement.GetProperty("access_token").GetString());
        using var me = JsonDocument.Parse(await subject.GetStringAsync("/api/auth/me", ct));
        Assert.Equal(user.Id, me.RootElement.GetProperty("id").GetInt64());

        using var client = CreateActorClient(host, actorId);
        var path = $"/api/users/{user.Id}/transfer";
        var payload = new { new_branch_id = targetBranchId, effective_at = effectiveAt, reason = "Prueba 4C" };
        var responses = await Task.WhenAll(client.PostAsJsonAsync(path, payload, ct), client.PostAsJsonAsync(path, payload, ct));
        AssertSingleCommit(responses);

        var history = await assignments.ListForUserAsync(user.Id, ct);
        Assert.Equal(2, history.Count);
        var previous = Assert.Single(history, item => item.Status == UserBranchAssignmentStatus.Ended);
        var current = Assert.Single(history, item => item.Status == UserBranchAssignmentStatus.Active);
        Assert.Equal(branchId, previous.BranchId);
        Assert.Equal(targetBranchId, current.BranchId);
        Assert.Equal(effectiveAt, previous.ValidUntil);
        Assert.Equal(effectiveAt, current.ValidFrom);
        var users = new SqlUserRepository(factory, accessor);
        var criteria = new UserSearchCriteria(user.Username, true, targetBranchId, null, effectiveAt);
        var (page, total) = await users.SearchAsync(criteria, 1, 1, ct);
        var listed = Assert.Single(page);
        Assert.Equal(1, total);
        Assert.Equal(user.Id, listed.Id);
        Assert.Equal(2, listed.BranchAssignments.Count);
        Assert.Empty((await users.SearchAsync(criteria, int.MaxValue, 100, ct)).Items);
        var audit = await new SqlAuditReader(factory, accessor).SearchAsync(
            new AuditSearchCriteria(actorId, "MOVE_USER_BRANCH", "User", user.Id, targetBranchId, null, null), 1, 10, ct);
        Assert.Equal(1, audit.Total);
        Assert.Single(audit.Items);
        foreach (var response in responses) response.Dispose();
    }

    private static void AssertSingleCommit(HttpResponseMessage[] responses) =>
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(response => response.StatusCode).Order());

    private static HttpClient CreateActorClient(DatabaseApiFactory host, long actorId)
    {
        var client = host.CreateClient();
        var issuer = host.Services.GetRequiredService<IAccessTokenIssuer>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issuer.IssueAccessToken(actorId));
        return client;
    }

    private static async Task SetLockTimeout(SqlServerTransactionScope scope, CancellationToken ct)
    {
        await using var command = SqlExecution.Command(scope.Connection, scope.Transaction, "SET LOCK_TIMEOUT 2000;");
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<long> CountAudit(SqlServerTransactionScope scope, string correlationId, CancellationToken ct)
    {
        await using var command = SqlExecution.Command(scope.Connection, scope.Transaction,
            "SELECT COUNT_BIG(1) FROM audit_logs WHERE correlation_id = @correlation_id;",
            SqlExecution.Parameter("@correlation_id", SqlDbType.NVarChar, correlationId, 100));
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    private static long RequiredId(string variable) =>
        long.TryParse(Environment.GetEnvironmentVariable(variable), out var id) && id > 0
            ? id
            : throw new InvalidOperationException($"Set {variable} to a positive fixture ID in the authorized test database.");

    private static ISqlConnectionFactory CreateFactory()
    {
        var settings = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
        if (string.IsNullOrWhiteSpace(settings.InitialCatalog) || settings.InitialCatalog.Equals("master", StringComparison.OrdinalIgnoreCase) ||
            settings.InitialCatalog.Equals("tempdb", StringComparison.OrdinalIgnoreCase) ||
            settings.InitialCatalog.Equals("model", StringComparison.OrdinalIgnoreCase) ||
            settings.InitialCatalog.Equals("msdb", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Set Initial Catalog to the authorized application test database.");
        settings.ConnectTimeout = 5;
        settings.ConnectRetryCount = 0;
        return new TestConnectionFactory(settings.ConnectionString);
    }

    private sealed class TestConnectionFactory(string connectionString) : ISqlConnectionFactory
    {
        public SqlConnection CreateConnection() => new(connectionString);
    }

    private sealed class DatabaseApiFactory(ISqlConnectionFactory connections) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            using var settings = connections.CreateConnection();
            builder.UseEnvironment("Testing");
            builder.UseSetting("SqlServer:ConnectionString", settings.ConnectionString);
            builder.UseSetting("Jwt:SecretKey", $"phase-4c-ephemeral-{Guid.NewGuid():N}");
            builder.UseSetting("Jwt:Algorithm", "HS256");
            builder.UseSetting("Jwt:AccessTokenExpireMinutes", "5");
        }
    }
}

internal sealed class Phase4CSqlServerFactAttribute : FactAttribute
{
    public Phase4CSqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerPhase4CIntegrationTests.ConnectionVariable)))
            Skip = "Requires the authorized SQL Server phase 4C test database.";
    }
}
