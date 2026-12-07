using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.UnitTests.Application;

public sealed class CatalogServiceTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task RolesReturnGrantedAndUnassignedPermissionsForEachRole()
    {
        var catalogs = new FakeCatalogReader
        {
            Roles = [new Role { Id = 1, Code = "ADMIN", Name = "Administrador" }, new Role { Id = 2, Code = "USER", Name = "Usuario" }],
            RolePermissions =
            [
                new(1, "VIEW_VISITS", "Ver visitas", "BRANCH", true),
                new(1, "MANAGE_USERS", "Gestionar usuarios", "GLOBAL", false),
                new(2, "VIEW_VISITS", "Ver visitas", "BRANCH", false)
            ]
        };
        var service = CreateService(catalogs, new FakePermissions { GlobalAllowed = true }, new FakeAssignments(7));

        var roles = await service.ListRolesAsync(default);

        Assert.True(roles[0].Permissions[0].Granted);
        Assert.False(roles[0].Permissions[1].Granted);
        Assert.False(Assert.Single(roles[1].Permissions).Granted);
    }

    [Fact]
    public async Task BranchCatalogUsesOnlyCurrentBranchWhenNoGlobalPermission()
    {
        var catalogs = new FakeCatalogReader
        {
            Branches =
            [
                new Branch { Id = 7, Code = "S01", Name = "Central", BranchTypeId = 1, IsActive = true },
                new Branch { Id = 8, Code = "S02", Name = "North", BranchTypeId = 1, IsActive = true }
            ]
        };
        var permissions = new FakePermissions { BranchAllowed = true };
        var service = CreateService(catalogs, permissions, new FakeAssignments(7));

        var result = await service.ListBranchesAsync(false, default);

        Assert.Equal([7L], catalogs.LastBranchIds);
        Assert.Single(result);
        Assert.Equal(7, result[0].Id);
    }

    [Fact]
    public async Task IncludeInactiveRequiresGlobalManagementPermission()
    {
        var permissions = new FakePermissions();
        var service = CreateService(new FakeCatalogReader(), permissions, new FakeAssignments(7));

        await Assert.ThrowsAsync<ApplicationForbiddenException>(() => service.ListVisitorTypesAsync(true, default));
        Assert.Contains("MANAGE_VISITOR_TYPES", permissions.RequestedCodes);
    }

    [Fact]
    public async Task BranchTypesRequireManageBranchesAndReturnActiveFlag()
    {
        var permissions = new FakePermissions { GlobalAllowed = true };
        var catalogs = new FakeCatalogReader
        {
            BranchTypes = [new BranchType { Id = 1, Code = "HQ", Name = "Headquarters", IsActive = true }]
        };
        var service = CreateService(catalogs, permissions, new FakeAssignments(7));

        var result = await service.ListBranchTypesAsync(false, default);

        Assert.Single(result);
        Assert.True(result[0].IsActive);
    }

    private static CatalogService CreateService(FakeCatalogReader catalogs, FakePermissions permissions, FakeAssignments assignments) =>
        new(catalogs, permissions, new BranchAccessService(assignments, new FakeClock()), new FakeCurrentUser());

    private sealed class FakeCatalogReader : ICatalogReader
    {
        public IReadOnlyList<Branch> Branches { get; init; } = [];
        public IReadOnlyList<BranchType> BranchTypes { get; init; } = [];
        public IReadOnlyList<VisitorType> VisitorTypes { get; init; } = [];
        public IReadOnlyList<VisitReason> VisitReasons { get; init; } = [];
        public IReadOnlyList<Role> Roles { get; init; } = [];
        public IReadOnlyList<RolePermissionCatalogRow> RolePermissions { get; init; } = [];
        public IReadOnlyList<long>? LastBranchIds { get; private set; }

        public Task<IReadOnlyList<Branch>> ListBranchesAsync(long? branchId, bool includeInactive, CancellationToken cancellationToken)
        {
            LastBranchIds = branchId is null ? Branches.Select(item => item.Id).ToArray() : Branches.Where(item => item.Id == branchId).Select(item => item.Id).ToArray();
            return Task.FromResult<IReadOnlyList<Branch>>(branchId is null ? Branches : Branches.Where(item => item.Id == branchId).ToArray());
        }
        public Task<IReadOnlyList<BranchType>> ListBranchTypesAsync(bool includeInactive, CancellationToken cancellationToken) => Task.FromResult(BranchTypes);
        public Task<IReadOnlyList<VisitorType>> ListVisitorTypesAsync(bool includeInactive, CancellationToken cancellationToken) => Task.FromResult(VisitorTypes);
        public Task<IReadOnlyList<VisitReason>> ListVisitReasonsAsync(bool includeInactive, CancellationToken cancellationToken) => Task.FromResult(VisitReasons);
        public Task<IReadOnlyList<Role>> ListRolesAsync(bool includeInactive, CancellationToken cancellationToken) => Task.FromResult(Roles);
        public Task<IReadOnlyList<RolePermissionCatalogRow>> ListRolePermissionsAsync(CancellationToken cancellationToken) => Task.FromResult(RolePermissions);
    }

    private sealed class FakePermissions : IPermissionEvaluator
    {
        public bool GlobalAllowed { get; init; }
        public bool BranchAllowed { get; init; }
        public List<string> RequestedCodes { get; } = [];
        public Task<bool> HasPermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken)
        {
            RequestedCodes.Add(permissionCode);
            return Task.FromResult((GlobalAllowed && branchId is null) || (BranchAllowed && branchId is not null));
        }
        public Task RequirePermissionAsync(long userId, string permissionCode, long? branchId, CancellationToken cancellationToken)
        {
            RequestedCodes.Add(permissionCode);
            return GlobalAllowed ? Task.CompletedTask : throw new ApplicationForbiddenException("forbidden");
        }
    }

    private sealed class FakeAssignments(long branchId) : IBranchAssignmentReader
    {
        public Task<IReadOnlyList<CurrentBranchAssignment>> GetCurrentAssignmentsAsync(long userId, DateTime atUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CurrentBranchAssignment>>([new CurrentBranchAssignment(
                new UserBranchAssignment { Id = 1, UserId = userId, BranchId = branchId, ValidFrom = Now.AddHours(-1), Status = UserBranchAssignmentStatus.Active }, true)]);
    }

    private sealed class FakeCurrentUser : ICurrentUser { public long UserId => 42; }
    private sealed class FakeClock : IClock { public DateTime UtcNow => Now; }
}
