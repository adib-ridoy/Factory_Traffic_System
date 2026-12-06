namespace FactoryTraffic.Domain.Configuration;

public sealed class MovementGroup
{
    public MovementGroup(
        string id,
        string name,
        IEnumerable<string> directions,
        IEnumerable<string>? conflictsWithGroupIds = null)
    {
        Id = RequireText(id, nameof(id));
        Name = RequireText(name, nameof(name));
        Directions = CopyDistinct(directions, nameof(directions));
        ConflictsWithGroupIds = conflictsWithGroupIds is null
            ? Array.Empty<string>()
            : CopyDistinct(conflictsWithGroupIds, nameof(conflictsWithGroupIds));

        if (Directions.Count == 0)
        {
            throw new ArgumentException("A movement group must include at least one direction.", nameof(directions));
        }

        if (ConflictsWithGroupIds.Contains(Id, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A movement group cannot conflict with itself.", nameof(conflictsWithGroupIds));
        }
    }

    public string Id { get; }
    public string Name { get; }
    public IReadOnlyList<string> Directions { get; }
    public IReadOnlyList<string> ConflictsWithGroupIds { get; }

    private static string RequireText(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim();
    }

    private static IReadOnlyList<string> CopyDistinct(IEnumerable<string> values, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(values, parameterName);

        var result = values.Select(value => RequireText(value, parameterName)).ToArray();
        if (result.Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Length)
        {
            throw new ArgumentException("Values must be unique.", parameterName);
        }

        return Array.AsReadOnly(result);
    }
}
