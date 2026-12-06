using FactoryTraffic.Domain.Commands;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.State;

namespace FactoryTraffic.Domain.Tests;

public sealed class JunctionStateMachineTests
{
    private readonly JunctionStateMachine _stateMachine = new();
    private readonly JunctionConfiguration _configuration = CreateConfiguration();

    [Fact]
    public void NewJunctionAcceptsIntentButWaitsForAllRedControllerConfirmationAndClearance()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var initial = new JunctionRuntimeState(_configuration);

        var requested = _stateMachine.ApplyCommand(
            initial,
            JunctionCommand.ManualGreenRequest("north-south"),
            now);

        Assert.Equal(SignalPhase.AllRed, requested.CurrentPhase);
        Assert.Equal("north-south", requested.PendingMovementGroupId);
        Assert.Equal(SignalColor.Red, requested.DesiredSignals.Signals["north"]);
        Assert.Null(requested.TransitionDeadlineAt);
        Assert.Equal(ControllerStatus.Pending, requested.ControllerStatus);
        Assert.False(requested.ActualSignals.IsKnown);

        var confirmedAllRed = _stateMachine.ReportControllerSignals(
            requested,
            SignalPlan.AllRed(_configuration.Directions),
            now);
        Assert.Equal(now.AddSeconds(2), confirmedAllRed.TransitionDeadlineAt);

        var stillAllRed = _stateMachine.AdvanceTransition(confirmedAllRed, now.AddSeconds(1));
        Assert.Same(confirmedAllRed, stillAllRed);

