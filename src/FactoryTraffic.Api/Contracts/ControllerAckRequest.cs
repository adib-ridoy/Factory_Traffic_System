using System.ComponentModel.DataAnnotations;
using FactoryTraffic.Domain.Enums;

namespace FactoryTraffic.Api.Contracts;

/// <summary>Simulates a controller response to its latest pending signal command.</summary>
public sealed record ControllerAckRequest
{
    /// <summary>Configured junction whose pending command receives this response.</summary>
    [Required, MaxLength(100)]
    public required string JunctionId { get; init; }

    /// <summary>ACK, NACK, OFFLINE, or DELAYED_ACK.</summary>
    [Required, MaxLength(20)]
    public required string Status { get; init; }

    /// <summary>Optional observed signals for ACK; omitted signals acknowledge the requested plan.</summary>
    public IReadOnlyDictionary<string, SignalColor>? ActualSignals { get; init; }

    /// <summary>Delay for DELAYED_ACK, in seconds; defaults to three seconds.</summary>
    [Range(1, 30)]
    public int DelaySeconds { get; init; } = 3;
}
