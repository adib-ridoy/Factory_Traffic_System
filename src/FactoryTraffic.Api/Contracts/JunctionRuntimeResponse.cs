using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Api.Contracts;

/// <summary>Reports a junction's requested and observed signal state.</summary>
public sealed record JunctionRuntimeResponse(
    string JunctionId,
    JunctionMode Mode,
    SignalPhase CurrentPhase,
    string? ActiveMovementGroupId,
    string? PendingMovementGroupId,
    IReadOnlyDictionary<string, SignalColor> DesiredSignals,
    IReadOnlyDictionary<string, SignalColor>? ActualSignals,
    ControllerStatus ControllerStatus,
    DateTimeOffset? TransitionDeadlineAt,
    DateTimeOffset? ManualOverrideExpiresAt,
    Guid? PendingControllerCommandId);
