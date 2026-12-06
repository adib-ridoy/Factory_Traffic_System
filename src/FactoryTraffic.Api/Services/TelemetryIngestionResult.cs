namespace FactoryTraffic.Api.Services;

public enum TelemetryIngestionStatus
{
    Accepted,
    Duplicate,
    EventIdConflict,
    StaleSequence,
    JunctionNotFound,
    InvalidDirection
}

public sealed record TelemetryIngestionResult(
    TelemetryIngestionStatus Status,
    int QueueCount,
    DateTimeOffset ReceivedAt);
