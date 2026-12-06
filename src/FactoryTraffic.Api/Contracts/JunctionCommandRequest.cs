using System.ComponentModel.DataAnnotations;

namespace FactoryTraffic.Api.Contracts;

/// <summary>Contains an operator intent; signal colors cannot be written directly.</summary>
public sealed record JunctionCommandRequest
{
    [Required, MaxLength(40)]
    public required string Command { get; init; }

    [MaxLength(100)]
    public string? MovementGroupId { get; init; }
}
