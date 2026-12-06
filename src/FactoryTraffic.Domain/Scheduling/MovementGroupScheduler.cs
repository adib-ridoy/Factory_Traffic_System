using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Domain.Scheduling;

/// <summary>
/// Scores eligible movement groups as 10 × queue count + priority points +
/// floor(wait seconds / 5) + starvation bonus. Priority points are Emergency=1000,
/// Truck=100, Forklift=50, and EmployeeVehicle=0. Emergency demand preempts all
/// non-emergency demand. At 60 seconds, starvation bonus raises a non-emergency
/// group's score above every non-starved non-emergency group. Score ties are
/// resolved by oldest waiting vehicle, then configured direction order, then
/// configured movement-group order.
/// </summary>
public sealed class MovementGroupScheduler
{
    private static readonly TimeSpan StarvationThreshold = TimeSpan.FromSeconds(60);
    private const long QueueCountWeight = 10;
    private const long WaitScoreIntervalSeconds = 5;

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
                GroupIndex = index,
                DirectionIndex = group.Directions
                    .Select(direction => configuration.Directions
                        .Select((configuredDirection, directionIndex) =>
                            (configuredDirection, directionIndex))
                        .Single(entry => string.Equals(
                            entry.configuredDirection,
                            direction,
                            StringComparison.OrdinalIgnoreCase))
                        .directionIndex)
                    .Min(),
                Demand = demandByGroup.TryGetValue(group.Id, out var demand) ? demand : null
            })
            .Where(candidate => candidate.Demand is { VehicleCount: > 0 })
            .ToArray();

        if (candidates.Length == 0)
        {
            return null;
        }

        var scoredCandidates = candidates
            .Select(candidate => new ScoredCandidate(
                candidate.Id,
                candidate.GroupIndex,
                candidate.DirectionIndex,
                candidate.Demand!,
                QueueCountWeight * candidate.Demand!.VehicleCount +
                    GetPriorityPoints(candidate.Demand.HighestPriorityVehicleType) +
                    Math.Max(0, (now - candidate.Demand.OldestVehicleWaitingSince).Ticks /
                        TimeSpan.TicksPerSecond) / WaitScoreIntervalSeconds,
                candidate.Demand.HighestPriorityVehicleType == VehicleType.Emergency,
                IsStarved(candidate.Demand, now)))
            .ToArray();
        var highestNonStarvedScore = scoredCandidates
            .Where(candidate => !candidate.IsEmergency && !candidate.IsStarved)
            .Select(candidate => candidate.BaseScore)
            .DefaultIfEmpty(-1)
            .Max();
        var starvationBonus = highestNonStarvedScore + 1;

        return scoredCandidates
            .OrderByDescending(candidate => candidate.IsEmergency)
            .ThenByDescending(candidate => candidate.IsStarved)
            .ThenByDescending(candidate => candidate.BaseScore +
                (candidate.IsStarved && !candidate.IsEmergency ? starvationBonus : 0))
            .ThenBy(candidate => candidate.Demand.OldestVehicleWaitingSince)
            .ThenBy(candidate => candidate.DirectionIndex)
            .ThenBy(candidate => candidate.GroupIndex)
            .Select(candidate => candidate.MovementGroupId)
            .First();
    }

    private static bool IsStarved(MovementGroupDemand demand, DateTimeOffset now) =>
        now - demand.OldestVehicleWaitingSince >= StarvationThreshold;

    private static long GetPriorityPoints(VehicleType vehicleType) =>
        vehicleType switch
        {
            VehicleType.Emergency => 1000,
            VehicleType.Truck => 100,
            VehicleType.Forklift => 50,
            VehicleType.EmployeeVehicle => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(vehicleType))
        };

    private sealed record ScoredCandidate(
        string MovementGroupId,
        int GroupIndex,
        int DirectionIndex,
        MovementGroupDemand Demand,
        long BaseScore,
        bool IsEmergency,
        bool IsStarved);
}
