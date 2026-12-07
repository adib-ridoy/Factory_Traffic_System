using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Api.Services;
using FactoryTraffic.Domain.Commands;
using FactoryTraffic.Domain.State;
using Microsoft.AspNetCore.Mvc;

namespace FactoryTraffic.Api.Controllers;

[ApiController]
[Route("api/junctions/{junctionId}/commands")]
public sealed class JunctionCommandsController(IJunctionRuntimeStore runtimeStore) : ControllerBase
{
    /// <summary>Applies an operator intent without accepting raw signal-state writes.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(JunctionRuntimeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<JunctionRuntimeResponse>> Execute(
        string junctionId,
        JunctionCommandRequest request,
        CancellationToken cancellationToken)
    {
        JunctionCommand command;
        if (string.Equals(request.Command, "MANUAL_GREEN_REQUEST", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(request.MovementGroupId))
            {
                await runtimeStore.RecordErrorAsync(
                    junctionId,
                    "INVALID_COMMAND",
                    "MANUAL_GREEN_REQUEST requires a configured movementGroupId.",
                    DateTimeOffset.UtcNow,
                    cancellationToken);
                return Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Movement group is required",
                    detail: "MANUAL_GREEN_REQUEST requires a configured movementGroupId.");
            }

            command = JunctionCommand.ManualGreenRequest(request.MovementGroupId);
        }
        else if (string.Equals(request.Command, "RETURN_TO_AUTOMATIC", StringComparison.Ordinal))
        {
            if (request.MovementGroupId is not null)
            {
                await runtimeStore.RecordErrorAsync(
                    junctionId,
                    "INVALID_COMMAND",
                    "RETURN_TO_AUTOMATIC does not accept a movementGroupId.",
                    DateTimeOffset.UtcNow,
                    cancellationToken);
                return Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Unexpected movement group",
                    detail: "RETURN_TO_AUTOMATIC does not accept a movementGroupId.");
            }

            command = JunctionCommand.ReturnToAutomatic();
        }
        else
        {
            await runtimeStore.RecordErrorAsync(
                junctionId,
                "UNSUPPORTED_COMMAND",
                "Supported commands are MANUAL_GREEN_REQUEST and RETURN_TO_AUTOMATIC.",
                DateTimeOffset.UtcNow,
                cancellationToken);
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Unsupported command",
                detail: "Supported commands are MANUAL_GREEN_REQUEST and RETURN_TO_AUTOMATIC.");
        }

        try
        {
            var state = await runtimeStore.ApplyCommandAsync(
                junctionId,
                command,
                DateTimeOffset.UtcNow,
                cancellationToken);
            state = await runtimeStore.ReconcileDemandAsync(
                junctionId,
                DateTimeOffset.UtcNow,
                cancellationToken);
            return Ok(ToResponse(state));
        }
        catch (KeyNotFoundException)
        {
            return Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Junction not found",
                detail: $"Junction '{junctionId}' is not registered.");
        }
        catch (ArgumentException exception)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid junction command",
                detail: exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Command conflicts with junction state",
                detail: exception.Message);
        }
    }

    private static JunctionRuntimeResponse ToResponse(JunctionRuntimeState state) => new(
        state.JunctionId,
        state.Mode,
        state.CurrentPhase,
        state.ActiveMovementGroupId,
        state.PendingMovementGroupId,
        state.DesiredSignals.Signals,
        state.ActualSignals.Signals?.Signals,
        state.ControllerStatus,
        state.TransitionDeadlineAt,
        state.ManualOverrideExpiresAt,
        state.PendingControllerCommandId);
}
