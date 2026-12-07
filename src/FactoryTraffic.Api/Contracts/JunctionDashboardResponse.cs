using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Api.Contracts;

/// <summary>Combines junction configuration, runtime state, and non-empty queues for the operator console.</summary>
public sealed record JunctionDashboardResponse(
    string JunctionId,
    string Name,
    IReadOnlyList<string> Directions,
    IReadOnlyList<MovementGroupSummaryResponse> MovementGroups,
    JunctionMode Mode,
    SignalPhase CurrentPhase,
    string? ActiveMovementGroupId,
    string? PendingMovementGroupId,
    IReadOnlyDictionary<string, SignalColor> DesiredSignals,
    IReadOnlyDictionary<string, SignalColor>? ActualSignals,
    ControllerStatus ControllerStatus,
    DateTimeOffset? TransitionDeadlineAt,
    DateTimeOffset? ManualOverrideExpiresAt,
    Guid? PendingControllerCommandId,
    IReadOnlyList<JunctionQueueResponse> Queues);

/// <summary>Summarizes a configured movement group and its participating directions.</summary>
public sealed record MovementGroupSummaryResponse(
    string Id,
    string Name,
    IReadOnlyList<string> Directions);

/// <summary>Reports a positive vehicle queue for one direction and vehicle type.</summary>
public sealed record JunctionQueueResponse(
    string Direction,
    string VehicleType,
    int QueueCount,
    DateTimeOffset UpdatedAt);
