namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class ControllerState
{
    public string JunctionId { get; set; } = string.Empty;
    public string Status { get; set; } = "UNKNOWN";
    public string ActualSignalsJson { get; set; } = "{}";
    public DateTimeOffset? LastAcknowledgedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Junction Junction { get; set; } = null!;
}
