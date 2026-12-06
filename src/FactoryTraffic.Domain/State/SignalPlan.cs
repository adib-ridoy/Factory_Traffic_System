using System.Collections.ObjectModel;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Domain.State;

public sealed class SignalPlan
{
    private readonly IReadOnlyDictionary<string, SignalColor> _signals;

    public SignalPlan(IEnumerable<KeyValuePair<string, SignalColor>> signals)
    {
        ArgumentNullException.ThrowIfNull(signals);

        var copy = new Dictionary<string, SignalColor>(StringComparer.OrdinalIgnoreCase);
        foreach (var (direction, color) in signals)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(direction);
            if (!Enum.IsDefined(color))
            {
                throw new ArgumentOutOfRangeException(nameof(signals), color, "Signal color is not defined.");
            }

            if (!copy.TryAdd(direction.Trim(), color))
            {
                throw new ArgumentException($"Duplicate signal direction '{direction}'.", nameof(signals));
            }
        }

        if (copy.Count == 0)
        {
            throw new ArgumentException("A signal plan must contain at least one direction.", nameof(signals));
        }

        _signals = new ReadOnlyDictionary<string, SignalColor>(copy);
    }

    public IReadOnlyDictionary<string, SignalColor> Signals => _signals;

    public static SignalPlan AllRed(IEnumerable<string> directions)
    {
        ArgumentNullException.ThrowIfNull(directions);
        return new SignalPlan(directions.Select(direction =>
            new KeyValuePair<string, SignalColor>(direction, SignalColor.Red)));
    }

    public static SignalPlan ForMovementGroup(
        JunctionConfiguration configuration,
        string movementGroupId,
        SignalColor color)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(movementGroupId);
        if (color == SignalColor.Red || !Enum.IsDefined(color))
        {
            throw new ArgumentOutOfRangeException(nameof(color), "A movement group must be green or yellow.");
        }

        var group = configuration.MovementGroups.SingleOrDefault(candidate =>
            string.Equals(candidate.Id, movementGroupId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException(
                $"Movement group '{movementGroupId}' is not configured for junction '{configuration.Id}'.",
                nameof(movementGroupId));
        var activeDirections = new HashSet<string>(group.Directions, StringComparer.OrdinalIgnoreCase);

        return new SignalPlan(configuration.Directions.Select(direction =>
            new KeyValuePair<string, SignalColor>(
                direction,
                activeDirections.Contains(direction) ? color : SignalColor.Red)));
    }

    public bool MatchesDirections(IEnumerable<string> directions)
    {
        ArgumentNullException.ThrowIfNull(directions);
        var expected = new HashSet<string>(directions, StringComparer.OrdinalIgnoreCase);
        return expected.SetEquals(_signals.Keys);
    }
}
