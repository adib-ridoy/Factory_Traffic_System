using System.Text.Json;

namespace FactoryTraffic.Api.Contracts;

/// <summary>One immutable audit record for a junction.</summary>
public sealed record AuditEntryResponse(
    long Id,
    string JunctionId,
    string EventType,
    string? Direction,
    string? Mode,
    JsonElement Details,
    DateTimeOffset OccurredAt);
