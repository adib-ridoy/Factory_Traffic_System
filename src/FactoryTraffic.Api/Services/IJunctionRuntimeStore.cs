using FactoryTraffic.Domain.Commands;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.State;

namespace FactoryTraffic.Api.Services;

public interface IJunctionRuntimeStore
{
    bool TryRegister(JunctionConfiguration configuration);
    JunctionRuntimeState? Find(string junctionId);
    JunctionRuntimeState ApplyCommand(string junctionId, JunctionCommand command, DateTimeOffset now);
    JunctionRuntimeState ReportControllerSignals(
        string junctionId,
        SignalPlan actualSignals,
        DateTimeOffset reportedAt);
    int AdvanceDueTransitions(DateTimeOffset now);
}
