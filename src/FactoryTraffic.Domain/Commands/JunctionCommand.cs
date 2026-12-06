namespace FactoryTraffic.Domain.Commands;

public sealed record JunctionCommand
{
    private JunctionCommand(JunctionCommandType type, string? movementGroupId)
    {
        Type = type;
        MovementGroupId = movementGroupId;
    }

    public JunctionCommandType Type { get; }
    public string? MovementGroupId { get; }

    public static JunctionCommand ManualGreenRequest(string movementGroupId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(movementGroupId);
        return new JunctionCommand(JunctionCommandType.ManualGreenRequest, movementGroupId.Trim());
    }

    public static JunctionCommand ReturnToAutomatic() =>
        new(JunctionCommandType.ReturnToAutomatic, null);
}
