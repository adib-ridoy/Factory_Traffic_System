namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class AuditEntry
{
    public long Id { get; set; }
    public string JunctionId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? Direction { get; set; }
    public string? Mode { get; set; }
    public string DetailsJson { get; set; } = "{}";
    public DateTimeOffset OccurredAt { get; set; }

    public Junction Junction { get; set; } = null!;
}
