namespace FactoryTraffic.Domain.Configuration;

public sealed class JunctionConfiguration
{
    public JunctionConfiguration(
        string id,
        string name,
        IEnumerable<string> directions,
        IEnumerable<MovementGroup> movementGroups)
    {
        Id = RequireText(id, nameof(id));
        Name = RequireText(name, nameof(name));
        Directions = CopyDistinct(directions, nameof(directions));

        var groups = movementGroups?.ToArray()
            ?? throw new ArgumentNullException(nameof(movementGroups));
        if (groups.Length == 0)
        {
            throw new ArgumentException("A junction must have at least one movement group.", nameof(movementGroups));
        }

        if (groups.Any(group => group is null))
        {
            throw new ArgumentException("Movement groups cannot contain null values.", nameof(movementGroups));
        }

        if (groups.Select(group => group.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != groups.Length)
        {
            throw new ArgumentException("Movement group IDs must be unique.", nameof(movementGroups));
        }

        var directionSet = new HashSet<string>(Directions, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (group.Directions.Any(direction => !directionSet.Contains(direction)))
            {
                throw new ArgumentException(
                    $"Movement group '{group.Id}' contains a direction not configured for this junction.",
                    nameof(movementGroups));
            }
        }

        var groupIds = new HashSet<string>(groups.Select(group => group.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            foreach (var conflictId in group.ConflictsWithGroupIds)
            {
                if (!groupIds.Contains(conflictId))
                {
                    throw new ArgumentException(
                        $"Movement group '{group.Id}' references unknown conflicting group '{conflictId}'.",
                        nameof(movementGroups));
                }

                var conflictingGroup = groups.Single(candidate =>
                    string.Equals(candidate.Id, conflictId, StringComparison.OrdinalIgnoreCase));
                if (!conflictingGroup.ConflictsWithGroupIds.Contains(group.Id, StringComparer.OrdinalIgnoreCase))
                {
                    throw new ArgumentException(
                        $"Conflict declarations between '{group.Id}' and '{conflictId}' must be symmetric.",
                        nameof(movementGroups));
                }
            }
        }

        MovementGroups = Array.AsReadOnly(groups);
    }

    public string Id { get; }
    public string Name { get; }
    public IReadOnlyList<string> Directions { get; }
    public IReadOnlyList<MovementGroup> MovementGroups { get; }

    private static string RequireText(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim();
    }

    private static IReadOnlyList<string> CopyDistinct(IEnumerable<string> values, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(values, parameterName);

        var result = values.Select(value => RequireText(value, parameterName)).ToArray();
        if (result.Length < 2)
        {
            throw new ArgumentException("A junction must configure at least two directions.", parameterName);
        }

        if (result.Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Length)
        {
            throw new ArgumentException("Configured directions must be unique.", parameterName);
        }

        return Array.AsReadOnly(result);
    }
}
