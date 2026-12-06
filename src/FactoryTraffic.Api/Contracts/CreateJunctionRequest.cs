using System.ComponentModel.DataAnnotations;

namespace FactoryTraffic.Api.Contracts;

/// <summary>Configures a junction and its movements without assuming fixed direction names.</summary>
public sealed record CreateJunctionRequest
{
    [Required, MaxLength(100)]
    public required string Id { get; init; }

    [Required, MaxLength(200)]
    public required string Name { get; init; }

    [Required, MinLength(2)]
    public required IReadOnlyList<string> Directions { get; init; }

    [Required, MinLength(1)]
    public required IReadOnlyList<MovementGroupRequest> MovementGroups { get; init; }
}
