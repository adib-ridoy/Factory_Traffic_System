using System.Text.Json;
using System.Text.Json.Serialization;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.State;
using FactoryTraffic.Infrastructure.Persistence.Entities;

namespace FactoryTraffic.Api.Services;

internal static class JunctionRuntimePersistenceMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SerializeConfiguration(JunctionConfiguration configuration) =>
        JsonSerializer.Serialize(
            new JunctionConfigurationDocument(
                configuration.Id,
                configuration.Name,
                configuration.Directions.ToArray(),
                configuration.MovementGroups.Select(group => new MovementGroupDocument(
                    group.Id,
                    group.Name,
                    group.Directions.ToArray(),
                    group.ConflictsWithGroupIds.ToArray())).ToArray()),
            JsonOptions);

    public static JunctionConfiguration DeserializeConfiguration(string configurationJson)
    {
        var document = JsonSerializer.Deserialize<JunctionConfigurationDocument>(
            configurationJson,
            JsonOptions)
            ?? throw new JsonException("Persisted junction configuration is empty.");
        return new JunctionConfiguration(
            document.Id,
            document.Name,
            document.Directions,
            document.MovementGroups.Select(group => new MovementGroup(
                group.Id,
                group.Name,
                group.Directions,
                group.ConflictsWithGroupIds)));
    }

    public static JunctionRuntimeState ToRuntimeState(
        JunctionConfiguration configuration,
        JunctionState persistedState)
    {
        var desiredSignals = DeserializeSignals(persistedState.DesiredSignalsJson)
            ?? throw new JsonException("Persisted desired signals are missing.");
        var actualSignals = DeserializeSignals(persistedState.ActualSignalsJson);

        return new JunctionRuntimeState(
            configuration,
            Enum.Parse<JunctionMode>(persistedState.Mode, ignoreCase: true),
            Enum.Parse<SignalPhase>(persistedState.CurrentPhase, ignoreCase: true),
            persistedState.ActiveMovementGroupId,
            desiredSignals,
            actualSignals is null
                ? ActualSignalSnapshot.Unknown
                : ActualSignalSnapshot.Known(actualSignals),
            Enum.Parse<ControllerStatus>(persistedState.ControllerStatus, ignoreCase: true),
            persistedState.TransitionDeadlineAt,
            persistedState.UpdatedAt,
            persistedState.PendingMovementGroupId,
            persistedState.ManualOverrideExpiresAt,
            persistedState.PendingControllerCommandId);
    }

    public static JunctionState CreateState(JunctionRuntimeState state) => new()
    {
        JunctionId = state.JunctionId,
        Mode = state.Mode.ToString(),
        CurrentPhase = state.CurrentPhase.ToString(),
        ActiveMovementGroupId = state.ActiveMovementGroupId,
        PendingMovementGroupId = state.PendingMovementGroupId,
        DesiredSignalsJson = SerializeSignals(state.DesiredSignals),
        ActualSignalsJson = SerializeSignals(state.ActualSignals.Signals),
        ControllerStatus = state.ControllerStatus.ToString(),
        TransitionDeadlineAt = state.TransitionDeadlineAt,
        UpdatedAt = state.UpdatedAt,
        ManualOverrideExpiresAt = state.ManualOverrideExpiresAt,
        PendingControllerCommandId = state.PendingControllerCommandId
    };

    public static void UpdateState(JunctionState persistedState, JunctionRuntimeState state)
    {
        persistedState.Mode = state.Mode.ToString();
        persistedState.CurrentPhase = state.CurrentPhase.ToString();
        persistedState.ActiveMovementGroupId = state.ActiveMovementGroupId;
        persistedState.PendingMovementGroupId = state.PendingMovementGroupId;
        persistedState.DesiredSignalsJson = SerializeSignals(state.DesiredSignals);
        persistedState.ActualSignalsJson = SerializeSignals(state.ActualSignals.Signals);
        persistedState.ControllerStatus = state.ControllerStatus.ToString();
        persistedState.TransitionDeadlineAt = state.TransitionDeadlineAt;
        persistedState.UpdatedAt = state.UpdatedAt;
        persistedState.ManualOverrideExpiresAt = state.ManualOverrideExpiresAt;
        persistedState.PendingControllerCommandId = state.PendingControllerCommandId;
    }

    public static ControllerState CreateControllerState(JunctionRuntimeState state) => new()
    {
        JunctionId = state.JunctionId,
        Status = state.ControllerStatus.ToString(),
        ActualSignalsJson = SerializeSignals(state.ActualSignals.Signals),
        UpdatedAt = state.UpdatedAt
    };

    public static void UpdateControllerState(
        ControllerState persistedState,
        JunctionRuntimeState state,
        DateTimeOffset? acknowledgedAt)
    {
        persistedState.Status = state.ControllerStatus.ToString();
        persistedState.ActualSignalsJson = SerializeSignals(state.ActualSignals.Signals);
        persistedState.UpdatedAt = state.UpdatedAt;
        if (acknowledgedAt is not null)
        {
            persistedState.LastAcknowledgedAt = acknowledgedAt;
        }
    }

    public static AuditEntry CreateAuditEntry(
        string junctionId,
        string eventType,
        string? direction,
        string? mode,
        object details,
        DateTimeOffset occurredAt) =>
        new(
            junctionId,
            eventType,
            direction,
            mode,
            JsonSerializer.Serialize(details, JsonOptions),
            occurredAt);

    public static string SerializeSignals(SignalPlan? signalPlan) =>
        JsonSerializer.Serialize(signalPlan?.Signals, JsonOptions);

    public static SignalPlan? DeserializeSignals(string signalsJson)
    {
        var signals = JsonSerializer.Deserialize<Dictionary<string, SignalColor>?>(
            signalsJson,
            JsonOptions);
        return signals is { Count: > 0 } ? new SignalPlan(signals) : null;
    }

    private sealed record JunctionConfigurationDocument(
        string Id,
        string Name,
        string[] Directions,
        MovementGroupDocument[] MovementGroups);

    private sealed record MovementGroupDocument(
        string Id,
        string Name,
        string[] Directions,
        string[] ConflictsWithGroupIds);
}
