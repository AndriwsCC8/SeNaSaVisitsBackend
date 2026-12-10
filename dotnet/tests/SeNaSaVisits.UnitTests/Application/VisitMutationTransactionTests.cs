using System.Text.Json;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;
using SeNaSaVisits.Domain.ValueObjects;

namespace SeNaSaVisits.UnitTests.Application;

public sealed class VisitMutationTransactionTests
{
    private static readonly DateTime Now = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("update")]
    [InlineData("complete")]
    [InlineData("cancel")]
    public async Task MutationsReadSaveAndAuditInOneTransactionInOrder(string operation)
    {
        var setup = Create();

        await Invoke(setup.Service, operation);

        Assert.Equal("begin", setup.Events[0]);
        Assert.True(setup.Events.IndexOf("locked-read") < setup.Events.IndexOf("save"));
        Assert.True(setup.Events.IndexOf("locked-read") < setup.Events.IndexOf("visit-authorized"));
        Assert.True(setup.Events.IndexOf("visit-authorized") < setup.Events.IndexOf("save"));
        Assert.True(setup.Events.IndexOf("save") < setup.Events.IndexOf("audit"));
        Assert.Equal("commit", setup.Events[^1]);
        Assert.Same(setup.Transaction, setup.Repository.ReadScope);
        Assert.Same(setup.Transaction, setup.Repository.SaveScope);
        Assert.Same(setup.Transaction, setup.AuditWriter.Scope);
        Assert.Contains(setup.Permission.AuthorizationChecks, check => check.InTransaction && check.BranchId == 7);
        Assert.Equal(0, setup.Repository.UnprotectedReadCount);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("save")]
    [InlineData("conflict")]
    [InlineData("audit")]
    public async Task MutationRollsBackOnReadSaveConflictOrAuditFailure(string failure)
    {
        var setup = Create(failAt: failure);

        if (failure == "conflict")
            await Assert.ThrowsAsync<ApplicationConflictException>(() => Invoke(setup.Service, "complete"));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => Invoke(setup.Service, "complete"));

        Assert.Equal("begin", setup.Events[0]);
        Assert.Equal("rollback", setup.Events[^1]);
        Assert.DoesNotContain("commit", setup.Events);
        if (failure is "save" or "conflict") Assert.DoesNotContain("audit", setup.Events);
        Assert.Null(setup.AuditWriter.PersistedAudit);
    }

    [Theory]
    [InlineData("complete", VisitStatus.Completed)]
    [InlineData("cancel", VisitStatus.Completed)]
    [InlineData("complete", VisitStatus.Cancelled)]
    [InlineData("update", VisitStatus.Completed)]
    [InlineData("update", VisitStatus.Cancelled)]
    [InlineData("cancel", VisitStatus.Cancelled)]
    public async Task TerminalVisitRejectsSubsequentConflictingTransitionWithoutAudit(string operation, VisitStatus terminalStatus)
    {
        var setup = Create();
        if (terminalStatus == VisitStatus.Completed) setup.Repository.Stored.Complete(2, Now);
        else setup.Repository.Stored.Cancel(2, Now, "prior cancellation");

        await Assert.ThrowsAsync<ApplicationConflictException>(() => Invoke(setup.Service, operation));

        Assert.Equal(terminalStatus, setup.Repository.Stored.Status);
        Assert.DoesNotContain("save", setup.Events);
        Assert.DoesNotContain("audit", setup.Events);
        Assert.Equal("rollback", setup.Events[^1]);
    }

    [Fact]
    public async Task UpdateAuditOldValuesComeFromTheProtectedReadAndNotAnUnprotectedRead()
    {
        var setup = Create(destination: "protected-old");
        var request = new VisitUpdateRequest(FieldUpdate<long?>.Omitted,
            FieldUpdate<string?>.Specified("new destination"), FieldUpdate<string?>.Omitted, FieldUpdate<string?>.Omitted);

        await setup.Service.UpdateAsync(9, request, null, default);

        Assert.Equal(0, setup.Repository.UnprotectedReadCount);
        Assert.Equal("protected-old", ReadAuditValue(setup.AuditWriter.PersistedAudit!.OldValues, "destination"));
        Assert.Equal("new destination", ReadAuditValue(setup.AuditWriter.PersistedAudit.NewValues, "destination"));
    }

    [Fact]
    public async Task ForeignBranchVisitIsNotFoundAndNeverSavedOrAudited()
    {
        var setup = Create(branchId: 8);

        await Assert.ThrowsAsync<ApplicationNotFoundException>(() => Invoke(setup.Service, "cancel"));

        Assert.DoesNotContain("save", setup.Events);
        Assert.DoesNotContain("audit", setup.Events);
        Assert.Equal("rollback", setup.Events[^1]);
    }

    [Fact]
    public async Task CompetingOrdinaryUpdatesUseFreshSerializedReadsAndPreserveOmittedFields()
    {
        var setup = Create(serializedTransactions: true);
        var destinationUpdate = new VisitUpdateRequest(FieldUpdate<long?>.Omitted,
            FieldUpdate<string?>.Specified("destination-1"), FieldUpdate<string?>.Omitted, FieldUpdate<string?>.Omitted);
        var notesUpdate = new VisitUpdateRequest(FieldUpdate<long?>.Omitted,
            FieldUpdate<string?>.Omitted, FieldUpdate<string?>.Omitted, FieldUpdate<string?>.Specified("notes-2"));

        await Task.WhenAll(
            setup.Service.UpdateAsync(9, destinationUpdate, null, default),
            setup.Service.UpdateAsync(9, notesUpdate, null, default));

        Assert.Equal("destination-1", setup.Repository.Stored.Destination);
        Assert.Equal("notes-2", setup.Repository.Stored.Notes);
        Assert.Equal(2, setup.Events.Count(value => value == "locked-read"));
        Assert.Equal(2, setup.Events.Count(value => value == "commit"));
    }

    private static Task<VisitDto> Invoke(VisitManagementService service, string operation) => operation switch
    {
        "update" => service.UpdateAsync(9, new VisitUpdateRequest(FieldUpdate<long?>.Omitted,
            FieldUpdate<string?>.Specified("updated"), FieldUpdate<string?>.Omitted, FieldUpdate<string?>.Omitted), null, default),
        "complete" => service.CompleteAsync(9, new VisitCompleteRequest(), null, default),
        "cancel" => service.CancelAsync(9, new VisitCancelRequest("cancelled by request"), null, default),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static string? ReadAuditValue(string? json, string key)
    {
        using var document = JsonDocument.Parse(json!);
        return document.RootElement.GetProperty(key).GetString();
    }

    private static Setup Create(string? failAt = null, long branchId = 7, string? destination = "original", bool serializedTransactions = false)
    {
        var events = new List<string>();
        var transaction = new FakeTransaction();
        var repository = new RecordingVisitRepository(events, transaction, CreateVisit(branchId, destination), failAt);
        var auditWriter = new RecordingAuditWriter(events, transaction, failAt);
        var references = new FakeReferences();
        var assignments = new FakeAssignmentReader();
        var runner = new RecordingTransactionRunner(events, transaction, serializedTransactions);
        var permission = new AllowPermission(transaction, events);
        var service = new VisitManagementService(repository, references, new FakeCurrentUser(), permission,
            new BranchAccessService(assignments, new FakeClock()), new FakeClock(), runner,
            new AuditService(auditWriter, new FakeClock()));
        return new Setup(service, events, transaction, repository, auditWriter, permission);
    }

    private static Visit CreateVisit(long branchId, string? destination)
    {
        var branch = new Branch { Id = branchId, Code = $"B{branchId}", Name = $"Branch {branchId}", BranchTypeId = 1, IsActive = true };
        var user = new User { Id = 1, Username = "actor", FirstName = "Test", LastName = "Actor", PasswordHash = "hash" };
        var visitor = new Visitor { Id = 3, FirstName = "Fictional", LastName = "Visitor", Identification = VisitorIdentification.From("123456789") };
        var reason = new VisitReason { Id = 4, Code = "REASON", Name = "Reason", IsActive = true };
        return new Visit
        {
            Id = 9, VisitorId = 3, Visitor = visitor, BranchId = branchId, Branch = branch, RegisteredByUserId = 1,
            RegisteredBy = user, ReasonId = 4, Reason = reason, EntryAt = Now.AddHours(-1), Destination = destination,
            CreatedAt = Now.AddHours(-1), UpdatedAt = Now.AddHours(-1)
        };
    }

    private sealed record Setup(VisitManagementService Service, List<string> Events, FakeTransaction Transaction,
        RecordingVisitRepository Repository, RecordingAuditWriter AuditWriter, AllowPermission Permission);

    private sealed class FakeTransaction : IApplicationTransaction
    {
        public bool IsActive { get; set; }
    }

    private sealed class RecordingTransactionRunner(List<string> events, FakeTransaction transaction, bool serialize) : ITransactionRunner
    {
        private readonly SemaphoreSlim gate = new(1, 1);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
            ExecuteWithTransactionAsync((_, token) => operation(token), cancellationToken);

        public async Task<T> ExecuteWithTransactionAsync<T>(Func<IApplicationTransaction, CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken)
        {
            if (serialize) await gate.WaitAsync(cancellationToken);
            events.Add("begin");
            transaction.IsActive = true;
            try
            {
                var result = await operation(transaction, cancellationToken);
                events.Add("commit");
                return result;
            }
            catch
            {
                events.Add("rollback");
                throw;
            }
            finally
            {
                transaction.IsActive = false;
                if (serialize) gate.Release();
            }
        }
    }

    private sealed class RecordingVisitRepository(List<string> events, FakeTransaction transaction, Visit initial, string? failAt) : IVisitRepository
    {
        public Visit Stored { get; private set; } = initial;
        public IApplicationTransaction? ReadScope { get; private set; }
        public IApplicationTransaction? SaveScope { get; private set; }
        public int UnprotectedReadCount { get; private set; }

        public Task<Visit?> GetInBranchAsync(long visitId, long branchId, CancellationToken cancellationToken)
        {
            UnprotectedReadCount++;
            return Task.FromResult<Visit?>(Stored.Id == visitId && Stored.BranchId == branchId ? Clone(Stored) : null);
        }

        public Task<Visit?> GetForUpdateInBranchAsync(long visitId, long branchId, IApplicationTransaction scope, CancellationToken cancellationToken)
        {
            Assert.Same(transaction, scope);
            ReadScope = scope;
            events.Add("locked-read");
            ThrowIf("read");
            return Task.FromResult<Visit?>(Stored.Id == visitId && Stored.BranchId == branchId ? Clone(Stored) : null);
        }

        public Task<(IReadOnlyList<Visit> Items, int Total)> SearchInBranchAsync(VisitSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult<(IReadOnlyList<Visit>, int)>(([], 0));
        public Task<IReadOnlyList<string>> GetReservedBadgeNumbersAsync(long branchId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AddAsync(Visit visit, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> SaveChangesAsync(Visit visit, VisitStatus expectedStatus, IApplicationTransaction scope, CancellationToken cancellationToken)
        {
            Assert.Same(transaction, scope);
            SaveScope = scope;
            events.Add("save");
            ThrowIf("save");
            if (failAt == "conflict" || Stored.Status != expectedStatus) return Task.FromResult(false);
            Stored = Clone(visit);
            return Task.FromResult(true);
        }

        private void ThrowIf(string operation)
        {
            if (failAt == operation) throw new InvalidOperationException($"Injected {operation} failure.");
        }

        private static Visit Clone(Visit source)
        {
            var copy = new Visit
            {
                Id = source.Id, VisitorId = source.VisitorId, Visitor = source.Visitor, BranchId = source.BranchId,
                Branch = source.Branch, RegisteredByUserId = source.RegisteredByUserId, RegisteredBy = source.RegisteredBy,
                EntryAt = source.EntryAt, ReasonId = source.ReasonId, Reason = source.Reason, Destination = source.Destination,
                VisitedPerson = source.VisitedPerson, Notes = source.Notes, CreatedAt = source.CreatedAt, UpdatedAt = source.UpdatedAt
            };
            if (source.Status == VisitStatus.Completed)
            {
                copy.Complete(source.CompletedByUserId!.Value, source.ExitAt!.Value);
                copy.CompletedBy = source.CompletedBy;
            }
            else if (source.Status == VisitStatus.Cancelled)
            {
                copy.Cancel(source.CancelledByUserId!.Value, source.CancelledAt!.Value, source.CancellationReason!);
                copy.CancelledBy = source.CancelledBy;
            }
            return copy;
        }
    }

    private sealed class RecordingAuditWriter(List<string> events, FakeTransaction transaction, string? failAt) : IAuditWriter
    {
        public IApplicationTransaction? Scope { get; private set; }
        public AuditLog? PersistedAudit { get; private set; }

        public Task AppendAsync(AuditLog auditLog, CancellationToken cancellationToken, IApplicationTransaction? scope = null)
        {
            Assert.Same(transaction, scope);
            Scope = scope;
            events.Add("audit");
            if (failAt == "audit") throw new InvalidOperationException("Injected audit failure.");
            PersistedAudit = auditLog;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeReferences : IVisitReferenceReader
    {
        public Task<Visitor?> GetVisitorAsync(long visitorId, CancellationToken cancellationToken) => Task.FromResult<Visitor?>(null);
        public Task<VisitReason?> GetReasonAsync(long reasonId, CancellationToken cancellationToken) =>
            Task.FromResult<VisitReason?>(new VisitReason { Id = reasonId, Code = "REASON", Name = "Reason", IsActive = true });
        public Task<Branch?> GetBranchAsync(long branchId, CancellationToken cancellationToken) => Task.FromResult<Branch?>(null);
        public Task<User?> GetUserAsync(long userId, CancellationToken cancellationToken) =>
            Task.FromResult<User?>(new User { Id = userId, Username = "actor", FirstName = "Test", LastName = "Actor", PasswordHash = "hash" });
    }

    private sealed class FakeAssignmentReader : IBranchAssignmentReader
    {
        public Task<IReadOnlyList<CurrentBranchAssignment>> GetCurrentAssignmentsAsync(long userId, DateTime atUtc, CancellationToken cancellationToken)
        {
            var branch = new Branch { Id = 7, Code = "B7", Name = "Branch 7", BranchTypeId = 1, IsActive = true };
            var assignment = new UserBranchAssignment
            {
                Id = 70, UserId = userId, BranchId = 7, Branch = branch, AssignedByUserId = userId,
                ValidFrom = atUtc.AddDays(-1), Status = UserBranchAssignmentStatus.Active
            };
            return Task.FromResult<IReadOnlyList<CurrentBranchAssignment>>([new CurrentBranchAssignment(assignment, true)]);
        }
    }

    private sealed class AllowPermission(FakeTransaction transaction, List<string> events) : IPermissionEvaluator
    {
        public List<(long? BranchId, bool InTransaction)> AuthorizationChecks { get; } = [];

        public Task<bool> HasPermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task RequirePermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken)
        {
            AuthorizationChecks.Add((branchId, transaction.IsActive));
            if (transaction.IsActive) events.Add("visit-authorized");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCurrentUser : ICurrentUser { public long UserId => 1; }
    private sealed class FakeClock : IClock { public DateTime UtcNow => Now; }
}
