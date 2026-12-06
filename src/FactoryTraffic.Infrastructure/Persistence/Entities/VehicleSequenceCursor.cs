namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class VehicleSequenceCursor
{
    public string JunctionId { get; set; } = string.Empty;
    public string VehicleId { get; set; } = string.Empty;
    public long LastSequenceNo { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Junction Junction { get; set; } = null!;
}
