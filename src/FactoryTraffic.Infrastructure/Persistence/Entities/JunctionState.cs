namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class JunctionState
{
    public string JunctionId { get; set; } = string.Empty;
    public string Mode { get; set; } = "AUTOMATIC";
    public string CurrentPhase { get; set; } = "ALL_RED";
    public string DesiredSignalsJson { get; set; } = "{}";
    public string ActualSignalsJson { get; set; } = "{}";
    public string ControllerStatus { get; set; } = "UNKNOWN";
    public DateTimeOffset? TransitionDeadlineAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Junction Junction { get; set; } = null!;
}
