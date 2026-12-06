using FactoryTraffic.Domain.Configuration;

namespace FactoryTraffic.Domain.Scheduling;

public sealed class MovementGroupScheduler
{
    private static readonly TimeSpan StarvationThreshold = TimeSpan.FromSeconds(60);

    public string? SelectNextMovementGroup(
        JunctionConfiguration configuration,
        IEnumerable<MovementGroupDemand> demands,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(demands);

        var demandByGroup = new Dictionary<string, MovementGroupDemand>(StringComparer.OrdinalIgnoreCase);
        foreach (var demand in demands)
        {
            ArgumentNullException.ThrowIfNull(demand);
            if (!configuration.MovementGroups.Any(group =>
                    string.Equals(group.Id, demand.MovementGroupId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException(
                    $"Movement group '{demand.MovementGroupId}' is not configured for junction '{configuration.Id}'.",
                    nameof(demands));
            }

            if (!demandByGroup.TryAdd(demand.MovementGroupId, demand))
            {
                throw new ArgumentException(
                    $"Demand for movement group '{demand.MovementGroupId}' was provided more than once.",
                    nameof(demands));
            }

            if (demand.OldestVehicleWaitingSince > now)
            {
                throw new ArgumentException(
                    $"Waiting time for movement group '{demand.MovementGroupId}' cannot be in the future.",
                    nameof(demands));
            }
        }

        var candidates = configuration.MovementGroups
            .Select((group, index) => new
            {
                group.Id,
                Index = index,
                Demand = demandByGroup.TryGetValue(group.Id, out var demand) ? demand : null
            })
            .Where(candidate => candidate.Demand is { VehicleCount: > 0 })
            .ToArray();

        var starvedCandidates = candidates
            .Where(candidate => now - candidate.Demand!.OldestVehicleWaitingSince >= StarvationThreshold)
            .ToArray();

        return starvedCandidates.Length > 0
            ? starvedCandidates
                .OrderBy(candidate => candidate.Demand!.OldestVehicleWaitingSince)
                .ThenBy(candidate => candidate.Index)
                .Select(candidate => candidate.Id)
                .First()
            : candidates
                .OrderBy(candidate => candidate.Demand!.OldestVehicleWaitingSince)
                .ThenBy(candidate => candidate.Index)
                .Select(candidate => candidate.Id)
                .FirstOrDefault();
    }
}
