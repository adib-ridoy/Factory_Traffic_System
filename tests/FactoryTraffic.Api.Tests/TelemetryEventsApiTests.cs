using System.Net;
using System.Net.Http.Json;
using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryTraffic.Api.Tests;

public sealed class TelemetryEventsApiTests : IAsyncLifetime
{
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

    public async Task InitializeAsync()
    {
        await StartApiAsync();
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
        await dbContext.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_junctionId is not null && _factory is not null)
        {
            using var scope = _factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FactoryTrafficDbContext>();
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
}
