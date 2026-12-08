using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.UnitTests.API;

public sealed partial class VisitsControllerTests
{
    [Fact]
    public async Task ConfigurationIsLimitedToAdministratorsAndUsesTheCurrentBranch()
    {
        using var factory = new VisitsApiFactory();
        using var client = factory.AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/configuration")).StatusCode);
        using var session = JsonDocument.Parse(await client.GetStringAsync("/api/configuration/session"));
        Assert.Equal(30, session.RootElement.GetProperty("idle_session_minutes").GetInt32());

        factory.State.Users.GrantSuperAdministrator();
        using var settings = JsonDocument.Parse(await client.GetStringAsync("/api/configuration?branch_id=99"));
        Assert.Equal(7, settings.RootElement.GetProperty("branch_id").GetInt64());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PutAsJsonAsync("/api/configuration", new { phone = "809-000-0000" })).StatusCode);
        using var response = await client.PutAsJsonAsync("/api/configuration?branch_id=99", new
        {
            phone = "809-000-0000", address = "Sede de pruebas", automatic_checkout = true,
            checkout_time = "18:00:00", audit_enabled = false, idle_session_minutes = 15
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var updated = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(7, updated.RootElement.GetProperty("branch_id").GetInt64());
        Assert.Equal("809-000-0000", updated.RootElement.GetProperty("phone").GetString());
        Assert.False(updated.RootElement.GetProperty("audit_enabled").GetBoolean());
        Assert.Equal("UPDATE_BRANCH_CONFIGURATION", Assert.Single(factory.State.Audit.Items).Action);
    }

    private sealed class FakeBranchConfiguration : IBranchConfigurationStore
    {
        private BranchConfiguration settings = new(7, "Sede de pruebas", null, null, false, new TimeOnly(18, 0), true, 30);

        public Task<BranchConfiguration?> ReadAsync(long branchId, CancellationToken cancellationToken) =>
            Task.FromResult<BranchConfiguration?>(branchId == settings.BranchId ? settings : null);

        public Task<bool> SaveAsync(long branchId, BranchConfigurationUpdate update, CancellationToken cancellationToken)
        {
            if (branchId != settings.BranchId) return Task.FromResult(false);
            settings = new(branchId, settings.BranchName, update.Phone, update.Address, update.AutomaticCheckout,
                update.CheckoutTime, update.AuditEnabled, update.IdleSessionMinutes);
            return Task.FromResult(true);
        }

        public Task RunAutomaticCheckoutsAsync(DateTime utcNow, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
