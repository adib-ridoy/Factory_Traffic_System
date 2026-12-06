namespace FactoryTraffic.Api.Contracts;

/// <summary>Describes a simulated controller acknowledgement result.</summary>
public sealed record ControllerAckResponse(
    string JunctionId,
    Guid ControllerCommandId,
    string Status,
    DateTimeOffset ProcessAfter);
