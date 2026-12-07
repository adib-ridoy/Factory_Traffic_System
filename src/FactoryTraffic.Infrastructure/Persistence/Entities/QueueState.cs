namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class QueueState
{
    public long Id { get; set; }
    public string JunctionId { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public int QueueCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? OldestVehicleWaitingSince { get; set; }

    public Junction Junction { get; set; } = null!;
}
