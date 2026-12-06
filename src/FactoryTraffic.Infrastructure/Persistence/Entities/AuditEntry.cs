namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class AuditEntry
{
    private AuditEntry()
    {
    }

    public AuditEntry(
        string junctionId,
        string eventType,
        string? direction,
        string? mode,
        string detailsJson,
        DateTimeOffset occurredAt)
    {
        JunctionId = junctionId;
        EventType = eventType;
        Direction = direction;
        Mode = mode;
        DetailsJson = detailsJson;
        OccurredAt = occurredAt;
    }

    public long Id { get; private set; }
    public string JunctionId { get; private set; } = string.Empty;
    public string EventType { get; private set; } = string.Empty;
    public string? Direction { get; private set; }
    public string? Mode { get; private set; }
    public string DetailsJson { get; private set; } = "{}";
    public DateTimeOffset OccurredAt { get; private set; }

    public Junction Junction { get; private set; } = null!;
}
