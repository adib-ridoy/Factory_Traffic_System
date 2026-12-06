using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Domain.State;

public sealed record VehicleQueue
{
    public VehicleQueue(
        string junctionId,
        string direction,
        VehicleType vehicleType,
        int count,
        DateTimeOffset updatedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(direction);
        if (!Enum.IsDefined(vehicleType))
        {
            throw new ArgumentOutOfRangeException(nameof(vehicleType));
        }

        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Queue count cannot be negative.");
        }

        JunctionId = junctionId.Trim();
        Direction = direction.Trim();
        VehicleType = vehicleType;
        Count = count;
        UpdatedAt = updatedAt;
    }

    public string JunctionId { get; }
    public string Direction { get; }
    public VehicleType VehicleType { get; }
    public int Count { get; }
    public DateTimeOffset UpdatedAt { get; }
}
