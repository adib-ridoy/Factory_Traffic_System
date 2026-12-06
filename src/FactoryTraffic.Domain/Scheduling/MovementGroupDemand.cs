namespace FactoryTraffic.Domain.Scheduling;

public sealed record MovementGroupDemand
{
    public MovementGroupDemand(
        string movementGroupId,
        int vehicleCount,
        DateTimeOffset oldestVehicleWaitingSince)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(movementGroupId);
        if (vehicleCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(vehicleCount), "Vehicle count cannot be negative.");
        }

        MovementGroupId = movementGroupId.Trim();
        VehicleCount = vehicleCount;
        OldestVehicleWaitingSince = oldestVehicleWaitingSince;
    }

    public string MovementGroupId { get; }
    public int VehicleCount { get; }
    public DateTimeOffset OldestVehicleWaitingSince { get; }
}
