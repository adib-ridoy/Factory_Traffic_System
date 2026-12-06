using FactoryTraffic.Domain.Commands;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.State;

namespace FactoryTraffic.Api.Services;

public interface IJunctionRuntimeStore
{
    Task InitializeAsync(CancellationToken cancellationToken);
    Task<bool> TryRegisterAsync(
        JunctionConfiguration configuration,
        DateTimeOffset now,
        CancellationToken cancellationToken);
    JunctionRuntimeState? Find(string junctionId);
    Task<JunctionRuntimeState> ApplyCommandAsync(
        string junctionId,
        JunctionCommand command,
        DateTimeOffset now,
        CancellationToken cancellationToken);
    Task RecordErrorAsync(
        string junctionId,
        string errorCode,
        string details,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);
    Task<JunctionRuntimeState> ReportControllerSignalsAsync(
        string junctionId,
        SignalPlan actualSignals,
        DateTimeOffset reportedAt,
        CancellationToken cancellationToken);
    Task<int> AdvanceDueTransitionsAsync(DateTimeOffset now, CancellationToken cancellationToken);
}
