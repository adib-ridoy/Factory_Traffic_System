using System.Collections.Concurrent;
using System.Text.Json;
using FactoryTraffic.Domain.Commands;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.Scheduling;
using FactoryTraffic.Domain.State;
using FactoryTraffic.Infrastructure.Persistence;
using FactoryTraffic.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FactoryTraffic.Api.Services;

public sealed class JunctionRuntimeStore(
    IDbContextFactory<FactoryTrafficDbContext> contextFactory,
    JunctionStateMachine stateMachine,
    MovementGroupScheduler movementGroupScheduler,
    ILogger<JunctionRuntimeStore> logger) : IJunctionRuntimeStore
{
    private static readonly TimeSpan ControllerAcknowledgementTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, JunctionRuntimeState> _states =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _junctionLocks =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        List<(string Id, string? ConfigurationJson)> junctions;
        await using (var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var junctionData = await dbContext.Junctions
                .AsNoTracking()
                .Select(junction => new { junction.Id, junction.ConfigurationJson })
                .ToListAsync(cancellationToken);
            junctions = junctionData
                .Select(junction => (junction.Id, junction.ConfigurationJson))
                .ToList();
        }

        foreach (var (junctionId, configurationJson) in junctions)
        {
            if (string.IsNullOrWhiteSpace(configurationJson))
            {
                logger.LogWarning(
                    "Junction {JunctionId} has no persisted configuration and was not restored.",
                    junctionId);
                continue;
            }

            var junctionLock = GetJunctionLock(junctionId);
            await junctionLock.WaitAsync(cancellationToken);
            try
            {
                await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
                await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({junctionId}))",
                    cancellationToken);

                var configuration = JunctionRuntimePersistenceMapper.DeserializeConfiguration(
                    configurationJson);
                var persistedState = await dbContext.JunctionStates
                    .FromSqlInterpolated(
                        $"""
                        SELECT * FROM "JunctionStates"
                        WHERE "JunctionId" = {junctionId}
                        FOR UPDATE
                        """)
                    .SingleOrDefaultAsync(cancellationToken);
                var current = persistedState is null
                    ? new JunctionRuntimeState(configuration)
                    : JunctionRuntimePersistenceMapper.ToRuntimeState(configuration, persistedState);
                var now = DateTimeOffset.UtcNow;

                var pendingCommand = current.PendingControllerCommandId is { } pendingCommandId
                    ? await dbContext.ControllerCommands.SingleOrDefaultAsync(
                        command =>
                            command.Id == pendingCommandId &&
                            command.JunctionId == junctionId &&
                            command.Status == "PENDING",
                        cancellationToken)
                    : null;
                if (pendingCommand is
                    {
                        CommandType: "RECOVERY_SET_ALL_RED",
                        DeadlineAt: { } deadline
                    } &&
                    deadline > now &&
                    !current.ActualSignals.IsKnown &&
                    current.CurrentPhase == SignalPhase.AllRed)
                {
                    var existingController = await dbContext.ControllerStates
                        .SingleOrDefaultAsync(controller => controller.JunctionId == junctionId, cancellationToken);
                    if (existingController is null)
                    {
                        dbContext.ControllerStates.Add(
                            JunctionRuntimePersistenceMapper.CreateControllerState(current));
                        await dbContext.SaveChangesAsync(cancellationToken);
                    }

                    await transaction.CommitAsync(cancellationToken);
                    _states[junctionId] = current;
                    logger.LogInformation(
                        "Resuming pending all-red controller recovery for junction {JunctionId}.",
                        junctionId);
                    continue;
                }

                var recovered = stateMachine.RecoverAfterRestart(current, now)
                    .WithPendingControllerCommandId(null);
                recovered = await PrepareControllerCommandAsync(
                    dbContext,
                    current,
                    recovered,
                    now,
                    cancellationToken,
                    force: true,
                    commandType: "RECOVERY_SET_ALL_RED");
                if (persistedState is null)
                {
                    dbContext.JunctionStates.Add(JunctionRuntimePersistenceMapper.CreateState(recovered));
                }
                else
                {
                    JunctionRuntimePersistenceMapper.UpdateState(persistedState, recovered);
                }

                var controller = await dbContext.ControllerStates
                    .SingleOrDefaultAsync(entity => entity.JunctionId == junctionId, cancellationToken);
                if (controller is null)
                {
                    dbContext.ControllerStates.Add(
                        JunctionRuntimePersistenceMapper.CreateControllerState(recovered));
                }
                else
                {
                    JunctionRuntimePersistenceMapper.UpdateControllerState(controller, recovered, null);
                }

                dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                    junctionId,
                    "STATE_RECOVERED",
                    null,
                    ToAuditMode(recovered.Mode),
                    new
                    {
                        previousMode = current.Mode.ToString(),
                        previousPhase = current.CurrentPhase.ToString(),
                        previousActiveMovementGroupId = current.ActiveMovementGroupId,
                        previousPendingMovementGroupId = current.PendingMovementGroupId,
                        previousTransitionDeadlineAt = current.TransitionDeadlineAt,
                        previousActualStateKnown = current.ActualSignals.IsKnown,
                        recoveryCommandId = recovered.PendingControllerCommandId,
                        desiredSignals = recovered.DesiredSignals.Signals
                    },
                    now));
                AddTransitionAudit(dbContext, current, recovered, now);

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                _states[junctionId] = recovered;
            }
            finally
            {
                junctionLock.Release();
            }
        }

        foreach (var junctionId in _states.Keys)
        {
            await ReconcileDemandAsync(
                junctionId,
                DateTimeOffset.UtcNow,
                cancellationToken);
        }
    }

    public async Task<bool> TryRegisterAsync(
        JunctionConfiguration configuration,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var junctionLock = GetJunctionLock(configuration.Id);
        await junctionLock.WaitAsync(cancellationToken);
        try
        {
            if (_states.ContainsKey(configuration.Id))
            {
                return false;
            }

            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var junction = await dbContext.Junctions
                .SingleOrDefaultAsync(entity => entity.Id == configuration.Id, cancellationToken);
            if (junction?.ConfigurationJson is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return false;
            }

            if (junction is null)
            {
                junction = new Junction
                {
                    Id = configuration.Id,
                    Name = configuration.Name,
                    ConfigurationJson = JunctionRuntimePersistenceMapper.SerializeConfiguration(configuration),
                    IsEnabled = true
                };
                dbContext.Junctions.Add(junction);
            }
            else
            {
                junction.Name = configuration.Name;
                junction.ConfigurationJson = JunctionRuntimePersistenceMapper.SerializeConfiguration(configuration);
                junction.IsEnabled = true;
            }

            var initialState = new JunctionRuntimeState(
                configuration,
                controllerStatus: ControllerStatus.Pending,
                updatedAt: now);
            var state = await PrepareControllerCommandAsync(
                dbContext,
                initialState,
                initialState,
                now,
                cancellationToken,
                force: true,
                commandType: "INITIAL_SET_ALL_RED");
            var persistedState = await dbContext.JunctionStates
                .SingleOrDefaultAsync(entity => entity.JunctionId == configuration.Id, cancellationToken);
            if (persistedState is null)
            {
                dbContext.JunctionStates.Add(JunctionRuntimePersistenceMapper.CreateState(state));
            }
            else
            {
                JunctionRuntimePersistenceMapper.UpdateState(persistedState, state);
            }

            var controllerState = await dbContext.ControllerStates
                .SingleOrDefaultAsync(entity => entity.JunctionId == configuration.Id, cancellationToken);
            if (controllerState is null)
            {
                dbContext.ControllerStates.Add(JunctionRuntimePersistenceMapper.CreateControllerState(state));
            }
            else
            {
                JunctionRuntimePersistenceMapper.UpdateControllerState(controllerState, state, null);
            }

            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                configuration.Id,
                "JUNCTION_REGISTERED",
                null,
                ToAuditMode(state.Mode),
                new
                {
                    configuration.Name,
                    configuration.Directions,
                    MovementGroups = configuration.MovementGroups,
                    state.PendingControllerCommandId
                },
                now));

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            await transaction.CommitAsync(cancellationToken);
            _states[configuration.Id] = state;
            return true;
        }
        finally
        {
            junctionLock.Release();
        }
    }

    public JunctionRuntimeState? Find(string junctionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        return _states.GetValueOrDefault(junctionId);
    }

    public async Task<JunctionRuntimeState> ApplyCommandAsync(
        string junctionId,
        JunctionCommand command,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        ArgumentNullException.ThrowIfNull(command);
        var knownState = Find(junctionId)
            ?? throw new KeyNotFoundException($"Junction '{junctionId}' is not registered.");
        junctionId = knownState.JunctionId;

        var junctionLock = GetJunctionLock(junctionId);
        await junctionLock.WaitAsync(cancellationToken);
        try
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var (configuration, persistedState) = await LoadForUpdateAsync(
                dbContext,
                junctionId,
                cancellationToken);
            var current = JunctionRuntimePersistenceMapper.ToRuntimeState(configuration, persistedState);

            JunctionRuntimeState updated;
            try
            {
                updated = stateMachine.ApplyCommand(current, command, now);
            }
            catch (Exception exception) when (
                exception is ArgumentException or InvalidOperationException)
            {
                dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                    current.JunctionId,
                    "ERROR",
                    null,
                    ToAuditMode(current.Mode),
                    new { code = "COMMAND_REJECTED", exception.Message },
                    now));
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                throw;
            }

            updated = await PrepareControllerCommandAsync(
                dbContext,
                current,
                updated,
                now,
                cancellationToken);
            JunctionRuntimePersistenceMapper.UpdateState(persistedState, updated);
            var persistedController = await dbContext.ControllerStates
                .SingleOrDefaultAsync(entity => entity.JunctionId == junctionId, cancellationToken);
            if (persistedController is null)
            {
                dbContext.ControllerStates.Add(JunctionRuntimePersistenceMapper.CreateControllerState(updated));
            }
            else
            {
                JunctionRuntimePersistenceMapper.UpdateControllerState(persistedController, updated, null);
            }

            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                current.JunctionId,
                "COMMAND",
                null,
                ToAuditMode(updated.Mode),
                new { command = command.Type.ToString(), command.MovementGroupId },
                now));
            AddTransitionAudit(dbContext, current, updated, now);

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _states[junctionId] = updated;
            return updated;
        }
        finally
        {
            junctionLock.Release();
        }
    }

    public async Task RecordErrorAsync(
        string junctionId,
        string errorCode,
        string details,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(junctionId) ||
            !_states.TryGetValue(junctionId, out var state))
        {
            return;
        }

        var junctionLock = GetJunctionLock(junctionId);
        await junctionLock.WaitAsync(cancellationToken);
        try
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                state.JunctionId,
                "ERROR",
                null,
                ToAuditMode(state.Mode),
                new { code = errorCode, details },
                occurredAt));
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            junctionLock.Release();
        }
    }

    public async Task<JunctionRuntimeState> ReportControllerSignalsAsync(
        string junctionId,
        SignalPlan actualSignals,
        DateTimeOffset reportedAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        ArgumentNullException.ThrowIfNull(actualSignals);
        var pendingCommandId = await GetPendingControllerCommandIdAsync(junctionId, cancellationToken);
        if (pendingCommandId is { } commandId)
        {
            if (!await ReportControllerResponseAsync(
                    junctionId,
                    commandId,
                    ControllerResponseType.Acknowledged,
                    actualSignals,
                    reportedAt,
                    cancellationToken))
            {
                throw new InvalidOperationException("The pending controller command changed before it was acknowledged.");
            }

            return Find(junctionId)!;
        }

        var knownState = Find(junctionId)
            ?? throw new KeyNotFoundException($"Junction '{junctionId}' is not registered.");
        junctionId = knownState.JunctionId;

        var junctionLock = GetJunctionLock(junctionId);
        await junctionLock.WaitAsync(cancellationToken);
        try
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var (configuration, persistedState) = await LoadForUpdateAsync(
                dbContext,
                junctionId,
                cancellationToken);
            var current = JunctionRuntimePersistenceMapper.ToRuntimeState(configuration, persistedState);

            JunctionRuntimeState updated;
            try
            {
                updated = stateMachine.ReportControllerSignals(current, actualSignals, reportedAt);
            }
            catch (ArgumentException exception)
            {
                dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                    current.JunctionId,
                    "ERROR",
                    null,
                    ToAuditMode(current.Mode),
                    new { code = "INVALID_CONTROLLER_RESPONSE", exception.Message },
                    reportedAt));
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                throw;
            }

            updated = await PrepareControllerCommandAsync(
                dbContext,
                current,
                updated,
                reportedAt,
                cancellationToken);
            JunctionRuntimePersistenceMapper.UpdateState(persistedState, updated);
            var controllerState = await dbContext.ControllerStates
                .SingleOrDefaultAsync(entity => entity.JunctionId == junctionId, cancellationToken);
            if (controllerState is null)
            {
                controllerState = JunctionRuntimePersistenceMapper.CreateControllerState(updated);
                dbContext.ControllerStates.Add(controllerState);
            }
            else
            {
                JunctionRuntimePersistenceMapper.UpdateControllerState(
                    controllerState,
                    updated,
                    reportedAt);
            }

            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                current.JunctionId,
                "CONTROLLER_RESPONSE",
                null,
                ToAuditMode(updated.Mode),
                new
                {
                    signals = actualSignals.Signals,
                    status = updated.ControllerStatus.ToString()
                },
                reportedAt));
            AddTransitionAudit(dbContext, current, updated, reportedAt);

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _states[junctionId] = updated;
            return updated;
        }
        finally
        {
            junctionLock.Release();
        }
    }

    public async Task<Guid?> GetPendingControllerCommandIdAsync(
        string junctionId,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await dbContext.JunctionStates
            .AsNoTracking()
            .Where(state => state.JunctionId == junctionId)
            .Select(state => state.PendingControllerCommandId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> ReportControllerResponseAsync(
        string junctionId,
        Guid commandId,
        ControllerResponseType responseType,
        SignalPlan? actualSignals,
        DateTimeOffset reportedAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        var knownState = Find(junctionId)
            ?? throw new KeyNotFoundException($"Junction '{junctionId}' is not registered.");
        junctionId = knownState.JunctionId;

        var junctionLock = GetJunctionLock(junctionId);
        await junctionLock.WaitAsync(cancellationToken);
        try
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var (configuration, persistedState) = await LoadForUpdateAsync(
                dbContext,
                junctionId,
                cancellationToken);
            var current = JunctionRuntimePersistenceMapper.ToRuntimeState(configuration, persistedState);

            var command = await dbContext.ControllerCommands
                .FromSqlInterpolated(
                    $"""
                    SELECT * FROM "ControllerCommands"
                    WHERE "Id" = {commandId} AND "JunctionId" = {junctionId}
                    FOR UPDATE
                    """)
                .SingleOrDefaultAsync(cancellationToken);
            var isLateAcknowledgement =
                command is not null &&
                responseType == ControllerResponseType.Acknowledged &&
                reportedAt >= command.DeadlineAt;
            if (command is null ||
                command.Status != "PENDING" ||
                current.PendingControllerCommandId != commandId ||
                isLateAcknowledgement)
            {
                dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                    junctionId,
                    "ERROR",
                    null,
                    ToAuditMode(current.Mode),
                    new
                    {
                        code = isLateAcknowledgement
                            ? "LATE_CONTROLLER_ACK"
                            : "STALE_CONTROLLER_RESPONSE",
                        commandId
                    },
                    reportedAt));
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return false;
            }

            JunctionRuntimeState updated;
            string auditType;
            switch (responseType)
            {
                case ControllerResponseType.Acknowledged:
                    var observedSignals = actualSignals ??
                        JunctionRuntimePersistenceMapper.DeserializeSignals(command.DesiredSignalsJson) ??
                        throw new JsonException($"Controller command '{commandId}' has no desired signal plan.");
                    updated = stateMachine.ReportControllerSignals(current, observedSignals, reportedAt);
                    command.Status = "ACKNOWLEDGED";
                    command.AcknowledgedAt = reportedAt;
                    command.ResponseDetails = JsonSerializer.Serialize(new
                    {
                        status = "ACK",
                        signals = observedSignals.Signals
                    });
                    auditType = "CONTROLLER_RESPONSE";
                    break;
                case ControllerResponseType.NegativeAcknowledgement:
                    updated = stateMachine.ReportControllerFailure(current, isOffline: false, reportedAt);
                    command.Status = "NACK";
                    command.AcknowledgedAt = reportedAt;
                    command.ResponseDetails = JsonSerializer.Serialize(new { status = "NACK" });
                    auditType = "ERROR";
                    break;
                case ControllerResponseType.Offline:
                    updated = stateMachine.ReportControllerFailure(current, isOffline: true, reportedAt);
                    command.Status = "OFFLINE";
                    command.AcknowledgedAt = reportedAt;
                    command.ResponseDetails = JsonSerializer.Serialize(new { status = "OFFLINE" });
                    auditType = "ERROR";
                    break;
                case ControllerResponseType.Timeout:
                    updated = stateMachine.ReportControllerFailure(current, isOffline: false, reportedAt);
                    command.Status = "TIMED_OUT";
                    command.ResponseDetails = JsonSerializer.Serialize(new { status = "TIMEOUT" });
                    auditType = "ERROR";
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(responseType), responseType, "Unsupported controller response.");
            }

            updated = updated.WithPendingControllerCommandId(null);
            updated = await PrepareControllerCommandAsync(
                dbContext,
                current,
                updated,
                reportedAt,
                cancellationToken);
            JunctionRuntimePersistenceMapper.UpdateState(persistedState, updated);
            var controllerState = await dbContext.ControllerStates
                .SingleOrDefaultAsync(entity => entity.JunctionId == junctionId, cancellationToken);
            if (controllerState is null)
            {
                dbContext.ControllerStates.Add(JunctionRuntimePersistenceMapper.CreateControllerState(updated));
            }
            else
            {
                JunctionRuntimePersistenceMapper.UpdateControllerState(
                    controllerState,
                    updated,
                    responseType == ControllerResponseType.Timeout ? null : reportedAt);
            }

            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                junctionId,
                auditType,
                null,
                ToAuditMode(updated.Mode),
                new
                {
                    code = responseType.ToString().ToUpperInvariant(),
                    commandId,
                    command.Status
                },
                reportedAt));
            AddTransitionAudit(dbContext, current, updated, reportedAt);

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _states[junctionId] = updated;
            return true;
        }
        finally
        {
            junctionLock.Release();
        }
    }

    public async Task<int> ExpirePendingControllerCommandsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
        var dueCommands = await dbContext.ControllerCommands
            .AsNoTracking()
            .Where(command => command.Status == "PENDING" && command.DeadlineAt <= now)
            .Select(command => new { command.JunctionId, command.Id })
            .ToListAsync(cancellationToken);

        var expiredCount = 0;
        foreach (var command in dueCommands)
        {
            if (await ReportControllerResponseAsync(
                    command.JunctionId,
                    command.Id,
                    ControllerResponseType.Timeout,
                    actualSignals: null,
                    now,
                    cancellationToken))
            {
                expiredCount++;
            }
        }

        return expiredCount;
    }

    public async Task<JunctionRuntimeState> ReconcileDemandAsync(
        string junctionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(junctionId);
        var knownState = Find(junctionId)
            ?? throw new KeyNotFoundException($"Junction '{junctionId}' is not registered.");
        junctionId = knownState.JunctionId;

        var junctionLock = GetJunctionLock(junctionId);
        await junctionLock.WaitAsync(cancellationToken);
        try
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var (configuration, persistedState) = await LoadForUpdateAsync(
                dbContext,
                junctionId,
                cancellationToken);
            var current = JunctionRuntimePersistenceMapper.ToRuntimeState(configuration, persistedState);
            var emergencyQueue = await dbContext.Queues
                .AsNoTracking()
                .Where(queue =>
                    queue.JunctionId == junctionId &&
                    queue.VehicleType == VehicleType.Emergency.ToString() &&
                    queue.QueueCount > 0)
                .OrderByDescending(queue => queue.UpdatedAt)
                .ThenBy(queue => queue.Direction)
                .FirstOrDefaultAsync(cancellationToken);

            var updated = current;
            string? auditType = null;
            string? auditDirection = null;
            int? auditQueueCount = null;
            if (emergencyQueue is not null)
            {
                var matchingGroups = configuration.MovementGroups
                    .Where(group => group.Directions.Contains(
                        emergencyQueue.Direction,
                        StringComparer.OrdinalIgnoreCase))
                    .OrderBy(group => group.Id, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (matchingGroups.Length == 0)
                {
                    dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                        junctionId,
                        "ERROR",
                        emergencyQueue.Direction,
                        ToAuditMode(current.Mode),
                        new { code = "UNMAPPED_EMERGENCY_DIRECTION", emergencyQueue.Direction },
                        now));
                    await dbContext.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return current;
                }

                if (current.Mode == JunctionMode.Degraded ||
                    (current.Mode == JunctionMode.Emergency &&
                     (current.ActiveMovementGroupId == matchingGroups[0].Id ||
                      current.PendingMovementGroupId == matchingGroups[0].Id)))
                {
                    await transaction.CommitAsync(cancellationToken);
                    return current;
                }

                updated = stateMachine.RequestEmergencyMovementGroup(
                    current,
                    matchingGroups[0].Id,
                    now);
                auditType = "EMERGENCY_OVERRIDE";
                auditDirection = emergencyQueue.Direction;
                auditQueueCount = emergencyQueue.QueueCount;
            }
            else if (current.Mode == JunctionMode.Emergency)
            {
                updated = stateMachine.EndEmergency(current, now);
                auditType = "EMERGENCY_CLEARED";
            }

            if (updated.Mode == JunctionMode.Automatic)
            {
                var movementGroupId = await SelectNextMovementGroupAsync(
                    dbContext,
                    configuration,
                    junctionId,
                    now,
                    cancellationToken);
                if (movementGroupId is not null &&
                    !string.Equals(
                        movementGroupId,
                        updated.ActiveMovementGroupId,
                        StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(
                        movementGroupId,
                        updated.PendingMovementGroupId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    updated = stateMachine.RequestScheduledMovementGroup(
                        updated,
                        movementGroupId,
                        now);
                    auditType = "AUTOMATIC_SCHEDULE";
                }
            }

            if (ReferenceEquals(updated, current))
            {
                await transaction.CommitAsync(cancellationToken);
                return current;
            }

            updated = await PrepareControllerCommandAsync(
                dbContext,
                current,
                updated,
                now,
                cancellationToken);
            JunctionRuntimePersistenceMapper.UpdateState(persistedState, updated);
            var controllerState = await dbContext.ControllerStates
                .SingleOrDefaultAsync(entity => entity.JunctionId == junctionId, cancellationToken);
            if (controllerState is null)
            {
                dbContext.ControllerStates.Add(JunctionRuntimePersistenceMapper.CreateControllerState(updated));
            }
            else
            {
                JunctionRuntimePersistenceMapper.UpdateControllerState(controllerState, updated, null);
            }

            dbContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                junctionId,
                auditType ?? "STATE_CHANGED",
                auditDirection,
                ToAuditMode(updated.Mode),
                new
                {
                    direction = auditDirection,
                    queueCount = auditQueueCount,
                    movementGroupId = updated.PendingMovementGroupId ?? updated.ActiveMovementGroupId
                },
                now));
            AddTransitionAudit(dbContext, current, updated, now);
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _states[junctionId] = updated;
            return updated;
        }
        finally
        {
            junctionLock.Release();
        }
    }

    private async Task<string?> SelectNextMovementGroupAsync(
        FactoryTrafficDbContext dbContext,
        JunctionConfiguration configuration,
        string junctionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var queues = await dbContext.Queues
            .AsNoTracking()
            .Where(queue => queue.JunctionId == junctionId && queue.QueueCount > 0)
            .ToListAsync(cancellationToken);
        var queuesByGroup = configuration.MovementGroups.ToDictionary(
            group => group.Id,
            _ => new List<QueueState>(),
            StringComparer.OrdinalIgnoreCase);

        foreach (var queue in queues)
        {
            var matchingGroups = configuration.MovementGroups
                .Where(group => group.Directions.Contains(
                    queue.Direction,
                    StringComparer.OrdinalIgnoreCase))
                .ToArray();
            if (matchingGroups.Length != 1)
            {
                if (matchingGroups.Length > 1)
                {
                    logger.LogWarning(
                        "Cannot automatically schedule queue for direction {Direction} at junction {JunctionId}: it belongs to multiple movement groups.",
                        queue.Direction,
                        junctionId);
                }

                continue;
            }

            queuesByGroup[matchingGroups[0].Id].Add(queue);
        }

        var demands = queuesByGroup
            .Where(entry => entry.Value.Count > 0)
            .Select(entry =>
            {
                var groupQueues = entry.Value;
                var highestPriorityVehicleType = groupQueues
                    .Select(queue => Enum.Parse<VehicleType>(queue.VehicleType, ignoreCase: true))
                    .OrderByDescending(GetPriorityPoints)
                    .First();
                var vehicleCount = checked((int)groupQueues.Sum(queue => (long)queue.QueueCount));
                var oldestWaitingSince = groupQueues
                    .Select(queue => queue.OldestVehicleWaitingSince ?? queue.UpdatedAt)
                    .Min();

                return new MovementGroupDemand(
                    entry.Key,
                    vehicleCount,
                    highestPriorityVehicleType,
                    oldestWaitingSince);
            })
            .ToArray();

        return movementGroupScheduler.SelectNextMovementGroup(configuration, demands, now);
    }

    private static int GetPriorityPoints(VehicleType vehicleType) =>
        vehicleType switch
        {
            VehicleType.Emergency => 1000,
            VehicleType.Truck => 100,
            VehicleType.Forklift => 50,
            VehicleType.EmployeeVehicle => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(vehicleType))
        };

    public async Task<int> AdvanceDueTransitionsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
        var dueJunctionIds = await dbContext.JunctionStates
            .AsNoTracking()
            .Where(state =>
                (state.TransitionDeadlineAt <= now ||
                 (state.Mode == JunctionMode.Manual.ToString() &&
                  state.ManualOverrideExpiresAt <= now)) &&
                dbContext.Junctions.Any(junction =>
                    junction.Id == state.JunctionId &&
                    junction.ConfigurationJson != null))
            .Select(state => state.JunctionId)
            .ToListAsync(cancellationToken);

        var advancedCount = 0;
        foreach (var junctionId in dueJunctionIds)
        {
            var junctionLock = GetJunctionLock(junctionId);
            await junctionLock.WaitAsync(cancellationToken);
            try
            {
                await using var transitionContext = await contextFactory.CreateDbContextAsync(cancellationToken);
                await using var transaction = await transitionContext.Database.BeginTransactionAsync(cancellationToken);
                var (configuration, persistedState) = await LoadForUpdateAsync(
                    transitionContext,
                    junctionId,
                    cancellationToken);
                var current = JunctionRuntimePersistenceMapper.ToRuntimeState(configuration, persistedState);
                var transitionIsDue =
                    current.TransitionDeadlineAt is { } deadline &&
                    now >= deadline;
                var manualOverrideIsDue =
                    current.Mode == JunctionMode.Manual &&
                    current.ManualOverrideExpiresAt is { } dueManualExpiry &&
                    now >= dueManualExpiry;
                if (!transitionIsDue && !manualOverrideIsDue)
                {
                    await transaction.CommitAsync(cancellationToken);
                    continue;
                }

                var updated = stateMachine.AdvanceTransition(current, now);
                if (ReferenceEquals(updated, current))
                {
                    await transaction.CommitAsync(cancellationToken);
                    continue;
                }

                updated = await PrepareControllerCommandAsync(
                    transitionContext,
                    current,
                    updated,
                    now,
                    cancellationToken);
                JunctionRuntimePersistenceMapper.UpdateState(persistedState, updated);
                var controllerState = await transitionContext.ControllerStates
                    .SingleOrDefaultAsync(entity => entity.JunctionId == junctionId, cancellationToken);
                if (controllerState is null)
                {
                    transitionContext.ControllerStates.Add(
                        JunctionRuntimePersistenceMapper.CreateControllerState(updated));
                }
                else
                {
                    JunctionRuntimePersistenceMapper.UpdateControllerState(controllerState, updated, null);
                }

                AddTransitionAudit(transitionContext, current, updated, now);
                if (current.Mode == JunctionMode.Manual &&
                    current.ManualOverrideExpiresAt is { } manualExpiry &&
                    now >= manualExpiry &&
                    updated.Mode == JunctionMode.Automatic)
                {
                    transitionContext.AuditEntries.Add(JunctionRuntimePersistenceMapper.CreateAuditEntry(
                        junctionId,
                        "MANUAL_OVERRIDE_EXPIRED",
                        null,
                        ToAuditMode(updated.Mode),
                        new { expiredAt = manualExpiry },
                        now));
                }

                await transitionContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                _states[junctionId] = updated;
                advancedCount++;
            }
            finally
            {
                junctionLock.Release();
            }
        }

        return advancedCount;
    }

    private async Task<JunctionRuntimeState> PrepareControllerCommandAsync(
        FactoryTrafficDbContext dbContext,
        JunctionRuntimeState previous,
        JunctionRuntimeState current,
        DateTimeOffset issuedAt,
        CancellationToken cancellationToken,
        bool force = false,
        string commandType = "SET_SIGNAL_PLAN")
    {
        var requiresControllerCommand =
            force ||
            !SignalPlansMatch(previous.DesiredSignals, current.DesiredSignals) ||
            (current.Mode == JunctionMode.Degraded &&
             current.ActualSignals.IsKnown &&
             current.ActualSignals.Signals is not null &&
             !SignalPlansMatch(current.DesiredSignals, current.ActualSignals.Signals)) ||
            (current.ControllerStatus == ControllerStatus.Pending &&
             previous.ControllerStatus != ControllerStatus.Pending &&
             previous.PendingControllerCommandId is null);
        if (!requiresControllerCommand)
        {
            return current;
        }

        var pendingCommands = await dbContext.ControllerCommands
            .Where(command =>
                command.JunctionId == current.JunctionId &&
                command.Status == "PENDING")
            .ToListAsync(cancellationToken);
        foreach (var pendingCommand in pendingCommands)
        {
            pendingCommand.Status = "SUPERSEDED";
            pendingCommand.ResponseDetails = JsonSerializer.Serialize(new { status = "SUPERSEDED" });
        }

        var command = new ControllerCommand
        {
            Id = Guid.NewGuid(),
            JunctionId = current.JunctionId,
            CommandType = commandType,
            DesiredSignalsJson = JunctionRuntimePersistenceMapper.SerializeSignals(current.DesiredSignals),
            Status = "PENDING",
            IssuedAt = issuedAt,
            DeadlineAt = issuedAt + ControllerAcknowledgementTimeout
        };
        dbContext.ControllerCommands.Add(command);
        return current.WithPendingControllerCommandId(command.Id);
    }

    private async Task<(JunctionConfiguration Configuration, JunctionState State)> LoadForUpdateAsync(
        FactoryTrafficDbContext dbContext,
        string junctionId,
        CancellationToken cancellationToken)
    {
        var configurationJson = await dbContext.Junctions
            .AsNoTracking()
            .Where(junction => junction.Id == junctionId)
            .Select(junction => junction.ConfigurationJson)
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(configurationJson))
        {
            throw new KeyNotFoundException($"Junction '{junctionId}' is not registered with a persisted configuration.");
        }

        var persistedState = await dbContext.JunctionStates
            .FromSqlInterpolated(
                $"""
                SELECT * FROM "JunctionStates"
                WHERE "JunctionId" = {junctionId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Junction '{junctionId}' has no persisted runtime state.");

        return (
            JunctionRuntimePersistenceMapper.DeserializeConfiguration(configurationJson),
            persistedState);
    }

    private static void AddTransitionAudit(
        FactoryTrafficDbContext dbContext,
        JunctionRuntimeState previous,
        JunctionRuntimeState current,
        DateTimeOffset occurredAt)
    {
        if (!HasTransition(previous, current))
        {
            return;
        }

        dbContext.AuditEntries.Add(CreateTransitionAuditEntry(
            current.JunctionId,
            previous,
            current,
            occurredAt));
    }

    private static AuditEntry CreateTransitionAuditEntry(
        string junctionId,
        JunctionRuntimeState previous,
        JunctionRuntimeState current,
        DateTimeOffset occurredAt) =>
        JunctionRuntimePersistenceMapper.CreateAuditEntry(
            junctionId,
            "TRANSITION",
            null,
            ToAuditMode(current.Mode),
            new
            {
                before = new
                {
                    mode = previous.Mode.ToString(),
                    phase = previous.CurrentPhase.ToString(),
                    previous.ActiveMovementGroupId,
                    previous.PendingMovementGroupId,
                    previous.TransitionDeadlineAt
                },
                after = new
                {
                    mode = current.Mode.ToString(),
                    phase = current.CurrentPhase.ToString(),
                    current.ActiveMovementGroupId,
                    current.PendingMovementGroupId,
                    current.TransitionDeadlineAt
                }
            },
            occurredAt);

    private static bool HasTransition(JunctionRuntimeState previous, JunctionRuntimeState current) =>
        previous.Mode != current.Mode ||
        previous.CurrentPhase != current.CurrentPhase ||
        previous.ActiveMovementGroupId != current.ActiveMovementGroupId ||
        previous.PendingMovementGroupId != current.PendingMovementGroupId ||
        previous.ControllerStatus != current.ControllerStatus ||
        previous.TransitionDeadlineAt != current.TransitionDeadlineAt ||
        !SignalPlansMatch(previous.DesiredSignals, current.DesiredSignals) ||
        previous.ActualSignals.IsKnown != current.ActualSignals.IsKnown ||
        (previous.ActualSignals.Signals is not null &&
         current.ActualSignals.Signals is not null &&
         !SignalPlansMatch(previous.ActualSignals.Signals, current.ActualSignals.Signals));

    private static bool SignalPlansMatch(SignalPlan left, SignalPlan right) =>
        left.Signals.Count == right.Signals.Count &&
        left.Signals.All(signal =>
            right.Signals.TryGetValue(signal.Key, out var color) && color == signal.Value);

    private static string ToAuditMode(JunctionMode mode) => mode.ToString().ToUpperInvariant();

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        };

    private SemaphoreSlim GetJunctionLock(string junctionId) =>
        _junctionLocks.GetOrAdd(junctionId, _ => new SemaphoreSlim(1, 1));
}
