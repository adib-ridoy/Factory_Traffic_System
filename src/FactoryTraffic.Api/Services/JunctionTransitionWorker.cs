namespace FactoryTraffic.Api.Services;

public sealed class JunctionTransitionWorker(
    IJunctionRuntimeStore runtimeStore,
    ILogger<JunctionTransitionWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await runtimeStore.InitializeAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var advancedCount = await runtimeStore.AdvanceDueTransitionsAsync(
                DateTimeOffset.UtcNow,
                stoppingToken);
            if (advancedCount > 0)
            {
                logger.LogInformation("Advanced {TransitionCount} junction transition(s).", advancedCount);
            }
        }
    }
}
