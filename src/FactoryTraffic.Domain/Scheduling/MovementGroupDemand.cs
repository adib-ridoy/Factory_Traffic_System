using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Domain.Scheduling;

public sealed record MovementGroupDemand
{
    public MovementGroupDemand(
        string movementGroupId,
        int vehicleCount,
        DateTimeOffset oldestVehicleWaitingSince)
        : this(
            movementGroupId,
            vehicleCount,
            VehicleType.EmployeeVehicle,
            oldestVehicleWaitingSince)
    {
    }

    public MovementGroupDemand(
        string movementGroupId,
        int vehicleCount,
        VehicleType highestPriorityVehicleType,
        DateTimeOffset oldestVehicleWaitingSince)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(movementGroupId);
        if (vehicleCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(vehicleCount), "Vehicle count cannot be negative.");
        }

        if (!Enum.IsDefined(highestPriorityVehicleType))
        {
            throw new ArgumentOutOfRangeException(nameof(highestPriorityVehicleType));
        }

        MovementGroupId = movementGroupId.Trim();
        VehicleCount = vehicleCount;
        HighestPriorityVehicleType = highestPriorityVehicleType;
        OldestVehicleWaitingSince = oldestVehicleWaitingSince;
    }

    public string MovementGroupId { get; }
    public int VehicleCount { get; }
    public VehicleType HighestPriorityVehicleType { get; }
    public DateTimeOffset OldestVehicleWaitingSince { get; }
}
