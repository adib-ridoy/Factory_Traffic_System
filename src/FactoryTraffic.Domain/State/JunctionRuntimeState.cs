using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Domain.State;

public sealed class JunctionRuntimeState
{
    public JunctionRuntimeState(
        JunctionConfiguration configuration,
        JunctionMode mode = JunctionMode.Automatic,
        SignalPhase currentPhase = SignalPhase.AllRed,
        string? activeMovementGroupId = null,
        SignalPlan? desiredSignals = null,
        ActualSignalSnapshot? actualSignals = null,
        ControllerStatus controllerStatus = ControllerStatus.Unknown,
        DateTimeOffset? transitionDeadlineAt = null,
        DateTimeOffset? updatedAt = null,
        string? pendingMovementGroupId = null,
        DateTimeOffset? manualOverrideExpiresAt = null,
        Guid? pendingControllerCommandId = null)
    {
        Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (!Enum.IsDefined(currentPhase))
        {
            throw new ArgumentOutOfRangeException(nameof(currentPhase));
        }

        if (!Enum.IsDefined(controllerStatus))
        {
            throw new ArgumentOutOfRangeException(nameof(controllerStatus));
        }

        if (activeMovementGroupId is not null &&
            !configuration.MovementGroups.Any(group =>
                string.Equals(group.Id, activeMovementGroupId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                $"Movement group '{activeMovementGroupId}' is not configured for junction '{configuration.Id}'.",
                nameof(activeMovementGroupId));
        }

        if (pendingMovementGroupId is not null &&
            !configuration.MovementGroups.Any(group =>
                string.Equals(group.Id, pendingMovementGroupId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                $"Movement group '{pendingMovementGroupId}' is not configured for junction '{configuration.Id}'.",
                nameof(pendingMovementGroupId));
        }

        if ((currentPhase is SignalPhase.Green or SignalPhase.Yellow) && activeMovementGroupId is null)
        {
            throw new ArgumentException("Green and yellow phases must identify their active movement group.", nameof(activeMovementGroupId));
        }

        if (currentPhase == SignalPhase.Yellow && pendingMovementGroupId is null)
        {
            throw new ArgumentException("A yellow phase must identify the movement group requested next.", nameof(pendingMovementGroupId));
        }

        Mode = mode;
        CurrentPhase = currentPhase;
        ActiveMovementGroupId = activeMovementGroupId;
        DesiredSignals = desiredSignals ?? SignalPlan.AllRed(configuration.Directions);
        if (!DesiredSignals.MatchesDirections(configuration.Directions))
        {
            throw new ArgumentException("Desired signals must specify every configured direction exactly once.", nameof(desiredSignals));
        }

        var expectedSignals = currentPhase switch
        {
            SignalPhase.Green => SignalPlan.ForMovementGroup(
                configuration,
                activeMovementGroupId!,
                SignalColor.Green),
            SignalPhase.Yellow => SignalPlan.ForMovementGroup(
                configuration,
                activeMovementGroupId!,
                SignalColor.Yellow),
            SignalPhase.AllRed => SignalPlan.AllRed(configuration.Directions),
            _ => throw new ArgumentOutOfRangeException(nameof(currentPhase))
        };
        if (!SignalPlansMatch(DesiredSignals, expectedSignals))
        {
            throw new ArgumentException(
                "Desired signals must match the configured movement group and current phase.",
                nameof(desiredSignals));
        }

        ActualSignals = actualSignals ?? ActualSignalSnapshot.Unknown;
        if (ActualSignals.IsKnown &&
            (ActualSignals.Signals is null || !ActualSignals.Signals.MatchesDirections(configuration.Directions)))
        {
            throw new ArgumentException("Known actual signals must specify every configured direction exactly once.", nameof(actualSignals));
        }

        ControllerStatus = controllerStatus;
        TransitionDeadlineAt = transitionDeadlineAt;
        UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow;
        PendingMovementGroupId = pendingMovementGroupId;
        if (manualOverrideExpiresAt is not null && mode != JunctionMode.Manual)
        {
            throw new ArgumentException("Only a manual junction mode can have a manual override expiry.", nameof(manualOverrideExpiresAt));
        }

        ManualOverrideExpiresAt = manualOverrideExpiresAt;
        PendingControllerCommandId = pendingControllerCommandId;
    }

    public JunctionConfiguration Configuration { get; }
    public string JunctionId => Configuration.Id;
    public JunctionMode Mode { get; }
    public SignalPhase CurrentPhase { get; }
    public string? ActiveMovementGroupId { get; }
    public SignalPlan DesiredSignals { get; }
    public ActualSignalSnapshot ActualSignals { get; }
    public ControllerStatus ControllerStatus { get; }
    public DateTimeOffset? TransitionDeadlineAt { get; }
    public DateTimeOffset UpdatedAt { get; }
    public string? PendingMovementGroupId { get; }
    public DateTimeOffset? ManualOverrideExpiresAt { get; }
    public Guid? PendingControllerCommandId { get; }

    public JunctionRuntimeState WithPendingControllerCommandId(Guid? commandId) =>
        new(
            Configuration,
            Mode,
            CurrentPhase,
            ActiveMovementGroupId,
            DesiredSignals,
            ActualSignals,
            ControllerStatus,
            TransitionDeadlineAt,
            UpdatedAt,
            PendingMovementGroupId,
            ManualOverrideExpiresAt,
            commandId);

    private static bool SignalPlansMatch(SignalPlan left, SignalPlan right) =>
        left.Signals.Count == right.Signals.Count &&
        left.Signals.All(signal =>
            right.Signals.TryGetValue(signal.Key, out var color) && color == signal.Value);
}
