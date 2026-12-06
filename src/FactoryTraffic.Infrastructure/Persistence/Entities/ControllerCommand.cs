namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class ControllerCommand
{
    public Guid Id { get; set; }
    public string JunctionId { get; set; } = string.Empty;
    public string CommandType { get; set; } = string.Empty;
    public string DesiredSignalsJson { get; set; } = "{}";
    public string Status { get; set; } = "PENDING";
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset? DeadlineAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public string? ResponseDetails { get; set; }

    public Junction Junction { get; set; } = null!;
}