        var greenRequested = _stateMachine.AdvanceTransition(confirmedAllRed, now.AddSeconds(2));
        Assert.Equal(SignalPhase.Green, greenRequested.CurrentPhase);
        Assert.Equal(SignalColor.Green, greenRequested.DesiredSignals.Signals["north"]);
        Assert.Equal(SignalColor.Red, greenRequested.ActualSignals.Signals!.Signals["north"]);
        Assert.Equal(ControllerStatus.Pending, greenRequested.ControllerStatus);
    }

    [Fact]
    public void ChangingGroupsRequiresAcknowledgedYellowThenAllRedBeforeGreen()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var northSouthGreen = SignalPlan.ForMovementGroup(
            _configuration,
            "north-south",
            SignalColor.Green);
        var initial = new JunctionRuntimeState(
            _configuration,
            currentPhase: SignalPhase.Green,
            activeMovementGroupId: "north-south",
            desiredSignals: northSouthGreen,
            actualSignals: ActualSignalSnapshot.Known(northSouthGreen),
            controllerStatus: ControllerStatus.Online);

        var yellowRequested = _stateMachine.ApplyCommand(
            initial,
            JunctionCommand.ManualGreenRequest("east-west"),
            now);

        Assert.Equal(SignalPhase.Yellow, yellowRequested.CurrentPhase);
        Assert.Equal(SignalColor.Yellow, yellowRequested.DesiredSignals.Signals["north"]);
        Assert.Equal(SignalColor.Red, yellowRequested.DesiredSignals.Signals["east"]);
        Assert.Null(yellowRequested.TransitionDeadlineAt);
        Assert.Equal(SignalColor.Green, yellowRequested.ActualSignals.Signals!.Signals["north"]);
        Assert.Equal(ControllerStatus.Pending, yellowRequested.ControllerStatus);

        var yellowConfirmed = _stateMachine.ReportControllerSignals(
            yellowRequested,
            SignalPlan.ForMovementGroup(_configuration, "north-south", SignalColor.Yellow),
            now);
        Assert.Equal(now.AddSeconds(5), yellowConfirmed.TransitionDeadlineAt);
        Assert.Same(yellowConfirmed, _stateMachine.AdvanceTransition(yellowConfirmed, now.AddSeconds(4)));

        var allRedRequested = _stateMachine.AdvanceTransition(yellowConfirmed, now.AddSeconds(5));
        Assert.Equal(SignalPhase.AllRed, allRedRequested.CurrentPhase);
        Assert.All(allRedRequested.DesiredSignals.Signals.Values, color => Assert.Equal(SignalColor.Red, color));
        Assert.Null(allRedRequested.TransitionDeadlineAt);
        Assert.Equal(SignalColor.Yellow, allRedRequested.ActualSignals.Signals!.Signals["north"]);

        var allRedConfirmed = _stateMachine.ReportControllerSignals(
            allRedRequested,
            SignalPlan.AllRed(_configuration.Directions),
            now.AddSeconds(5));
        Assert.Equal(now.AddSeconds(7), allRedConfirmed.TransitionDeadlineAt);
        Assert.Same(allRedConfirmed, _stateMachine.AdvanceTransition(allRedConfirmed, now.AddSeconds(6)));

        var eastWestGreenRequested = _stateMachine.AdvanceTransition(allRedConfirmed, now.AddSeconds(7));
        Assert.Equal(SignalPhase.Green, eastWestGreenRequested.CurrentPhase);
        Assert.Equal(SignalColor.Red, eastWestGreenRequested.DesiredSignals.Signals["north"]);
        Assert.Equal(SignalColor.Green, eastWestGreenRequested.DesiredSignals.Signals["east"]);
        Assert.Equal(SignalColor.Red, eastWestGreenRequested.ActualSignals.Signals!.Signals["east"]);

        var eastWestConfirmed = _stateMachine.ReportControllerSignals(
            eastWestGreenRequested,
            SignalPlan.ForMovementGroup(_configuration, "east-west", SignalColor.Green),
            now.AddSeconds(7));
        Assert.Equal(ControllerStatus.Online, eastWestConfirmed.ControllerStatus);
        Assert.Equal(SignalColor.Red, eastWestConfirmed.ActualSignals.Signals!.Signals["north"]);
        Assert.Equal(SignalColor.Green, eastWestConfirmed.ActualSignals.Signals!.Signals["east"]);
    }

    [Fact]
    public void RetargetingDuringYellowDoesNotRestartItsClearanceTimer()
    {
        var now = DateTimeOffset.UtcNow;
        var current = CreateNorthSouthGreenState();
        var yellowRequested = _stateMachine.ApplyCommand(
            current,
            JunctionCommand.ManualGreenRequest("east-west"),
            now);
        var yellowConfirmed = _stateMachine.ReportControllerSignals(
            yellowRequested,
            SignalPlan.ForMovementGroup(_configuration, "north-south", SignalColor.Yellow),
            now);

        var retargeted = _stateMachine.ApplyCommand(
            yellowConfirmed,
            JunctionCommand.ManualGreenRequest("north-south"),
            now.AddSeconds(2));

        Assert.Equal(yellowConfirmed.TransitionDeadlineAt, retargeted.TransitionDeadlineAt);
        Assert.Equal("north-south", retargeted.PendingMovementGroupId);
        Assert.Equal(SignalPhase.Yellow, retargeted.CurrentPhase);
    }

    [Fact]
    public void ControllerDivergenceEntersDegradedFailSafeAndStopsAutomaticAdvancement()
    {
        var now = DateTimeOffset.UtcNow;
        var yellowRequested = _stateMachine.ApplyCommand(
            CreateNorthSouthGreenState(),
            JunctionCommand.ManualGreenRequest("east-west"),
            now);
        var conflictingReport = SignalPlan.ForMovementGroup(
            _configuration,
            "east-west",
            SignalColor.Green);

        var degraded = _stateMachine.ReportControllerSignals(yellowRequested, conflictingReport, now);

        Assert.Equal(JunctionMode.Degraded, degraded.Mode);
        Assert.Equal(ControllerStatus.Degraded, degraded.ControllerStatus);
        Assert.All(degraded.DesiredSignals.Signals.Values, color => Assert.Equal(SignalColor.Red, color));
        Assert.Equal(SignalColor.Green, degraded.ActualSignals.Signals!.Signals["east"]);
        Assert.Same(degraded, _stateMachine.AdvanceTransition(degraded, now.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => _stateMachine.ApplyCommand(
            degraded,
            JunctionCommand.ManualGreenRequest("north-south"),
            now));
    }

    [Fact]
    public void ReturnToAutomaticDoesNotBypassAnActiveClearance()
    {
        var now = DateTimeOffset.UtcNow;
        var yellowRequested = _stateMachine.ApplyCommand(
            CreateNorthSouthGreenState(),
            JunctionCommand.ManualGreenRequest("east-west"),
            now);
        var yellowConfirmed = _stateMachine.ReportControllerSignals(
            yellowRequested,
            SignalPlan.ForMovementGroup(_configuration, "north-south", SignalColor.Yellow),
            now);

        var automatic = _stateMachine.ApplyCommand(
            yellowConfirmed,
            JunctionCommand.ReturnToAutomatic(),
            now.AddSeconds(1));

        Assert.Equal(JunctionMode.Automatic, automatic.Mode);
        Assert.Equal(SignalPhase.Yellow, automatic.CurrentPhase);
        Assert.Equal(yellowConfirmed.TransitionDeadlineAt, automatic.TransitionDeadlineAt);
        Assert.Equal(yellowConfirmed.DesiredSignals.Signals, automatic.DesiredSignals.Signals);
    }

    [Fact]
    public void ManualCommandRejectsUnconfiguredMovementGroup()
    {
        Assert.Throws<ArgumentException>(() => _stateMachine.ApplyCommand(
            new JunctionRuntimeState(_configuration),
            JunctionCommand.ManualGreenRequest("loading-bay"),
            DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ManualOverrideExpiresAfterFiveMinutesWithoutChangingSignals()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var manual = _stateMachine.ApplyCommand(
            new JunctionRuntimeState(_configuration),
            JunctionCommand.ManualGreenRequest("north-south"),
            now);

        var expired = _stateMachine.AdvanceTransition(
            manual,
            now + JunctionStateMachine.ManualOverrideDuration);

        Assert.Equal(now.AddMinutes(5), manual.ManualOverrideExpiresAt);
        Assert.Equal(JunctionMode.Automatic, expired.Mode);
        Assert.Null(expired.ManualOverrideExpiresAt);
        Assert.Equal(manual.CurrentPhase, expired.CurrentPhase);
        Assert.Equal(manual.DesiredSignals.Signals, expired.DesiredSignals.Signals);
    }

    [Fact]
    public void EmergencyRequestOverridesManualModeAndClearsManualLeaseWhenEnded()
    {
        var now = DateTimeOffset.UtcNow;
        var manual = _stateMachine.ApplyCommand(
            new JunctionRuntimeState(_configuration),
            JunctionCommand.ManualGreenRequest("north-south"),
            now);

        var emergency = _stateMachine.RequestEmergencyMovementGroup(
            manual,
            "east-west",
            now.AddSeconds(1));
        var automatic = _stateMachine.EndEmergency(emergency, now.AddSeconds(2));

        Assert.Equal(JunctionMode.Emergency, emergency.Mode);
        Assert.Null(emergency.ManualOverrideExpiresAt);
        Assert.Equal("east-west", emergency.PendingMovementGroupId);
        Assert.Equal(JunctionMode.Automatic, automatic.Mode);
        Assert.Null(automatic.ManualOverrideExpiresAt);
        Assert.Equal("east-west", automatic.PendingMovementGroupId);
    }

    [Fact]
    public void ControllerFailureUsesAllRedDesiredStateAndUnknownActualState()
    {
        var failed = _stateMachine.ReportControllerFailure(
            CreateNorthSouthGreenState(),
            isOffline: true,
            DateTimeOffset.UtcNow);

        Assert.Equal(JunctionMode.Degraded, failed.Mode);
        Assert.Equal(ControllerStatus.Offline, failed.ControllerStatus);
        Assert.False(failed.ActualSignals.IsKnown);
        Assert.All(failed.DesiredSignals.Signals.Values, color => Assert.Equal(SignalColor.Red, color));
    }

    [Fact]
    public void RestartRecoveryRequiresConfirmedAllRedBeforeStartingClearance()
    {
        var now = DateTimeOffset.UtcNow;
        var green = CreateNorthSouthGreenState();

        var recovered = _stateMachine.RecoverAfterRestart(green, now);
        var acknowledged = _stateMachine.ReportControllerSignals(
            recovered,
            SignalPlan.AllRed(_configuration.Directions),
            now.AddSeconds(1));

        Assert.Equal(SignalPhase.AllRed, recovered.CurrentPhase);
        Assert.Equal("north-south", recovered.PendingMovementGroupId);
        Assert.Equal(SignalPlan.AllRed(_configuration.Directions).Signals, recovered.DesiredSignals.Signals);
        Assert.False(recovered.ActualSignals.IsKnown);
        Assert.Equal(ControllerStatus.Pending, recovered.ControllerStatus);
        Assert.Null(recovered.TransitionDeadlineAt);
        Assert.Equal(now.AddSeconds(3), acknowledged.TransitionDeadlineAt);
    }

    [Fact]
    public void RestartRecoveryExpiresAnElapsedManualLease()
    {
        var now = DateTimeOffset.UtcNow;
        var manual = _stateMachine.ApplyCommand(
            new JunctionRuntimeState(_configuration),
            JunctionCommand.ManualGreenRequest("north-south"),
            now);

        var recovered = _stateMachine.RecoverAfterRestart(
            manual,
            manual.ManualOverrideExpiresAt!.Value.AddSeconds(1));

        Assert.Equal(JunctionMode.Automatic, recovered.Mode);
        Assert.Null(recovered.ManualOverrideExpiresAt);
        Assert.Equal(SignalPhase.AllRed, recovered.CurrentPhase);
        Assert.False(recovered.ActualSignals.IsKnown);
    }

    private JunctionRuntimeState CreateNorthSouthGreenState()
    {
        var greenSignals = SignalPlan.ForMovementGroup(
            _configuration,
            "north-south",
            SignalColor.Green);
        return new JunctionRuntimeState(
            _configuration,
            currentPhase: SignalPhase.Green,
            activeMovementGroupId: "north-south",
            desiredSignals: greenSignals,
            actualSignals: ActualSignalSnapshot.Known(greenSignals),
            controllerStatus: ControllerStatus.Online);
    }

    private static JunctionConfiguration CreateConfiguration() => new(
        "junction-a",
        "Junction A",
        ["north", "south", "east", "west"],
        [
            new MovementGroup("north-south", "North/South", ["north", "south"], ["east-west"]),
            new MovementGroup("east-west", "East/West", ["east", "west"], ["north-south"])
        ]);
}
