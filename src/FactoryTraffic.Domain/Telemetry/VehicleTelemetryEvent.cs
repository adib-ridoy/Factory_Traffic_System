using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Domain.Telemetry;

public sealed record VehicleTelemetryEvent
{
    public VehicleTelemetryEvent(
        string eventId,
        string junctionId,
        string vehicleId,
        VehicleType vehicleType,
        string direction,
        TelemetryEventType eventType,
        long sequenceNo,
        DateTimeOffset occurredAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(direction);
        if (!Enum.IsDefined(vehicleType))
        {
            throw new ArgumentOutOfRangeException(nameof(vehicleType));
        }

        if (!Enum.IsDefined(eventType))
        {
            throw new ArgumentOutOfRangeException(nameof(eventType));
        }

        if (sequenceNo <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequenceNo), "Sequence number must be positive.");
        }

        if (occurredAt == default)
        {
            throw new ArgumentOutOfRangeException(nameof(occurredAt), "Occurrence time must be specified.");
        }

        EventId = eventId.Trim();
        JunctionId = junctionId.Trim();
        VehicleId = vehicleId.Trim();
        VehicleType = vehicleType;
        Direction = direction.Trim();
        EventType = eventType;
        SequenceNo = sequenceNo;
        OccurredAt = occurredAt;
    }

    public string EventId { get; }
    public string JunctionId { get; }
    public string VehicleId { get; }
    public VehicleType VehicleType { get; }
    public string Direction { get; }
    public TelemetryEventType EventType { get; }
    public long SequenceNo { get; }
    public DateTimeOffset OccurredAt { get; }
}
