using System.ComponentModel.DataAnnotations;

namespace FactoryTraffic.Api.Contracts;

/// <summary>Defines one mutually configured set of movements for a junction.</summary>
public sealed record MovementGroupRequest
{
    [Required, MaxLength(100)]
    public required string Id { get; init; }

    [Required, MaxLength(200)]
    public required string Name { get; init; }

    [Required, MinLength(1)]
    public required IReadOnlyList<string> Directions { get; init; }

    public IReadOnlyList<string> ConflictsWithGroupIds { get; init; } = Array.Empty<string>();
}
