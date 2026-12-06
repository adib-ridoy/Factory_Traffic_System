namespace FactoryTraffic.Api.Contracts;

/// <summary>Reports the result of applying a telemetry event to its vehicle queue.</summary>
public sealed record TelemetryEventResponse(
    string EventId,
    string JunctionId,
    long SequenceNo,
    int QueueCount,
    DateTimeOffset ReceivedAt,
    bool IsDuplicate);
