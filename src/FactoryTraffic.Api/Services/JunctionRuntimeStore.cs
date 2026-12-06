using System.Collections.Concurrent;
using FactoryTraffic.Domain.Commands;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.State;

namespace FactoryTraffic.Api.Services;

public sealed class JunctionRuntimeStore(JunctionStateMachine stateMachine) : IJunctionRuntimeStore
{
    private readonly ConcurrentDictionary<string, JunctionRuntimeState> _states =
        new(StringComparer.OrdinalIgnoreCase);

    public bool TryRegister(JunctionConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return _states.TryAdd(configuration.Id, new JunctionRuntimeState(configuration));
    }

    public JunctionRuntimeState? Find(string junctionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        return _states.GetValueOrDefault(junctionId);
    }

    public JunctionRuntimeState ApplyCommand(string junctionId, JunctionCommand command, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        ArgumentNullException.ThrowIfNull(command);

        while (_states.TryGetValue(junctionId, out var current))
        {
            var updated = stateMachine.ApplyCommand(current, command, now);
            if (ReferenceEquals(updated, current) || _states.TryUpdate(junctionId, updated, current))
            {
                return updated;
            }
        }

        throw new KeyNotFoundException($"Junction '{junctionId}' is not registered.");
    }

    public JunctionRuntimeState ReportControllerSignals(
        string junctionId,
        SignalPlan actualSignals,
        DateTimeOffset reportedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        ArgumentNullException.ThrowIfNull(actualSignals);

        while (_states.TryGetValue(junctionId, out var current))
        {
            var updated = stateMachine.ReportControllerSignals(current, actualSignals, reportedAt);
            if (ReferenceEquals(updated, current) || _states.TryUpdate(junctionId, updated, current))
            {
                return updated;
            }
        }

        throw new KeyNotFoundException($"Junction '{junctionId}' is not registered.");
    }

    public int AdvanceDueTransitions(DateTimeOffset now)
    {
        var advancedCount = 0;
        foreach (var (junctionId, observed) in _states)
        {
            if (observed.TransitionDeadlineAt is not { } deadline || now < deadline)
            {
                continue;
            }

            var updated = stateMachine.AdvanceTransition(observed, now);
            if (!ReferenceEquals(updated, observed) && _states.TryUpdate(junctionId, updated, observed))
            {
                advancedCount++;
            }
        }

        return advancedCount;
    }
}
