using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FactoryTraffic.Api.Services;

public sealed class JunctionDashboardService(
    IDbContextFactory<FactoryTrafficDbContext> contextFactory) : IJunctionDashboardService
{
    public async Task<IReadOnlyList<JunctionDashboardResponse>> GetAllAsync(
        CancellationToken cancellationToken)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
        var junctions = await dbContext.Junctions
            .AsNoTracking()
            .Include(junction => junction.State)
            .Where(junction => junction.IsEnabled && junction.ConfigurationJson != null)
            .OrderBy(junction => junction.Id)
            .ToListAsync(cancellationToken);
        var junctionIds = junctions.Select(junction => junction.Id).ToArray();
        var queues = await dbContext.Queues
            .AsNoTracking()
            .Where(queue => junctionIds.Contains(queue.JunctionId) && queue.QueueCount > 0)
            .OrderBy(queue => queue.Direction)
            .ThenBy(queue => queue.VehicleType)
            .ToListAsync(cancellationToken);
        var queuesByJunction = queues
            .GroupBy(queue => queue.JunctionId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<JunctionQueueResponse>)group
                    .Select(queue => new JunctionQueueResponse(
                        queue.Direction,
                        queue.VehicleType,
                        queue.QueueCount,
                        queue.UpdatedAt))
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);

        return junctions.Select(junction =>
        {
            var configuration = JunctionRuntimePersistenceMapper.DeserializeConfiguration(
                junction.ConfigurationJson!);
            var runtimeState = junction.State is null
                ? throw new InvalidOperationException(
                    $"Junction '{junction.Id}' has no persisted runtime state.")
                : JunctionRuntimePersistenceMapper.ToRuntimeState(configuration, junction.State);

            return new JunctionDashboardResponse(
                junction.Id,
                junction.Name,
                configuration.Directions,
                configuration.MovementGroups
                    .Select(group => new MovementGroupSummaryResponse(
                        group.Id,
                        group.Name,
                        group.Directions))
                    .ToArray(),
                runtimeState.Mode,
                runtimeState.CurrentPhase,
                runtimeState.ActiveMovementGroupId,
                runtimeState.PendingMovementGroupId,
                runtimeState.DesiredSignals.Signals,
                runtimeState.ActualSignals.Signals?.Signals,
                runtimeState.ControllerStatus,
                runtimeState.TransitionDeadlineAt,
                runtimeState.ManualOverrideExpiresAt,
                runtimeState.PendingControllerCommandId,
                queuesByJunction.TryGetValue(junction.Id, out var junctionQueues)
                    ? junctionQueues
                    : Array.Empty<JunctionQueueResponse>());
        }).ToArray();
    }
}
