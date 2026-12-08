using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.API;

public sealed class AutomaticCheckoutWorker(IServiceScopeFactory scopes, IClock clock,
    ILogger<AutomaticCheckoutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Wait for the first interval so startup and health checks are independent of scheduled work.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<IBranchConfigurationStore>();
                var transaction = scope.ServiceProvider.GetRequiredService<ITransactionRunner>();
                await transaction.ExecuteAsync(async ct =>
                {
                    await store.RunAutomaticCheckoutsAsync(clock.UtcNow, ct);
                    return true;
                }, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Automatic checkout failed. The worker will retry at the next interval.");
            }
        }
    }
}
