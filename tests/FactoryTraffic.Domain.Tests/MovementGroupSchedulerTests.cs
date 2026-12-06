using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Scheduling;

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
    public void EqualDemandAndWaitSelectsFirstConfiguredMovementGroup()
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
    public void WaitingAtLeastSixtySecondsTakesPriorityOverLargerQueue()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var demands = new[]
        {
            new MovementGroupDemand("north-south", 1, now.AddSeconds(-60)),
            new MovementGroupDemand("east-west", 20, now.AddSeconds(-10))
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
