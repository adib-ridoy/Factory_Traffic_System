namespace FactoryTraffic.Infrastructure.Persistence.Entities;

public sealed class Junction
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ConfigurationJson { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }

    public JunctionState? State { get; set; }
    public ControllerState? Controller { get; set; }
    public ICollection<QueueState> Queues { get; set; } = new List<QueueState>();
    public ICollection<TelemetryEvent> TelemetryEvents { get; set; } = new List<TelemetryEvent>();
    public ICollection<VehicleSequenceCursor> SequenceCursors { get; set; } = new List<VehicleSequenceCursor>();
    public ICollection<ControllerCommand> ControllerCommands { get; set; } = new List<ControllerCommand>();
    public ICollection<AuditEntry> AuditEntries { get; set; } = new List<AuditEntry>();
}
