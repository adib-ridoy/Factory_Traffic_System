using FactoryTraffic.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace FactoryTraffic.Infrastructure.Persistence;

public sealed class FactoryTrafficDbContext(DbContextOptions<FactoryTrafficDbContext> options)
    : DbContext(options)
{
    public DbSet<Junction> Junctions => Set<Junction>();
    public DbSet<JunctionState> JunctionStates => Set<JunctionState>();
    public DbSet<QueueState> Queues => Set<QueueState>();
    public DbSet<TelemetryEvent> TelemetryEvents => Set<TelemetryEvent>();
    public DbSet<VehicleSequenceCursor> VehicleSequenceCursors => Set<VehicleSequenceCursor>();
    public DbSet<ControllerState> ControllerStates => Set<ControllerState>();
    public DbSet<ControllerCommand> ControllerCommands => Set<ControllerCommand>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Junction>(entity =>
        {
            entity.HasKey(junction => junction.Id);
            entity.Property(junction => junction.Id).HasMaxLength(100);
            entity.Property(junction => junction.Name).HasMaxLength(200).IsRequired();
            entity.Property(junction => junction.ConfigurationJson).HasColumnType("jsonb");
            entity.Property(junction => junction.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });

        modelBuilder.Entity<JunctionState>(entity =>
        {
            entity.HasKey(state => state.JunctionId);
            entity.Property(state => state.Mode).HasMaxLength(32).IsRequired();
            entity.Property(state => state.CurrentPhase).HasMaxLength(32).IsRequired();
            entity.Property(state => state.ActiveMovementGroupId).HasMaxLength(100);
            entity.Property(state => state.PendingMovementGroupId).HasMaxLength(100);
            entity.Property(state => state.ManualOverrideExpiresAt);
            entity.Property(state => state.DesiredSignalsJson).HasColumnType("jsonb");
            entity.Property(state => state.ActualSignalsJson).HasColumnType("jsonb");
            entity.Property(state => state.ControllerStatus).HasMaxLength(32).IsRequired();
            entity.HasOne(state => state.Junction)
                .WithOne(junction => junction.State)
                .HasForeignKey<JunctionState>(state => state.JunctionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QueueState>(entity =>
        {
            entity.HasKey(queue => queue.Id);
            entity.HasIndex(queue => new { queue.JunctionId, queue.Direction, queue.VehicleType }).IsUnique();
            entity.Property(queue => queue.Direction).HasMaxLength(32).IsRequired();
            entity.Property(queue => queue.VehicleType).HasMaxLength(32).IsRequired();
            entity.ToTable(table => table.HasCheckConstraint("CK_Queues_QueueCount_NonNegative", "\"QueueCount\" >= 0"));
            entity.HasOne(queue => queue.Junction)
                .WithMany(junction => junction.Queues)
                .HasForeignKey(queue => queue.JunctionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TelemetryEvent>(entity =>
        {
            entity.HasKey(telemetryEvent => telemetryEvent.EventId);
            entity.Property(telemetryEvent => telemetryEvent.EventId).HasMaxLength(200);
            entity.Property(telemetryEvent => telemetryEvent.VehicleId).HasMaxLength(200).IsRequired();
            entity.Property(telemetryEvent => telemetryEvent.EventType).HasMaxLength(40).IsRequired();
            entity.Property(telemetryEvent => telemetryEvent.VehicleType).HasMaxLength(40).IsRequired();
            entity.Property(telemetryEvent => telemetryEvent.Direction).HasMaxLength(32).IsRequired();
            entity.HasIndex(telemetryEvent => new { telemetryEvent.JunctionId, telemetryEvent.VehicleId, telemetryEvent.SequenceNo })
                .IsUnique();
            entity.HasOne(telemetryEvent => telemetryEvent.Junction)
                .WithMany(junction => junction.TelemetryEvents)
                .HasForeignKey(telemetryEvent => telemetryEvent.JunctionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VehicleSequenceCursor>(entity =>
        {
            entity.HasKey(cursor => new { cursor.JunctionId, cursor.VehicleId });
            entity.Property(cursor => cursor.VehicleId).HasMaxLength(200);
            entity.HasOne(cursor => cursor.Junction)
                .WithMany(junction => junction.SequenceCursors)
                .HasForeignKey(cursor => cursor.JunctionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ControllerState>(entity =>
        {
            entity.HasKey(state => state.JunctionId);
            entity.Property(state => state.Status).HasMaxLength(32).IsRequired();
            entity.Property(state => state.ActualSignalsJson).HasColumnType("jsonb");
            entity.HasOne(state => state.Junction)
                .WithOne(junction => junction.Controller)
                .HasForeignKey<ControllerState>(state => state.JunctionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ControllerCommand>(entity =>
        {
            entity.HasKey(command => command.Id);
            entity.Property(command => command.CommandType).HasMaxLength(64).IsRequired();
            entity.Property(command => command.DesiredSignalsJson).HasColumnType("jsonb");
            entity.Property(command => command.Status).HasMaxLength(32).IsRequired();
            entity.Property(command => command.ResponseDetails).HasColumnType("jsonb");
            entity.HasIndex(command => new { command.JunctionId, command.Status, command.IssuedAt });
            entity.HasOne(command => command.Junction)
                .WithMany(junction => junction.ControllerCommands)
                .HasForeignKey(command => command.JunctionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditEntry>(entity =>
        {
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.EventType).HasMaxLength(64).IsRequired();
            entity.Property(entry => entry.Direction).HasMaxLength(32);
            entity.Property(entry => entry.Mode).HasMaxLength(32);
            entity.Property(entry => entry.DetailsJson).HasColumnType("jsonb");
            entity.HasIndex(entry => new { entry.JunctionId, entry.OccurredAt });
            entity.HasIndex(entry => new { entry.JunctionId, entry.EventType, entry.OccurredAt });
            entity.HasOne(entry => entry.Junction)
                .WithMany(junction => junction.AuditEntries)
                .HasForeignKey(entry => entry.JunctionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnsureAuditEntriesAreAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        EnsureAuditEntriesAreAppendOnly();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnsureAuditEntriesAreAppendOnly()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(entry =>
                entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Audit entries are append-only and cannot be changed or deleted.");
        }
    }
}
