using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Api.Services;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.Telemetry;
using Microsoft.AspNetCore.Mvc;

namespace FactoryTraffic.Api.Controllers;

/// <summary>Accepts idempotent vehicle arrival and clearance events.</summary>
[ApiController]
[Route("api/telemetry/events")]
public sealed class TelemetryEventsController(
    ITelemetryIngestionService ingestionService,
    IJunctionRuntimeStore runtimeStore) : ControllerBase
{
    private static readonly TimeSpan AllowedFutureClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Ingests a sequenced vehicle event. Gaps are accepted; duplicate IDs are idempotent,
    /// while sequences not greater than the last accepted sequence for that vehicle return 409.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(TelemetryEventResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TelemetryEventResponse>> Ingest(
        IngestTelemetryEventRequest request,
        CancellationToken cancellationToken)
    {
        if (new[]
            {
                request.EventId,
                request.JunctionId,
                request.VehicleId,
                request.VehicleType,
                request.Direction,
                request.EventType
            }.Any(string.IsNullOrWhiteSpace))
        {
                return await RejectAsync(
                    request.JunctionId,
                    "INVALID_TELEMETRY",
                    "Invalid telemetry event",
                    "Event, junction, vehicle, direction, vehicle type, and event type values are required.",
                    cancellationToken);
        }

        if (!TryParseEventType(request.EventType, out var eventType))
        {
                return await RejectAsync(
                    request.JunctionId,
                    "INVALID_EVENT_TYPE",
                    "Unsupported event type",
                    "EventType must be VEHICLE_ARRIVED or VEHICLE_CLEARED.",
                    cancellationToken);
        }

        if (!TryParseVehicleType(request.VehicleType, out var vehicleType))
        {
                return await RejectAsync(
                    request.JunctionId,
                    "INVALID_VEHICLE_TYPE",
                    "Unsupported vehicle type",
                    "VehicleType must be EMERGENCY, TRUCK, FORKLIFT, or EMPLOYEE_VEHICLE.",
                    cancellationToken);
        }

            if (request.SequenceNo <= 0)
            {
                return await RejectAsync(
                    request.JunctionId,
                    "INVALID_SEQUENCE",
                    "Invalid sequence number",
                    "SequenceNo must be a positive integer.",
                    cancellationToken);
            }

        var occurredAt = request.OccurredAt!.Value;
        var now = DateTimeOffset.UtcNow;
        if (occurredAt == default || occurredAt > now + AllowedFutureClockSkew)
        {
                return await RejectAsync(
                    request.JunctionId,
                    "INVALID_EVENT_TIMESTAMP",
                    "Invalid event timestamp",
                    "OccurredAt must be specified and cannot be more than five minutes in the future.",
                    cancellationToken);
        }

        var telemetryEvent = new VehicleTelemetryEvent(
            request.EventId,
            request.JunctionId,
            request.VehicleId,
            vehicleType,
            request.Direction,
            eventType,
            request.SequenceNo,
            occurredAt);
        var result = await ingestionService.IngestAsync(telemetryEvent, cancellationToken);

        return result.Status switch
        {
            TelemetryIngestionStatus.Accepted => Ok(ToResponse(telemetryEvent, result, false)),
            TelemetryIngestionStatus.Duplicate => Ok(ToResponse(telemetryEvent, result, true)),
            TelemetryIngestionStatus.EventIdConflict => Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Event ID already used",
                detail: "An event ID cannot be reused with a different payload."),
            TelemetryIngestionStatus.StaleSequence => Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Stale vehicle sequence",
                detail: "SequenceNo must be greater than the last accepted sequence number for this vehicle."),
            TelemetryIngestionStatus.JunctionNotFound => Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Junction not found",
                detail: $"Junction '{telemetryEvent.JunctionId}' is not registered."),
            TelemetryIngestionStatus.InvalidDirection => Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid direction",
                detail: $"Direction '{telemetryEvent.Direction}' is not configured for this junction."),
            _ => throw new ArgumentOutOfRangeException(nameof(result.Status))
        };
    }

    private async Task<ActionResult<TelemetryEventResponse>> RejectAsync(
        string junctionId,
        string errorCode,
        string title,
        string detail,
        CancellationToken cancellationToken)
    {
        await runtimeStore.RecordErrorAsync(
            junctionId,
            errorCode,
            detail,
            DateTimeOffset.UtcNow,
            cancellationToken);
        return Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: title,
            detail: detail);
    }

    private static TelemetryEventResponse ToResponse(
        VehicleTelemetryEvent telemetryEvent,
        TelemetryIngestionResult result,
        bool isDuplicate) =>
        new(
            telemetryEvent.EventId,
            telemetryEvent.JunctionId,
            telemetryEvent.SequenceNo,
            result.QueueCount,
            result.ReceivedAt,
            isDuplicate);

    private static bool TryParseEventType(string value, out TelemetryEventType eventType)
    {
        switch (value.Trim().ToUpperInvariant())
        {
            case "VEHICLE_ARRIVED":
                eventType = TelemetryEventType.VehicleArrived;
                return true;
            case "VEHICLE_CLEARED":
                eventType = TelemetryEventType.VehicleCleared;
                return true;
            default:
                eventType = default;
                return false;
        }
    }

    private static bool TryParseVehicleType(string value, out VehicleType vehicleType)
    {
        switch (value.Trim().ToUpperInvariant())
        {
            case "EMERGENCY":
                vehicleType = VehicleType.Emergency;
                return true;
            case "TRUCK":
                vehicleType = VehicleType.Truck;
                return true;
            case "FORKLIFT":
                vehicleType = VehicleType.Forklift;
                return true;
            case "EMPLOYEE_VEHICLE":
                vehicleType = VehicleType.EmployeeVehicle;
                return true;
            default:
                vehicleType = default;
                return false;
        }
    }
}
