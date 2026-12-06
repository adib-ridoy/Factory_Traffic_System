namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class TelemetryEvent
{
    public string EventId { get; set; } = string.Empty;
    public string JunctionId { get; set; } = string.Empty;
    public string VehicleId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public long SequenceNo { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }

    public Junction Junction { get; set; } = null!;
}
