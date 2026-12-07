using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Api.Services;
using FactoryTraffic.Domain.Enums;
using FactoryTraffic.Domain.State;
using Microsoft.AspNetCore.Mvc;

namespace FactoryTraffic.Api.Controllers;

/// <summary>Simulates responses from a junction controller.</summary>
[ApiController]
[Route("api/controller/ack")]
public sealed class ControllerAckController(
    IJunctionRuntimeStore runtimeStore,
    IDelayedControllerAckScheduler delayedAckScheduler) : ControllerBase
{
    /// <summary>Applies an ACK, NACK, OFFLINE, or asynchronous delayed ACK to the pending command.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(ControllerAckResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ControllerAckResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ControllerAckResponse>> Acknowledge(
        ControllerAckRequest request,
        CancellationToken cancellationToken)
    {
        var junction = runtimeStore.Find(request.JunctionId);
        if (junction is null)
        {
            return Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Junction not found",
                detail: $"Junction '{request.JunctionId}' is not registered.");
        }

        var status = request.Status.Trim().ToUpperInvariant();
        var responseType = status switch
        {
            "ACK" => ControllerResponseType.Acknowledged,
            "NACK" => ControllerResponseType.NegativeAcknowledgement,
            "OFFLINE" => ControllerResponseType.Offline,
            "DELAYED_ACK" => ControllerResponseType.Acknowledged,
            _ => (ControllerResponseType?)null
        };
        if (responseType is null)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Unsupported controller response",
                detail: "Status must be ACK, NACK, OFFLINE, or DELAYED_ACK.");
        }

        var commandId = await runtimeStore.GetPendingControllerCommandIdAsync(
            junction.JunctionId,
            cancellationToken);
        if (commandId is null)
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "No pending controller command",
                detail: "The junction has no command awaiting a controller response.");
        }

        SignalPlan? actualSignals = null;
        if (request.ActualSignals is not null &&
            status is "ACK" or "DELAYED_ACK")
        {
            actualSignals = new SignalPlan(request.ActualSignals);
            if (!actualSignals.MatchesDirections(junction.Configuration.Directions))
            {
                await runtimeStore.RecordErrorAsync(
                    junction.JunctionId,
                    "INVALID_CONTROLLER_SIGNALS",
                    "Controller ACK must report every configured direction exactly once.",
                    DateTimeOffset.UtcNow,
                    cancellationToken);
                return Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid controller signal report",
                    detail: "ActualSignals must include every configured direction exactly once.");
            }
        }

        if (status == "DELAYED_ACK")
        {
            var delay = TimeSpan.FromSeconds(request.DelaySeconds);
            await delayedAckScheduler.ScheduleAsync(
                junction.JunctionId,
                commandId.Value,
                actualSignals,
                delay,
                cancellationToken);
            return Accepted(new ControllerAckResponse(
                junction.JunctionId,
                commandId.Value,
                status,
                DateTimeOffset.UtcNow + delay));
        }

        var applied = await runtimeStore.ReportControllerResponseAsync(
            junction.JunctionId,
            commandId.Value,
            responseType.Value,
            status == "ACK" ? actualSignals : null,
            DateTimeOffset.UtcNow,
            cancellationToken);
        if (!applied)
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Controller command is no longer pending",
                detail: "The command was already acknowledged, superseded, or timed out.");
        }

        if (responseType == ControllerResponseType.Acknowledged)
        {
            await runtimeStore.ReconcileDemandAsync(
                junction.JunctionId,
                DateTimeOffset.UtcNow,
                cancellationToken);
        }

        return Ok(new ControllerAckResponse(
            junction.JunctionId,
            commandId.Value,
            status,
            DateTimeOffset.UtcNow));
    }
}
