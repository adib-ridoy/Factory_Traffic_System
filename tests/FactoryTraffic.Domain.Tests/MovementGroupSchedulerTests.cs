using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.Scheduling;
using FactoryTraffic.Domain.State;

namespace FactoryTraffic.Domain.Tests;

public sealed class MovementGroupSchedulerTests
{
    private readonly MovementGroupScheduler _scheduler = new();
    private readonly JunctionConfiguration _configuration = new(
        "junction-a",
        "Junction A",
        ["north", "south", "east", "west"],
        [
            new MovementGroup("north-south", "North/South", ["north", "south"], ["east-west"]),
            new MovementGroup("east-west", "East/West", ["east", "west"], ["north-south"])
        ]);

    [Fact]
    public void LargerQueueWinsWhenPriorityAndWaitAreEqual()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("north-south", 8, now.AddSeconds(-10)),
            new MovementGroupDemand("east-west", 4, now.AddSeconds(-10))
        };

        var selected = _scheduler.SelectNextMovementGroup(_configuration, demands, now);

        Assert.Equal("north-south", selected);
    }

    [Fact]
    public void HigherVehiclePriorityWinsWhenQueueAndWaitAreEqual()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("north-south", 3, VehicleType.Forklift, now.AddSeconds(-10)),
            new MovementGroupDemand("east-west", 3, VehicleType.Truck, now.AddSeconds(-10))
        };

        var selected = _scheduler.SelectNextMovementGroup(_configuration, demands, now);

        Assert.Equal("east-west", selected);
    }

    [Fact]
    public void LongerWaitIncreasesScoreAndBreaksAnOtherwiseEqualScoreTie()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("north-south", 22, now.AddSeconds(-5)),
            new MovementGroupDemand("east-west", 11, VehicleType.Truck, now.AddSeconds(-55))
        };

        var selected = _scheduler.SelectNextMovementGroup(_configuration, demands, now);

        Assert.Equal("east-west", selected);
    }

    [Fact]
    public void WaitingAtLeastSixtySecondsGetsStarvationBonusOverLargerNonStarvedQueue()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("north-south", 1, now.AddSeconds(-60)),
            new MovementGroupDemand("east-west", 20, now.AddSeconds(-59))
        };

        var selected = _scheduler.SelectNextMovementGroup(_configuration, demands, now);

        Assert.Equal("north-south", selected);
    }

    [Fact]
    public void EmergencyDemandPreemptsStarvedNonEmergencyDemand()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("north-south", 1, VehicleType.Emergency, now.AddSeconds(-1)),
            new MovementGroupDemand("east-west", 20, VehicleType.Truck, now.AddSeconds(-120))
        };

        var selected = _scheduler.SelectNextMovementGroup(_configuration, demands, now);

        Assert.Equal("north-south", selected);
    }

    [Fact]
    public void EmergencyPreemptionStillUsesYellowAndAllRedClearance()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("north-south", 1, now.AddSeconds(-1)),
            new MovementGroupDemand("east-west", 1, VehicleType.Emergency, now)
        };
        var selected = _scheduler.SelectNextMovementGroup(_configuration, demands, now);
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
        var stateMachine = new JunctionStateMachine();

        var yellowRequested = stateMachine.RequestScheduledMovementGroup(initial, selected!, now);

        Assert.Equal(SignalPhase.Yellow, yellowRequested.CurrentPhase);
        Assert.Equal("east-west", yellowRequested.PendingMovementGroupId);
        Assert.Null(yellowRequested.TransitionDeadlineAt);
        Assert.Equal(JunctionMode.Automatic, yellowRequested.Mode);

        var yellowConfirmed = stateMachine.ReportControllerSignals(
            yellowRequested,
            SignalPlan.ForMovementGroup(_configuration, "north-south", SignalColor.Yellow),
            now);
        var allRedRequested = stateMachine.AdvanceTransition(
            yellowConfirmed,
            now.AddSeconds(5));
        Assert.Equal(SignalPhase.AllRed, allRedRequested.CurrentPhase);
        Assert.Equal("east-west", allRedRequested.PendingMovementGroupId);

        var allRedConfirmed = stateMachine.ReportControllerSignals(
            allRedRequested,
            SignalPlan.AllRed(_configuration.Directions),
            now.AddSeconds(5));
        var greenRequested = stateMachine.AdvanceTransition(
            allRedConfirmed,
            now.AddSeconds(7));

        Assert.Equal(SignalPhase.Green, greenRequested.CurrentPhase);
        Assert.Equal("east-west", greenRequested.ActiveMovementGroupId);
        Assert.Equal(SignalColor.Green, greenRequested.DesiredSignals.Signals["east"]);
    }

    [Fact]
    public void ExactScoreAndWaitTieUsesConfiguredDirectionOrder()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("east-west", 3, now.AddSeconds(-10)),
            new MovementGroupDemand("north-south", 3, now.AddSeconds(-10))
        };

        var selected = _scheduler.SelectNextMovementGroup(_configuration, demands, now);

        Assert.Equal("north-south", selected);
    }

    [Fact]
    public void EmptyDemandsDoNotProduceAScheduledMovementGroup()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        var selected = _scheduler.SelectNextMovementGroup(
            _configuration,
            [new MovementGroupDemand("north-south", 0, now)],
            now);

        Assert.Null(selected);
    }
}
