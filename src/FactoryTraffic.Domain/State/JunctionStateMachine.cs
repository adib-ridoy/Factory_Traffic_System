using FactoryTraffic.Domain.Commands;
using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Domain.State;

public sealed class JunctionStateMachine
{
    private static readonly TimeSpan YellowClearance = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AllRedClearance = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ManualOverrideDuration = TimeSpan.FromMinutes(5);

    public JunctionRuntimeState ApplyCommand(
        JunctionRuntimeState state,
        JunctionCommand command,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(command);

        return command.Type switch
        {
            JunctionCommandType.ManualGreenRequest => ApplyManualGreenRequest(state, command, now),
            JunctionCommandType.ReturnToAutomatic => ReturnToAutomatic(state, now),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command.Type, "Unsupported junction command.")
        };
    }

    public JunctionRuntimeState RequestScheduledMovementGroup(
        JunctionRuntimeState state,
        string movementGroupId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(movementGroupId);
        if (state.Mode != JunctionMode.Automatic)
        {
            throw new InvalidOperationException("Scheduled movement requests require automatic mode.");
        }

        return ApplyMovementGroupRequest(
            state,
            movementGroupId,
            JunctionMode.Automatic,
            now);
    }

    public JunctionRuntimeState RequestEmergencyMovementGroup(
        JunctionRuntimeState state,
        string movementGroupId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(movementGroupId);
        if (state.Mode == JunctionMode.Degraded)
        {
            throw new InvalidOperationException("Emergency movement requests cannot clear a degraded junction.");
        }

        return ApplyMovementGroupRequest(
            state,
            movementGroupId,
            JunctionMode.Emergency,
            now);
    }

    public JunctionRuntimeState EndEmergency(JunctionRuntimeState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Mode != JunctionMode.Emergency)
        {
            return state;
        }

        return Copy(
            state,
            mode: JunctionMode.Automatic,
            phase: state.CurrentPhase,
            activeGroupId: state.ActiveMovementGroupId,
            desiredSignals: state.DesiredSignals,
            actualSignals: state.ActualSignals,
            controllerStatus: state.ControllerStatus,
            transitionDeadlineAt: state.TransitionDeadlineAt,
            pendingGroupId: state.PendingMovementGroupId,
            updatedAt: now);
    }

    public JunctionRuntimeState RecoverAfterRestart(
        JunctionRuntimeState state,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);

        var mode = state.Mode == JunctionMode.Manual &&
            state.ManualOverrideExpiresAt is { } expiry &&
            now >= expiry
                ? JunctionMode.Automatic
                : state.Mode;
        var pendingGroupId = mode == JunctionMode.Degraded
            ? null
            : state.CurrentPhase == SignalPhase.Green
                ? state.PendingMovementGroupId ?? state.ActiveMovementGroupId
                : state.PendingMovementGroupId;

        return new JunctionRuntimeState(
            state.Configuration,
            mode,
            SignalPhase.AllRed,
            activeMovementGroupId: null,
            desiredSignals: SignalPlan.AllRed(state.Configuration.Directions),
            actualSignals: ActualSignalSnapshot.Unknown,
            controllerStatus: ControllerStatus.Pending,
            transitionDeadlineAt: null,
            updatedAt: now,
            pendingMovementGroupId: pendingGroupId,
            manualOverrideExpiresAt: mode == JunctionMode.Manual
                ? state.ManualOverrideExpiresAt
                : null);
    }

    public JunctionRuntimeState ReportControllerFailure(
        JunctionRuntimeState state,
        bool isOffline,
        DateTimeOffset reportedAt)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Copy(
            state,
            mode: JunctionMode.Degraded,
            phase: SignalPhase.AllRed,
            activeGroupId: null,
            desiredSignals: SignalPlan.AllRed(state.Configuration.Directions),
            actualSignals: ActualSignalSnapshot.Unknown,
            controllerStatus: isOffline ? ControllerStatus.Offline : ControllerStatus.Degraded,
            transitionDeadlineAt: null,
            pendingGroupId: null,
            updatedAt: reportedAt);
    }

    public JunctionRuntimeState ReportControllerSignals(
        JunctionRuntimeState state,
        SignalPlan actualSignals,
        DateTimeOffset reportedAt)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(actualSignals);
        if (!actualSignals.MatchesDirections(state.Configuration.Directions))
        {
            throw new ArgumentException("Controller signals must specify every configured direction exactly once.", nameof(actualSignals));
        }

        var actualSnapshot = ActualSignalSnapshot.Known(actualSignals);
        if (state.Mode == JunctionMode.Degraded)
        {
            var safeSignals = SignalPlan.AllRed(state.Configuration.Directions);
            return Copy(
                state,
                mode: JunctionMode.Degraded,
                phase: SignalPhase.AllRed,
                activeGroupId: null,
                desiredSignals: safeSignals,
                actualSignals: actualSnapshot,
                controllerStatus: SignalPlansMatch(safeSignals, actualSignals)
                    ? ControllerStatus.Online
                    : ControllerStatus.Degraded,
                transitionDeadlineAt: null,
                pendingGroupId: null,
                updatedAt: reportedAt);
        }

        if (!SignalPlansMatch(state.DesiredSignals, actualSignals))
        {
            return Copy(
                state,
                mode: JunctionMode.Degraded,
                phase: SignalPhase.AllRed,
                activeGroupId: null,
                desiredSignals: SignalPlan.AllRed(state.Configuration.Directions),
                actualSignals: actualSnapshot,
                controllerStatus: ControllerStatus.Degraded,
                transitionDeadlineAt: null,
                pendingGroupId: null,
                updatedAt: reportedAt);
        }

        var deadline = state.TransitionDeadlineAt;
        if (state.ControllerStatus != ControllerStatus.Online)
        {
            deadline = state.CurrentPhase switch
            {
                SignalPhase.Yellow => reportedAt + YellowClearance,
                SignalPhase.AllRed when state.PendingMovementGroupId is not null =>
                    reportedAt + AllRedClearance,
                _ => deadline
            };
        }

        return Copy(
            state,
            mode: state.Mode,
            phase: state.CurrentPhase,
            activeGroupId: state.ActiveMovementGroupId,
            desiredSignals: state.DesiredSignals,
            actualSignals: actualSnapshot,
            controllerStatus: ControllerStatus.Online,
            transitionDeadlineAt: deadline,
            pendingGroupId: state.PendingMovementGroupId,
            updatedAt: reportedAt);
    }

    public JunctionRuntimeState AdvanceTransition(JunctionRuntimeState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.Mode == JunctionMode.Manual &&
            state.ManualOverrideExpiresAt is { } manualExpiry &&
            now >= manualExpiry)
        {
            state = Copy(
                state,
                mode: JunctionMode.Automatic,
                phase: state.CurrentPhase,
                activeGroupId: state.ActiveMovementGroupId,
                desiredSignals: state.DesiredSignals,
                actualSignals: state.ActualSignals,
                controllerStatus: state.ControllerStatus,
                transitionDeadlineAt: state.TransitionDeadlineAt,
                pendingGroupId: state.PendingMovementGroupId,
                updatedAt: now);
        }

        if (state.Mode == JunctionMode.Degraded ||
            state.TransitionDeadlineAt is not { } deadline ||
            now < deadline)
        {
            return state;
        }

        if (state.CurrentPhase == SignalPhase.Yellow)
        {
            return Copy(
                state,
                mode: state.Mode,
                phase: SignalPhase.AllRed,
                activeGroupId: null,
                desiredSignals: SignalPlan.AllRed(state.Configuration.Directions),
                actualSignals: state.ActualSignals,
                controllerStatus: ControllerStatus.Pending,
                transitionDeadlineAt: null,
                pendingGroupId: state.PendingMovementGroupId,
                updatedAt: now);
        }

        if (state.CurrentPhase == SignalPhase.AllRed && state.PendingMovementGroupId is { } targetGroupId)
        {
            return Copy(
                state,
                mode: state.Mode,
                phase: SignalPhase.Green,
                activeGroupId: targetGroupId,
                desiredSignals: SignalPlan.ForMovementGroup(state.Configuration, targetGroupId, SignalColor.Green),
                actualSignals: state.ActualSignals,
                controllerStatus: ControllerStatus.Pending,
                transitionDeadlineAt: null,
                pendingGroupId: null,
                updatedAt: now);
        }

        return Copy(
            state,
            mode: state.Mode,
            phase: state.CurrentPhase,
            activeGroupId: state.ActiveMovementGroupId,
            desiredSignals: state.DesiredSignals,
            actualSignals: state.ActualSignals,
            controllerStatus: state.ControllerStatus,
            transitionDeadlineAt: null,
            pendingGroupId: null,
            updatedAt: now);
    }

    private static JunctionRuntimeState ApplyManualGreenRequest(
        JunctionRuntimeState state,
        JunctionCommand command,
        DateTimeOffset now)
    {
        if (state.Mode is JunctionMode.Degraded or JunctionMode.Emergency)
        {
            throw new InvalidOperationException($"Manual commands are not accepted while the junction is {state.Mode}.");
        }

        var targetGroupId = command.MovementGroupId
            ?? throw new ArgumentException("A manual green request must specify a movement group.", nameof(command));
        return ApplyMovementGroupRequest(state, targetGroupId, JunctionMode.Manual, now);
    }

    private static JunctionRuntimeState ApplyMovementGroupRequest(
        JunctionRuntimeState state,
        string targetGroupId,
        JunctionMode requestedMode,
        DateTimeOffset now)
    {
        var targetGroup = state.Configuration.MovementGroups.SingleOrDefault(group =>
            string.Equals(group.Id, targetGroupId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException(
                $"Movement group '{targetGroupId}' is not configured for junction '{state.JunctionId}'.",
                nameof(targetGroupId));

        if (state.CurrentPhase == SignalPhase.Green &&
            string.Equals(state.ActiveMovementGroupId, targetGroup.Id, StringComparison.OrdinalIgnoreCase))
        {
            return Copy(
                state,
                mode: requestedMode,
                phase: state.CurrentPhase,
                activeGroupId: state.ActiveMovementGroupId,
                desiredSignals: state.DesiredSignals,
                actualSignals: state.ActualSignals,
                controllerStatus: state.ControllerStatus,
                transitionDeadlineAt: state.TransitionDeadlineAt,
                pendingGroupId: null,
                updatedAt: now,
                manualOverrideExpiresAt: requestedMode == JunctionMode.Manual
                    ? now + ManualOverrideDuration
                    : null);
        }

        if (state.CurrentPhase == SignalPhase.Green)
        {
            var activeGroupId = state.ActiveMovementGroupId
                ?? throw new InvalidOperationException("A green phase must have an active movement group.");
            return Copy(
                state,
                mode: requestedMode,
                phase: SignalPhase.Yellow,
                activeGroupId: activeGroupId,
                desiredSignals: SignalPlan.ForMovementGroup(state.Configuration, activeGroupId, SignalColor.Yellow),
                actualSignals: state.ActualSignals,
                controllerStatus: ControllerStatus.Pending,
                transitionDeadlineAt: null,
                pendingGroupId: targetGroup.Id,
                updatedAt: now,
                manualOverrideExpiresAt: requestedMode == JunctionMode.Manual
                    ? now + ManualOverrideDuration
                    : null);
        }

        if (state.CurrentPhase == SignalPhase.Yellow)
        {
            return Copy(
                state,
                mode: requestedMode,
                phase: state.CurrentPhase,
                activeGroupId: state.ActiveMovementGroupId,
                desiredSignals: state.DesiredSignals,
                actualSignals: state.ActualSignals,
                controllerStatus: state.ControllerStatus,
                transitionDeadlineAt: state.TransitionDeadlineAt,
                pendingGroupId: targetGroup.Id,
                updatedAt: now,
                manualOverrideExpiresAt: requestedMode == JunctionMode.Manual
                    ? now + ManualOverrideDuration
                    : null);
        }

        var allRedPlan = SignalPlan.AllRed(state.Configuration.Directions);
        var allRedAlreadyConfirmed = state.ActualSignals.IsKnown &&
            state.ActualSignals.Signals is not null &&
            SignalPlansMatch(allRedPlan, state.ActualSignals.Signals);
        return Copy(
            state,
            mode: requestedMode,
            phase: SignalPhase.AllRed,
            activeGroupId: state.ActiveMovementGroupId,
            desiredSignals: allRedPlan,
            actualSignals: state.ActualSignals,
            controllerStatus: allRedAlreadyConfirmed ? ControllerStatus.Online : ControllerStatus.Pending,
            transitionDeadlineAt: state.TransitionDeadlineAt ??
                (allRedAlreadyConfirmed ? now + AllRedClearance : null),
            pendingGroupId: targetGroup.Id,
            updatedAt: now,
            manualOverrideExpiresAt: requestedMode == JunctionMode.Manual
                ? now + ManualOverrideDuration
                : null);
    }

    private static JunctionRuntimeState ReturnToAutomatic(JunctionRuntimeState state, DateTimeOffset now)
    {
        if (state.Mode is JunctionMode.Degraded or JunctionMode.Emergency)
        {
            throw new InvalidOperationException($"Automatic mode cannot be requested while the junction is {state.Mode}.");
        }

        return state.Mode == JunctionMode.Automatic
            ? state
            : Copy(
                state,
                mode: JunctionMode.Automatic,
                phase: state.CurrentPhase,
                activeGroupId: state.ActiveMovementGroupId,
                desiredSignals: state.DesiredSignals,
                actualSignals: state.ActualSignals,
                controllerStatus: state.ControllerStatus,
                transitionDeadlineAt: state.TransitionDeadlineAt,
                pendingGroupId: state.PendingMovementGroupId,
                updatedAt: now);
    }

    private static bool SignalPlansMatch(SignalPlan left, SignalPlan right) =>
        left.Signals.Count == right.Signals.Count &&
        left.Signals.All(signal =>
            right.Signals.TryGetValue(signal.Key, out var color) && color == signal.Value);

    private static JunctionRuntimeState Copy(
        JunctionRuntimeState state,
        JunctionMode mode,
        SignalPhase phase,
        string? activeGroupId,
        SignalPlan desiredSignals,
        ActualSignalSnapshot actualSignals,
        ControllerStatus controllerStatus,
        DateTimeOffset? transitionDeadlineAt,
        string? pendingGroupId,
        DateTimeOffset updatedAt,
        DateTimeOffset? manualOverrideExpiresAt = null) =>
        new(
            state.Configuration,
            mode,
            phase,
            activeGroupId,
            desiredSignals,
            actualSignals,
            controllerStatus,
            transitionDeadlineAt,
            updatedAt,
            pendingGroupId,
            mode == JunctionMode.Manual
                ? manualOverrideExpiresAt ?? state.ManualOverrideExpiresAt
                : null,
            state.PendingControllerCommandId);
}
