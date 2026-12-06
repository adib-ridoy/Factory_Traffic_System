using FactoryTraffic.Domain.State;

namespace FactoryTraffic.Api.Services;

public interface IDelayedControllerAckScheduler
{
    Task ScheduleAsync(
        string junctionId,
        Guid commandId,
        SignalPlan? actualSignals,
        TimeSpan delay,
        CancellationToken cancellationToken);
}
