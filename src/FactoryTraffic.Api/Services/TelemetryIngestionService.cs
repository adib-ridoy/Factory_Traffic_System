using System.Data;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.Telemetry;
using FactoryTraffic.Infrastructure.Persistence;
using FactoryTraffic.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FactoryTraffic.Api.Services;

public sealed class TelemetryIngestionService(
    FactoryTrafficDbContext dbContext,
    IJunctionRuntimeStore runtimeStore) : ITelemetryIngestionService
{
    public async Task<TelemetryIngestionResult> IngestAsync(
        VehicleTelemetryEvent telemetryEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(telemetryEvent);
        var receivedAt = DateTimeOffset.UtcNow;

        var junctionState = runtimeStore.Find(telemetryEvent.JunctionId);
        if (junctionState is null)
        {
            return Result(TelemetryIngestionStatus.JunctionNotFound);
        }

        var canonicalDirection = junctionState.Configuration.Directions.FirstOrDefault(direction =>
            string.Equals(direction, telemetryEvent.Direction, StringComparison.OrdinalIgnoreCase));
        if (canonicalDirection is null)
        {
            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                junctionState.JunctionId,
                "ERROR",
                telemetryEvent.Direction,
                junctionState.Mode.ToString().ToUpperInvariant(),
                new { code = "INVALID_DIRECTION", telemetryEvent.EventId, telemetryEvent.Direction },
                receivedAt));
            await dbContext.SaveChangesAsync(cancellationToken);
            return Result(TelemetryIngestionStatus.InvalidDirection);
        }

        var canonicalEvent = new VehicleTelemetryEvent(
            telemetryEvent.EventId,
            junctionState.JunctionId,
            telemetryEvent.VehicleId,
            telemetryEvent.VehicleType,
            canonicalDirection,
            telemetryEvent.EventType,
            telemetryEvent.SequenceNo,
            NormalizeTimestamp(telemetryEvent.OccurredAt));

        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken);

        var persistedState = await dbContext.JunctionStates
            .FromSqlInterpolated(
                $"""
                SELECT * FROM "JunctionStates"
                WHERE "JunctionId" = {canonicalEvent.JunctionId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                $"Junction '{canonicalEvent.JunctionId}' has no persisted runtime state.");

        var existingEvent = await dbContext.TelemetryEvents
            .AsNoTracking()
            .SingleOrDefaultAsync(
                storedEvent => storedEvent.EventId == canonicalEvent.EventId,
                cancellationToken);
        if (existingEvent is not null)
        {
            var status = Matches(existingEvent, canonicalEvent)
                ? TelemetryIngestionStatus.Duplicate
                : TelemetryIngestionStatus.EventIdConflict;
            if (status == TelemetryIngestionStatus.EventIdConflict)
            {
                dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                    canonicalEvent.JunctionId,
                    "ERROR",
                    canonicalEvent.Direction,
                    persistedState.Mode.ToUpperInvariant(),
                    new { code = "EVENT_ID_REUSED", canonicalEvent.EventId },
                    receivedAt));
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            var currentCount = await GetQueueCountAsync(canonicalEvent, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TelemetryIngestionResult(status, currentCount, receivedAt);
        }

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "VehicleSequenceCursors" ("JunctionId", "VehicleId", "LastSequenceNo", "UpdatedAt")
            VALUES ({canonicalEvent.JunctionId}, {canonicalEvent.VehicleId}, 0, {receivedAt})
            ON CONFLICT ("JunctionId", "VehicleId") DO NOTHING
            """,
            cancellationToken);

        var cursor = await dbContext.VehicleSequenceCursors
            .FromSqlInterpolated(
                $"""
                SELECT * FROM "VehicleSequenceCursors"
                WHERE "JunctionId" = {canonicalEvent.JunctionId}
                  AND "VehicleId" = {canonicalEvent.VehicleId}
                FOR UPDATE
                """)
            .SingleAsync(cancellationToken);

        existingEvent = await dbContext.TelemetryEvents
            .AsNoTracking()
            .SingleOrDefaultAsync(
                storedEvent => storedEvent.EventId == canonicalEvent.EventId,
                cancellationToken);
        if (existingEvent is not null)
        {
            var status = Matches(existingEvent, canonicalEvent)
                ? TelemetryIngestionStatus.Duplicate
                : TelemetryIngestionStatus.EventIdConflict;
            if (status == TelemetryIngestionStatus.EventIdConflict)
            {
                dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                    canonicalEvent.JunctionId,
                    "ERROR",
                    canonicalEvent.Direction,
                    persistedState.Mode.ToUpperInvariant(),
                    new { code = "EVENT_ID_REUSED", canonicalEvent.EventId },
                    receivedAt));
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            var currentCount = await GetQueueCountAsync(canonicalEvent, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TelemetryIngestionResult(status, currentCount, receivedAt);
        }

        if (canonicalEvent.SequenceNo <= cursor.LastSequenceNo)
        {
            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                canonicalEvent.JunctionId,
                "ERROR",
                canonicalEvent.Direction,
                persistedState.Mode.ToUpperInvariant(),
                new
                {
                    code = "STALE_SEQUENCE",
                    canonicalEvent.EventId,
                    canonicalEvent.VehicleId,
                    receivedSequenceNo = canonicalEvent.SequenceNo,
                    lastSequenceNo = cursor.LastSequenceNo
                },
                receivedAt));
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Result(TelemetryIngestionStatus.StaleSequence);
        }

        var persistedEvent = new TelemetryEvent
        {
            EventId = canonicalEvent.EventId,
            JunctionId = canonicalEvent.JunctionId,
            VehicleId = canonicalEvent.VehicleId,
            EventType = canonicalEvent.EventType.ToString(),
            VehicleType = canonicalEvent.VehicleType.ToString(),
            Direction = canonicalEvent.Direction,
            SequenceNo = canonicalEvent.SequenceNo,
            OccurredAt = canonicalEvent.OccurredAt,
            ReceivedAt = receivedAt
        };
        dbContext.TelemetryEvents.Add(persistedEvent);
        dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
            canonicalEvent.JunctionId,
            canonicalEvent.EventType == TelemetryEventType.VehicleArrived
                ? "VEHICLE_ARRIVED"
                : "VEHICLE_CLEARED",
            canonicalEvent.Direction,
            persistedState.Mode.ToUpperInvariant(),
            new
            {
                canonicalEvent.EventId,
                canonicalEvent.VehicleId,
                VehicleType = canonicalEvent.VehicleType.ToString(),
                canonicalEvent.SequenceNo
            },
            receivedAt));

        cursor.LastSequenceNo = canonicalEvent.SequenceNo;
        cursor.UpdatedAt = receivedAt;

        var queueDelta = canonicalEvent.EventType == TelemetryEventType.VehicleArrived ? 1 : -1;
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "Queues" (
                "JunctionId",
                "Direction",
                "VehicleType",
                "QueueCount",
                "UpdatedAt",
                "OldestVehicleWaitingSince")
            VALUES (
                {canonicalEvent.JunctionId},
                {canonicalEvent.Direction},
                {canonicalEvent.VehicleType.ToString()},
                GREATEST({queueDelta}, 0),
                {receivedAt},
                CASE WHEN {queueDelta} > 0 THEN {receivedAt} ELSE NULL END)
            ON CONFLICT ("JunctionId", "Direction", "VehicleType")
            DO UPDATE SET
                "QueueCount" = GREATEST("Queues"."QueueCount" + {queueDelta}, 0),
                "UpdatedAt" = {receivedAt},
                "OldestVehicleWaitingSince" = CASE
                    WHEN GREATEST("Queues"."QueueCount" + {queueDelta}, 0) = 0 THEN NULL
                    WHEN "Queues"."QueueCount" = 0 AND {queueDelta} > 0 THEN {receivedAt}
                    ELSE "Queues"."OldestVehicleWaitingSince"
                END
            """,
            cancellationToken);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation
            })
        {
            await transaction.RollbackAsync(cancellationToken);
            await transaction.DisposeAsync();
            dbContext.ChangeTracker.Clear();

            var winner = await dbContext.TelemetryEvents
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    storedEvent => storedEvent.EventId == canonicalEvent.EventId,
                    cancellationToken);
            if (winner is not null)
            {
                var duplicateStatus = Matches(winner, canonicalEvent)
                    ? TelemetryIngestionStatus.Duplicate
                    : TelemetryIngestionStatus.EventIdConflict;
                if (duplicateStatus == TelemetryIngestionStatus.EventIdConflict)
                {
                    await runtimeStore.RecordErrorAsync(
                        canonicalEvent.JunctionId,
                        "EVENT_ID_REUSED",
                        $"Event ID '{canonicalEvent.EventId}' was reused with a different payload.",
                        receivedAt,
                        cancellationToken);
                }

                var currentCount = await GetQueueCountAsync(canonicalEvent, cancellationToken);
                return new TelemetryIngestionResult(duplicateStatus, currentCount, receivedAt);
            }

            await runtimeStore.RecordErrorAsync(
                canonicalEvent.JunctionId,
                "STALE_SEQUENCE",
                $"Sequence {canonicalEvent.SequenceNo} conflicts with an already persisted event.",
                receivedAt,
                cancellationToken);
            return Result(TelemetryIngestionStatus.StaleSequence);
        }

        var queueCount = await GetQueueCountAsync(canonicalEvent, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await runtimeStore.ReconcileDemandAsync(
            canonicalEvent.JunctionId,
            receivedAt,
            cancellationToken);

        return new TelemetryIngestionResult(TelemetryIngestionStatus.Accepted, queueCount, receivedAt);

        TelemetryIngestionResult Result(TelemetryIngestionStatus status) =>
            new(status, 0, receivedAt);
    }

    private async Task<int> GetQueueCountAsync(
        VehicleTelemetryEvent telemetryEvent,
        CancellationToken cancellationToken) =>
        await dbContext.Queues
            .AsNoTracking()
            .Where(queue =>
                queue.JunctionId == telemetryEvent.JunctionId &&
                queue.Direction == telemetryEvent.Direction &&
                queue.VehicleType == telemetryEvent.VehicleType.ToString())
            .Select(queue => queue.QueueCount)
            .SingleOrDefaultAsync(cancellationToken);

    private static bool Matches(TelemetryEvent storedEvent, VehicleTelemetryEvent telemetryEvent) =>
        storedEvent.JunctionId == telemetryEvent.JunctionId &&
        storedEvent.VehicleId == telemetryEvent.VehicleId &&
        storedEvent.EventType == telemetryEvent.EventType.ToString() &&
        storedEvent.VehicleType == telemetryEvent.VehicleType.ToString() &&
        storedEvent.Direction == telemetryEvent.Direction &&
        storedEvent.SequenceNo == telemetryEvent.SequenceNo &&
        storedEvent.OccurredAt == telemetryEvent.OccurredAt;

    private static DateTimeOffset NormalizeTimestamp(DateTimeOffset occurredAt)
    {
        var utcTicks = occurredAt.ToUniversalTime().Ticks;
        return new DateTimeOffset(utcTicks - utcTicks % 10, TimeSpan.Zero);
    }
}
