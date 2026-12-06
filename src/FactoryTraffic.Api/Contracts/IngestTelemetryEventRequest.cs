using System.ComponentModel.DataAnnotations;

namespace FactoryTraffic.Api.Contracts;

/// <summary>Reports a vehicle arrival or clearance observed by a junction sensor.</summary>
public sealed record IngestTelemetryEventRequest
{
    [Required, StringLength(200, MinimumLength = 1)]
    public required string EventId { get; init; }

    [Required, StringLength(100, MinimumLength = 1)]
    public required string JunctionId { get; init; }

    [Required, StringLength(200, MinimumLength = 1)]
    public required string VehicleId { get; init; }

    [Required, StringLength(40, MinimumLength = 1)]
    public required string VehicleType { get; init; }

    [Required, StringLength(32, MinimumLength = 1)]
    public required string Direction { get; init; }

    [Required, StringLength(40, MinimumLength = 1)]
    public required string EventType { get; init; }

    [Range(1, long.MaxValue)]
    public long SequenceNo { get; init; }

    [Required]
    public DateTimeOffset? OccurredAt { get; init; }
}
