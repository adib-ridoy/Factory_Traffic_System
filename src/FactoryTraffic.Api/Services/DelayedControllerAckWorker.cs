using System.Threading.Channels;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.State;

namespace FactoryTraffic.Api.Services;

public sealed class DelayedControllerAckWorker(
    IJunctionRuntimeStore runtimeStore,
    ILogger<DelayedControllerAckWorker> logger) : BackgroundService, IDelayedControllerAckScheduler
{
    private readonly Channel<DelayedControllerAck> _queue =
        Channel.CreateUnbounded<DelayedControllerAck>();

    public Task ScheduleAsync(
        string junctionId,
        Guid commandId,
        SignalPlan? actualSignals,
        TimeSpan delay,
        CancellationToken cancellationToken) =>
        _queue.Writer.WriteAsync(
            new DelayedControllerAck(junctionId, commandId, actualSignals, delay),
            cancellationToken).AsTask();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var delayedAck in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            await Task.Delay(delayedAck.Delay, stoppingToken);
            var applied = await runtimeStore.ReportControllerResponseAsync(
                delayedAck.JunctionId,
                delayedAck.CommandId,
                ControllerResponseType.Acknowledged,
                delayedAck.ActualSignals,
                DateTimeOffset.UtcNow,
                stoppingToken);
            if (!applied)
            {
                logger.LogInformation(
                    "Ignored stale delayed controller ACK {CommandId} for junction {JunctionId}.",
                    delayedAck.CommandId,
                    delayedAck.JunctionId);
                continue;
            }

            await runtimeStore.ReconcileDemandAsync(
                delayedAck.JunctionId,
                DateTimeOffset.UtcNow,
                stoppingToken);
        }
    }

    private sealed record DelayedControllerAck(
        string JunctionId,
        Guid CommandId,
        SignalPlan? ActualSignals,
        TimeSpan Delay);
}
