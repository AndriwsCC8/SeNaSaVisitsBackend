using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.UnitTests.API;

public sealed partial class VisitsControllerTests
{
    [Theory]
    [InlineData("SUPER_ADMIN", true, true)]
    [InlineData("ADMIN", true, false)]
    [InlineData("RECEPTIONIST", false, false)]
    public async Task NotificationScopeUsesTheAuthenticatedRoleAndBranch(string role, bool administrator, bool globalUserChanges)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        var feed = new NotificationFeedDouble();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRoleRepository>();
            services.AddSingleton<IRoleRepository>(new NotificationRoleDouble(role));
            services.RemoveAll<INotificationFeed>();
            services.AddSingleton<INotificationFeed>(feed);
        }));
        using var client = host.CreateClient();
        using var authenticated = factory.AuthenticatedClient();
        client.DefaultRequestHeaders.Authorization = authenticated.DefaultRequestHeaders.Authorization;

        using var response = await client.GetAsync("/api/notifications?branch_id=8");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(((long?)7, true, administrator, globalUserChanges), Assert.Single(feed.Calls));
    }

    private sealed class NotificationRoleDouble(string role) : IRoleRepository
    {
        public Task<Role?> GetByCodeAsync(string roleCode, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Role>> ListActiveForUserAsync(long userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Role>>([new Role { Code = role, Name = role }]);
        public Task ReplaceActiveRoleAsync(long userId, Role role, long assignedByUserId, DateTime atUtc, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NotificationFeedDouble : INotificationFeed
    {
        public List<(long? Branch, bool Visits, bool Administrator, bool GlobalUserChanges)> Calls { get; } = [];
        public Task<IReadOnlyList<NotificationEvent>> ReadAsync(long? branchId, bool visits, bool administrator, bool globalUserChanges,
            DateTime nowUtc, CancellationToken cancellationToken)
        {
            Calls.Add((branchId, visits, administrator, globalUserChanges));
            return Task.FromResult<IReadOnlyList<NotificationEvent>>([]);
        }
    }
}
