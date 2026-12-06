using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.State;
using FactoryTraffic.Domain.Telemetry;

namespace FactoryTraffic.Domain.Tests;

public sealed class JunctionDomainModelTests
{
    [Fact]
    public void ConfigurationSupportsCustomJunctionDirectionsAndMovementGroups()
    {
        var configuration = new JunctionConfiguration(
            "junction-b",
            "Junction B",
            ["loading-bay", "assembly", "warehouse", "dispatch"],
            [
                new MovementGroup("bay-to-assembly", "Bay to assembly", ["loading-bay", "assembly"], ["warehouse-to-dispatch"]),
                new MovementGroup("warehouse-to-dispatch", "Warehouse to dispatch", ["warehouse", "dispatch"], ["bay-to-assembly"])
            ]);

        Assert.Equal("junction-b", configuration.Id);
        Assert.Contains("loading-bay", configuration.Directions);
        Assert.Equal(2, configuration.MovementGroups.Count);
    }

    [Fact]
    public void ConfigurationRejectsMovementGroupsWithUnknownDirections()
    {
        Assert.Throws<ArgumentException>(() => new JunctionConfiguration(
            "junction-a",
            "Junction A",
            ["north", "south"],
            [new MovementGroup("north-south", "North/South", ["north", "east"])]));
    }

    [Fact]
    public void ConfigurationRequiresSymmetricMovementConflicts()
    {
        Assert.Throws<ArgumentException>(() => new JunctionConfiguration(
            "junction-a",
            "Junction A",
            ["north", "south", "east", "west"],
            [
                new MovementGroup("north-south", "North/South", ["north", "south"], ["east-west"]),
                new MovementGroup("east-west", "East/West", ["east", "west"])
            ]));
    }

    [Fact]
    public void NewRuntimeStateStartsWithDesiredAllRedAndExplicitlyUnknownActualSignals()
    {
        var configuration = CreateFourWayConfiguration();

        var state = new JunctionRuntimeState(configuration);

        Assert.Equal(JunctionMode.Automatic, state.Mode);
        Assert.Equal(SignalPhase.AllRed, state.CurrentPhase);
        Assert.All(state.DesiredSignals.Signals.Values, color => Assert.Equal(SignalColor.Red, color));
        Assert.False(state.ActualSignals.IsKnown);
        Assert.Null(state.ActualSignals.Signals);
        Assert.Equal(ControllerStatus.Unknown, state.ControllerStatus);
        Assert.Null(state.TransitionDeadlineAt);
    }

    [Fact]
    public void RuntimeStateRejectsSignalsMissingConfiguredDirections()
    {
        var configuration = CreateFourWayConfiguration();
        var partialSignals = new SignalPlan(
        [
            new("north", SignalColor.Red),
            new("south", SignalColor.Red)
        ]);

        Assert.Throws<ArgumentException>(() => new JunctionRuntimeState(
            configuration,
            desiredSignals: partialSignals));
    }

    [Fact]
    public void RuntimeStateRejectsConflictingGreenMovementGroups()
    {
        var configuration = CreateFourWayConfiguration();
        var conflictingSignals = new SignalPlan(
        [
            new("north", SignalColor.Green),
            new("south", SignalColor.Green),
            new("east", SignalColor.Green),
            new("west", SignalColor.Green)
        ]);

        Assert.Throws<ArgumentException>(() => new JunctionRuntimeState(
            configuration,
            currentPhase: SignalPhase.Green,
            activeMovementGroupId: "north-south",
            desiredSignals: conflictingSignals));
    }

    [Fact]
    public void RuntimeStateKeepsDesiredAndActualSignalsSeparate()
    {
        var configuration = CreateFourWayConfiguration();
        var actual = SignalPlan.AllRed(configuration.Directions);
        var desired = new SignalPlan(
        [
            new("north", SignalColor.Green),
            new("south", SignalColor.Green),
            new("east", SignalColor.Red),
            new("west", SignalColor.Red)
        ]);

        var state = new JunctionRuntimeState(
            configuration,
            currentPhase: SignalPhase.Green,
            activeMovementGroupId: "north-south",
            desiredSignals: desired,
            actualSignals: ActualSignalSnapshot.Known(actual),
            controllerStatus: ControllerStatus.Online,
            transitionDeadlineAt: DateTimeOffset.UtcNow.AddSeconds(10));

        Assert.Equal(SignalColor.Green, state.DesiredSignals.Signals["north"]);
        Assert.Equal(SignalColor.Red, state.ActualSignals.Signals!.Signals["north"]);
        Assert.True(state.ActualSignals.IsKnown);
        Assert.NotNull(state.TransitionDeadlineAt);
    }

    [Fact]
    public void VehicleQueueRejectsNegativeCount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VehicleQueue(
            "junction-a",
            "north",
            VehicleType.Truck,
            -1,
            DateTimeOffset.UtcNow));
    }

    [Fact]
    public void TelemetryEventCarriesTypedEventAndRejectsNegativeSequence()
    {
        var eventTime = DateTimeOffset.UtcNow;
        var telemetryEvent = new VehicleTelemetryEvent(
            "event-1",
            "junction-b",
            "vehicle-42",
            VehicleType.Emergency,
            "loading-bay",
            TelemetryEventType.VehicleArrived,
            1,
            eventTime);

        Assert.Equal(TelemetryEventType.VehicleArrived, telemetryEvent.EventType);
        Assert.Equal(VehicleType.Emergency, telemetryEvent.VehicleType);
        Assert.Equal("loading-bay", telemetryEvent.Direction);
        Assert.Throws<ArgumentOutOfRangeException>(() => new VehicleTelemetryEvent(
            "event-2",
            "junction-b",
            "vehicle-42",
            VehicleType.Emergency,
            "loading-bay",
            TelemetryEventType.VehicleCleared,
            0,
            eventTime));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VehicleTelemetryEvent(
            "event-3",
            "junction-b",
            "vehicle-42",
            VehicleType.Emergency,
            "loading-bay",
            TelemetryEventType.VehicleCleared,
            -1,
            eventTime));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VehicleTelemetryEvent(
            "event-4",
            "junction-b",
            "vehicle-42",
            VehicleType.Emergency,
            "loading-bay",
            TelemetryEventType.VehicleCleared,
            1,
            default));
    }

    private static JunctionConfiguration CreateFourWayConfiguration() => new(
        "junction-a",
        "Junction A",
        ["north", "south", "east", "west"],
        [
            new MovementGroup("north-south", "North/South", ["north", "south"], ["east-west"]),
            new MovementGroup("east-west", "East/West", ["east", "west"], ["north-south"])
        ]);
}
