using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Api.Services;
using FactoryTraffic.Domain.State;
using FactoryTraffic.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryTraffic.Api.Tests;

public sealed class TelemetryEventsApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _connectionString = GetConnectionString();
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string? _junctionId;

    [Fact]
    public async Task ValidEventIsPersistedAndIncrementsQueue()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var response = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("arrival-1", 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<TelemetryEventResponse>();
        Assert.NotNull(result);
        Assert.Equal("arrival-1", result.EventId);
        Assert.Equal(1, result.QueueCount);
        Assert.False(result.IsDuplicate);
    }

    [Fact]
    public async Task OpenApiDocumentListsTelemetryIngestionEndpoint()
    {
        await StartApiAsync();

        using var response = await _client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/telemetry/events", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OperatorDashboardListsConfiguredJunctionsAndQueues()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var telemetryResponse = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload(
                $"dashboard-arrival-{_junctionId}",
                1,
                direction: "east",
                vehicleType: "TRUCK"));
        Assert.Equal(HttpStatusCode.OK, telemetryResponse.StatusCode);

        using var dashboardResponse = await _client.GetAsync("/api/junctions");
        Assert.Equal(HttpStatusCode.OK, dashboardResponse.StatusCode);
        var junctions = await dashboardResponse.Content
            .ReadFromJsonAsync<JunctionDashboardResponse[]>(ApiJsonOptions);
        Assert.NotNull(junctions);
        var junction = Assert.Single(junctions, item => item.JunctionId == _junctionId);
        Assert.Equal(_junctionId, junction.JunctionId);
        Assert.Equal("Telemetry API Test Junction", junction.Name);
        Assert.Contains("north", junction.Directions);
        Assert.Contains(junction.MovementGroups, group => group.Id == "north-south");
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Pending, junction.ControllerStatus);
        Assert.Null(junction.ActualSignals);

        var queue = Assert.Single(junction.Queues);
        Assert.Equal("east", queue.Direction);
        Assert.Equal(1, queue.QueueCount);
    }

    [Fact]
    public async Task NewJunctionStartsWithAnUnconfirmedAllRedControllerCommand()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var stateResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
        Assert.Equal(HttpStatusCode.OK, stateResponse.StatusCode);
        var state = await stateResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);

        Assert.NotNull(state);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Pending, state.ControllerStatus);
        Assert.Null(state.ActualSignals);
        Assert.All(state.DesiredSignals.Values, signal =>
            Assert.Equal(FactoryTraffic.Domain.Enums.SignalColor.Red, signal));
        Assert.NotNull(state.PendingControllerCommandId);
    }

    [Fact]
    public async Task InitialControllerCommandCanBeAcknowledgedAfterFiveSeconds()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
        var command = await dbContext.ControllerCommands
            .SingleAsync(item => item.JunctionId == _junctionId);
        var runtimeStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();

        var accepted = await runtimeStore.ReportControllerResponseAsync(
            _junctionId!,
            command.Id,
            FactoryTraffic.Domain.Enums.ControllerResponseType.Acknowledged,
            SignalPlan.AllRed(runtimeStore.Find(_junctionId!)!.Configuration.Directions),
            command.IssuedAt.AddSeconds(10),
            CancellationToken.None);

        Assert.True(accepted);
        Assert.Equal(
            FactoryTraffic.Domain.Enums.ControllerStatus.Online,
            runtimeStore.Find(_junctionId!)!.ControllerStatus);
    }

    [Fact]
    public async Task AutomaticQueueDemandSchedulesMovementAndEmptyQueueDoesNotDegradeJunction()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var arrival = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload(
                $"auto-arrival-{_junctionId}",
                1,
                vehicleId: "auto-scheduled-vehicle"));
        Assert.Equal(HttpStatusCode.OK, arrival.StatusCode);

        var runtimeStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();
        var waitingState = runtimeStore.Find(_junctionId!);
        Assert.NotNull(waitingState);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Automatic, waitingState.Mode);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalPhase.AllRed, waitingState.CurrentPhase);
        Assert.Equal("north-south", waitingState.PendingMovementGroupId);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Pending, waitingState.ControllerStatus);
        Assert.Null(waitingState.TransitionDeadlineAt);
        Assert.NotNull(waitingState.PendingControllerCommandId);
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
            var oldestWaitingSince = await dbContext.Queues
                .Where(queue =>
                    queue.JunctionId == _junctionId &&
                    queue.Direction == "north" &&
                    queue.VehicleType == "Truck")
                .Select(queue => queue.OldestVehicleWaitingSince)
                .SingleAsync();
            Assert.NotNull(oldestWaitingSince);
        }

        using var initialAck = await _client.PostAsJsonAsync(
            "/api/controller/ack",
            new { junctionId = _junctionId, status = "ACK" });
        Assert.Equal(HttpStatusCode.OK, initialAck.StatusCode);
        var acknowledgedAllRedState = runtimeStore.Find(_junctionId!);
        Assert.NotNull(acknowledgedAllRedState);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Online, acknowledgedAllRedState.ControllerStatus);
        Assert.NotNull(acknowledgedAllRedState.TransitionDeadlineAt);

        await Task.Delay(TimeSpan.FromSeconds(2.1));
        await runtimeStore.AdvanceDueTransitionsAsync(
            DateTimeOffset.UtcNow,
            CancellationToken.None);
        var greenState = runtimeStore.Find(_junctionId!);
        Assert.NotNull(greenState);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalPhase.Green, greenState.CurrentPhase);
        Assert.Equal("north-south", greenState.ActiveMovementGroupId);
        Assert.NotNull(greenState.PendingControllerCommandId);

        using var greenAck = await _client.PostAsJsonAsync(
            "/api/controller/ack",
            new { junctionId = _junctionId, status = "ACK" });
        Assert.Equal(HttpStatusCode.OK, greenAck.StatusCode);

        using var clearance = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload(
                $"auto-clearance-{_junctionId}",
                2,
                eventType: "VEHICLE_CLEARED",
                vehicleId: "auto-scheduled-vehicle"));
        Assert.Equal(HttpStatusCode.OK, clearance.StatusCode);

        var clearedState = runtimeStore.Find(_junctionId!);
        Assert.NotNull(clearedState);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Automatic, clearedState.Mode);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Online, clearedState.ControllerStatus);
        Assert.True(clearedState.ActualSignals.IsKnown);
        Assert.Equal(0, await ReadQueueCountAsync());
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
            var oldestWaitingSince = await dbContext.Queues
                .Where(queue =>
                    queue.JunctionId == _junctionId &&
                    queue.Direction == "north" &&
                    queue.VehicleType == "Truck")
                .Select(queue => queue.OldestVehicleWaitingSince)
                .SingleAsync();
            Assert.Null(oldestWaitingSince);
        }
    }

    [Fact]
    public async Task RepeatedEventIdIsIdempotentAndCannotChangeItsPayload()
    {
        await StartApiAsync();
        await CreateJunctionAsync();
        var payload = CreateEventPayload("arrival-duplicate", 1);

        using var accepted = await _client.PostAsJsonAsync("/api/telemetry/events", payload);
        using var duplicate = await _client.PostAsJsonAsync("/api/telemetry/events", payload);
        using var reusedId = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("arrival-duplicate", 2, "VEHICLE_CLEARED"));

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, reusedId.StatusCode);
        var duplicateResult = await duplicate.Content.ReadFromJsonAsync<TelemetryEventResponse>();
        Assert.NotNull(duplicateResult);
        Assert.True(duplicateResult.IsDuplicate);
        Assert.Equal(1, duplicateResult.QueueCount);
        Assert.Equal(1, await ReadQueueCountAsync());
    }

    [Fact]
    public async Task MalformedPayloadValuesAreRejected()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var invalidEventType = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("invalid-event-type", 1, "VEHICLE_STOPPED"));
        using var invalidVehicleType = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("invalid-vehicle-type", 1, vehicleType: "BUS"));
        using var missingEventId = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("", 1));
        using var blankVehicleId = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("blank-vehicle", 1, vehicleId: " "));
        using var invalidDirection = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("invalid-direction", 1, direction: "loading-bay"));
        using var invalidSequence = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("invalid-sequence", 0));
        using var futureTimestamp = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("future-timestamp", 1, occurredAt: DateTimeOffset.UtcNow.AddMinutes(6)));
        using var malformedJson = await _client.PostAsync(
            "/api/telemetry/events",
            new StringContent("{")
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") }
            });

        Assert.Equal(HttpStatusCode.BadRequest, invalidEventType.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidVehicleType.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingEventId.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, blankVehicleId.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidDirection.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidSequence.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, futureTimestamp.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformedJson.StatusCode);
        Assert.Equal(0, await ReadQueueCountAsync());
    }

    [Fact]
    public async Task StaleSequenceIsRejectedAndDoesNotMutateQueue()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var first = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("arrival-sequence-2", 2));
        using var stale = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("arrival-sequence-1", 1));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(1, await ReadQueueCountAsync());
    }

    [Fact]
    public async Task RepeatedClearancesNeverDecrementQueueBelowZero()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var arrival = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("vehicle-arrival", 1));
        using var firstClearance = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("vehicle-clearance-1", 2, "VEHICLE_CLEARED"));
        using var repeatedClearance = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("vehicle-clearance-2", 3, "VEHICLE_CLEARED"));

        Assert.Equal(HttpStatusCode.OK, arrival.StatusCode);
        Assert.Equal(HttpStatusCode.OK, firstClearance.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeatedClearance.StatusCode);
        var firstClearanceResult = await firstClearance.Content.ReadFromJsonAsync<TelemetryEventResponse>();
        var repeatedClearanceResult = await repeatedClearance.Content.ReadFromJsonAsync<TelemetryEventResponse>();
        Assert.NotNull(firstClearanceResult);
        Assert.NotNull(repeatedClearanceResult);
        Assert.Equal(0, firstClearanceResult.QueueCount);
        Assert.Equal(0, repeatedClearanceResult.QueueCount);
        Assert.Equal(0, await ReadQueueCountAsync());
    }

    [Fact]
    public async Task ConcurrentEventsAndCommandsAreSerializedAcrossApiHosts()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        await using var secondFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:FactoryTraffic"] = _connectionString
                }));
        });
        using var secondClient = secondFactory.CreateClient();

        const int operationCount = 24;
        var operations = new List<Task<HttpResponseMessage>>(operationCount * 2);
        for (var index = 0; index < operationCount; index++)
        {
            var eventClient = index % 2 == 0 ? _client : secondClient;
            var commandClient = index % 2 == 0 ? secondClient : _client;
            operations.Add(eventClient.PostAsJsonAsync(
                "/api/telemetry/events",
                CreateEventPayload(
                    $"concurrent-arrival-{_junctionId}-{index}",
                    1,
                    vehicleId: $"concurrent-vehicle-{index}")));
            operations.Add(commandClient.PostAsJsonAsync(
                $"/api/junctions/{_junctionId}/commands",
                new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" }));
        }

        var responses = await Task.WhenAll(operations);
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        Assert.Equal(operationCount, await ReadQueueCountAsync());

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
        Assert.Equal(
            operationCount,
            await dbContext.TelemetryEvents.CountAsync(item => item.JunctionId == _junctionId));
        Assert.Equal(
            operationCount,
            await dbContext.AuditEntries.CountAsync(entry =>
                entry.JunctionId == _junctionId && entry.EventType == "VEHICLE_ARRIVED"));
        Assert.Equal(
            operationCount,
            await dbContext.AuditEntries.CountAsync(entry =>
                entry.JunctionId == _junctionId && entry.EventType == "COMMAND"));
        Assert.Equal(
            "Manual",
            await dbContext.JunctionStates
                .Where(state => state.JunctionId == _junctionId)
                .Select(state => state.Mode)
                .SingleAsync());
    }

    [Theory]
    [InlineData("NACK", FactoryTraffic.Domain.Enums.ControllerStatus.Degraded)]
    [InlineData("OFFLINE", FactoryTraffic.Domain.Enums.ControllerStatus.Offline)]
    public async Task ControllerFailuresEnterFailSafeWithoutClaimingActualSignals(
        string status,
        FactoryTraffic.Domain.Enums.ControllerStatus expectedControllerStatus)
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);

        using var ackResponse = await _client.PostAsJsonAsync(
            "/api/controller/ack",
            new { junctionId = _junctionId, status });
        Assert.Equal(HttpStatusCode.OK, ackResponse.StatusCode);

        using var stateResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
        var state = await stateResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(state);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Degraded, state.Mode);
        Assert.Equal(expectedControllerStatus, state.ControllerStatus);
        Assert.Null(state.ActualSignals);
        Assert.All(state.DesiredSignals.Values, color =>
            Assert.Equal(FactoryTraffic.Domain.Enums.SignalColor.Red, color));
    }

    [Fact]
    public async Task DivergentAcknowledgementRecordsObservedSignalsAndDegrades()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);
        using var ackResponse = await _client.PostAsJsonAsync(
            "/api/controller/ack",
            new
            {
                junctionId = _junctionId,
                status = "ACK",
                actualSignals = new Dictionary<string, string>
                {
                    ["north"] = "Green",
                    ["south"] = "Red",
                    ["east"] = "Red",
                    ["west"] = "Red"
                }
            });
        Assert.Equal(HttpStatusCode.OK, ackResponse.StatusCode);

        using var stateResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
        var state = await stateResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(state);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Degraded, state.Mode);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalColor.Green, state.ActualSignals!["north"]);
        Assert.All(state.DesiredSignals.Values, color =>
            Assert.Equal(FactoryTraffic.Domain.Enums.SignalColor.Red, color));
        Assert.NotNull(state.PendingControllerCommandId);
    }

    [Fact]
    public async Task DelayedAcknowledgementIsAppliedByBackgroundWorker()
    {
        await StartApiAsync();
        await CreateJunctionAsync();
        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);

        using var ackResponse = await _client.PostAsJsonAsync(
            "/api/controller/ack",
            new { junctionId = _junctionId, status = "DELAYED_ACK" });
        Assert.Equal(HttpStatusCode.Accepted, ackResponse.StatusCode);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
        JunctionRuntimeResponse? state = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var stateResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
            state = await stateResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
            if (state?.ControllerStatus == FactoryTraffic.Domain.Enums.ControllerStatus.Online)
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.NotNull(state);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Online, state.ControllerStatus);
        Assert.NotNull(state.ActualSignals);
    }

    [Fact]
    public async Task ControllerCommandTimeoutEntersDegradedFailSafe()
    {
        await StartApiAsync();
        await CreateJunctionAsync();
        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);

        var runtimeStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();
        var commandId = await runtimeStore.GetPendingControllerCommandIdAsync(
            _junctionId!,
            CancellationToken.None);
        Assert.NotNull(commandId);
        var expired = await runtimeStore.ExpirePendingControllerCommandsAsync(
            DateTimeOffset.UtcNow.AddSeconds(31),
            CancellationToken.None);

        Assert.True(expired >= 1);
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
            var commandStatus = await dbContext.ControllerCommands
                .Where(command => command.Id == commandId)
                .Select(command => command.Status)
                .SingleAsync();
            Assert.Equal("TIMED_OUT", commandStatus);
        }

        var state = runtimeStore.Find(_junctionId!);
        Assert.NotNull(state);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Degraded, state.Mode);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Degraded, state.ControllerStatus);
        Assert.False(state.ActualSignals.IsKnown);
        Assert.Null(state.ManualOverrideExpiresAt);
    }

    [Fact]
    public async Task LateControllerAcknowledgementIsRejectedAndCommandTimesOut()
    {
        await StartApiAsync();
        await CreateJunctionAsync();
        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);

        var runtimeStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();
        var commandId = await runtimeStore.GetPendingControllerCommandIdAsync(
            _junctionId!,
            CancellationToken.None);
        Assert.NotNull(commandId);
        var lateResponseAt = DateTimeOffset.UtcNow.AddMinutes(1);
        var accepted = await runtimeStore.ReportControllerResponseAsync(
            _junctionId!,
            commandId.Value,
            FactoryTraffic.Domain.Enums.ControllerResponseType.Acknowledged,
            SignalPlan.AllRed(runtimeStore.Find(_junctionId!)!.Configuration.Directions),
            lateResponseAt,
            CancellationToken.None);

        Assert.False(accepted);
        Assert.False(runtimeStore.Find(_junctionId!)!.ActualSignals.IsKnown);
        var expired = await runtimeStore.ExpirePendingControllerCommandsAsync(
            lateResponseAt,
            CancellationToken.None);
        Assert.True(expired >= 1);
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
            var commandStatus = await dbContext.ControllerCommands
                .Where(command => command.Id == commandId)
                .Select(command => command.Status)
                .SingleAsync();
            Assert.Equal("TIMED_OUT", commandStatus);
        }

        var state = runtimeStore.Find(_junctionId!);
        Assert.NotNull(state);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Degraded, state.Mode);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Degraded, state.ControllerStatus);
        Assert.False(state.ActualSignals.IsKnown);
    }

    [Fact]
    public async Task EmergencyDemandOverridesManualModeAndReturnsToAutomaticWhenCleared()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);
        var manualState = await commandResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(manualState);
        Assert.InRange(
            (manualState.ManualOverrideExpiresAt!.Value - DateTimeOffset.UtcNow).TotalSeconds,
            295,
            300);

        var runtimeStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();
        await runtimeStore.ReconcileDemandAsync(
            _junctionId!,
            DateTimeOffset.UtcNow.AddSeconds(1),
            CancellationToken.None);
        var noEmergencyState = runtimeStore.Find(_junctionId!);
        Assert.NotNull(noEmergencyState);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Manual, noEmergencyState.Mode);

        using var emergencyArrival = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload(
                "emergency-arrival",
                1,
                vehicleType: "EMERGENCY",
                direction: "east",
                vehicleId: "emergency-vehicle"));
        Assert.Equal(HttpStatusCode.OK, emergencyArrival.StatusCode);
        var emergencyState = runtimeStore.Find(_junctionId!);
        Assert.NotNull(emergencyState);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Emergency, emergencyState.Mode);
        Assert.Null(emergencyState.ManualOverrideExpiresAt);
        Assert.Equal("east-west", emergencyState.PendingMovementGroupId);

        using var emergencyClearance = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload(
                "emergency-clearance",
                2,
                eventType: "VEHICLE_CLEARED",
                vehicleType: "EMERGENCY",
                direction: "east",
                vehicleId: "emergency-vehicle"));
        Assert.Equal(HttpStatusCode.OK, emergencyClearance.StatusCode);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Automatic, runtimeStore.Find(_junctionId!)!.Mode);
    }

    [Fact]
    public async Task ManualOverrideExpiresToAutomaticMode()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);
        var manualState = await commandResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(manualState);
        Assert.NotNull(manualState.ManualOverrideExpiresAt);

        var runtimeStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();
        await runtimeStore.AdvanceDueTransitionsAsync(
            manualState.ManualOverrideExpiresAt.Value.AddSeconds(1),
            CancellationToken.None);

        var expiredState = runtimeStore.Find(_junctionId!);
        Assert.NotNull(expiredState);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Automatic, expiredState.Mode);
        Assert.Null(expiredState.ManualOverrideExpiresAt);
    }

    [Fact]
    public async Task RestartRequestsAllRedAndResumesOnlyAfterControllerConfirmation()
    {
        await StartApiAsync();
        await CreateJunctionAsync();

        using var telemetryResponse = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("persisted-arrival", 1));
        Assert.Equal(HttpStatusCode.OK, telemetryResponse.StatusCode);

        using var commandResponse = await _client.PostAsJsonAsync(
            $"/api/junctions/{_junctionId}/commands",
            new { command = "MANUAL_GREEN_REQUEST", movementGroupId = "north-south" });
        Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);

        var runtimeStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();
        var reportedAt = DateTimeOffset.UtcNow;
        var report = await runtimeStore.ReportControllerSignalsAsync(
            _junctionId!,
            SignalPlan.AllRed(["north", "south", "east", "west"]),
            reportedAt,
            CancellationToken.None);
        var persistedDeadline = NormalizeToMicroseconds(reportedAt.AddSeconds(2));
        Assert.Equal(persistedDeadline, NormalizeToMicroseconds(report.TransitionDeadlineAt!.Value));

        await RestartApiAsync();

        using var stateResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
        Assert.Equal(HttpStatusCode.OK, stateResponse.StatusCode);
        var restoredState = await stateResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(restoredState);
        Assert.Equal(_junctionId, restoredState.JunctionId);
        Assert.Equal(FactoryTraffic.Domain.Enums.JunctionMode.Manual, restoredState.Mode);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalPhase.AllRed, restoredState.CurrentPhase);
        Assert.Equal("north-south", restoredState.PendingMovementGroupId);
        Assert.Null(restoredState.TransitionDeadlineAt);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalColor.Red, restoredState.DesiredSignals["north"]);
        Assert.Null(restoredState.ActualSignals);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Pending, restoredState.ControllerStatus);
        Assert.NotNull(restoredState.PendingControllerCommandId);
        Assert.Equal(1, await ReadQueueCountAsync());
        var recoveryCommandId = restoredState.PendingControllerCommandId;

        await RestartApiAsync();

        using var resumedRecoveryResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
        var resumedRecoveryState = await resumedRecoveryResponse.Content
            .ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(resumedRecoveryState);
        Assert.Equal(recoveryCommandId, resumedRecoveryState.PendingControllerCommandId);
        Assert.Null(resumedRecoveryState.ActualSignals);

        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
            var recoveryDetails = await dbContext.AuditEntries
                .Where(entry =>
                    entry.JunctionId == _junctionId &&
                    entry.EventType == "STATE_RECOVERED")
                .OrderByDescending(entry => entry.OccurredAt)
                .Select(entry => entry.DetailsJson)
                .FirstAsync();
            using var details = JsonDocument.Parse(recoveryDetails);
            Assert.Equal(
                "AllRed",
                details.RootElement.GetProperty("previousPhase").GetString());
            Assert.Equal(
                persistedDeadline,
                NormalizeToMicroseconds(
                    details.RootElement
                        .GetProperty("previousTransitionDeadlineAt")
                        .GetDateTimeOffset()));
            Assert.Equal(
                "RECOVERY_SET_ALL_RED",
                await dbContext.ControllerCommands
                    .Where(command => command.Id == recoveryCommandId)
                    .Select(command => command.CommandType)
                    .SingleAsync());
            Assert.Equal(
                1,
                await dbContext.ControllerCommands.CountAsync(command =>
                    command.JunctionId == _junctionId &&
                    command.CommandType == "RECOVERY_SET_ALL_RED" &&
                    command.Status == "PENDING"));
        }

        using var restoredConfigurationEvent = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("persisted-south-arrival", 2, direction: "south"));
        Assert.Equal(HttpStatusCode.OK, restoredConfigurationEvent.StatusCode);

        using var recoveryAck = await _client.PostAsJsonAsync(
            "/api/controller/ack",
            new { junctionId = _junctionId, status = "ACK" });
        Assert.Equal(HttpStatusCode.OK, recoveryAck.StatusCode);
        using var confirmedStateResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
        var confirmedState = await confirmedStateResponse.Content
            .ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(confirmedState);
        Assert.Equal(FactoryTraffic.Domain.Enums.ControllerStatus.Online, confirmedState.ControllerStatus);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalColor.Red, confirmedState.ActualSignals!["north"]);
        Assert.NotNull(confirmedState.TransitionDeadlineAt);

        var restoredStore = _factory.Services.GetRequiredService<IJunctionRuntimeStore>();
        var advancedCount = await restoredStore.AdvanceDueTransitionsAsync(
            confirmedState.TransitionDeadlineAt.Value,
            CancellationToken.None);
        Assert.Equal(1, advancedCount);

        using var advancedResponse = await _client.GetAsync($"/api/junctions/{_junctionId}");
        var advancedState = await advancedResponse.Content.ReadFromJsonAsync<JunctionRuntimeResponse>(ApiJsonOptions);
        Assert.NotNull(advancedState);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalPhase.Green, advancedState.CurrentPhase);
        Assert.Equal("north-south", advancedState.ActiveMovementGroupId);
        Assert.Equal(FactoryTraffic.Domain.Enums.SignalColor.Red, advancedState.ActualSignals!["north"]);
        Assert.NotNull(advancedState.PendingControllerCommandId);
    }

    [Fact]
    public async Task HistorySupportsEventTypeDirectionAndModeFilters()
    {
        await StartApiAsync();
        await CreateJunctionAsync();
        using var eventResponse = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("history-arrival", 1));
        Assert.Equal(HttpStatusCode.OK, eventResponse.StatusCode);

        using var filteredHistory = await _client.GetAsync(
            $"/api/junctions/{_junctionId}/history?eventType=vehicle_arrived&direction=NORTH&mode=automatic");
        using var unmatchedHistory = await _client.GetAsync(
            $"/api/junctions/{_junctionId}/history?eventType=COMMAND&mode=MANUAL");

        Assert.Equal(HttpStatusCode.OK, filteredHistory.StatusCode);
        Assert.Equal(HttpStatusCode.OK, unmatchedHistory.StatusCode);
        var entries = await filteredHistory.Content.ReadFromJsonAsync<AuditEntryResponse[]>();
        var unmatched = await unmatchedHistory.Content.ReadFromJsonAsync<AuditEntryResponse[]>();
        Assert.NotNull(entries);
        Assert.NotNull(unmatched);
        var entry = Assert.Single(entries);
        Assert.Equal("VEHICLE_ARRIVED", entry.EventType);
        Assert.Equal("north", entry.Direction);
        Assert.Equal("AUTOMATIC", entry.Mode);
        Assert.Empty(unmatched);
    }

    [Fact]
    public async Task AuditEntriesCannotBeModifiedThroughDbContext()
    {
        await StartApiAsync();
        await CreateJunctionAsync();
        using var eventResponse = await _client.PostAsJsonAsync(
            "/api/telemetry/events",
            CreateEventPayload("immutable-audit-entry", 1));
        Assert.Equal(HttpStatusCode.OK, eventResponse.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
        var entry = await dbContext.AuditEntries.FirstAsync(audit => audit.JunctionId == _junctionId);
        dbContext.Entry(entry).State = EntityState.Modified;

        await Assert.ThrowsAsync<InvalidOperationException>(() => dbContext.SaveChangesAsync());
    }

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<FactoryTrafficDbContext>()
            .UseNpgsql(_connectionString)
            .Options;
        await using var dbContext = new FactoryTrafficDbContext(options);
        await dbContext.Database.MigrateAsync();
        await StartApiAsync();
    }

    public async Task DisposeAsync()
    {
        if (_junctionId is not null && _factory is not null)
        {
            using var scope = _factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
            await dbContext.AuditEntries
                .Where(entry => entry.JunctionId == _junctionId)
                .ExecuteDeleteAsync();
            await dbContext.Junctions
                .Where(junction => junction.Id == _junctionId)
                .ExecuteDeleteAsync();
        }

        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    private async Task RestartApiAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        _factory = null!;
        _client = null!;
        await StartApiAsync();
    }

    private Task StartApiAsync()
    {
        if (_factory is not null)
        {
            return Task.CompletedTask;
        }

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:FactoryTraffic"] = _connectionString
                }));
        });
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    private async Task CreateJunctionAsync()
    {
        _junctionId = $"telemetry-test-{Guid.NewGuid():N}";
        using var response = await _client.PostAsJsonAsync(
            "/api/junctions",
            new
            {
                id = _junctionId,
                name = "Telemetry API Test Junction",
                directions = new[] { "north", "south", "east", "west" },
                movementGroups = new[]
                {
                    new
                    {
                        id = "north-south",
                        name = "North/South",
                        directions = new[] { "north", "south" },
                        conflictsWithGroupIds = new[] { "east-west" }
                    },
                    new
                    {
                        id = "east-west",
                        name = "East/West",
                        directions = new[] { "east", "west" },
                        conflictsWithGroupIds = new[] { "north-south" }
                    }
                }
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private object CreateEventPayload(
        string eventId,
        long sequenceNo,
        string eventType = "VEHICLE_ARRIVED",
        string vehicleType = "TRUCK",
        DateTimeOffset? occurredAt = null,
        string vehicleId = "vehicle-1",
        string direction = "north") =>
        new
        {
            eventId,
            junctionId = _junctionId,
            vehicleId,
            vehicleType,
            direction,
            eventType,
            sequenceNo,
            occurredAt = occurredAt ?? DateTimeOffset.UtcNow
        };

    private async Task<int> ReadQueueCountAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
        return await dbContext.Queues
            .Where(queue =>
                queue.JunctionId == _junctionId &&
                queue.Direction == "north" &&
                queue.VehicleType == "Truck")
            .Select(queue => queue.QueueCount)
            .SingleOrDefaultAsync();
    }

    private static string GetConnectionString()
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(typeof(Program).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();
        return configuration.GetConnectionString("FactoryTraffic")
            ?? throw new InvalidOperationException(
                "Telemetry API tests require the FactoryTraffic connection string in API user-secrets or ConnectionStrings__FactoryTraffic.");
    }

    private static DateTimeOffset NormalizeToMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);
}
